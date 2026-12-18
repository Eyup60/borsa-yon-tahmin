using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Services;

/// <summary>
/// TCMB XML döviz kurları, BtcTurk/Binance kripto paraları, Yahoo ABD/Emtia fiyatları ve yerel BIST kapanışlarını
/// paralel olarak toplayıp SQLite önbelleğine (FxRates & AssetQuotes) yazar.
/// </summary>
public sealed class MultiAssetMarketDataService(
    IWealthRepository wealthRepository,
    SqliteMarketDataRepository marketRepository,
    TcmbFxProvider tcmbFxProvider,
    CryptoPriceProvider cryptoPriceProvider,
    GlobalAssetPriceProvider globalProvider,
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

        // 2. Kripto, Global ABD/Emtia ve yerel BIST fiyatlarını paralel topla
        var cryptoTask = cryptoPriceProvider.FetchQuotesAsync(usdTry, ct);
        var globalTask = globalProvider.FetchGlobalQuotesAsync(usdTry, ct);
        var bistTask = ReadLocalBistQuotesAsync(ct);

        await Task.WhenAll(cryptoTask, globalTask, bistTask);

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
        allQuotes.AddRange(globalQuotes);
        if (globalQuotes.Count > 0)
        {
            activeSources.Add("Yahoo ABD/Emtia");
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
