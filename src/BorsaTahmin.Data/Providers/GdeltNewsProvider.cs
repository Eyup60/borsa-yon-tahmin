using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Xml.Linq;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// GDELT DOC 2.0 API üzerinden Türkçe finans/BIST haber başlıklarını çeker (VR-03, VR-11).
/// GDELT erişilemez olduğunda otomatik olarak Google Haberler Türkçe RSS akışına geçer.
/// </summary>
public sealed class GdeltNewsProvider : NewsProviderBase
{
    private static readonly TimeSpan DefaultMinRequestInterval = TimeSpan.FromSeconds(5.5);
    private static readonly TimeSpan DefaultMaxRetryAfterDelay = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan PrimaryAttemptTimeout = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan GdeltCooldownDuration = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim _rateLimitGate = new(1, 1);
    private readonly TimeSpan _minRequestInterval;
    private readonly TimeSpan _maxRetryAfterDelay;
    private readonly bool _enableRssFallback;
    private DateTimeOffset _lastRequestUtc = DateTimeOffset.MinValue;
    private DateTimeOffset _gdeltCooldownUntilUtc = DateTimeOffset.MinValue;

    public GdeltNewsProvider(
        HttpClient httpClient,
        IOptions<AppOptions> options,
        ILogger<GdeltNewsProvider> logger)
        : this(httpClient, options, logger, DefaultMinRequestInterval, enableRssFallback: true, maxRetryAfterDelay: DefaultMaxRetryAfterDelay)
    {
    }

    internal GdeltNewsProvider(
        HttpClient httpClient,
        IOptions<AppOptions> options,
        ILogger<GdeltNewsProvider> logger,
        TimeSpan minRequestInterval,
        bool enableRssFallback = true,
        TimeSpan? maxRetryAfterDelay = null)
        : base(httpClient, options, logger)
    {
        _minRequestInterval = minRequestInterval;
        _enableRssFallback = enableRssFallback;
        _maxRetryAfterDelay = maxRetryAfterDelay ?? DefaultMaxRetryAfterDelay;
    }

    public override string SourceName => "GDELT";

    public override async Task<IReadOnlyList<NewsItem>> FetchNewsAsync(string symbol, CancellationToken ct = default)
    {
        var stockOption = Options.Stocks.FirstOrDefault(s =>
            string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase));

        if (!_enableRssFallback || DateTimeOffset.UtcNow >= _gdeltCooldownUntilUtc)
        {
            var gdeltResult = await TryFetchFromGdeltAsync(symbol, stockOption, ct);
            if (gdeltResult is not null)
            {
                return gdeltResult;
            }
        }

        if (_enableRssFallback)
        {
            return await FetchGoogleNewsFallbackAsync(symbol, stockOption, ct);
        }

        throw new DataSourceException(SourceName, "GDELT haber akışına ulaşılamadı.");
    }

    private async Task<IReadOnlyList<NewsItem>?> TryFetchFromGdeltAsync(
        string symbol,
        StockOption? stockOption,
        CancellationToken ct)
    {
        var query = BuildQuery(symbol, stockOption);
        var url = $"https://api.gdeltproject.org/api/v2/doc/doc?query={Uri.EscapeDataString(query)}&mode=ArtList&maxrecords=40&format=json&sort=DateDesc";

        try
        {
            HttpResponseMessage? response = null;
            string? rawJson = null;

            for (int attempt = 0; attempt < 2; attempt++)
            {
                await WaitForRateLimitAsync(ct);

                using var gdeltCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                gdeltCts.CancelAfter(PrimaryAttemptTimeout);

                using var request = CreateGetRequest(url, "application/json");
                response = await HttpClient.SendAsync(request, gdeltCts.Token);
                if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt == 0)
                {
                    var delay = ResolveRetryAfterDelay(response);
                    response.Dispose();
                    response = null;
                    if (delay > TimeSpan.Zero)
                    {
                        Logger.LogWarning("GDELT 429 döndürdü; {DelayMs} ms beklenip yeniden deneniyor: {Symbol}", (int)delay.TotalMilliseconds, symbol);
                        await Task.Delay(delay, ct);
                    }

                    continue;
                }

                if (response.StatusCode == HttpStatusCode.TooManyRequests)
                {
                    response.Dispose();
                    if (_enableRssFallback)
                    {
                        _gdeltCooldownUntilUtc = DateTimeOffset.UtcNow.Add(GdeltCooldownDuration);
                        Logger.LogWarning("GDELT oran sınırına (429) takıldı; Google Haberler TR yedeğine geçiliyor: {Symbol}", symbol);
                        return null;
                    }

                    throw new DataSourceException(SourceName, "GDELT oran sınırına takıldı (HTTP 429); birkaç saniye sonra yeniden deneyin.");
                }

                if (!response.IsSuccessStatusCode)
                {
                    var statusCode = (int)response.StatusCode;
                    response.Dispose();
                    if (_enableRssFallback)
                    {
                        _gdeltCooldownUntilUtc = DateTimeOffset.UtcNow.Add(GdeltCooldownDuration);
                        Logger.LogWarning("GDELT API HTTP {Status} döndürdü; Google Haberler TR yedeğine geçiliyor: {Symbol}", statusCode, symbol);
                        return null;
                    }

                    throw new DataSourceException(SourceName, $"GDELT API HTTP {statusCode} döndürdü.");
                }

                rawJson = await response.Content.ReadAsStringAsync(gdeltCts.Token);
                response.Dispose();
                break;
            }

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
                var title = art.TryGetProperty("title", out var t) ? CleanHeadline(t.GetString()) : "";
                var link = art.TryGetProperty("url", out var u) ? u.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(link))
                {
                    continue;
                }

                var seenDate = art.TryGetProperty("seendate", out var sd) ? sd.GetString() : null;
                var publishedTr = ParseGdeltDate(seenDate);

                var matched = Matcher.MatchSymbol(title)
                              ?? (string.IsNullOrWhiteSpace(symbol) || symbol.Contains(',') || stockOption?.IsIndex == true
                                  ? null
                                  : symbol.ToUpperInvariant());

                list.Add(CreateNewsItem(title, publishedTr, link, source: SourceName, symbol: matched));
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
        catch (Exception ex) when (_enableRssFallback)
        {
            _gdeltCooldownUntilUtc = DateTimeOffset.UtcNow.Add(GdeltCooldownDuration);
            Logger.LogInformation(ex, "GDELT erişilemedi ({Symbol}); Google Haberler TR RSS yedeği kullanılıyor", symbol);
            return null;
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "GDELT haber çekme hatası: {Symbol}", symbol);
            throw new DataSourceException(SourceName, "GDELT haber akışına ulaşılamadı.", ex);
        }
    }

    private async Task<IReadOnlyList<NewsItem>> FetchGoogleNewsFallbackAsync(
        string symbol,
        StockOption? stockOption,
        CancellationToken ct)
    {
        var rssQuery = BuildGoogleNewsQuery(symbol, stockOption);
        var rssUrl = $"https://news.google.com/rss/search?q={Uri.EscapeDataString(rssQuery)}&hl=tr&gl=TR&ceid=TR:tr";

        try
        {
            using var request = CreateGetRequest(rssUrl, "application/rss+xml, application/xml, text/xml");
            using var response = await HttpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new DataSourceException(SourceName, $"GDELT ve yedek haber akışı HTTP {(int)response.StatusCode} döndürdü.");
            }

            var xml = await response.Content.ReadAsStringAsync(ct);
            if (string.IsNullOrWhiteSpace(xml))
            {
                return [];
            }

            var doc = XDocument.Parse(xml, LoadOptions.None);
            var list = new List<NewsItem>();

            foreach (var item in doc.Descendants("item").Take(25))
            {
                var rawTitle = CleanHeadline((string?)item.Element("title"));
                var title = StripTrailingSource(rawTitle);
                var link = ((string?)item.Element("link"))?.Trim();
                if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(link))
                {
                    continue;
                }

                var pubDateText = (string?)item.Element("pubDate");
                var publishedTr = DateTimeOffset.TryParse(pubDateText, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dto)
                    ? ToTurkeyTime(dto)
                    : NowTurkey();

                var matched = Matcher.MatchSymbol(title)
                              ?? (string.IsNullOrWhiteSpace(symbol) || symbol.Contains(',') || stockOption?.IsIndex == true
                                  ? null
                                  : symbol.ToUpperInvariant());

                var sourceName = CleanHeadline((string?)item.Element("source"));
                if (string.IsNullOrWhiteSpace(sourceName))
                {
                    sourceName = "Google Haberler";
                }

                list.Add(CreateNewsItem(title, publishedTr, link, source: sourceName, symbol: matched));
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
            Logger.LogWarning(ex, "GDELT ve Google Haberler yedek akışı başarısız: {Symbol}", symbol);
            throw new DataSourceException(SourceName, "GDELT ve yedek haber akışına ulaşılamadı.", ex);
        }
    }

    private async Task WaitForRateLimitAsync(CancellationToken ct)
    {
        if (_minRequestInterval <= TimeSpan.Zero)
        {
            return;
        }

        await _rateLimitGate.WaitAsync(ct);
        try
        {
            var elapsed = DateTimeOffset.UtcNow - _lastRequestUtc;
            if (_lastRequestUtc != DateTimeOffset.MinValue && elapsed < _minRequestInterval)
            {
                var wait = _minRequestInterval - elapsed;
                await Task.Delay(wait, ct);
            }

            _lastRequestUtc = DateTimeOffset.UtcNow;
        }
        finally
        {
            _rateLimitGate.Release();
        }
    }

    private TimeSpan ResolveRetryAfterDelay(HttpResponseMessage response)
    {
        TimeSpan candidate;
        if (response.Headers.RetryAfter is { Delta: { } delta } && delta > TimeSpan.Zero)
        {
            candidate = delta;
        }
        else if (response.Headers.RetryAfter is { Date: { } date })
        {
            var diff = date - DateTimeOffset.UtcNow;
            candidate = diff > TimeSpan.Zero ? diff : _minRequestInterval;
        }
        else
        {
            candidate = _minRequestInterval > TimeSpan.Zero ? _minRequestInterval : DefaultMinRequestInterval;
        }

        return candidate > _maxRetryAfterDelay ? _maxRetryAfterDelay : candidate;
    }

    private static string BuildQuery(string symbol, StockOption? stock)
    {
        if (string.IsNullOrWhiteSpace(symbol) || stock is { IsIndex: true })
        {
            return "(\"Borsa İstanbul\" OR BIST100 OR XU100) sourcelang:turkish";
        }

        if (symbol.Contains(','))
        {
            var batchTerms = symbol.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant())
                .Distinct();
            return $"({string.Join(" OR ", batchTerms)}) sourcelang:turkish";
        }

        var terms = new List<string> { symbol.ToUpperInvariant() };
        if (!string.IsNullOrWhiteSpace(stock?.Name))
        {
            terms.Add($"\"{stock.Name}\"");
        }

        return $"({string.Join(" OR ", terms)}) sourcelang:turkish";
    }

    private static string BuildGoogleNewsQuery(string symbol, StockOption? stock)
    {
        if (string.IsNullOrWhiteSpace(symbol) || stock is { IsIndex: true })
        {
            return "\"Borsa İstanbul\" OR BIST100 OR XU100";
        }

        if (symbol.Contains(','))
        {
            var batchTerms = symbol.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => s.ToUpperInvariant())
                .Distinct();
            return $"({string.Join(" OR ", batchTerms)}) Borsa";
        }

        return !string.IsNullOrWhiteSpace(stock?.Name)
            ? $"({symbol.ToUpperInvariant()} OR \"{stock.Name}\") Borsa"
            : $"{symbol.ToUpperInvariant()} Borsa";
    }

    private static string StripTrailingSource(string headline)
    {
        var idx = headline.LastIndexOf(" - ", StringComparison.Ordinal);
        return idx >= 12 ? headline[..idx].Trim() : headline;
    }

    private static DateTime ParseGdeltDate(string? seenDate)
    {
        if (!string.IsNullOrWhiteSpace(seenDate) &&
            DateTime.TryParseExact(seenDate, "yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var utc))
        {
            return UtcToTurkeyTime(utc);
        }

        return NowTurkey();
    }
}
