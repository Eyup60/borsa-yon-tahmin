using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Services;

public sealed class DataSyncService(
    SqliteMarketDataRepository repository,
    IPriceProvider priceProvider,
    IEnumerable<INewsProvider> newsProviders,
    ISentimentService sentimentService,
    IOptions<AppOptions> options,
    ILogger<DataSyncService> logger) : IDataSyncService
{
    /// <summary>Eski araçlar ve basit çağrılar için ilerleme/parametre almayan uyumluluk sarmalayıcısı.</summary>
    public Task<DataSyncReport> SyncAllAsync(CancellationToken ct = default) => SyncAsync(progress: null, ct);

    public async Task<DataSyncReport> SyncAsync(IProgress<SyncProgress>? progress = null, CancellationToken ct = default)
    {
        progress?.Report(new SyncProgress("Veritabanı hazırlanıyor…", 5));
        await repository.EnsureInitializedAsync(ct);

        int totalNewBars = 0;
        int totalNewNews = 0;
        var warnings = new List<string>();
        var affectedDays = new HashSet<(string Symbol, DateOnly Day)>();

        // 1. Fiyatları çek (Yahoo Finance) — %10..%45
        var stocks = options.Value.Stocks;
        int priceRecordCount = 0;
        Exception? lastPriceError = null;
        for (int i = 0; i < stocks.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var stock = stocks[i];
            int pct = 10 + (int)((i / (double)Math.Max(1, stocks.Count)) * 35);
            progress?.Report(new SyncProgress($"{stock.Symbol} fiyatları çekiliyor…", pct));

            try
            {
                var lastDate = await repository.GetLastPriceDateAsync(stock.Symbol, ct);
                var from = lastDate?.AddDays(-5) ?? DateOnly.FromDateTime(DateTime.Today.AddYears(-2));
                var bars = await priceProvider.FetchPricesAsync(stock.Symbol, from, ct);
                totalNewBars += await repository.UpsertPricesAsync(bars, ct);
                priceRecordCount += bars.Count;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastPriceError = ex;
                warnings.Add($"{stock.Symbol} fiyatları alınamadı: {ex.Message}");
                logger.LogWarning(ex, "Fiyat senkronizasyonu başarısız: {Symbol}", stock.Symbol);
            }
        }

        await repository.UpsertSourceStatusAsync(new DataSourceStatus
        {
            Source = priceProvider.SourceName,
            LastSuccessAt = lastPriceError is null ? DateTime.Now : null,
            LastError = lastPriceError?.Message,
            RecordCount = priceRecordCount
        }, ct);

        // 2. Haberleri çek (RSS, KAP, GDELT) — %45..%80
        var providerList = newsProviders.ToList();
        var nonIndexStocks = stocks.Where(s => !s.IsIndex).ToList();
        for (int p = 0; p < providerList.Count; p++)
        {
            ct.ThrowIfCancellationRequested();
            var provider = providerList[p];
            int pct = 45 + (int)((p / (double)Math.Max(1, providerList.Count)) * 35);
            progress?.Report(new SyncProgress($"{provider.SourceName} haberleri çekiliyor…", pct));

            int providerNewsCount = 0;
            Exception? providerError = null;
            try
            {
                var generalItems = await provider.FetchNewsAsync("", ct);
                totalNewNews += await SaveAndTrackNewsAsync(generalItems, nonIndexStocks, affectedDays, ct);
                providerNewsCount += generalItems.Count;

                if (string.Equals(provider.SourceName, "GDELT", StringComparison.OrdinalIgnoreCase))
                {
                    var batches = nonIndexStocks.Chunk(5).ToList();
                    for (int bIdx = 0; bIdx < batches.Count; bIdx++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var batch = batches[bIdx];
                        var batchSymbols = string.Join(",", batch.Select(s => s.Symbol));
                        int subPct = pct + (int)(((bIdx + 1) / (double)(batches.Count + 1)) * (35.0 / Math.Max(1, providerList.Count)));
                        progress?.Report(new SyncProgress($"GDELT haberleri çekiliyor ({batchSymbols})…", Math.Min(79, subPct)));

                        try
                        {
                            var stockItems = await provider.FetchNewsAsync(batchSymbols, ct);
                            totalNewNews += await SaveAndTrackNewsAsync(stockItems, nonIndexStocks, affectedDays, ct);
                            providerNewsCount += stockItems.Count;
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception stockEx)
                        {
                            providerError ??= stockEx;
                            warnings.Add($"GDELT ({batchSymbols}): {stockEx.Message}");
                            logger.LogWarning(stockEx, "GDELT hisse haberleri alınamadı: {Symbols}", batchSymbols);
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                providerError = ex;
                warnings.Add($"{provider.SourceName}: {ex.Message}");
                logger.LogWarning(ex, "Haber kaynağı senkronizasyonu başarısız: {Source}", provider.SourceName);
            }

            await repository.UpsertSourceStatusAsync(new DataSourceStatus
            {
                Source = provider.SourceName,
                LastSuccessAt = providerError is null ? DateTime.Now : null,
                LastError = providerError?.Message,
                RecordCount = providerNewsCount
            }, ct);
        }

        // 3. Günlük duygu skorlarını (S_d + EMA3) hesapla — %80..%98
        var orderedDays = affectedDays.OrderBy(x => x.Day).ToList();
        int updatedSentimentDays = 0;
        for (int i = 0; i < orderedDays.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var (symbol, day) = orderedDays[i];
            int pct = 80 + (int)((i / (double)Math.Max(1, orderedDays.Count)) * 18);
            progress?.Report(new SyncProgress($"Duygu skorları hesaplanıyor ({symbol})…", pct));
            await RecalculateDailySentimentAsync(symbol, day, ct);
            updatedSentimentDays++;
        }

        if (totalNewBars == 0 && totalNewNews == 0 && warnings.Count > 0 && lastPriceError is not null)
        {
            throw new DataSourceException(priceProvider.SourceName, warnings[0], lastPriceError);
        }

        progress?.Report(new SyncProgress("Tamamlandı.", 100));
        return new DataSyncReport(totalNewBars, totalNewNews, updatedSentimentDays, warnings);
    }

    private async Task<int> SaveAndTrackNewsAsync(
        IReadOnlyList<NewsItem> items,
        IReadOnlyList<StockOption> stocks,
        HashSet<(string Symbol, DateOnly Day)> affectedDays,
        CancellationToken ct)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        int inserted = await repository.InsertNewNewsAsync(items, ct);
        foreach (var item in items)
        {
            if (!string.IsNullOrWhiteSpace(item.Symbol))
            {
                affectedDays.Add((item.Symbol, item.TradingDay));
            }
            else
            {
                foreach (var s in stocks)
                {
                    affectedDays.Add((s.Symbol, item.TradingDay));
                }
            }
        }

        return inserted;
    }

    private async Task RecalculateDailySentimentAsync(string symbol, DateOnly tradingDay, CancellationToken ct)
    {
        var newsForDay = await repository.GetNewsForDayAsync(symbol, tradingDay, ct);
        if (newsForDay.Count == 0)
        {
            return;
        }

        var scoredItems = new List<NewsItem>();
        double sumDiff = 0.0;

        foreach (var item in newsForDay)
        {
            float pPos, pNeg;
            if (item.PPos.HasValue && item.PNeg.HasValue)
            {
                pPos = item.PPos.Value;
                pNeg = item.PNeg.Value;
            }
            else
            {
                try
                {
                    var pred = sentimentService.PredictSentiment(item.Headline);
                    item.PredictedLabel = pred.Label;
                    item.PPos = pred.PPos;
                    item.PNeg = pred.PNeg;
                    item.PNeu = pred.PNeu;
                    scoredItems.Add(item);
                    pPos = pred.PPos;
                    pNeg = pred.PNeg;
                }
                catch (ModelNotFoundException)
                {
                    pPos = 0f;
                    pNeg = 0f;
                }
            }

            sumDiff += (pPos - pNeg);
        }

        if (scoredItems.Count > 0)
        {
            await repository.UpdateNewsSentimentsAsync(scoredItems, ct);
        }

        double score = Math.Round(Math.Clamp(sumDiff / newsForDay.Count, -1.0, 1.0), 6);
        var recentSentiments = await repository.GetDailySentimentsAsync(symbol, tradingDay.AddDays(-14), ct);
        var prev = recentSentiments.LastOrDefault(x => x.TradingDay < tradingDay);
        double ema3 = prev?.Ema3 is { } prevEma
            ? Math.Round((0.5 * score) + (0.5 * prevEma), 6)
            : score;

        await repository.UpsertDailySentimentAsync(new DailySentiment
        {
            Symbol = symbol,
            TradingDay = tradingDay,
            Score = score,
            NewsCount = newsForDay.Count,
            Ema3 = ema3
        }, ct);
    }
}

