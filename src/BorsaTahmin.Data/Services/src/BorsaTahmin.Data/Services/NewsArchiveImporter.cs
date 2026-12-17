using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using BorsaTahmin.Data.Persistence;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Services;

public sealed record ArchiveImportResult(int InsertedCount, int SkippedDuplicateCount, int ErrorCount);

/// <summary>
/// Geçmiş haber arşivini CSV veya JSON dosyasından içe aktarır; hatalı satırları sayıp raporlar (VR-03).
/// </summary>
public sealed class NewsArchiveImporter(
    SqliteMarketDataRepository repository,
    IOptions<AppOptions> options)
{
    private readonly StockNewsMatcher _matcher = new(options.Value.Stocks);

    public async Task<ArchiveImportResult> ImportAsync(string filePath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            throw new FileNotFoundException("Haber arşivi dosyası bulunamadı.", filePath);
        }

        await repository.EnsureInitializedAsync(ct);

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        var (items, errorCount) = ext == ".json"
            ? await ParseJsonAsync(filePath, ct)
            : await ParseCsvAsync(filePath, ct);

        int inserted = await repository.InsertNewNewsAsync(items, ct);
        int duplicates = Math.Max(0, items.Count - inserted);
        return new ArchiveImportResult(inserted, duplicates, errorCount);
    }

    private async Task<(List<NewsItem> Items, int Errors)> ParseJsonAsync(string filePath, CancellationToken ct)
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
                var headline = el.TryGetProperty("headline", out var h) ? h.GetString()?.Trim() : null;
                var dateStr = el.TryGetProperty("publishedAt", out var d) ? d.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(headline) || !DateTime.TryParse(dateStr, CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
                {
                    errors++;
                    continue;
                }

                var source = el.TryGetProperty("source", out var s) && !string.IsNullOrWhiteSpace(s.GetString()) ? s.GetString()!.Trim() : "Arşiv";
                var url = el.TryGetProperty("url", out var u) && !string.IsNullOrWhiteSpace(u.GetString())
                    ? u.GetString()!.Trim()
                    : BuildArchiveUrl(source, dt, headline);
                var symbol = el.TryGetProperty("symbol", out var sym) && !string.IsNullOrWhiteSpace(sym.GetString())
                    ? sym.GetString()!.Trim().ToUpperInvariant()
                    : _matcher.MatchSymbol(headline);

                items.Add(new NewsItem
                {
                    Symbol = symbol,
                    PublishedAt = dt,
                    TradingDay = BistTradingCalendar.AlignNewsPublishTime(dt, options.Value.NewsCutoffTime),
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

    private async Task<(List<NewsItem> Items, int Errors)> ParseCsvAsync(string filePath, CancellationToken ct)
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

            var parts = raw.Split(',');
            if (parts.Length < 2 ||
                !DateTime.TryParse(parts[0].Trim().Trim('"'), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var dt))
            {
                errors++;
                continue;
            }

            var headline = parts[1].Trim().Trim('"');
            if (string.IsNullOrWhiteSpace(headline))
            {
                errors++;
                continue;
            }

            var source = parts.Length > 2 && !string.IsNullOrWhiteSpace(parts[2].Trim().Trim('"')) ? parts[2].Trim().Trim('"') : "Arşiv";
            var url = parts.Length > 3 && !string.IsNullOrWhiteSpace(parts[3].Trim().Trim('"'))
                ? parts[3].Trim().Trim('"')
                : BuildArchiveUrl(source, dt, headline);
            var symbol = parts.Length > 4 && !string.IsNullOrWhiteSpace(parts[4].Trim().Trim('"'))
                ? parts[4].Trim().Trim('"').ToUpperInvariant()
                : _matcher.MatchSymbol(headline);

            items.Add(new NewsItem
            {
                Symbol = symbol,
                PublishedAt = dt,
                TradingDay = BistTradingCalendar.AlignNewsPublishTime(dt, options.Value.NewsCutoffTime),
                Headline = headline,
                Source = source,
                Url = url
            });
        }

        return (items, errors);
    }

    private static string BuildArchiveUrl(string source, DateTime publishedTr, string headline)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes($"{source}|{publishedTr:yyyyMMddHHmm}|{headline}"));
        return $"archive:{Convert.ToHexString(bytes)[..24].ToLowerInvariant()}";
    }
}
