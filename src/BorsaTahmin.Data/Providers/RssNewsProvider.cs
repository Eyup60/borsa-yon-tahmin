using System.ServiceModel.Syndication;
using System.Xml;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Türkçe ekonomi ve finans RSS akışlarından haber başlıklarını toplar ve BIST işlem gününe hizalar (VR-02, VR-07).
/// </summary>
public sealed class RssNewsProvider(
    HttpClient httpClient,
    IOptions<AppOptions> options,
    ILogger<RssNewsProvider> logger) : NewsProviderBase(httpClient, options, logger)
{
    private static readonly (string Name, string Url)[] DefaultFeeds =
    [
        ("BloombergHT", "https://www.bloomberght.com/rss"),
        ("Anadolu Ajansı Ekonomi", "https://www.aa.com.tr/tr/rss/default?cat=ekonomi"),
        ("Investing TR", "https://tr.investing.com/rss/news_25.rss"),
    ];

    public override string SourceName => "Finans RSS";

    /// <summary>Akışlar appsettings.json'dan okunur (ALT-08); ayar boşsa varsayılan liste kullanılır.</summary>
    private (string Name, string Url)[] Feeds =>
        Options.RssFeeds is { Count: > 0 } configured
            ? configured.Where(f => !string.IsNullOrWhiteSpace(f.Url)).Select(f => (f.Name, f.Url)).ToArray()
            : DefaultFeeds;

    public override async Task<IReadOnlyList<NewsItem>> FetchNewsAsync(string symbol, CancellationToken ct = default)
    {
        var results = new List<NewsItem>();
        int failedFeeds = 0;
        var feeds = Feeds;

        foreach (var (feedName, feedUrl) in feeds)
        {
            try
            {
                using var request = CreateGetRequest(feedUrl);
                using var response = await HttpClient.SendAsync(request, ct);
                if (!response.IsSuccessStatusCode)
                {
                    failedFeeds++;
                    Logger.LogWarning("RSS akışı yanıt vermedi ({Feed}): HTTP {Status}", feedName, (int)response.StatusCode);
                    continue;
                }

                await using var stream = await response.Content.ReadAsStreamAsync(ct);
                using var xmlReader = XmlReader.Create(stream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
                var feed = SyndicationFeed.Load(xmlReader);

                foreach (var item in feed.Items)
                {
                    var headline = CleanHeadline(item.Title?.Text);
                    if (string.IsNullOrWhiteSpace(headline))
                    {
                        continue;
                    }

                    var matchedSymbol = Matcher.MatchSymbol(headline);
                    if (!MatchesRequestedSymbol(symbol, matchedSymbol))
                    {
                        continue;
                    }

                    var publishedOffset = item.PublishDate != DateTimeOffset.MinValue
                        ? item.PublishDate
                        : item.LastUpdatedTime != DateTimeOffset.MinValue
                            ? item.LastUpdatedTime
                            : DateTimeOffset.UtcNow;

                    var publishedTr = ToTurkeyTime(publishedOffset);
                    var link = item.Links.FirstOrDefault()?.Uri?.ToString();
                    var url = !string.IsNullOrWhiteSpace(link)
                        ? link.Trim()
                        : $"archive:{ComputeHash($"{feedName}|{publishedTr:yyyyMMddHHmm}|{headline}")}";

                    results.Add(CreateNewsItem(headline, publishedTr, url, source: feedName, symbol: matchedSymbol));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failedFeeds++;
                Logger.LogWarning(ex, "RSS akışı okunamadı: {Feed}", feedName);
            }
        }

        if (failedFeeds == feeds.Length)
        {
            throw new DataSourceException(SourceName, "Hiçbir finans RSS akışına erişilemedi.");
        }

        return results.DistinctBy(x => x.Url).ToList();
    }
}
