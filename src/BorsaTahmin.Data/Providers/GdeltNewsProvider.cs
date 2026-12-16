using System.Globalization;
using System.Text.Json;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// GDELT DOC 2.0 API üzerinden Türkçe finans/BIST haber başlıklarını çeker (VR-03).
/// </summary>
public sealed class GdeltNewsProvider(
    HttpClient httpClient,
    IOptions<AppOptions> options,
    ILogger<GdeltNewsProvider> logger) : INewsProvider
{
    private static readonly TimeZoneInfo TurkeyTimeZone = ResolveTurkeyTimeZone();
    private readonly StockNewsMatcher _matcher = new(options.Value.Stocks);

    public string SourceName => "GDELT";

    public DateOnly AlignTradingDay(DateTime publishTime) =>
        BistTradingCalendar.AlignNewsPublishTime(publishTime, options.Value.NewsCutoffTime);

    public async Task<IReadOnlyList<NewsItem>> FetchNewsAsync(string symbol, CancellationToken ct = default)
    {
        var stockOption = options.Value.Stocks.FirstOrDefault(s =>
            string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase));

        var query = BuildQuery(symbol, stockOption);
        var url = $"https://api.gdeltproject.org/api/v2/doc/doc?query={Uri.EscapeDataString(query)}&mode=ArtList&maxrecords=40&format=json&sort=DateDesc";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) BorsaTahmin/1.0");

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new DataSourceException(SourceName, $"GDELT API HTTP {(int)response.StatusCode} döndürdü.");
            }

            var rawJson = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(rawJson) || !rawJson.TrimStart().StartsWith('{'))
            {
                return [];
            }

            using var doc = JsonDocument.Parse(rawJson);
            if (!doc.RootElement.TryGetProperty("articles", out var articles) || articles.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<NewsItem>();
            foreach (var art in articles.EnumerateArray())
            {
                var title = art.TryGetProperty("title", out var t) ? RssNewsProvider.CleanHeadline(t.GetString()) : "";
                var link = art.TryGetProperty("url", out var u) ? u.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(link))
                {
                    continue;
                }

                var seenDate = art.TryGetProperty("seendate", out var sd) ? sd.GetString() : null;
                var publishedTr = ParseGdeltDate(seenDate);

                var matched = _matcher.MatchSymbol(title)
                              ?? (string.IsNullOrWhiteSpace(symbol) || stockOption?.IsIndex == true ? null : symbol.ToUpperInvariant());

                list.Add(new NewsItem
                {
                    Symbol = matched,
                    PublishedAt = publishedTr,
                    TradingDay = AlignTradingDay(publishedTr),
                    Headline = title,
                    Source = "GDELT",
                    Url = link
                });
            }

            return list.DistinctBy(x => x.Url).ToList();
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
            logger.LogWarning(ex, "GDELT haber çekme hatası: {Symbol}", symbol);
            throw new DataSourceException(SourceName, "GDELT haber akışına ulaşılamadı.", ex);
        }
    }

    private static string BuildQuery(string symbol, StockOption? stock)
    {
        if (string.IsNullOrWhiteSpace(symbol) || stock is { IsIndex: true })
        {
            return "(\"Borsa İstanbul\" OR BIST100 OR XU100) sourcelang:turkish";
        }

        var terms = new List<string> { symbol.ToUpperInvariant() };
        if (!string.IsNullOrWhiteSpace(stock?.Name))
        {
            terms.Add($"\"{stock.Name}\"");
        }

        return $"({string.Join(" OR ", terms)}) sourcelang:turkish";
    }

    private static DateTime ParseGdeltDate(string? seenDate)
    {
        if (!string.IsNullOrWhiteSpace(seenDate) &&
            DateTime.TryParseExact(seenDate, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
        {
            return TimeZoneInfo.ConvertTimeFromUtc(utc, TurkeyTimeZone);
        }

        return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TurkeyTimeZone);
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
