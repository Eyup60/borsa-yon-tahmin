using System.Globalization;
using System.Net;
using System.Text.Json;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// GDELT DOC 2.0 API üzerinden Türkçe finans/BIST haber başlıklarını çeker (VR-03, VR-11).
/// GDELT'in istek hız sınırına (5 saniyede 1 istek) uymak için ardışık çağrıları sıraya koyar.
/// </summary>
public sealed class GdeltNewsProvider : NewsProviderBase
{
    private static readonly TimeSpan DefaultMinRequestInterval = TimeSpan.FromSeconds(5.5);

    private readonly SemaphoreSlim _rateLimitGate = new(1, 1);
    private readonly TimeSpan _minRequestInterval;
    private DateTimeOffset _lastRequestUtc = DateTimeOffset.MinValue;

    public GdeltNewsProvider(
        HttpClient httpClient,
        IOptions<AppOptions> options,
        ILogger<GdeltNewsProvider> logger)
        : this(httpClient, options, logger, DefaultMinRequestInterval)
    {
    }

    internal GdeltNewsProvider(
        HttpClient httpClient,
        IOptions<AppOptions> options,
        ILogger<GdeltNewsProvider> logger,
        TimeSpan minRequestInterval)
        : base(httpClient, options, logger)
    {
        _minRequestInterval = minRequestInterval;
    }

    public override string SourceName => "GDELT";

    public override async Task<IReadOnlyList<NewsItem>> FetchNewsAsync(string symbol, CancellationToken ct = default)
    {
        var stockOption = Options.Stocks.FirstOrDefault(s =>
            string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase));

        var query = BuildQuery(symbol, stockOption);
        var url = $"https://api.gdeltproject.org/api/v2/doc/doc?query={Uri.EscapeDataString(query)}&mode=ArtList&maxrecords=40&format=json&sort=DateDesc";

        try
        {
            await WaitForRateLimitAsync(ct);

            using var request = CreateGetRequest(url, "application/json");
            using var response = await HttpClient.SendAsync(request, ct);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                throw new DataSourceException(SourceName, "GDELT oran sınırına takıldı (HTTP 429); birkaç saniye sonra yeniden deneyin.");
            }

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
        catch (Exception ex)
        {
            Logger.LogWarning(ex, "GDELT haber çekme hatası: {Symbol}", symbol);
            throw new DataSourceException(SourceName, "GDELT haber akışına ulaşılamadı.", ex);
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
