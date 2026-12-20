using System.Globalization;
using System.Text.Json;
using BorsaTahmin.Core.Wealth;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// EXCHANGERATE_API_KEY tanımlıysa USD, EUR, GBP ve CHF kurlarını ExchangeRate-API v6 üzerinden çeker.
/// </summary>
public sealed class ExchangeRateApiProvider(HttpClient httpClient, ILogger<ExchangeRateApiProvider> logger)
    : ISystemApiKeyProvider
{
    public const string ApiKeyEnvName = "EXCHANGERATE_API_KEY";
    public const string SourceName = "ExchangeRate-API";

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly string[] TargetCurrencies = ["USD", "EUR", "GBP", "CHF"];

    public string ProviderKey => ApiKeyEnvName;
    public string DisplaySourceName => SourceName;
    public bool SupportsLiveQuotes => true;
    public bool ProvidesFxRates => true;
    public int Priority => 10;

    public async Task<ApiKeyTestResult> TestConnectionAsync(
        string apiKey,
        string? apiSecret = null,
        CancellationToken ct = default)
    {
        var trimmed = apiKey?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return new ApiKeyTestResult(false, "ExchangeRate-API hatası: API anahtarı boş.");
        }

        const string url = "https://v6.exchangerate-api.com/v6/latest/USD";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("BorsaTahmin/1.0");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", trimmed);

            using var response = await httpClient.SendAsync(request, ct);
            var json = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var apiErr = TryExtractErrorType(json) ?? $"HTTP {(int)response.StatusCode}";
                return new ApiKeyTestResult(false, $"ExchangeRate-API hatası: {SystemApiProviderRegistry.MaskSecret(apiErr, trimmed)}");
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (IsErrorResult(root, out var errorType))
            {
                return new ApiKeyTestResult(false, $"ExchangeRate-API hatası: {SystemApiProviderRegistry.MaskSecret(errorType, trimmed)}");
            }

            if (root.TryGetProperty("conversion_rates", out var rates)
                && rates.TryGetProperty("TRY", out var tryEl)
                && tryEl.TryGetDecimal(out var usdTry)
                && usdTry > 0m)
            {
                return new ApiKeyTestResult(true, string.Create(Turkish, $"ExchangeRate-API bağlantısı başarılı (USD/TRY = {usdTry:N2} TL)."));
            }

            return new ApiKeyTestResult(false, "ExchangeRate-API hatası: Kur bilgisi okunamadı.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (JsonException)
        {
            return new ApiKeyTestResult(false, "ExchangeRate-API hatası: Geçersiz JSON yanıtı alındı.");
        }
        catch (Exception ex)
        {
            logger.LogWarning("ExchangeRate-API bağlantı testi başarısız: {ErrorType}", ex.GetType().Name);
            return new ApiKeyTestResult(false, "ExchangeRate-API hatası: Servise ulaşılamadı.");
        }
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

        const string url = "https://v6.exchangerate-api.com/v6/latest/TRY";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("BorsaTahmin/1.0");
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", trimmed);

            using var response = await httpClient.SendAsync(request, ct);
            var json = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var apiErr = TryExtractErrorType(json) ?? $"HTTP {(int)response.StatusCode}";
                return new ExternalMarketFetchResult([], [], SystemApiProviderRegistry.MaskSecret(apiErr, trimmed));
            }

            var (rates, error) = ParseLatestTryJson(json);
            return new ExternalMarketFetchResult(rates, [], error is null ? null : SystemApiProviderRegistry.MaskSecret(error, trimmed));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("ExchangeRate-API kur çekimi başarısız: {ErrorType}", ex.GetType().Name);
            return new ExternalMarketFetchResult([], [], "ExchangeRate-API servisine ulaşılamadı.");
        }
    }

    internal static (IReadOnlyList<FxRate> Rates, string? ErrorMessage) ParseLatestTryJson(
        string json,
        DateOnly? rateDate = null,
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
            if (root.ValueKind != JsonValueKind.Object)
            {
                return ([], "Beklenmeyen JSON biçimi.");
            }

            if (IsErrorResult(root, out var errorType))
            {
                return ([], errorType);
            }

            if (!root.TryGetProperty("conversion_rates", out var ratesEl) || ratesEl.ValueKind != JsonValueKind.Object)
            {
                return ([], "Kur tablosu bulunamadı.");
            }

            var now = updatedAtUtc ?? DateTime.UtcNow;
            var date = rateDate ?? DateOnly.FromDateTime(DateTime.Today);
            var results = new List<FxRate>();

            foreach (var code in TargetCurrencies)
            {
                if (!ratesEl.TryGetProperty(code, out var el) || !el.TryGetDecimal(out var tryToForeign) || tryToForeign <= 0m)
                {
                    continue;
                }

                var foreignToTry = Math.Round(1m / tryToForeign, 4);
                results.Add(new FxRate
                {
                    BaseCurrency = code,
                    TargetCurrency = "TRY",
                    Rate = foreignToTry,
                    RateDate = date,
                    Source = SourceName,
                    UpdatedAtUtc = now,
                });
            }

            return (results, results.Count == 0 ? "Geçerli kur kaydı bulunamadı." : null);
        }
        catch (JsonException)
        {
            return ([], "Geçersiz JSON yanıtı alındı.");
        }
    }

    private static bool IsErrorResult(JsonElement root, out string errorType)
    {
        if (root.TryGetProperty("result", out var resultEl)
            && string.Equals(resultEl.GetString(), "error", StringComparison.OrdinalIgnoreCase))
        {
            errorType = root.TryGetProperty("error-type", out var errEl) && errEl.ValueKind == JsonValueKind.String
                ? errEl.GetString() ?? "Bilinmeyen hata."
                : "Bilinmeyen hata.";
            return true;
        }

        errorType = "";
        return false;
    }

    private static string? TryExtractErrorType(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && IsErrorResult(doc.RootElement, out var err)
                ? err
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
