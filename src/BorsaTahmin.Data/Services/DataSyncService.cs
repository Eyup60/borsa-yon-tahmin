using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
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
    internal TimeSpan NewsCallTimeout { get; init; } = TimeSpan.FromSeconds(12);
    internal TimeSpan GdeltCallTimeout { get; init; } = TimeSpan.FromSeconds(15);
    private bool _reassignedOnce;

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

        // 1. Fiyatları paralel çek (Yahoo Finance, en fazla 5 eşzamanlı istek) — %10..%45
        var stocks = options.Value.Stocks;
        int priceRecordCount = 0;
        Exception? lastPriceError = null;
        if (stocks.Count > 0)
        {
            progress?.Report(new SyncProgress("Fiyatlar çekiliyor (Yahoo Finance)…", 10));
            using var priceGate = new SemaphoreSlim(5, 5);
            var priceTasks = stocks.Select(async stock =>
            {
                await priceGate.WaitAsync(ct);
                try
                {
                    var lastDate = await repository.GetLastPriceDateAsync(stock.Symbol, ct);
                    var from = lastDate?.AddDays(-5) ?? DateOnly.FromDateTime(DateTime.Today.AddYears(-2));
                    var bars = await priceProvider.FetchPricesAsync(stock.Symbol, from, ct);
                    return (stock.Symbol, Bars: (IReadOnlyList<PriceBar>)bars, Error: (Exception?)null);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return (stock.Symbol, Bars: (IReadOnlyList<PriceBar>)[], Error: (Exception?)ex);
                }
                finally
                {
                    priceGate.Release();
                }
            }).ToList();

            int completedPrices = 0;
            while (priceTasks.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var finished = await Task.WhenAny(priceTasks);
                priceTasks.Remove(finished);
                var priceRes = await finished;
                completedPrices++;

                if (priceRes.Error is not null)
                {
                    lastPriceError ??= priceRes.Error;
                    warnings.Add($"{priceRes.Symbol} fiyatları alınamadı: {priceRes.Error.Message}");
                    logger.LogWarning(priceRes.Error, "Fiyat senkronizasyonu başarısız: {Symbol}", priceRes.Symbol);
                }
                else if (priceRes.Bars.Count > 0)
                {
                    totalNewBars += await repository.UpsertPricesAsync(priceRes.Bars, ct);
                    priceRecordCount += priceRes.Bars.Count;
                }

                int pct = 10 + (int)((completedPrices / (double)stocks.Count) * 35);
                progress?.Report(new SyncProgress($"Fiyatlar çekildi ({completedPrices}/{stocks.Count}: {priceRes.Symbol})…", Math.Min(44, pct)));
            }
        }

        await repository.UpsertSourceStatusAsync(new DataSourceStatus
        {
            Source = priceProvider.SourceName,
            LastSuccessAt = lastPriceError is null ? DateTime.Now : null,
            LastError = lastPriceError?.Message,
            RecordCount = priceRecordCount
        }, ct);

        // 1b. VR-08: Gözlemlenen XU100 işlem günü takvimini haber hizalaması için hazırla.
        var xu100Symbol = stocks.FirstOrDefault(s => s.IsIndex)?.Symbol ?? "XU100";
        var xu100Bars = await repository.GetPricesAsync(xu100Symbol, new DateOnly(2020, 1, 1), ct);
        IReadOnlySet<DateOnly>? xu100TradingDays = xu100Bars.Count > 0
            ? xu100Bars.Select(b => b.Date).ToHashSet()
            : null;

        // 2. Haberleri paralel çek (RSS, KAP, GDELT) — %45..%80
        var providerList = newsProviders.ToList();
        var nonIndexStocks = stocks.Where(s => !s.IsIndex).ToList();
        if (providerList.Count > 0)
        {
            progress?.Report(new SyncProgress(
                $"Haberler çekiliyor ({string.Join(", ", providerList.Select(p => p.SourceName))})…",
                45));

            var pending = providerList
                .Select(provider => FetchProviderNewsAsync(provider, nonIndexStocks, ct))
                .ToList();

            var remainingNames = providerList.Select(p => p.SourceName).ToList();
            int completed = 0;

            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var finished = await Task.WhenAny(pending);
                pending.Remove(finished);

                var res = await finished;
                completed++;
                remainingNames.Remove(res.Provider.SourceName);

                if (res.Items.Count > 0)
                {
                    totalNewNews += await SaveAndTrackNewsAsync(res.Items, nonIndexStocks, affectedDays, xu100TradingDays, ct);
                }

                if (res.Warnings.Count > 0)
                {
                    warnings.AddRange(res.Warnings);
                }

                await repository.UpsertSourceStatusAsync(new DataSourceStatus
                {
                    Source = res.Provider.SourceName,
                    LastSuccessAt = res.Error is null ? DateTime.Now : null,
                    LastError = res.Error?.Message,
                    RecordCount = res.Items.Count
                }, ct);

                int pct = 45 + (int)((completed / (double)providerList.Count) * 35);
                if (remainingNames.Count > 0)
                {
                    progress?.Report(new SyncProgress(
                        $"{res.Provider.SourceName} tamamlandı · bekleniyor: {string.Join(", ", remainingNames)}…",
                        Math.Min(79, pct)));
                }
            }
        }

        // 3. Günlük duygu skorlarını (S_d + EMA3) hesapla — %80..%98
        if (totalNewNews > 0 || !_reassignedOnce)
        {
            var matcher = new StockNewsMatcher(options.Value.Stocks);
            await repository.ReassignUnmatchedNewsSymbolsAsync(matcher, ct);
            _reassignedOnce = true;
        }

        var unscoredDays = await repository.GetUnscoredNewsDaysAsync(ct);
        foreach (var (sym, day) in unscoredDays)
        {
            if (!string.IsNullOrWhiteSpace(sym))
            {
                affectedDays.Add((sym, day));
            }
            else
            {
                foreach (var s in nonIndexStocks)
                {
                    affectedDays.Add((s.Symbol, day));
                }
            }
        }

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

        if (priceRecordCount == 0 && totalNewNews == 0 && warnings.Count > 0 && lastPriceError is not null)
        {
            throw new DataSourceException(priceProvider.SourceName, warnings[0], lastPriceError);
        }

        progress?.Report(new SyncProgress("Tamamlandı.", 100));
        return new DataSyncReport(totalNewBars, totalNewNews, updatedSentimentDays, warnings);
    }

    private sealed record ProviderFetchResult(
        INewsProvider Provider,
        List<NewsItem> Items,
        Exception? Error,
        List<string> Warnings);

    private async Task<ProviderFetchResult> FetchProviderNewsAsync(
        INewsProvider provider,
        IReadOnlyList<StockOption> nonIndexStocks,
        CancellationToken ct)
    {
        var items = new List<NewsItem>();
        var providerWarnings = new List<string>();
        Exception? providerError = null;

        try
        {
            var generalItems = await CallWithBudgetAsync(
                NewsCallTimeout,
                ct,
                token => provider.FetchNewsAsync("", token));
            items.AddRange(generalItems);

            if (string.Equals(provider.SourceName, "GDELT", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var batch in nonIndexStocks.Chunk(5))
                {
                    ct.ThrowIfCancellationRequested();
                    var batchSymbols = string.Join(",", batch.Select(s => s.Symbol));
                    try
                    {
                        var stockItems = await CallWithBudgetAsync(
                            GdeltCallTimeout,
                            ct,
                            token => provider.FetchNewsAsync(batchSymbols, token));
                        items.AddRange(stockItems);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (OperationCanceledException)
                    {
                        var timeoutEx = new TimeoutException($"GDELT ({batchSymbols}) zaman aşımına uğradı (sunucu yanıt vermedi).");
                        providerError ??= timeoutEx;
                        providerWarnings.Add(timeoutEx.Message);
                        logger.LogWarning("GDELT hisse grubu zaman aşımına uğradı, kalan gruplar atlanıyor: {Symbols}", batchSymbols);
                        break;
                    }
                    catch (Exception stockEx)
                    {
                        providerError ??= stockEx;
                        providerWarnings.Add($"GDELT ({batchSymbols}): {stockEx.Message}");
                        logger.LogWarning(stockEx, "GDELT hisse haberleri alınamadı: {Symbols}", batchSymbols);
                    }
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            var timeoutEx = new TimeoutException($"{provider.SourceName} zaman aşımına uğradı (sunucu yanıt vermedi).");
            providerError = timeoutEx;
            providerWarnings.Add(timeoutEx.Message);
            logger.LogWarning("Haber kaynağı zaman aşımına uğradı: {Source}", provider.SourceName);
        }
        catch (Exception ex)
        {
            providerError = ex;
            providerWarnings.Add($"{provider.SourceName}: {ex.Message}");
            logger.LogWarning(ex, "Haber kaynağı senkronizasyonu başarısız: {Source}", provider.SourceName);
        }

        return new ProviderFetchResult(provider, items, providerError, providerWarnings);
    }

    private static async Task<T> CallWithBudgetAsync<T>(
        TimeSpan timeout,
        CancellationToken outerCt,
        Func<CancellationToken, Task<T>> operation)
    {
        using var budgetCts = CancellationTokenSource.CreateLinkedTokenSource(outerCt);
        budgetCts.CancelAfter(timeout);
        return await operation(budgetCts.Token);
    }

    private async Task<int> SaveAndTrackNewsAsync(
        IReadOnlyList<NewsItem> items,
        IReadOnlyList<StockOption> stocks,
        HashSet<(string Symbol, DateOnly Day)> affectedDays,
        IReadOnlySet<DateOnly>? xu100TradingDays,
        CancellationToken ct)
    {
        if (items.Count == 0)
        {
            return 0;
        }

        foreach (var candidate in items)
        {
            candidate.TradingDay = BistTradingCalendar.AlignNewsPublishTime(
                candidate.PublishedAt,
                options.Value.NewsCutoffTime,
                xu100TradingDays);
        }

        var insertedItems = await repository.InsertAndReturnNewNewsAsync(items, ct);
        foreach (var item in insertedItems)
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

        return insertedItems.Count;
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
        bool modelMissing = false;

        foreach (var item in newsForDay)
        {
            float pPos, pNeg;
            if (item.PPos.HasValue && item.PNeg.HasValue)
            {
                pPos = item.PPos.Value;
                pNeg = item.PNeg.Value;
            }
            else if (modelMissing)
            {
                pPos = 0f;
                pNeg = 0f;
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
                    modelMissing = true;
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

