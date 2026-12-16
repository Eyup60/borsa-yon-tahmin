using System.Net;
using System.Security.Cryptography;
using System.ServiceModel.Syndication;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Türkçe ekonomi ve finans RSS akışlarından haber başlıklarını toplar ve BIST işlem gününe hizalar (VR-02, VR-07).
/// </summary>
public sealed partial class RssNewsProvider(
    HttpClient httpClient,
    IOptions<AppOptions> options,
    ILogger<RssNewsProvider> logger) : INewsProvider
{
    private static readonly (string Name, string Url)[] DefaultFeeds =
    [
        ("BloombergHT", "https://www.bloomberght.com/rss"),
        ("Anadolu Ajansı Ekonomi", "https://www.aa.com.tr/tr/rss/default?cat=ekonomi"),
        ("Investing TR", "https://tr.investing.com/rss/news_25.rss"),
    ];

    private static readonly TimeZoneInfo TurkeyTimeZone = ResolveTurkeyTimeZone();
    private readonly StockNewsMatcher _matcher = new(options.Value.Stocks);

    public string SourceName => "Finans RSS";

    public DateOnly AlignTradingDay(DateTime publishTime) =>
        BistTradingCalendar.AlignNewsPublishTime(publishTime, options.Value.NewsCutoffTime);

    /// <summary>Akışlar appsettings.json'dan okunur (ALT-08); ayar boşsa varsayılan liste kullanılır.</summary>
    private (string Name, string Url)[] Feeds =>
        options.Value.RssFeeds is { Count: > 0 } configured
            ? configured.Where(f => !string.IsNullOrWhiteSpace(f.Url)).Select(f => (f.Name, f.Url)).ToArray()
            : DefaultFeeds;

    public async Task<IReadOnlyList<NewsItem>> FetchNewsAsync(string symbol, CancellationToken ct = default)
    {
        var results = new List<NewsItem>();
        int failedFeeds = 0;
        var feeds = Feeds;

        foreach (var (feedName, feedUrl) in feeds)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, feedUrl);
                request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) BorsaTahmin/1.0");

                using var response = await httpClient.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    failedFeeds++;
                    logger.LogWarning("RSS akışı yanıt vermedi ({Feed}): HTTP {Status}", feedName, (int)response.StatusCode);
                    continue;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var xmlReader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
                var feed = SyndicationFeed.Load(xmlReader);

                foreach (var item in feed.Items)
                {
                    var rawTitle = item.Title?.Text;
                    var headline = CleanHeadline(rawTitle);
                    if (string.IsNullOrWhiteSpace(headline))
                    {
                        continue;
                    }

                    var matchedSymbol = _matcher.MatchSymbol(headline);
                    if (!string.IsNullOrWhiteSpace(symbol) &&
                        !string.Equals(matchedSymbol, symbol, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var publishedOffset = item.PublishDate != DateTimeOffset.MinValue
                        ? item.PublishDate
                        : item.LastUpdatedTime != DateTimeOffset.MinValue
                            ? item.LastUpdatedTime
                            : DateTimeOffset.UtcNow;

                    var publishedTr = TimeZoneInfo.ConvertTime(publishedOffset, TurkeyTimeZone).DateTime;
                    var link = item.Links.FirstOrDefault()?.Uri?.ToString();
                    var url = !string.IsNullOrWhiteSpace(link)
                        ? link.Trim()
                        : $"archive:{ComputeHash($"{feedName}|{publishedTr:yyyyMMddHHmm}|{headline}")}";

                    results.Add(new NewsItem
                    {
                        Symbol = matchedSymbol,
                        PublishedAt = publishedTr,
                        TradingDay = AlignTradingDay(publishedTr),
                        Headline = headline,
                        Source = feedName,
                        Url = url
                    });
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failedFeeds++;
                logger.LogWarning(ex, "RSS akışı okunamadı: {Feed}", feedName);
            }
        }

        if (failedFeeds == feeds.Length)
        {
            throw new DataSourceException(SourceName, "Hiçbir finans RSS akışına erişilemedi.");
        }

        return results.DistinctBy(x => x.Url).ToList();
    }

    internal static string CleanHeadline(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var decoded = WebUtility.HtmlDecode(raw);
        var noHtml = HtmlTagRegex().Replace(decoded, " ");
        return MultiSpaceRegex().Replace(noHtml, " ").Trim();
    }

    private static string ComputeHash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes)[..24].ToLowerInvariant();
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

    [GeneratedRegex("<.*?>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();
}
