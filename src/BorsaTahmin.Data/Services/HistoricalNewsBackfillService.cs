using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using BorsaTahmin.Data.Providers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Services;

public sealed record HistoricalBackfillResult(
    IReadOnlyList<NewsItem> Items,
    int KapCount,
    int GoogleNewsCount,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Geçmiş dönem BIST haberlerini ve KAP özel durum açıklamalarını gerçek kaynaklardan tarayarak
/// tarihî arşiv üretir ve veritabanını geçmiş duygu skorlarıyla besler (VR-03, VR-04).
/// </summary>
public sealed partial class HistoricalNewsBackfillService
{
    private const string DefaultBistCompaniesUrl = "https://www.kap.org.tr/tr/bist-sirketler";
    private const string DefaultKapCriteriaUrl = "https://www.kap.org.tr/tr/api/disclosure/members/byCriteria";
    private const string DefaultGoogleNewsBaseUrl = "https://news.google.com/rss/search";
    private const string BrowserUserAgent =
        "Mozilla/5.0 (Macintosh; Intel Mac OS X 10_15_7) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    private static readonly TimeSpan DefaultRequestDelay = TimeSpan.FromMilliseconds(250);
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly TimeZoneInfo TurkeyTimeZone = ResolveTurkeyTimeZone();
    private static readonly string[] KapDateFormats =
    [
        "dd.MM.yyyy HH:mm:ss",
        "dd.MM.yyyy HH:mm",
        "dd.MM.yy HH:mm:ss",
        "dd.MM.yy HH:mm",
        "yyyy-MM-dd'T'HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss"
    ];

    private readonly HttpClient _httpClient;
    private readonly AppOptions _options;
    private readonly ILogger<HistoricalNewsBackfillService> _logger;
    private readonly TimeSpan _requestDelay;
    private readonly string _bistCompaniesUrl;
    private readonly string _kapCriteriaUrl;
    private readonly string _googleNewsBaseUrl;
    private readonly StockNewsMatcher _matcher;

    public HistoricalNewsBackfillService(
        HttpClient httpClient,
        IOptions<AppOptions> options,
        ILogger<HistoricalNewsBackfillService> logger)
        : this(httpClient, options, logger, DefaultRequestDelay, DefaultBistCompaniesUrl, DefaultKapCriteriaUrl, DefaultGoogleNewsBaseUrl)
    {
    }

    internal HistoricalNewsBackfillService(
        HttpClient httpClient,
        IOptions<AppOptions> options,
        ILogger<HistoricalNewsBackfillService> logger,
        TimeSpan requestDelay,
        string? bistCompaniesUrl = null,
        string? kapCriteriaUrl = null,
        string? googleNewsBaseUrl = null)
    {
        _httpClient = httpClient;
        _options = options.Value;
        _logger = logger;
        _requestDelay = requestDelay;
        _bistCompaniesUrl = bistCompaniesUrl ?? DefaultBistCompaniesUrl;
        _kapCriteriaUrl = kapCriteriaUrl ?? DefaultKapCriteriaUrl;
        _googleNewsBaseUrl = googleNewsBaseUrl ?? DefaultGoogleNewsBaseUrl;
        _matcher = new StockNewsMatcher(_options.Stocks);
    }

    public async Task<HistoricalBackfillResult> FetchAsync(
        DateOnly from,
        DateOnly to,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (to < from)
        {
            (from, to) = (to, from);
        }

        var items = new List<NewsItem>();
        var warnings = new List<string>();
        var trackedStocks = _options.Stocks.Where(s => !s.IsIndex && !string.IsNullOrWhiteSpace(s.Symbol)).ToList();

        progress?.Report("KAP şirket OID eşlemeleri yükleniyor…");
        var (kapItems, kapWarnings) = await FetchKapHistoryAsync(trackedStocks, from, to, progress, ct);
        items.AddRange(kapItems);
        warnings.AddRange(kapWarnings);

        progress?.Report("Google Haberler TR geçmiş haber pencereleri taranıyor…");
        var (googleItems, googleWarnings) = await FetchGoogleNewsHistoryAsync(trackedStocks, from, to, progress, ct);
        items.AddRange(googleItems);
        warnings.AddRange(googleWarnings);

        var deduped = items
            .Where(x => !string.IsNullOrWhiteSpace(x.Headline) && !string.IsNullOrWhiteSpace(x.Url))
            .DistinctBy(x => x.Url, StringComparer.Ordinal)
            .OrderBy(x => x.PublishedAt)
            .ToList();

        return new HistoricalBackfillResult(deduped, kapItems.Count, googleItems.Count, warnings);
    }

    public static async Task WriteCsvArchiveAsync(string filePath, IEnumerable<NewsItem> items, CancellationToken ct = default)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var lines = new List<string> { "PublishedAt,Headline,Source,Url,Symbol" };
        foreach (var item in items)
        {
            var published = item.PublishedAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
            lines.Add(string.Join(",",
                EscapeCsv(published),
                EscapeCsv(item.Headline),
                EscapeCsv(item.Source),
                EscapeCsv(item.Url),
                EscapeCsv(item.Symbol ?? "")));
        }

        await File.WriteAllLinesAsync(filePath, lines, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);
    }

    private async Task<(List<NewsItem> Items, List<string> Warnings)> FetchKapHistoryAsync(
        IReadOnlyList<StockOption> trackedStocks,
        DateOnly from,
        DateOnly to,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var results = new List<NewsItem>();
        var warnings = new List<string>();
        Dictionary<string, string> oidMap;

        try
        {
            oidMap = await LoadKapCompanyOidsAsync(trackedStocks, ct);
            if (oidMap.Count == 0)
            {
                warnings.Add("KAP şirket listesinde izlenen BIST sembolleri bulunamadı.");
                return (results, warnings);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            warnings.Add($"KAP şirket listesi alınamadı: {ex.Message}");
            _logger.LogWarning(ex, "KAP şirket listesi çekilemedi");
            return (results, warnings);
        }

        var windows = BuildWindows(from, to, maxDaysPerWindow: 180);
        int processed = 0;
        int totalRequests = oidMap.Count * windows.Count;

        foreach (var (symbol, oid) in oidMap)
        {
            foreach (var (winStart, winEnd) in windows)
            {
                ct.ThrowIfCancellationRequested();
                processed++;
                progress?.Report($"KAP geçmişi ({processed}/{totalRequests}): {symbol} {winStart:yyyy-MM-dd}..{winEnd:yyyy-MM-dd}");

                try
                {
                    await DelayAsync(ct);
                    var batch = await FetchKapWindowAsync(symbol, oid, winStart, winEnd, ct);
                    results.AddRange(batch);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var msg = $"KAP ({symbol} {winStart:yyyy-MM-dd}..{winEnd:yyyy-MM-dd}): {ex.Message}";
                    warnings.Add(msg);
                    _logger.LogWarning(ex, "KAP geçmiş penceresi alınamadı: {Symbol} {Start}..{End}", symbol, winStart, winEnd);
                }
            }
        }

        return (results.DistinctBy(x => x.Url, StringComparer.Ordinal).ToList(), warnings);
    }

    private async Task<Dictionary<string, string>> LoadKapCompanyOidsAsync(
        IReadOnlyList<StockOption> trackedStocks,
        CancellationToken ct)
    {
        var targetSymbols = trackedStocks
            .Select(s => s.Symbol.Trim().ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        using var request = CreateKapRequest(HttpMethod.Get, _bistCompaniesUrl, accept: "text/html,application/xhtml+xml,application/json");
        using var response = await _httpClient.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        }

        var html = await response.Content.ReadAsStringAsync(ct);
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (Regex regex in new[] { EscapedKapOidRegex(), UnescapedKapOidRegex() })
        {
            foreach (Match match in regex.Matches(html))
            {
                var oid = match.Groups[1].Value.Trim();
                var rawCodes = match.Groups[2].Value;
                if (string.IsNullOrWhiteSpace(oid) || string.IsNullOrWhiteSpace(rawCodes))
                {
                    continue;
                }

                foreach (var code in rawCodes.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    var sym = code.ToUpperInvariant();
                    if (targetSymbols.Contains(sym) && !map.ContainsKey(sym))
                    {
                        map[sym] = oid;
                    }
                }
            }
        }

        return map;
    }

    private async Task<List<NewsItem>> FetchKapWindowAsync(
        string symbol,
        string mkkMemberOid,
        DateOnly from,
        DateOnly to,
        CancellationToken ct)
    {
        var payload = JsonSerializer.Serialize(new
        {
            fromDate = from.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            toDate = to.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            memberTypes = new[] { "IGS" },
            disclosureTypes = new[] { "ODA", "FR", "DG" },
            subjectList = Array.Empty<string>(),
            mkkMemberOidList = new[] { mkkMemberOid },
            bdkMemberOidList = Array.Empty<string>(),
            mainSector = "",
            sector = "",
            subSector = "",
            marketOid = "",
            isLate = "",
            term = "",
            fromSrc = false,
            index = "",
            srcCategory = ""
        });

        using var request = CreateKapRequest(HttpMethod.Post, _kapCriteriaUrl, accept: "application/json");
        request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

        using var response = await _httpClient.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        }

        var rawJson = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(rawJson) || !rawJson.TrimStart().StartsWith('['))
        {
            return [];
        }

        using var doc = JsonDocument.Parse(rawJson);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        var items = new List<NewsItem>();
        foreach (var entry in doc.RootElement.EnumerateArray())
        {
            var node = ResolveKapNode(entry);
            var subject = NewsProviderBase.CleanHeadline(GetJsonString(node, "subject") ?? GetJsonString(node, "title"));
            var summary = NewsProviderBase.CleanHeadline(GetJsonString(node, "summary"));
            if (string.IsNullOrWhiteSpace(subject) && string.IsNullOrWhiteSpace(summary))
            {
                continue;
            }

            var headline = BuildKapHeadline(symbol, subject, summary);
            var publishedTr = ParseKapDate(GetJsonString(node, "publishDate"));
            var disclosureIndex = GetJsonString(node, "disclosureIndex") ?? GetJsonString(node, "disclosureId");
            var url = !string.IsNullOrWhiteSpace(disclosureIndex)
                ? $"https://www.kap.org.tr/tr/Bildirim/{disclosureIndex}"
                : $"kap:{ComputeHash($"{symbol}|{publishedTr:yyyyMMddHHmm}|{headline}")}";

            items.Add(new NewsItem
            {
                Symbol = symbol.ToUpperInvariant(),
                PublishedAt = publishedTr,
                TradingDay = BistTradingCalendar.AlignNewsPublishTime(publishedTr, _options.NewsCutoffTime),
                Headline = headline,
                Source = "KAP",
                Url = url
            });
        }

        return items;
    }

    private async Task<(List<NewsItem> Items, List<string> Warnings)> FetchGoogleNewsHistoryAsync(
        IReadOnlyList<StockOption> trackedStocks,
        DateOnly from,
        DateOnly to,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var results = new List<NewsItem>();
        var warnings = new List<string>();
        var stockWindows = BuildWindows(from, to, maxDaysPerWindow: 60);
        var macroWindows = BuildWindows(from, to, maxDaysPerWindow: 30);

        int totalSteps = (trackedStocks.Count * stockWindows.Count) + macroWindows.Count;
        int currentStep = 0;

        foreach (var stock in trackedStocks)
        {
            var term = $"({stock.Symbol} OR \"{stock.Name}\")";
            foreach (var (winStart, winEnd) in stockWindows)
            {
                ct.ThrowIfCancellationRequested();
                currentStep++;
                progress?.Report($"Google Haberler ({currentStep}/{totalSteps}): {stock.Symbol} {winStart:yyyy-MM-dd}..{winEnd:yyyy-MM-dd}");

                var query = $"{term} after:{winStart:yyyy-MM-dd} before:{winEnd.AddDays(1):yyyy-MM-dd}";
                try
                {
                    await DelayAsync(ct);
                    var batch = await FetchGoogleNewsQueryAsync(query, forcedSymbol: stock.Symbol, ct);
                    results.AddRange(batch);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    var msg = $"Google Haberler ({stock.Symbol} {winStart:yyyy-MM-dd}..{winEnd:yyyy-MM-dd}): {ex.Message}";
                    warnings.Add(msg);
                    _logger.LogWarning(ex, "Google Haberler geçmiş penceresi alınamadı: {Symbol} {Start}..{End}", stock.Symbol, winStart, winEnd);
                }
            }
        }

        foreach (var (winStart, winEnd) in macroWindows)
        {
            ct.ThrowIfCancellationRequested();
            currentStep++;
            progress?.Report($"Google Haberler Makro ({currentStep}/{totalSteps}): {winStart:yyyy-MM-dd}..{winEnd:yyyy-MM-dd}");

            var query = $"(\"Borsa İstanbul\" OR \"BIST 100\" OR \"TCMB\") after:{winStart:yyyy-MM-dd} before:{winEnd.AddDays(1):yyyy-MM-dd}";
            try
            {
                await DelayAsync(ct);
                var batch = await FetchGoogleNewsQueryAsync(query, forcedSymbol: null, ct);
                results.AddRange(batch);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var msg = $"Google Haberler (Makro {winStart:yyyy-MM-dd}..{winEnd:yyyy-MM-dd}): {ex.Message}";
                warnings.Add(msg);
                _logger.LogWarning(ex, "Google Haberler makro penceresi alınamadı: {Start}..{End}", winStart, winEnd);
            }
        }

        return (results.DistinctBy(x => x.Url, StringComparer.Ordinal).ToList(), warnings);
    }

    private async Task<List<NewsItem>> FetchGoogleNewsQueryAsync(
        string query,
        string? forcedSymbol,
        CancellationToken ct)
    {
        var separator = _googleNewsBaseUrl.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        var url = $"{_googleNewsBaseUrl}{separator}q={Uri.EscapeDataString(query)}&hl=tr&gl=TR&ceid=TR:tr";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd(BrowserUserAgent);
        request.Headers.Accept.ParseAdd("application/rss+xml, application/xml, text/xml");

        using var response = await _httpClient.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
        }

        var xml = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(xml))
        {
            return [];
        }

        var doc = XDocument.Parse(xml, LoadOptions.None);
        var items = new List<NewsItem>();

        foreach (var node in doc.Descendants("item"))
        {
            var rawTitle = NewsProviderBase.CleanHeadline((string?)node.Element("title"));
            var headline = StripTrailingPublisher(rawTitle);
            var link = ((string?)node.Element("link"))?.Trim();
            if (string.IsNullOrWhiteSpace(headline) || string.IsNullOrWhiteSpace(link))
            {
                continue;
            }

            var pubDateRaw = (string?)node.Element("pubDate");
            if (!DateTimeOffset.TryParse(pubDateRaw, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var dto))
            {
                continue;
            }

            var publishedTr = TimeZoneInfo.ConvertTime(dto, TurkeyTimeZone).DateTime;
            var matchedSymbol = _matcher.MatchSymbol(headline) ?? forcedSymbol?.Trim().ToUpperInvariant();
            var publisher = NewsProviderBase.CleanHeadline((string?)node.Element("source"));
            if (string.IsNullOrWhiteSpace(publisher))
            {
                publisher = "Google Haberler";
            }

            items.Add(new NewsItem
            {
                Symbol = matchedSymbol,
                PublishedAt = publishedTr,
                TradingDay = BistTradingCalendar.AlignNewsPublishTime(publishedTr, _options.NewsCutoffTime),
                Headline = headline,
                Source = publisher,
                Url = link
            });
        }

        return items;
    }

    private Task DelayAsync(CancellationToken ct) =>
        _requestDelay > TimeSpan.Zero ? Task.Delay(_requestDelay, ct) : Task.CompletedTask;

    internal static IReadOnlyList<(DateOnly Start, DateOnly End)> BuildWindows(DateOnly from, DateOnly to, int maxDaysPerWindow)
    {
        var windows = new List<(DateOnly, DateOnly)>();
        var cursor = from;
        while (cursor <= to)
        {
            var end = cursor.AddDays(maxDaysPerWindow - 1);
            if (end > to)
            {
                end = to;
            }

            windows.Add((cursor, end));
            cursor = end.AddDays(1);
        }

        return windows;
    }

    private static HttpRequestMessage CreateKapRequest(HttpMethod method, string url, string accept)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.UserAgent.ParseAdd(BrowserUserAgent);
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.TryAddWithoutValidation("Origin", "https://www.kap.org.tr");
        request.Headers.TryAddWithoutValidation("Referer", "https://www.kap.org.tr/tr/bildirim-sorgu");
        return request;
    }

    private static JsonElement ResolveKapNode(JsonElement entry)
    {
        if (entry.ValueKind == JsonValueKind.Object)
        {
            if (entry.TryGetProperty("basic", out var basic) && basic.ValueKind == JsonValueKind.Object)
            {
                return basic;
            }

            if (entry.TryGetProperty("disclosureBasic", out var disclosureBasic) && disclosureBasic.ValueKind == JsonValueKind.Object)
            {
                return disclosureBasic;
            }
        }

        return entry;
    }

    private static string BuildKapHeadline(string symbol, string subject, string summary)
    {
        string body;
        if (!string.IsNullOrWhiteSpace(subject) && !string.IsNullOrWhiteSpace(summary))
        {
            body = summary.Contains(subject, StringComparison.OrdinalIgnoreCase)
                ? summary
                : subject.Contains(summary, StringComparison.OrdinalIgnoreCase)
                    ? subject
                    : $"{subject} — {summary}";
        }
        else
        {
            body = !string.IsNullOrWhiteSpace(subject) ? subject : summary;
        }

        var prefix = $"{symbol.ToUpperInvariant()} KAP: ";
        var headline = body.StartsWith(symbol, StringComparison.OrdinalIgnoreCase) ? body : $"{prefix}{body}";
        return headline.Length > 550 ? headline[..550].TrimEnd() + "…" : headline;
    }

    private static string StripTrailingPublisher(string title)
    {
        if (string.IsNullOrWhiteSpace(title))
        {
            return string.Empty;
        }

        var idx = title.LastIndexOf(" - ", StringComparison.Ordinal);
        return idx > 15 ? title[..idx].Trim() : title;
    }

    private static DateTime ParseKapDate(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TurkeyTimeZone);
        }

        var trimmed = raw.Trim();
        if (DateTime.TryParseExact(trimmed, KapDateFormats, Turkish, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            return TimeZoneInfo.ConvertTime(dto, TurkeyTimeZone).DateTime;
        }

        return DateTime.TryParse(trimmed, Turkish, DateTimeStyles.None, out var parsed)
            ? parsed
            : TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, TurkeyTimeZone);
    }

    private static string? GetJsonString(JsonElement node, string propertyName)
    {
        if (node.ValueKind != JsonValueKind.Object || !node.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString()?.Trim(),
            JsonValueKind.Number => prop.GetRawText(),
            _ => null
        };
    }

    private static string ComputeHash(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes)[..24].ToLowerInvariant();
    }

    private static string EscapeCsv(string value)
    {
        if (!value.Contains('"') && !value.Contains(',') && !value.Contains('\n') && !value.Contains('\r'))
        {
            return value;
        }

        return $"\"{value.Replace("\"", "\"\"")}\"";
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

    [GeneratedRegex(@"\\""mkkMemberOid\\"":\\""([a-fA-F0-9]+)\\""[^}]*?\\""stockCode\\"":\\""([^\\""]+)\\""")]
    private static partial Regex EscapedKapOidRegex();

    [GeneratedRegex(@"""mkkMemberOid""\s*:\s*""([a-fA-F0-9]+)""[^}]*?""stockCode""\s*:\s*""([^""]+)""")]
    private static partial Regex UnescapedKapOidRegex();
}
