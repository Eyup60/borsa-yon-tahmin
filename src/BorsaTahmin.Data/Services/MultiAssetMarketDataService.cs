using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Services;

/// <summary>
/// TCMB XML döviz kurları, BtcTurk/Binance kripto paraları, isteğe bağlı Twelve Data ABD hisseleri,
/// Yahoo ABD/Emtia fiyatları ve yerel BIST kapanışlarını paralel toplayıp SQLite önbelleğine yazar.
/// </summary>
public sealed class MultiAssetMarketDataService(
    IWealthRepository wealthRepository,
    SqliteMarketDataRepository marketRepository,
    TcmbFxProvider tcmbFxProvider,
    CryptoPriceProvider cryptoPriceProvider,
    GlobalAssetPriceProvider globalProvider,
    TwelveDataPriceProvider twelveDataProvider,
    ISecureApiConnectionStore apiConnectionStore,
    IOptions<AppOptions> options,
    ILogger<MultiAssetMarketDataService> logger) : IMultiAssetQuoteService
{
    public async Task<MultiAssetSyncReport> SyncQuotesAndFxAsync(CancellationToken ct = default)
    {
        await wealthRepository.EnsureSeedCatalogAsync(ct);

        var warnings = new List<string>();
        var activeSources = new List<string>();

        // 1. Önce döviz kurlarını çek (TCMB XML -> yoksa Yahoo FX yedeği)
        var fxRates = (await tcmbFxProvider.FetchDailyRatesAsync(ct)).ToList();
        if (fxRates.Count == 0)
        {
            warnings.Add("TCMB XML yanıt vermedi; Yahoo Finance FX yedeği kullanıldı.");
            fxRates = (await globalProvider.FetchFxFallbackRatesAsync(ct)).ToList();
            if (fxRates.Count > 0)
            {
                activeSources.Add("Yahoo FX");
            }
        }
        else
        {
            activeSources.Add("TCMB XML");
        }

        if (fxRates.Count > 0)
        {
            await wealthRepository.UpsertFxRatesAsync(fxRates, ct);
        }

        var usdTry = fxRates.FirstOrDefault(r => string.Equals(r.BaseCurrency, "USD", StringComparison.OrdinalIgnoreCase))?.Rate ?? 0m;
        if (usdTry <= 0m)
        {
            var storedFx = await wealthRepository.GetFxRatesAsync(ct);
            usdTry = storedFx.FirstOrDefault(r => string.Equals(r.BaseCurrency, "USD", StringComparison.OrdinalIgnoreCase))?.Rate ?? 0m;
        }

        // 2. Kripto, Global ABD/Emtia, isteğe bağlı Twelve Data ve yerel BIST fiyatlarını paralel topla
        var twelveDataKey = await apiConnectionStore.ResolveSystemApiKeyAsync(TwelveDataPriceProvider.ApiKeyEnvName, ct: ct);
        var cryptoTask = cryptoPriceProvider.FetchQuotesAsync(usdTry, ct);
        var globalTask = globalProvider.FetchGlobalQuotesAsync(usdTry, ct);
        var bistTask = ReadLocalBistQuotesAsync(ct);
        var twelveDataTask = !string.IsNullOrWhiteSpace(twelveDataKey)
            ? twelveDataProvider.FetchUsQuotesAsync(twelveDataKey, usdTry, ct)
            : Task.FromResult<(IReadOnlyList<AssetQuote> Quotes, string? ErrorMessage)>(([], null));

        await Task.WhenAll(cryptoTask, globalTask, bistTask, twelveDataTask);

        var allQuotes = new List<AssetQuote>();

        foreach (var fx in fxRates)
        {
            allQuotes.Add(new AssetQuote
            {
                Symbol = fx.BaseCurrency,
                AssetClass = AssetClass.Forex,
                Currency = fx.BaseCurrency,
                Price = 1m,
                PriceTry = fx.Rate,
                ChangePercent = 0.0,
                Source = fx.Source,
                UpdatedAtUtc = fx.UpdatedAtUtc,
            });
        }

        var cryptoQuotes = await cryptoTask;
        allQuotes.AddRange(cryptoQuotes);
        if (cryptoQuotes.Count > 0)
        {
            activeSources.Add(cryptoQuotes[0].Source);
        }
        else
        {
            warnings.Add("Kripto fiyat kaynaklarına ulaşılamadı.");
        }

        var globalQuotes = await globalTask;
        var mergedGlobal = new Dictionary<string, AssetQuote>(StringComparer.OrdinalIgnoreCase);
        foreach (var gq in globalQuotes)
        {
            mergedGlobal[gq.Symbol] = gq;
        }

        if (globalQuotes.Count > 0)
        {
            activeSources.Add("Yahoo ABD/Emtia");
        }

        var (twelveDataQuotes, twelveDataError) = await twelveDataTask;
        if (twelveDataQuotes.Count > 0)
        {
            foreach (var tdq in twelveDataQuotes)
            {
                mergedGlobal[tdq.Symbol] = tdq;
            }

            activeSources.Add(TwelveDataPriceProvider.SourceName);
        }
        else if (!string.IsNullOrWhiteSpace(twelveDataKey) && !string.IsNullOrWhiteSpace(twelveDataError))
        {
            warnings.Add($"Twelve Data kullanılamadı ({twelveDataError}); Yahoo Finance yedeği kullanıldı.");
        }

        if (mergedGlobal.Count > 0)
        {
            allQuotes.AddRange(mergedGlobal.Values);
        }
        else
        {
            warnings.Add("ABD hisse/emtia verileri alınamadı.");
        }

        var bistQuotes = await bistTask;
        allQuotes.AddRange(bistQuotes);
        if (bistQuotes.Count > 0)
        {
            activeSources.Add("BIST (Yerel/Yahoo)");
        }

        await wealthRepository.UpsertAssetQuotesAsync(allQuotes, ct);
        logger.LogInformation("Çoklu varlık senkronizasyonu tamamlandı: {FxCount} kur, {QuoteCount} fiyat", fxRates.Count, allQuotes.Count);

        return new MultiAssetSyncReport(fxRates.Count, allQuotes.Count, activeSources.Distinct().ToList(), warnings);
    }

    private async Task<IReadOnlyList<AssetQuote>> ReadLocalBistQuotesAsync(CancellationToken ct)
    {
        var symbols = options.Value.Stocks
            .Where(s => !s.IsIndex && !string.IsNullOrWhiteSpace(s.Symbol))
            .Select(s => s.Symbol)
            .ToList();
        if (symbols.Count == 0)
        {
            return [];
        }

        var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-14));
        var grouped = await marketRepository.GetPricesForSymbolsAsync(symbols, from, ct);
        var now = DateTime.UtcNow;
        var list = new List<AssetQuote>();

        foreach (var (symbol, bars) in grouped)
        {
            if (bars.Count == 0)
            {
                continue;
            }

            var last = bars[^1];
            double changePct = bars.Count >= 2 && bars[^2].Close > 0m
                ? (double)((last.Close - bars[^2].Close) / bars[^2].Close * 100m)
                : 0.0;

            list.Add(new AssetQuote
            {
                Symbol = symbol,
                AssetClass = AssetClass.EquityTr,
                Currency = "TRY",
                Price = last.Close,
                PriceTry = last.Close,
                ChangePercent = Math.Round(changePct, 2),
                Source = "BIST / Yahoo",
                UpdatedAtUtc = now,
            });
        }

        return list;
    }
}
