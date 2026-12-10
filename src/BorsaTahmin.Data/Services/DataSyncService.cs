using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Services;

public sealed record DataSyncReport(
    int NewPriceBars,
    int NewNewsItems,
    int UpdatedSentimentDays,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Fiyat ve haber sağlayıcılarından verileri çeker, SQLite veritabanına yazar,
/// duygu analizi çalıştırıp günlük duygu skorlarını (S_d + EMA3) günceller.
/// </summary>
public sealed class DataSyncService(
    SqliteMarketDataRepository repository,
    IPriceProvider priceProvider,
    IEnumerable<INewsProvider> newsProviders,
    ISentimentService sentimentService,
    IOptions<AppOptions> options,
    ILogger<DataSyncService> logger)
{
    public async Task<DataSyncReport> SyncAllAsync(CancellationToken ct = default)
    {
        await repository.EnsureInitializedAsync(ct);

        int totalNewBars = 0;
        int totalNewNews = 0;
        var warnings = new List<string>();
        var affectedDays = new HashSet<(string Symbol, DateOnly Day)>();

        // 1. Fiyatları çek (Yahoo Finance)
        int priceRecordCount = 0;
        Exception? lastPriceError = null;
        foreach (var stock in options.Value.Stocks)
        {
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

        // 2. Haberleri çek ve işlem gününe hizala (RSS + GDELT)
        var nonIndexStocks = options.Value.Stocks.Where(s => !s.IsIndex).ToList();
        foreach (var provider in newsProviders)
        {
            int providerNewsCount = 0;
            Exception? providerError = null;

            try
            {
                // Önce genel akışı tara (symbol = "")
                var generalItems = await provider.FetchNewsAsync("", ct);
                totalNewNews += await SaveAndTrackNewsAsync(generalItems, nonIndexStocks, affectedDays, ct);
                providerNewsCount += generalItems.Count;

                // GDELT gibi hisse bazlı sorgu destekleyen kaynaklar için hisse bazlı çek
                if (string.Equals(provider.SourceName, "GDELT", StringComparison.OrdinalIgnoreCase))
                {
                    foreach (var stock in nonIndexStocks)
                    {
                        var stockItems = await provider.FetchNewsAsync(stock.Symbol, ct);
                        totalNewNews += await SaveAndTrackNewsAsync(stockItems, nonIndexStocks, affectedDays, ct);
                        providerNewsCount += stockItems.Count;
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

        // 3. Etkilenen hisse ve işlem günleri için günlük duygu skorunu (S_d + EMA3) hesapla
        int updatedSentimentDays = 0;
        foreach (var (symbol, day) in affectedDays.OrderBy(x => x.Day))
        {
            await RecalculateDailySentimentAsync(symbol, day, ct);
            updatedSentimentDays++;
        }

        // Eğer tüm kaynaklar tamamen çöktüyse DataSourceException fırlat ki ErrorHandler çevrimdışı moda geçebilsin
        if (totalNewBars == 0 && totalNewNews == 0 && warnings.Count > 0 && lastPriceError is not null)
        {
            throw new DataSourceException(priceProvider.SourceName, warnings[0], lastPriceError);
        }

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
                    // Duygu modeli henüz eğitilmemişse nötr kabul edilir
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

        // 3 günlük üssel hareketli ortalama (EMA3)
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
