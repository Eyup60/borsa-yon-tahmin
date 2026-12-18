using System.Text.Json;
using BorsaTahmin.Core.Wealth;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Yahoo Finance Chart API üzerinden ABD hisseleri, ETF'ler, emtia kontratları (GC=F, SI=F, PL=F, PA=F, CL=F)
/// ve yedek döviz paritelerini paralel çeker; ons altından gram/çeyrek/tam altın ve ALTIN.S1 fiyatını türetir.
/// </summary>
public sealed class GlobalAssetPriceProvider(HttpClient httpClient, ILogger<GlobalAssetPriceProvider> logger)
{
    public const decimal TroyOunceGrams = 31.1034768m;

    private static readonly (string InternalSymbol, string YahooTicker, AssetClass AssetClass, string Currency)[] Targets =
    [
        ("AAPL", "AAPL", AssetClass.EquityUs, "USD"),
        ("MSFT", "MSFT", AssetClass.EquityUs, "USD"),
        ("NVDA", "NVDA", AssetClass.EquityUs, "USD"),
        ("AMZN", "AMZN", AssetClass.EquityUs, "USD"),
        ("GOOGL", "GOOGL", AssetClass.EquityUs, "USD"),
        ("TSLA", "TSLA", AssetClass.EquityUs, "USD"),
        ("SPY", "SPY", AssetClass.Etf, "USD"),
        ("QQQ", "QQQ", AssetClass.Etf, "USD"),
        ("VOO", "VOO", AssetClass.Etf, "USD"),
        ("XAU_OZ", "GC=F", AssetClass.Commodity, "USD"),
        ("XAG_OZ", "SI=F", AssetClass.Commodity, "USD"),
        ("XPT", "PL=F", AssetClass.Commodity, "USD"),
        ("XPD", "PA=F", AssetClass.Commodity, "USD"),
        ("BRENT", "CL=F", AssetClass.Commodity, "USD"),
    ];

    private static readonly (string Currency, string YahooTicker)[] FxFallbacks =
    [
        ("USD", "TRY=X"),
        ("EUR", "EURTRY=X"),
        ("GBP", "GBPTRY=X"),
        ("CHF", "CHFTRY=X"),
    ];

    public async Task<IReadOnlyList<FxRate>> FetchFxFallbackRatesAsync(CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var tasks = FxFallbacks.Select(async pair =>
        {
            var (price, _) = await FetchTickerPriceAsync(pair.YahooTicker, ct);
            return price is > 0m
                ? new FxRate
                {
                    BaseCurrency = pair.Currency,
                    TargetCurrency = "TRY",
                    Rate = Math.Round(price.Value, 4),
                    RateDate = today,
                    Source = "Yahoo Finance",
                    UpdatedAtUtc = now,
                }
                : null;
        });

        var resolved = await Task.WhenAll(tasks);
        return resolved.OfType<FxRate>().ToList();
    }

    public async Task<IReadOnlyList<AssetQuote>> FetchGlobalQuotesAsync(decimal usdTryRate, CancellationToken ct = default)
    {
        using var gate = new SemaphoreSlim(5, 5);
        var now = DateTime.UtcNow;

        var tasks = Targets.Select(async target =>
        {
            await gate.WaitAsync(ct);
            try
            {
                var (price, changePct) = await FetchTickerPriceAsync(target.YahooTicker, ct);
                return (Target: target, Price: price, ChangePercent: changePct);
            }
            finally
            {
                gate.Release();
            }
        });

        var rawResults = await Task.WhenAll(tasks);
        var quotes = new List<AssetQuote>();
        decimal? goldOunceUsd = null;
        double goldChangePct = 0.0;
        decimal? silverOunceUsd = null;
        double silverChangePct = 0.0;

        foreach (var item in rawResults)
        {
            if (item.Price is not > 0m)
            {
                continue;
            }

            if (item.Target.InternalSymbol == "XAU_OZ")
            {
                goldOunceUsd = item.Price.Value;
                goldChangePct = item.ChangePercent;
                continue;
            }

            if (item.Target.InternalSymbol == "XAG_OZ")
            {
                silverOunceUsd = item.Price.Value;
                silverChangePct = item.ChangePercent;
                continue;
            }

            var price = Math.Round(item.Price.Value, 4);
            var priceTry = string.Equals(item.Target.Currency, "USD", StringComparison.OrdinalIgnoreCase)
                ? (usdTryRate > 0m ? Math.Round(price * usdTryRate, 4) : 0m)
                : price;

            quotes.Add(new AssetQuote
            {
                Symbol = item.Target.InternalSymbol,
                AssetClass = item.Target.AssetClass,
                Currency = item.Target.Currency,
                Price = price,
                PriceTry = priceTry,
                ChangePercent = Math.Round(item.ChangePercent, 2),
                Source = "Yahoo Finance",
                UpdatedAtUtc = now,
            });
        }

        if (goldOunceUsd.HasValue && usdTryRate > 0m)
        {
            quotes.AddRange(DeriveGoldQuotes(goldOunceUsd.Value, usdTryRate, goldChangePct, now));
        }

        if (silverOunceUsd.HasValue && usdTryRate > 0m)
        {
            var gramSilverTry = Math.Round((silverOunceUsd.Value / TroyOunceGrams) * usdTryRate, 4);
            quotes.Add(new AssetQuote
            {
                Symbol = "XAG_GR",
                AssetClass = AssetClass.Commodity,
                Currency = "TRY",
                Price = gramSilverTry,
                PriceTry = gramSilverTry,
                ChangePercent = Math.Round(silverChangePct, 2),
                Source = "Yahoo (SI=F)",
                UpdatedAtUtc = now,
            });
        }

        return quotes;
    }

    public static IReadOnlyList<AssetQuote> DeriveGoldQuotes(
        decimal goldOunceUsd,
        decimal usdTryRate,
        double changePercent,
        DateTime? updatedAtUtc = null)
    {
        if (goldOunceUsd <= 0m || usdTryRate <= 0m)
        {
            return [];
        }

        var now = updatedAtUtc ?? DateTime.UtcNow;
        var gramTry = Math.Round((goldOunceUsd / TroyOunceGrams) * usdTryRate, 2);
        var ceyrekTry = Math.Round(gramTry * 1.63m, 2);
        var tamTry = Math.Round(gramTry * 6.52m, 2);
        var sertifikaTry = Math.Round(gramTry / 100m, 2);

        return
        [
            new AssetQuote
            {
                Symbol = "XAU_GR",
                AssetClass = AssetClass.Gold,
                Currency = "TRY",
                Price = gramTry,
                PriceTry = gramTry,
                ChangePercent = Math.Round(changePercent, 2),
                Source = "Yahoo (GC=F)+TCMB",
                UpdatedAtUtc = now,
            },
            new AssetQuote
            {
                Symbol = "XAU_CEYREK",
                AssetClass = AssetClass.Gold,
                Currency = "TRY",
                Price = ceyrekTry,
                PriceTry = ceyrekTry,
                ChangePercent = Math.Round(changePercent, 2),
                Source = "Türetilen (Gram)",
                UpdatedAtUtc = now,
            },
            new AssetQuote
            {
                Symbol = "XAU_TAM",
                AssetClass = AssetClass.Gold,
                Currency = "TRY",
                Price = tamTry,
                PriceTry = tamTry,
                ChangePercent = Math.Round(changePercent, 2),
                Source = "Türetilen (Gram)",
                UpdatedAtUtc = now,
            },
            new AssetQuote
            {
                Symbol = "ALTIN.S1",
                AssetClass = AssetClass.Gold,
                Currency = "TRY",
                Price = sertifikaTry,
                PriceTry = sertifikaTry,
                ChangePercent = Math.Round(changePercent, 2),
                Source = "Türetilen (0,01g)",
                UpdatedAtUtc = now,
            },
        ];
    }

    private async Task<(decimal? Price, double ChangePercent)> FetchTickerPriceAsync(string yahooTicker, CancellationToken ct)
    {
        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(yahooTicker)}?range=5d&interval=1d";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) BorsaTahmin/1.0");

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                return (null, 0.0);
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("chart", out var chart)
                || !chart.TryGetProperty("result", out var results)
                || results.ValueKind != JsonValueKind.Array
                || results.GetArrayLength() == 0)
            {
                return (null, 0.0);
            }

            var resultEl = results[0];
            var meta = resultEl.GetProperty("meta");
            decimal? marketPrice = meta.TryGetProperty("regularMarketPrice", out var rp) && rp.TryGetDecimal(out var mp)
                ? mp
                : null;
            if (marketPrice is null or <= 0m)
            {
                return (null, 0.0);
            }

            decimal? prevClose = null;
            if (meta.TryGetProperty("regularMarketPreviousClose", out var rmpc) && rmpc.TryGetDecimal(out var rmp) && rmp > 0m)
            {
                prevClose = rmp;
            }
            else if (meta.TryGetProperty("previousClose", out var pc0) && pc0.TryGetDecimal(out var p0) && p0 > 0m)
            {
                prevClose = p0;
            }
            else
            {
                prevClose = TryResolvePreviousDailyClose(resultEl, marketPrice.Value);
            }

            if (prevClose is null or <= 0m
                && meta.TryGetProperty("chartPreviousClose", out var cpc)
                && cpc.TryGetDecimal(out var cprev)
                && cprev > 0m)
            {
                prevClose = cprev;
            }

            double changePct = prevClose is > 0m
                ? (double)((marketPrice.Value - prevClose.Value) / prevClose.Value * 100m)
                : 0.0;

            return (marketPrice, changePct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "Global fiyat çekilemedi: {Ticker}", yahooTicker);
            return (null, 0.0);
        }
    }

    private static decimal? TryResolvePreviousDailyClose(JsonElement resultEl, decimal marketPrice)
    {
        if (!resultEl.TryGetProperty("indicators", out var indicators)
            || !indicators.TryGetProperty("quote", out var quotes)
            || quotes.ValueKind != JsonValueKind.Array
            || quotes.GetArrayLength() == 0
            || !quotes[0].TryGetProperty("close", out var closeArr)
            || closeArr.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var closes = new List<decimal>();
        foreach (var el in closeArr.EnumerateArray())
        {
            if (el.ValueKind == JsonValueKind.Number && el.TryGetDecimal(out var val) && val > 0m)
            {
                closes.Add(val);
            }
        }

        if (closes.Count == 0)
        {
            return null;
        }

        var tolerance = Math.Max(0.01m, marketPrice * 0.001m);
        if (closes.Count >= 2 && Math.Abs(closes[^1] - marketPrice) <= tolerance)
        {
            return closes[^2];
        }

        return Math.Abs(closes[^1] - marketPrice) > tolerance
            ? closes[^1]
            : (closes.Count >= 2 ? closes[^2] : null);
    }
}
