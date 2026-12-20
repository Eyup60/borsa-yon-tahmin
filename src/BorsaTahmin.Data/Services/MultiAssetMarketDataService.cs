using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Services;

/// <summary>
/// TCMB XML döviz kurları, BtcTurk/Binance kripto paraları, Yahoo ABD/Emtia fiyatları,
/// yerel BIST kapanışları ve kayıtlı herhangi bir <see cref="ISystemApiKeyProvider"/> kaynağını
/// (TCMB EVDS, ExchangeRate-API, Twelve Data, CoinGecko vb.) tek boru hattında birleştirir.
/// </summary>
public sealed class MultiAssetMarketDataService(
    IWealthRepository wealthRepository,
    SqliteMarketDataRepository marketRepository,
    TcmbFxProvider tcmbFxProvider,
    CryptoPriceProvider cryptoPriceProvider,
    GlobalAssetPriceProvider globalProvider,
    SystemApiProviderRegistry apiProviderRegistry,
    ISecureApiConnectionStore apiConnectionStore,
    IOptions<AppOptions> options,
    ILogger<MultiAssetMarketDataService> logger) : IMultiAssetQuoteService
{
    public async Task<MultiAssetSyncReport> SyncQuotesAndFxAsync(CancellationToken ct = default)
    {
        await wealthRepository.EnsureSeedCatalogAsync(ct);

        var warnings = new List<string>();
        var activeSources = new List<string>();

        // 0. Canlı veri sağlayan kayıtlı sistem API anahtarlarını tek seferde çöz
        var activeLiveProviders = new List<(ISystemApiKeyProvider Provider, string ApiKey)>();
        foreach (var provider in apiProviderRegistry.All.Where(p => p.SupportsLiveQuotes))
        {
            var key = await apiConnectionStore.ResolveSystemApiKeyAsync(provider.ProviderKey, ct: ct);
            if (!string.IsNullOrWhiteSpace(key))
            {
                activeLiveProviders.Add((provider, key));
            }
        }

        // 1. Döviz kurları: TCMB XML (yoksa Yahoo FX) + kayıtlı FX API sağlayıcıları (Priority sırasıyla üzerine yazar)
        var fxMap = new Dictionary<string, FxRate>(StringComparer.OrdinalIgnoreCase);
        var baseFxRates = await tcmbFxProvider.FetchDailyRatesAsync(ct);
        if (baseFxRates.Count == 0)
        {
            warnings.Add("TCMB XML yanıt vermedi; Yahoo Finance FX yedeği kullanıldı.");
            baseFxRates = await globalProvider.FetchFxFallbackRatesAsync(ct);
            if (baseFxRates.Count > 0)
            {
                activeSources.Add("Yahoo FX");
            }
        }
        else
        {
            activeSources.Add("TCMB XML");
        }

        foreach (var fx in baseFxRates)
        {
            fxMap[fx.BaseCurrency] = fx;
        }

        var extraQuotesFromFxProviders = new List<(int Priority, string SourceName, IReadOnlyList<AssetQuote> Quotes)>();
        var fxApiProviders = activeLiveProviders.Where(x => x.Provider.ProvidesFxRates).ToList();
        if (fxApiProviders.Count > 0)
        {
            var fxApiResults = await Task.WhenAll(fxApiProviders.Select(async entry =>
                (entry.Provider, Result: await entry.Provider.FetchMarketDataAsync(entry.ApiKey, 0m, ct))));

            foreach (var (provider, result) in fxApiResults.OrderBy(r => r.Provider.Priority))
            {
                if (result.FxRates.Count > 0)
                {
                    foreach (var fx in result.FxRates)
                    {
                        fxMap[fx.BaseCurrency] = fx;
                    }

                    activeSources.Add(provider.DisplaySourceName);
                }
                else if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
                {
                    warnings.Add($"{provider.DisplaySourceName} kullanılamadı ({result.ErrorMessage}); mevcut kur korundu.");
                }

                if (result.Quotes.Count > 0)
                {
                    extraQuotesFromFxProviders.Add((provider.Priority, provider.DisplaySourceName, result.Quotes));
                }
            }
        }

        var fxRates = fxMap.Values.ToList();
        if (fxRates.Count > 0)
        {
            await wealthRepository.UpsertFxRatesAsync(fxRates, ct);
        }

        var usdTry = fxMap.TryGetValue("USD", out var usdRate) ? usdRate.Rate : 0m;
        if (usdTry <= 0m)
        {
            var storedFx = await wealthRepository.GetFxRatesAsync(ct);
            usdTry = storedFx.FirstOrDefault(r => string.Equals(r.BaseCurrency, "USD", StringComparison.OrdinalIgnoreCase))?.Rate ?? 0m;
        }

        // 2. Kripto, Global ABD/Emtia, yerel BIST ve kayıtlı diğer API sağlayıcılarını paralel topla
        var quoteApiProviders = activeLiveProviders.Where(x => !x.Provider.ProvidesFxRates).ToList();
        var cryptoTask = cryptoPriceProvider.FetchQuotesAsync(usdTry, ct);
        var globalTask = globalProvider.FetchGlobalQuotesAsync(usdTry, ct);
        var bistTask = ReadLocalBistQuotesAsync(ct);
        var quoteApiTasks = quoteApiProviders
            .Select(async entry => (entry.Provider, Result: await entry.Provider.FetchMarketDataAsync(entry.ApiKey, usdTry, ct)))
            .ToList();

        await Task.WhenAll(cryptoTask, globalTask, bistTask, Task.WhenAll(quoteApiTasks));

        // Önce ücretsiz kaynaklar (FX, kripto, global, BIST), sonra öncelik sırasıyla API anahtarlı kaynaklar üzerine yazar.
        var quoteMap = new Dictionary<string, AssetQuote>(StringComparer.OrdinalIgnoreCase);

        foreach (var fx in fxRates)
        {
            quoteMap[fx.BaseCurrency] = new AssetQuote
            {
                Symbol = fx.BaseCurrency,
                AssetClass = AssetClass.Forex,
                Currency = fx.BaseCurrency,
                Price = 1m,
                PriceTry = fx.Rate,
                ChangePercent = 0.0,
                Source = fx.Source,
                UpdatedAtUtc = fx.UpdatedAtUtc,
            };
        }

        var cryptoQuotes = await cryptoTask;
        foreach (var cq in cryptoQuotes)
        {
            quoteMap[cq.Symbol] = cq;
        }

        if (cryptoQuotes.Count > 0)
        {
            activeSources.Add(cryptoQuotes[0].Source);
        }
        else if (!quoteApiProviders.Any(p => p.Provider.ProviderKey == CoinGeckoPriceProvider.ApiKeyEnvName))
        {
            warnings.Add("Kripto fiyat kaynaklarına ulaşılamadı.");
        }

        var globalQuotes = await globalTask;
        foreach (var gq in globalQuotes)
        {
            quoteMap[gq.Symbol] = gq;
        }

        if (globalQuotes.Count > 0)
        {
            activeSources.Add("Yahoo ABD/Emtia");
        }
        else
        {
            warnings.Add("ABD hisse/emtia verileri alınamadı.");
        }

        var bistQuotes = await bistTask;
        foreach (var bq in bistQuotes)
        {
            quoteMap[bq.Symbol] = bq;
        }

        if (bistQuotes.Count > 0)
        {
            activeSources.Add("BIST (Yerel/Yahoo)");
        }

        // FX aşamasında dönen ek quote'lar varsa uygula
        foreach (var (_, sourceName, quotes) in extraQuotesFromFxProviders.OrderBy(x => x.Priority))
        {
            foreach (var q in quotes)
            {
                quoteMap[q.Symbol] = q;
            }

            if (!activeSources.Contains(sourceName))
            {
                activeSources.Add(sourceName);
            }
        }

        // Kayıtlı diğer canlı API sağlayıcıları (Twelve Data, CoinGecko vb.)
        var quoteApiResults = await Task.WhenAll(quoteApiTasks);
        foreach (var (provider, result) in quoteApiResults.OrderBy(r => r.Provider.Priority))
        {
            if (result.Quotes.Count > 0)
            {
                foreach (var q in result.Quotes)
                {
                    quoteMap[q.Symbol] = q;
                }

                activeSources.Add(provider.DisplaySourceName);
            }
            else if (!string.IsNullOrWhiteSpace(result.ErrorMessage))
            {
                warnings.Add($"{provider.DisplaySourceName} kullanılamadı ({result.ErrorMessage}); ücretsiz yedek kaynak kullanıldı.");
            }
        }

        var allQuotes = quoteMap.Values.ToList();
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
