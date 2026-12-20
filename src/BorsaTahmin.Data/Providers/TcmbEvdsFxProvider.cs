using System.Globalization;
using System.Text.Json;
using BorsaTahmin.Core.Wealth;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// TCMB_EVDS_API_KEY tanımlıysa resmî TCMB EVDS satış kurlarını (USD, EUR, GBP, CHF) çeker.
/// Resmî kaynak olduğu için ExchangeRate-API üzerinde önceliklidir (Priority = 20).
/// </summary>
public sealed class TcmbEvdsFxProvider(HttpClient httpClient, ILogger<TcmbEvdsFxProvider> logger)
    : ISystemApiKeyProvider
{
    public const string ApiKeyEnvName = "TCMB_EVDS_API_KEY";
    public const string SourceName = "TCMB EVDS";

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly (string FieldName, string CurrencyCode)[] SeriesFields =
    [
        ("TP_DK_USD_S_YTL", "USD"),
        ("TP_DK_EUR_S_YTL", "EUR"),
        ("TP_DK_GBP_S_YTL", "GBP"),
        ("TP_DK_CHF_S_YTL", "CHF"),
    ];

    public string ProviderKey => ApiKeyEnvName;
    public string DisplaySourceName => SourceName;
    public bool SupportsLiveQuotes => true;
    public bool ProvidesFxRates => true;
    public int Priority => 20;

    public async Task<ApiKeyTestResult> TestConnectionAsync(
        string apiKey,
        string? apiSecret = null,
        CancellationToken ct = default)
    {
        var result = await FetchMarketDataAsync(apiKey, currentUsdTry: 0m, ct);
        if (result.FxRates.Count == 0)
        {
            return new ApiKeyTestResult(false, $"TCMB EVDS hatası: {result.ErrorMessage ?? "Kur bilgisi okunamadı."}");
        }

        var usd = result.FxRates.FirstOrDefault(r => r.BaseCurrency == "USD");
        var msg = usd is not null
            ? string.Create(Turkish, $"TCMB EVDS bağlantısı başarılı (USD/TRY = {usd.Rate:N2} TL).")
            : $"TCMB EVDS bağlantısı başarılı ({result.FxRates.Count} kur alındı).";
        return new ApiKeyTestResult(true, msg);
    }

    public async Task<ExternalMarketFetchResult> FetchMarketDataAsync(
        string apiKey,
        decimal currentUsdTry,
        CancellationToken ct = default)
    {
        var trimmed = apiKey?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return new ExternalMarketFetchResult([], [], "API anahtarı boş.");
        }

        var today = DateOnly.FromDateTime(DateTime.Today);
        var start = today.AddDays(-7);
        var url = $"https://evds2.tcmb.gov.tr/service/evds/series=TP.DK.USD.S.YTL-TP.DK.EUR.S.YTL-TP.DK.GBP.S.YTL-TP.DK.CHF.S.YTL&startDate={start:dd-MM-yyyy}&endDate={today:dd-MM-yyyy}&type=json";

        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("BorsaTahmin/1.0");
            request.Headers.TryAddWithoutValidation("key", trimmed);

            using var response = await httpClient.SendAsync(request, ct);
            var json = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                return new ExternalMarketFetchResult([], [], $"HTTP {(int)response.StatusCode}");
            }

            var (rates, error) = ParseEvdsJson(json);
            return new ExternalMarketFetchResult(rates, [], error is null ? null : SystemApiProviderRegistry.MaskSecret(error, trimmed));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("TCMB EVDS kur çekimi başarısız: {ErrorType}", ex.GetType().Name);
            return new ExternalMarketFetchResult([], [], "TCMB EVDS servisine ulaşılamadı.");
        }
    }

    internal static (IReadOnlyList<FxRate> Rates, string? ErrorMessage) ParseEvdsJson(
        string json,
        DateTime? updatedAtUtc = null)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return ([], "Boş yanıt alındı.");
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("items", out var items)
                || items.ValueKind != JsonValueKind.Array
                || items.GetArrayLength() == 0)
            {
                return ([], "EVDS yanıtında kur verisi bulunamadı.");
            }

            var now = updatedAtUtc ?? DateTime.UtcNow;
            var latestByCurrency = new Dictionary<string, FxRate>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in items.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var rateDate = DateOnly.FromDateTime(DateTime.Today);
                if (item.TryGetProperty("Tarih", out var dateEl) && dateEl.ValueKind == JsonValueKind.String
                    && DateOnly.TryParseExact(dateEl.GetString(), "dd-MM-yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate))
                {
                    rateDate = parsedDate;
                }

                foreach (var (field, code) in SeriesFields)
                {
                    if (!TryParseEvdsDecimal(item, field, out var rate) || rate <= 0m)
                    {
                        continue;
                    }

                    latestByCurrency[code] = new FxRate
                    {
                        BaseCurrency = code,
                        TargetCurrency = "TRY",
                        Rate = Math.Round(rate, 4),
                        RateDate = rateDate,
                        Source = SourceName,
                        UpdatedAtUtc = now,
                    };
                }
            }

            return (latestByCurrency.Values.ToList(), latestByCurrency.Count == 0 ? "Geçerli EVDS satış kuru bulunamadı." : null);
        }
        catch (JsonException)
        {
            return ([], "Geçersiz EVDS JSON yanıtı alındı.");
        }
    }

    private static bool TryParseEvdsDecimal(JsonElement obj, string field, out decimal value)
    {
        value = 0m;
        if (!obj.TryGetProperty(field, out var el))
        {
            return false;
        }

        if (el.ValueKind == JsonValueKind.Number)
        {
            return el.TryGetDecimal(out value);
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            var str = el.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(str))
            {
                return false;
            }

            return decimal.TryParse(str, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        return false;
    }
}
