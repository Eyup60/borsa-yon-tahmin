using System.Globalization;
using System.Text.Json;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Yahoo Finance Chart API üzerinden günlük BIST OHLCV ve AdjClose verilerini çeker (VR-01).
/// </summary>
public sealed class YahooPriceProvider(HttpClient httpClient, ILogger<YahooPriceProvider> logger) : IPriceProvider
{
    private static readonly TimeZoneInfo TurkeyTimeZone = ResolveTurkeyTimeZone();

    public string SourceName => "Yahoo Finance";

    public async Task<IReadOnlyList<PriceBar>> FetchPricesAsync(string symbol, DateOnly? from = null, CancellationToken ct = default)
    {
        var yahooSymbol = ToYahooSymbol(symbol);
        var startDate = from ?? DateOnly.FromDateTime(DateTime.UtcNow.AddYears(-2));
        var period1 = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).ToUnixTimeSeconds();
        var period2 = DateTimeOffset.UtcNow.AddDays(1).ToUnixTimeSeconds();

        var url = $"https://query1.finance.yahoo.com/v8/finance/chart/{Uri.EscapeDataString(yahooSymbol)}?period1={period1}&period2={period2}&interval=1d&events=div,splits";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) BorsaTahmin/1.0");

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new DataSourceException(SourceName, $"{symbol} fiyat isteği HTTP {(int)response.StatusCode} döndürdü.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

            var chart = doc.RootElement.GetProperty("chart");
            if (chart.TryGetProperty("error", out var errorEl) && errorEl.ValueKind != JsonValueKind.Null)
            {
                var desc = errorEl.TryGetProperty("description", out var d) ? d.GetString() : "Bilinmeyen Yahoo API hatası";
                throw new DataSourceException(SourceName, $"{symbol}: {desc}");
            }

            if (!chart.TryGetProperty("result", out var results) || results.GetArrayLength() == 0)
            {
                return [];
            }

            var result = results[0];
            if (!result.TryGetProperty("timestamp", out var timestampsEl) || timestampsEl.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var indicators = result.GetProperty("indicators");
            var quote = indicators.GetProperty("quote")[0];
            var opens = quote.GetProperty("open");
            var highs = quote.GetProperty("high");
            var lows = quote.GetProperty("low");
            var closes = quote.GetProperty("close");
            var volumes = quote.GetProperty("volume");

            JsonElement? adjCloses = null;
            if (indicators.TryGetProperty("adjclose", out var adjArr) && adjArr.GetArrayLength() > 0 &&
                adjArr[0].TryGetProperty("adjclose", out var adjEl))
            {
                adjCloses = adjEl;
            }

            var barsByDate = new Dictionary<DateOnly, PriceBar>();
            int count = timestampsEl.GetArrayLength();

            for (int i = 0; i < count; i++)
            {
                if (!TryGetDecimal(closes, i, out var close) || close <= 0)
                {
                    continue;
                }

                long unixSec = timestampsEl[i].GetInt64();
                var utcTime = DateTimeOffset.FromUnixTimeSeconds(unixSec);
                var trTime = TimeZoneInfo.ConvertTime(utcTime, TurkeyTimeZone);
                var date = DateOnly.FromDateTime(trTime.DateTime);

                if (from.HasValue && date < from.Value)
                {
                    continue;
                }

                decimal open = TryGetDecimal(opens, i, out var o) && o > 0 ? o : close;
                decimal high = TryGetDecimal(highs, i, out var h) && h > 0 ? Math.Max(h, Math.Max(open, close)) : Math.Max(open, close);
                decimal low = TryGetDecimal(lows, i, out var l) && l > 0 ? Math.Min(l, Math.Min(open, close)) : Math.Min(open, close);
                decimal adjClose = adjCloses.HasValue && TryGetDecimal(adjCloses.Value, i, out var ac) && ac > 0 ? ac : close;
                long volume = TryGetInt64(volumes, i, out var v) && v >= 0 ? v : 0;

                barsByDate[date] = new PriceBar
                {
                    Symbol = symbol.ToUpperInvariant(),
                    Date = date,
                    Open = Math.Round(open, 4),
                    High = Math.Round(high, 4),
                    Low = Math.Round(low, 4),
                    Close = Math.Round(close, 4),
                    AdjClose = Math.Round(adjClose, 4),
                    Volume = volume
                };
            }

            return barsByDate.Values.OrderBy(x => x.Date).ToList();
        }
        catch (DataSourceException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Yahoo Finance fiyat çekme hatası: {Symbol}", symbol);
            throw new DataSourceException(SourceName, $"{symbol} verisi alınırken hata oluştu.", ex);
        }
    }

    internal static string ToYahooSymbol(string symbol)
    {
        var clean = symbol.Trim().ToUpperInvariant();
        return clean.EndsWith(".IS", StringComparison.Ordinal) ? clean : $"{clean}.IS";
    }

    private static bool TryGetDecimal(JsonElement array, int index, out decimal value)
    {
        value = 0m;
        if (index >= array.GetArrayLength())
        {
            return false;
        }

        var el = array[index];
        if (el.ValueKind != JsonValueKind.Number)
        {
            return false;
        }

        if (el.TryGetDecimal(out value))
        {
            return true;
        }

        double d = el.GetDouble();
        if (double.IsFinite(d))
        {
            value = Convert.ToDecimal(d, CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }

    private static bool TryGetInt64(JsonElement array, int index, out long value)
    {
        value = 0;
        if (index >= array.GetArrayLength())
        {
            return false;
        }

        var el = array[index];
        return el.ValueKind == JsonValueKind.Number && el.TryGetInt64(out value);
    }

    private static TimeZoneInfo ResolveTurkeyTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Turkey Standard Time");
        }
        catch (TimeZoneNotFoundException)
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Europe/Istanbul");
        }
    }
}
