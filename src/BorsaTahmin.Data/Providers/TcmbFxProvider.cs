using System.Globalization;
using System.Xml.Linq;
using BorsaTahmin.Core.Wealth;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// TCMB resmi günlük döviz kurlarını (today.xml) API anahtarı gerektirmeden çeker (USD, EUR, GBP, CHF).
/// </summary>
public sealed class TcmbFxProvider(HttpClient httpClient, ILogger<TcmbFxProvider> logger)
{
    public const string DefaultTodayXmlUrl = "https://www.tcmb.gov.tr/kurlar/today.xml";
    private static readonly string[] TargetCurrencies = ["USD", "EUR", "GBP", "CHF"];

    public async Task<IReadOnlyList<FxRate>> FetchDailyRatesAsync(CancellationToken ct = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, DefaultTodayXmlUrl);
            request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (compatible; BorsaTahmin/1.0)");

            using var response = await httpClient.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("TCMB XML HTTP {Status} döndürdü.", (int)response.StatusCode);
                return [];
            }

            var xml = await response.Content.ReadAsStringAsync(ct);
            return ParseTodayXml(xml);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "TCMB kur verisi alınamadı.");
            return [];
        }
    }

    internal static IReadOnlyList<FxRate> ParseTodayXml(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return [];
        }

        var doc = XDocument.Parse(xml);
        var root = doc.Root;
        if (root is null)
        {
            return [];
        }

        var tarihAttr = (string?)root.Attribute("Tarih");
        var rateDate = DateOnly.TryParseExact(tarihAttr, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)
            ? parsed
            : DateOnly.FromDateTime(DateTime.Today);

        var now = DateTime.UtcNow;
        var results = new List<FxRate>();

        foreach (var currEl in root.Elements("Currency"))
        {
            var code = ((string?)currEl.Attribute("Kod") ?? (string?)currEl.Attribute("CurrencyCode"))?.Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(code) || !TargetCurrencies.Contains(code))
            {
                continue;
            }

            var unit = decimal.TryParse((string?)currEl.Element("Unit"), NumberStyles.Number, CultureInfo.InvariantCulture, out var u) && u > 0m
                ? u
                : 1m;

            var sellingStr = (string?)currEl.Element("ForexSelling");
            var buyingStr = (string?)currEl.Element("ForexBuying");
            var rawRate = TryParseDecimal(sellingStr) ?? TryParseDecimal(buyingStr);
            if (rawRate is null or <= 0m)
            {
                continue;
            }

            results.Add(new FxRate
            {
                BaseCurrency = code,
                TargetCurrency = "TRY",
                Rate = Math.Round(rawRate.Value / unit, 4),
                RateDate = rateDate,
                Source = "TCMB XML",
                UpdatedAtUtc = now,
            });
        }

        return results;
    }

    private static decimal? TryParseDecimal(string? raw) =>
        decimal.TryParse(raw?.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
}
