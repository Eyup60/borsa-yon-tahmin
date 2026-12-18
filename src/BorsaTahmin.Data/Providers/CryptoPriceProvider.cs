using System.Globalization;
using System.Text.Json;
using BorsaTahmin.Core.Wealth;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Anahtarsız kripto para fiyat sağlayıcısı. Birincil olarak BtcTurk TRY paritelerini,
/// erişilemezse Binance public ticker uç noktasını (USDTRY çarpanıyla) kullanır.
/// </summary>
public sealed class CryptoPriceProvider(HttpClient httpClient, ILogger<CryptoPriceProvider> logger)
{
    public const string BtcTurkTickerUrl = "https://api.btcturk.com/api/v2/ticker";
    public const string BinanceTickerUrl = "https://api.binance.com/api/v3/ticker/price";

    private static readonly Dictionary<string, string> BtcTurkPairs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BTCTRY"] = "BTC",
        ["ETHTRY"] = "ETH",
        ["USDTTRY"] = "USDT",
        ["USDCTRY"] = "USDC",
        ["SOLTRY"] = "SOL",
        ["AVAXTRY"] = "AVAX",
        ["XRPTRY"] = "XRP",
    };

    private static readonly Dictionary<string, string> BinancePairs = new(StringComparer.OrdinalIgnoreCase)
    {
        ["BTCUSDT"] = "BTC",
        ["ETHUSDT"] = "ETH",
        ["SOLUSDT"] = "SOL",
        ["AVAXUSDT"] = "AVAX",
        ["XRPUSDT"] = "XRP",
    };

    public async Task<IReadOnlyList<AssetQuote>> FetchQuotesAsync(decimal usdTryRate, CancellationToken ct = default)
    {
        var btcTurk = await TryFetchBtcTurkAsync(usdTryRate, ct);
        if (btcTurk.Count > 0)
        {
            return btcTurk;
        }

        return await TryFetchBinanceAsync(usdTryRate, ct);
    }

    private async Task<IReadOnlyList<AssetQuote>> TryFetchBtcTurkAsync(decimal usdTryRate, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BtcTurkTickerUrl);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; BorsaTahmin/1.0)");

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("BtcTurk ticker HTTP {Status} döndürdü.", (int)response.StatusCode);
                return [];
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            return ParseBtcTurkJson(json, usdTryRate);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "BtcTurk kripto verisi alınamadı, Binance yedeği denenecek.");
            return [];
        }
    }

    private async Task<IReadOnlyList<AssetQuote>> TryFetchBinanceAsync(decimal usdTryRate, CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, BinanceTickerUrl);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; BorsaTahmin/1.0)");

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Binance ticker HTTP {Status} döndürdü.", (int)response.StatusCode);
                return [];
            }

            var json = await response.Content.ReadAsStringAsync(ct);
            return ParseBinanceJson(json, usdTryRate);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Binance kripto verisi alınamadı.");
            return [];
        }
    }

    internal static IReadOnlyList<AssetQuote> ParseBtcTurkJson(string json, decimal usdTryRate)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var now = DateTime.UtcNow;
        var results = new List<AssetQuote>();

        foreach (var item in data.EnumerateArray())
        {
            var pair = item.TryGetProperty("pair", out var p) ? p.GetString() : null;
            if (string.IsNullOrWhiteSpace(pair) || !BtcTurkPairs.TryGetValue(pair, out var symbol))
            {
                continue;
            }

            if (!item.TryGetProperty("last", out var lastEl) || !TryReadDecimal(lastEl, out var lastPrice) || lastPrice <= 0m)
            {
                continue;
            }

            double changePct = item.TryGetProperty("dailyPercent", out var pctEl) && pctEl.TryGetDouble(out var pct)
                ? pct
                : 0.0;

            results.Add(new AssetQuote
            {
                Symbol = symbol,
                AssetClass = AssetClass.Crypto,
                Currency = "TRY",
                Price = Math.Round(lastPrice, 4),
                PriceTry = Math.Round(lastPrice, 4),
                ChangePercent = Math.Round(changePct, 2),
                Source = "BtcTurk",
                UpdatedAtUtc = now,
            });
        }

        return results;
    }

    internal static IReadOnlyList<AssetQuote> ParseBinanceJson(string json, decimal usdTryRate)
    {
        if (string.IsNullOrWhiteSpace(json) || usdTryRate <= 0m)
        {
            return [];
        }

        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var now = DateTime.UtcNow;
        var results = new List<AssetQuote>();

        foreach (var item in doc.RootElement.EnumerateArray())
        {
            var pair = item.TryGetProperty("symbol", out var s) ? s.GetString() : null;
            if (string.IsNullOrWhiteSpace(pair) || !BinancePairs.TryGetValue(pair, out var symbol))
            {
                continue;
            }

            if (!item.TryGetProperty("price", out var priceEl) || !TryReadDecimal(priceEl, out var usdPrice) || usdPrice <= 0m)
            {
                continue;
            }

            var priceTry = Math.Round(usdPrice * usdTryRate, 4);
            results.Add(new AssetQuote
            {
                Symbol = symbol,
                AssetClass = AssetClass.Crypto,
                Currency = "TRY",
                Price = priceTry,
                PriceTry = priceTry,
                ChangePercent = 0.0,
                Source = "Binance",
                UpdatedAtUtc = now,
            });
        }

        if (results.Count > 0 && usdTryRate > 0m)
        {
            results.Add(new AssetQuote
            {
                Symbol = "USDT",
                AssetClass = AssetClass.Crypto,
                Currency = "TRY",
                Price = usdTryRate,
                PriceTry = usdTryRate,
                ChangePercent = 0.0,
                Source = "Binance+FX",
                UpdatedAtUtc = now,
            });
            results.Add(new AssetQuote
            {
                Symbol = "USDC",
                AssetClass = AssetClass.Crypto,
                Currency = "TRY",
                Price = usdTryRate,
                PriceTry = usdTryRate,
                ChangePercent = 0.0,
                Source = "Binance+FX",
                UpdatedAtUtc = now,
            });
        }

        return results;
    }

    private static bool TryReadDecimal(JsonElement el, out decimal value)
    {
        value = 0m;
        return el.ValueKind switch
        {
            JsonValueKind.Number => el.TryGetDecimal(out value),
            JsonValueKind.String => decimal.TryParse(el.GetString(), NumberStyles.Number, CultureInfo.InvariantCulture, out value),
            _ => false,
        };
    }
}
