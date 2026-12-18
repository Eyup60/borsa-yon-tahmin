using System.Globalization;
using System.Text;
using System.Text.Json;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Kamuyu Aydınlatma Platformu (KAP) güncel bildirim akışından takip edilen BIST hisselerine ait duyuruları çeker (VR-04).
/// </summary>
public sealed class KapNewsProvider : NewsProviderBase
{
    public const string DefaultDisclosuresUrl = "https://www.kap.org.tr/tr/api/disclosure/members/byCriteria";
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] DateFormats =
    [
        "dd.MM.yyyy HH:mm:ss",
        "dd.MM.yyyy HH:mm",
        "dd.MM.yy HH:mm:ss",
        "dd.MM.yy HH:mm",
        "yyyy-MM-dd'T'HH:mm:ss",
        "yyyy-MM-dd HH:mm:ss"
    ];

    private readonly string _endpointUrl;
    private readonly HashSet<string> _trackedSymbols;

    public KapNewsProvider(
        HttpClient httpClient,
        IOptions<AppOptions> options,
        ILogger<KapNewsProvider> logger)
        : this(httpClient, options, logger, DefaultDisclosuresUrl)
    {
    }

    internal KapNewsProvider(
        HttpClient httpClient,
        IOptions<AppOptions> options,
        ILogger<KapNewsProvider> logger,
        string endpointUrl)
        : base(httpClient, options, logger)
    {
        _endpointUrl = endpointUrl;
        _trackedSymbols = Options.Stocks
            .Where(s => !s.IsIndex && !string.IsNullOrWhiteSpace(s.Symbol))
            .Select(s => s.Symbol.Trim().ToUpperInvariant())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    public override string SourceName => "KAP";

    public override async Task<IReadOnlyList<NewsItem>> FetchNewsAsync(string symbol, CancellationToken ct = default)
    {
        try
        {
            var today = NowTurkey().Date;
            var payload = JsonSerializer.Serialize(new
            {
                fromDate = today.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                toDate = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                mkkMemberOidList = Array.Empty<string>(),
                subjectList = Array.Empty<string>()
            });

            using var request = new HttpRequestMessage(HttpMethod.Post, _endpointUrl);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36");
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.TryAddWithoutValidation("Origin", "https://www.kap.org.tr");
            request.Headers.Referrer = new Uri("https://www.kap.org.tr/tr/bildirim-sorgu");
            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");

            using var response = await HttpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                throw new DataSourceException(SourceName, $"KAP bildirim servisi HTTP {(int)response.StatusCode} döndürdü.");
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

            var results = new List<NewsItem>();
            foreach (var entry in doc.RootElement.EnumerateArray())
            {
                var node = ResolveBasicNode(entry);
                var title = CleanHeadline(GetString(node, "title") ?? GetString(node, "subject"));
                var summary = CleanHeadline(GetString(node, "summary"));
                var companyTitle = CleanHeadline(GetString(node, "companyTitle") ?? GetString(node, "kapTitle"));
                var stockCodes = string.Join(
                    ",",
                    new[] { GetString(node, "stockCodes"), GetString(node, "relatedStocks") }
                        .Where(s => !string.IsNullOrWhiteSpace(s)));

                if (string.IsNullOrWhiteSpace(title) && string.IsNullOrWhiteSpace(summary))
                {
                    continue;
                }

                var matchedSymbol = ResolveSymbol(stockCodes, companyTitle, title, summary);
                if (string.IsNullOrWhiteSpace(matchedSymbol))
                {
                    continue;
                }

                if (!MatchesRequestedSymbol(symbol, matchedSymbol))
                {
                    continue;
                }

                var headline = BuildHeadline(matchedSymbol, companyTitle, title, summary);
                if (string.IsNullOrWhiteSpace(headline))
                {
                    continue;
                }

                var publishDateRaw = GetString(node, "publishDate");
                var publishedTr = ParseKapDate(publishDateRaw);
                var disclosureIndex = GetDisclosureIndex(node);
                var url = disclosureIndex is not null
                    ? $"https://www.kap.org.tr/tr/Bildirim/{disclosureIndex}"
                    : $"kap:{ComputeHash($"{matchedSymbol}|{publishedTr:yyyyMMddHHmm}|{headline}")}";

                results.Add(CreateNewsItem(headline, publishedTr, url, source: SourceName, symbol: matchedSymbol));
            }

            return results.DistinctBy(x => x.Url).ToList();
        }
        catch (DataSourceException)
        {
            throw;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            Logger.LogWarning(ex, "KAP bildirim servisi zaman aşımına uğradı: {Symbol}", symbol);
            throw new DataSourceException(SourceName, "KAP bildirim servisi yanıt vermedi (zaman aşımı).", ex);
        }
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "KAP bildirimleri çekilirken hata oluştu: {Symbol}", symbol);
            throw new DataSourceException(SourceName, $"KAP bildirim servisine ulaşılamadı: {ex.Message}", ex);
        }
    }

    private static JsonElement ResolveBasicNode(JsonElement entry)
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

    private string? ResolveSymbol(string? stockCodes, string companyTitle, string title, string summary)
    {
        if (!string.IsNullOrWhiteSpace(stockCodes))
        {
            var tokens = stockCodes.Split([',', ';', ' ', '/'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var token in tokens)
            {
                var upper = token.ToUpperInvariant();
                if (_trackedSymbols.Contains(upper))
                {
                    return upper;
                }
            }
        }

        return Matcher.MatchSymbol($"{companyTitle} {title} {summary}");
    }

    private static string BuildHeadline(string symbol, string companyTitle, string title, string summary)
    {
        var body = !string.IsNullOrWhiteSpace(title) ? title : summary;
        if (!string.IsNullOrWhiteSpace(summary)
            && !string.IsNullOrWhiteSpace(title)
            && !summary.Contains(title, StringComparison.OrdinalIgnoreCase)
            && summary.Length <= 200)
        {
            body = $"{title} — {summary}";
        }

        var prefix = !string.IsNullOrWhiteSpace(companyTitle) ? companyTitle : symbol;
        var headline = body.Contains(symbol, StringComparison.OrdinalIgnoreCase)
                       || (!string.IsNullOrWhiteSpace(companyTitle) && body.Contains(companyTitle, StringComparison.OrdinalIgnoreCase))
            ? body
            : $"{prefix}: {body}";

        return headline.Length > 550 ? headline[..550].TrimEnd() + "…" : headline;
    }

    internal static DateTime ParseKapDate(string? raw, DateTime? referenceNowTr = null)
    {
        var nowTr = referenceNowTr ?? NowTurkey();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return nowTr;
        }

        var trimmed = raw.Trim();
        if (TryParseRelativeDate(trimmed, "Bugün", nowTr.Date, out var todayDt)
            || TryParseRelativeDate(trimmed, "Dün", nowTr.Date.AddDays(-1), out todayDt))
        {
            return todayDt;
        }

        if (DateTime.TryParseExact(trimmed, DateFormats, Turkish, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        if (DateTimeOffset.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var dto))
        {
            return ToTurkeyTime(dto);
        }

        if (DateTime.TryParse(trimmed, Turkish, DateTimeStyles.None, out var parsed))
        {
            return parsed;
        }

        return nowTr;
    }

    private static bool TryParseRelativeDate(string text, string prefix, DateTime baseDate, out DateTime result)
    {
        result = default;
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var timePart = text[prefix.Length..].Trim();
        if (TimeOnly.TryParseExact(timePart, ["HH:mm:ss", "HH:mm"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
        {
            result = baseDate.Add(time.ToTimeSpan());
            return true;
        }

        return false;
    }

    private static string? GetString(JsonElement node, string propertyName)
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

    private static string? GetDisclosureIndex(JsonElement node) =>
        GetString(node, "disclosureIndex") ?? GetString(node, "disclosureId");
}
