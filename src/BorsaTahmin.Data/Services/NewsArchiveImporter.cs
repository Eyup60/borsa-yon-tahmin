using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using BorsaTahmin.Data.Persistence;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Services;

public sealed record ArchiveImportResult(
    int InsertedCount,
    int SkippedDuplicateCount,
    int ErrorCount,
    int UpdatedSentimentDays = 0);

public interface INewsArchiveImporter
{
    Task<ArchiveImportResult> ImportAsync(string filePath, CancellationToken ct = default);
}

/// <summary>
/// Geçmiş haber arşivini CSV veya JSON dosyasından içe aktarır; hatalı satırları sayıp raporlar (VR-03, UI-08).
/// </summary>
public sealed class NewsArchiveImporter(
    SqliteMarketDataRepository repository,
    IOptions<AppOptions> options,
    ISentimentService? sentimentService = null) : INewsArchiveImporter
{
    private readonly StockNewsMatcher _matcher = new(options.Value.Stocks);

    public async Task<ArchiveImportResult> ImportAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Haber arşivi dosyası bulunamadı.", filePath);
        }

        await repository.EnsureInitializedAsync(ct);

        var xu100Symbol = options.Value.Stocks.FirstOrDefault(s => s.IsIndex)?.Symbol ?? "XU100";
        var xu100Bars = await repository.GetPricesAsync(xu100Symbol, new DateOnly(2020, 1, 1), ct);
        IReadOnlySet<DateOnly>? xu100TradingDays = xu100Bars.Count > 0
            ? xu100Bars.Select(b => b.Date).ToHashSet()
            : null;

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var (items, errorCount) = ext == ".json"
            ? await ParseJsonAsync(filePath, xu100TradingDays, ct)
            : await ParseCsvAsync(filePath, xu100TradingDays, ct);

        int inserted = await repository.InsertNewNewsAsync(items, ct);
        int duplicates = Math.Max(0, items.Count - inserted);
        int updatedSentimentDays = 0;
        if (inserted > 0 && sentimentService is not null)
        {
            (_, updatedSentimentDays) = await repository.RecalculateDailySentimentsAsync(sentimentService, forceRescore: false, ct);
        }

        return new ArchiveImportResult(inserted, duplicates, errorCount, updatedSentimentDays);
    }

    private async Task<(List<NewsItem> Items, int Errors)> ParseJsonAsync(
        string filePath,
        IReadOnlySet<DateOnly>? xu100TradingDays,
        CancellationToken ct)
    {
        var items = new List<NewsItem>();
        int errors = 0;
        var text = await File.ReadAllTextAsync(filePath, ct);

        using var doc = JsonDocument.Parse(text);
        if (doc.RootElement.ValueKind != JsonValueKind.Array)
        {
            return (items, 1);
        }

        foreach (var el in doc.RootElement.EnumerateArray())
        {
            try
            {
                var headline = TryGetString(el, "headline") ?? TryGetString(el, "Headline");
                var dateStr = TryGetString(el, "publishedAt") ?? TryGetString(el, "PublishedAt");
                if (string.IsNullOrWhiteSpace(headline) || !DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                {
                    errors++;
                    continue;
                }

                var source = TryGetString(el, "source") ?? TryGetString(el, "Source") ?? "Arşiv";
                var url = TryGetString(el, "url") ?? TryGetString(el, "Url") ?? BuildArchiveUrl(source, dt, headline);
                var rawSymbol = TryGetString(el, "symbol") ?? TryGetString(el, "Symbol");
                var symbol = !string.IsNullOrWhiteSpace(rawSymbol)
                    ? rawSymbol.ToUpperInvariant()
                    : _matcher.MatchSymbol(headline);

                items.Add(new NewsItem
                {
                    Symbol = symbol,
                    PublishedAt = dt,
                    TradingDay = BistTradingCalendar.AlignNewsPublishTime(dt, options.Value.NewsCutoffTime, xu100TradingDays),
                    Headline = headline,
                    Source = source,
                    Url = url
                });
            }
            catch
            {
                errors++;
            }
        }

        return (items, errors);
    }

    private async Task<(List<NewsItem> Items, int Errors)> ParseCsvAsync(
        string filePath,
        IReadOnlySet<DateOnly>? xu100TradingDays,
        CancellationToken ct)
    {
        var items = new List<NewsItem>();
        int errors = 0;
        var lines = await File.ReadAllLinesAsync(filePath, ct);

        // Beklenen başlık: PublishedAt,Headline,Source,Url,Symbol (Url ve Symbol opsiyonel)
        foreach (var raw in lines.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            var parts = SplitCsvLine(raw);
            if (parts.Count < 2 ||
                !DateTime.TryParse(parts[0].Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
            {
                errors++;
                continue;
            }

            var headline = parts[1].Trim();
            if (string.IsNullOrWhiteSpace(headline))
            {
                errors++;
                continue;
            }

            var source = parts.Count > 2 && !string.IsNullOrWhiteSpace(parts[2]) ? parts[2].Trim() : "Arşiv";
            var url = parts.Count > 3 && !string.IsNullOrWhiteSpace(parts[3])
                ? parts[3].Trim()
                : BuildArchiveUrl(source, dt, headline);
            var symbol = parts.Count > 4 && !string.IsNullOrWhiteSpace(parts[4])
                ? parts[4].Trim().ToUpperInvariant()
                : _matcher.MatchSymbol(headline);

            items.Add(new NewsItem
            {
                Symbol = symbol,
                PublishedAt = dt,
                TradingDay = BistTradingCalendar.AlignNewsPublishTime(dt, options.Value.NewsCutoffTime, xu100TradingDays),
                Headline = headline,
                Source = source,
                Url = url
            });
        }

        return (items, errors);
    }

    private static List<string> SplitCsvLine(string line)
    {
        var fields = new List<string>();
        var sb = new StringBuilder();
        bool inQuotes = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (c == '"')
            {
                if (inQuotes && i + 1 < line.Length && line[i + 1] == '"')
                {
                    sb.Append('"');
                    i++;
                }
                else
                {
                    inQuotes = !inQuotes;
                }
            }
            else if (c == ',' && !inQuotes)
            {
                fields.Add(sb.ToString());
                sb.Clear();
            }
            else
            {
                sb.Append(c);
            }
        }

        fields.Add(sb.ToString());
        return fields;
    }

    private static string? TryGetString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()?.Trim() is { Length: > 0 } value ? value : null
            : null;

    private static string BuildArchiveUrl(string source, DateTime publishedTr, string headline)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{source}|{publishedTr:yyyyMMddHHmm}|{headline}"));
        return $"archive:{Convert.ToHexString(bytes)[..24].ToLowerInvariant()}";
    }
}
