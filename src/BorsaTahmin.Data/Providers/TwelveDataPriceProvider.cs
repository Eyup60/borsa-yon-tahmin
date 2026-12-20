using System.Globalization;
using System.Text.Json;
using BorsaTahmin.Core.Wealth;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// TWELVE_DATA_API_KEY tanımlıysa ABD hisseleri ve SPY ETF fiyatlarını tek toplu istekle
/// Twelve Data REST API'sinden çeker (ücretsiz 8 kredi/dk limitine uyumlu: 7 sembol).
/// </summary>
public sealed class TwelveDataPriceProvider(HttpClient httpClient, ILogger<TwelveDataPriceProvider> logger)
    : ISystemApiKeyProvider
{
    public const string ApiKeyEnvName = "TWELVE_DATA_API_KEY";
    public const string SourceName = "Twelve Data";

    public string ProviderKey => ApiKeyEnvName;
    public string DisplaySourceName => SourceName;
    public bool SupportsLiveQuotes => true;
    public bool ProvidesFxRates => false;
    public int Priority => 10;

    async Task<ApiKeyTestResult> ISystemApiKeyProvider.TestConnectionAsync(
        string apiKey,
        string? apiSecret,
        CancellationToken ct)
    {
        var (ok, message) = await TestConnectionAsync(apiKey, ct);
        return new ApiKeyTestResult(ok, message);
    }

    async Task<ExternalMarketFetchResult> ISystemApiKeyProvider.FetchMarketDataAsync(
        string apiKey,
        decimal currentUsdTry,
        CancellationToken ct)
    {
        var (quotes, error) = await FetchUsQuotesAsync(apiKey, currentUsdTry, ct);
        return new ExternalMarketFetchResult([], quotes, error);
    }

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly (string Symbol, AssetClass AssetClass)[] Targets =
    [
        ("AAPL", AssetClass.EquityUs),
        ("MSFT", AssetClass.EquityUs),
        ("NVDA", AssetClass.EquityUs),
        ("AMZN", AssetClass.EquityUs),
        ("GOOGL", AssetClass.EquityUs),
        ("TSLA", AssetClass.EquityUs),
        ("SPY", AssetClass.Etf),
    ];

    private static readonly string SymbolQuery = string.Join(",", Targets.Select(t => t.Symbol));

    public async Task<(IReadOnlyList<AssetQuote> Quotes, string? ErrorMessage)> FetchUsQuotesAsync(
        string apiKey,
        decimal usdTryRate,
        CancellationToken ct = default)
    {
        var trimmedKey = apiKey?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(trimmedKey))
        {
            return ([], "API anahtarı boş.");
        }

        var url = $"https://api.twelvedata.com/quote?symbol={SymbolQuery}";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("BorsaTahmin/1.0");
            request.Headers.TryAddWithoutValidation("Authorization", $"apikey {trimmedKey}");

            using var response = await httpClient.SendAsync(request, ct);
            var json = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var err = TryExtractErrorMessage(json) ?? $"HTTP {(int)response.StatusCode}";
                return ([], SanitizeMessage(err, trimmedKey));
            }

            var (quotes, error) = ParseBatchQuoteJson(json, usdTryRate);
            return (quotes, error is null ? null : SanitizeMessage(error, trimmedKey));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Twelve Data toplu fiyat isteği başarısız: {ErrorType}", ex.GetType().Name);
            return ([], "Twelve Data servisine ulaşılamadı.");
        }
    }

    public async Task<(bool Ok, string Message)> TestConnectionAsync(string apiKey, CancellationToken ct = default)
    {
        var trimmedKey = apiKey?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(trimmedKey))
        {
            return (false, "Twelve Data hatası: API anahtarı boş.");
        }

        var url = "https://api.twelvedata.com/price?symbol=AAPL";
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("BorsaTahmin/1.0");
            request.Headers.TryAddWithoutValidation("Authorization", $"apikey {trimmedKey}");

            using var response = await httpClient.SendAsync(request, ct);
            var json = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var err = TryExtractErrorMessage(json) ?? $"HTTP {(int)response.StatusCode}";
                return (false, $"Twelve Data hatası: {SanitizeMessage(err, trimmedKey)}");
            }

            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (IsErrorElement(root, out var apiError))
            {
                return (false, $"Twelve Data hatası: {SanitizeMessage(apiError, trimmedKey)}");
            }

            if (TryGetDecimalProperty(root, "price", out var price) && price > 0m)
            {
                return (true, string.Create(Turkish, $"Twelve Data bağlantısı başarılı (AAPL = ${price:N2})."));
            }

            return (false, "Twelve Data hatası: Fiyat bilgisi okunamadı.");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (JsonException)
        {
            return (false, "Twelve Data hatası: Geçersiz JSON yanıtı alındı.");
        }
        catch (Exception ex)
        {
            logger.LogWarning("Twelve Data bağlantı testi başarısız: {ErrorType}", ex.GetType().Name);
            return (false, "Twelve Data hatası: Servise ulaşılamadı.");
        }
    }

    internal static (IReadOnlyList<AssetQuote> Quotes, string? ErrorMessage) ParseBatchQuoteJson(
        string json,
        decimal usdTryRate,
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

            if (IsErrorElement(root, out var topError))
            {
                return ([], topError);
            }

            var now = updatedAtUtc ?? DateTime.UtcNow;
            var quotes = new List<AssetQuote>();
            string? firstSymbolError = null;

            foreach (var (symbol, assetClass) in Targets)
            {
                JsonElement itemEl;
                if (root.TryGetProperty(symbol, out var nested) && nested.ValueKind == JsonValueKind.Object)
                {
                    itemEl = nested;
                }
                else if (root.TryGetProperty("symbol", out var rootSym)
                         && string.Equals(rootSym.GetString(), symbol, StringComparison.OrdinalIgnoreCase))
                {
                    itemEl = root;
                }
                else
                {
                    continue;
                }

                if (IsErrorElement(itemEl, out var symError))
                {
                    firstSymbolError ??= symError;
                    continue;
                }

                decimal price = 0m;
                if (!TryGetDecimalProperty(itemEl, "close", out price) && !TryGetDecimalProperty(itemEl, "price", out price))
                {
                    continue;
                }

                if (price <= 0m)
                {
                    continue;
                }

                TryGetDoubleProperty(itemEl, "percent_change", out var changePct);
                if (!double.IsFinite(changePct))
                {
                    changePct = 0.0;
                }

                var roundedPrice = Math.Round(price, 4);
                var priceTry = usdTryRate > 0m ? Math.Round(roundedPrice * usdTryRate, 4) : 0m;

                quotes.Add(new AssetQuote
                {
                    Symbol = symbol,
                    AssetClass = assetClass,
                    Currency = "USD",
                    Price = roundedPrice,
                    PriceTry = priceTry,
                    ChangePercent = Math.Round(changePct, 2),
                    Source = SourceName,
                    UpdatedAtUtc = now,
                });
            }

            return (quotes, quotes.Count == 0 ? firstSymbolError ?? "Geçerli fiyat kaydı bulunamadı." : null);
        }
        catch (JsonException)
        {
            return ([], "Geçersiz JSON yanıtı alındı.");
        }
    }

    private static bool IsErrorElement(JsonElement el, out string message)
    {
        if (el.TryGetProperty("status", out var statusEl)
            && string.Equals(statusEl.GetString(), "error", StringComparison.OrdinalIgnoreCase))
        {
            message = el.TryGetProperty("message", out var msgEl) && msgEl.ValueKind == JsonValueKind.String
                ? msgEl.GetString() ?? "Bilinmeyen Twelve Data hatası."
                : "Bilinmeyen Twelve Data hatası.";
            return true;
        }

        message = "";
        return false;
    }

    private static string? TryExtractErrorMessage(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                   && doc.RootElement.TryGetProperty("message", out var msgEl)
                   && msgEl.ValueKind == JsonValueKind.String
                ? msgEl.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGetDecimalProperty(JsonElement obj, string name, out decimal value)
    {
        value = 0m;
        if (!obj.TryGetProperty(name, out var el))
        {
            return false;
        }

        if (el.ValueKind == JsonValueKind.Number)
        {
            return el.TryGetDecimal(out value);
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            return decimal.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        return false;
    }

    private static bool TryGetDoubleProperty(JsonElement obj, string name, out double value)
    {
        value = 0.0;
        if (!obj.TryGetProperty(name, out var el))
        {
            return false;
        }

        if (el.ValueKind == JsonValueKind.Number)
        {
            return el.TryGetDouble(out value);
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            return double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
        }

        return false;
    }

    private static string SanitizeMessage(string message, string apiKey) =>
        string.IsNullOrWhiteSpace(apiKey) ? message : message.Replace(apiKey, "***", StringComparison.Ordinal);
}
