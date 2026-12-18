using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Tüm haber sağlayıcıları (RSS, GDELT, KAP) için ortak soyut taban sınıf.
/// Kalıtım ile ortak zaman dilimi dönüşümü, başlık temizleme, hisse eşleştirme ve BIST işlem günü hizalaması paylaşılır.
/// </summary>
public abstract partial class NewsProviderBase : INewsProvider
{
    protected const string DefaultUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) BorsaTahmin/1.0";
    protected static readonly TimeZoneInfo TurkeyTimeZone = ResolveTurkeyTimeZone();

    protected NewsProviderBase(HttpClient httpClient, IOptions<AppOptions> options, ILogger logger)
    {
        HttpClient = httpClient;
        Options = options.Value;
        Logger = logger;
        Matcher = new StockNewsMatcher(Options.Stocks);
    }

    protected HttpClient HttpClient { get; }

    protected AppOptions Options { get; }

    protected ILogger Logger { get; }

    protected StockNewsMatcher Matcher { get; }

    public abstract string SourceName { get; }

    public abstract Task<IReadOnlyList<NewsItem>> FetchNewsAsync(string symbol, CancellationToken ct = default);

    public virtual DateOnly AlignTradingDay(DateTime publishTime) =>
        BistTradingCalendar.AlignNewsPublishTime(publishTime, Options.NewsCutoffTime);

    protected HttpRequestMessage CreateGetRequest(string url, string? acceptHeader = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(DefaultUserAgent);
        if (!string.IsNullOrWhiteSpace(acceptHeader))
        {
            request.Headers.Accept.ParseAdd(acceptHeader);
        }

        return request;
    }

    protected NewsItem CreateNewsItem(
        string headline,
        DateTime publishedTr,
        string url,
        string? source = null,
        string? symbol = null) => new()
        {
            Symbol = string.IsNullOrWhiteSpace(symbol) ? null : symbol.Trim().ToUpperInvariant(),
            PublishedAt = publishedTr,
            TradingDay = AlignTradingDay(publishedTr),
            Headline = headline,
            Source = string.IsNullOrWhiteSpace(source) ? SourceName : source.Trim(),
            Url = url.Trim()
        };

    protected static bool MatchesRequestedSymbol(string? requestedSymbol, string? matchedSymbol) =>
        string.IsNullOrWhiteSpace(requestedSymbol)
        || string.Equals(matchedSymbol, requestedSymbol, StringComparison.OrdinalIgnoreCase);

    protected internal static string CleanHeadline(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var decoded = WebUtility.HtmlDecode(raw);
        var noHtml = HtmlTagRegex().Replace(decoded, " ");
        return MultiSpaceRegex().Replace(noHtml, " ").Trim();
    }

    protected static string ComputeHash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes)[..24].ToLowerInvariant();
    }

    protected static DateTime ToTurkeyTime(DateTimeOffset offset) =>
        TimeZoneInfo.ConvertTime(offset, TurkeyTimeZone).DateTime;

    protected static DateTime UtcToTurkeyTime(DateTime utc) =>
        TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), TurkeyTimeZone);

    protected static DateTime NowTurkey() => UtcToTurkeyTime(DateTime.UtcNow);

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
