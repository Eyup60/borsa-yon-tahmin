using System.Globalization;
using System.Net;
using System.Text.Json;
using BorsaTahmin.Core.Wealth;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// COINGECKO_API_KEY tanımlıysa kripto para fiyatlarını CoinGecko API'sinden çeker
/// (önce Demo API, 401/403 durumunda Pro API uç noktası denenir).
/// </summary>
public sealed class CoinGeckoPriceProvider(HttpClient httpClient, ILogger<CoinGeckoPriceProvider> logger)
    : ISystemApiKeyProvider
{
    public const string ApiKeyEnvName = "COINGECKO_API_KEY";
    public const string SourceName = "CoinGecko";

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly (string CoinId, string Symbol)[] Targets =
    [
        ("bitcoin", "BTC"),
        ("ethereum", "ETH"),
        ("tether", "USDT"),
        ("usd-coin", "USDC"),
        ("solana", "SOL"),
        ("avalanche-2", "AVAX"),
        ("ripple", "XRP"),
    ];

    private static readonly string IdsQuery = string.Join(",", Targets.Select(t => t.CoinId));

    public string ProviderKey => ApiKeyEnvName;
    public string DisplaySourceName => SourceName;
    public bool SupportsLiveQuotes => true;
    public bool ProvidesFxRates => false;
    public int Priority => 10;

    public async Task<ApiKeyTestResult> TestConnectionAsync(
        string apiKey,
        string? apiSecret = null,
        CancellationToken ct = default)
    {
        var trimmed = apiKey?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return new ApiKeyTestResult(false, "CoinGecko hatası: API anahtarı boş.");
        }

        const string path = "/api/v3/simple/price?ids=bitcoin&vs_currencies=usd";
        var (status, json, error) = await SendWithDemoOrProFallbackAsync(path, trimmed, ct);
        if (error is not null)
        {
            return new ApiKeyTestResult(false, $"CoinGecko hatası: {SystemApiProviderRegistry.MaskSecret(error, trimmed)}");
        }

        if (status != HttpStatusCode.OK)
        {
            var apiMsg = TryExtractErrorMessage(json) ?? $"HTTP {(int)status}";
            return new ApiKeyTestResult(false, $"CoinGecko hatası: {SystemApiProviderRegistry.MaskSecret(apiMsg, trimmed)}");
        }

        var (quotes, parseErr) = ParseSimplePriceJson(json, currentUsdTry: 0m);
        var btc = quotes.FirstOrDefault(q => q.Symbol == "BTC");
        if (btc is not null && btc.Price > 0m)
        {
            return new ApiKeyTestResult(true, string.Create(Turkish, $"CoinGecko bağlantısı başarılı (BTC = ${btc.Price:N2})."));
        }

        return new ApiKeyTestResult(false, $"CoinGecko hatası: {parseErr ?? "Fiyat bilgisi okunamadı."}");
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

        var path = $"/api/v3/simple/price?ids={IdsQuery}&vs_currencies=try,usd&include_24hr_change=true";
        var (status, json, error) = await SendWithDemoOrProFallbackAsync(path, trimmed, ct);
        if (error is not null)
        {
            return new ExternalMarketFetchResult([], [], SystemApiProviderRegistry.MaskSecret(error, trimmed));
        }

        if (status != HttpStatusCode.OK)
        {
            var apiMsg = TryExtractErrorMessage(json) ?? $"HTTP {(int)status}";
            return new ExternalMarketFetchResult([], [], SystemApiProviderRegistry.MaskSecret(apiMsg, trimmed));
        }

        var (quotes, parseErr) = ParseSimplePriceJson(json, currentUsdTry);
        return new ExternalMarketFetchResult([], quotes, parseErr is null ? null : SystemApiProviderRegistry.MaskSecret(parseErr, trimmed));
    }

    private async Task<(HttpStatusCode Status, string Body, string? NetworkError)> SendWithDemoOrProFallbackAsync(
        string relativePath,
        string apiKey,
        CancellationToken ct)
    {
        var demo = await SendSingleAsync($"https://api.coingecko.com{relativePath}", "x-cg-demo-api-key", apiKey, ct);
        if (demo.NetworkError is not null)
        {
            return demo;
        }

        if (demo.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            return await SendSingleAsync($"https://pro-api.coingecko.com{relativePath}", "x-cg-pro-api-key", apiKey, ct);
        }

        return demo;
    }

    private async Task<(HttpStatusCode Status, string Body, string? NetworkError)> SendSingleAsync(
        string url,
        string headerName,
        string apiKey,
        CancellationToken ct)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.UserAgent.ParseAdd("BorsaTahmin/1.0");
            request.Headers.TryAddWithoutValidation(headerName, apiKey);

            using var response = await httpClient.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);
            return (response.StatusCode, body, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("CoinGecko isteği başarısız: {ErrorType}", ex.GetType().Name);
            return (HttpStatusCode.ServiceUnavailable, "", "CoinGecko servisine ulaşılamadı.");
        }
    }

    internal static (IReadOnlyList<AssetQuote> Quotes, string? ErrorMessage) ParseSimplePriceJson(
        string json,
        decimal currentUsdTry,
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

            if (TryExtractErrorFromRoot(root, out var rootErr))
            {
                return ([], rootErr);
            }

            var now = updatedAtUtc ?? DateTime.UtcNow;
            var quotes = new List<AssetQuote>();

            foreach (var (coinId, symbol) in Targets)
            {
                if (!root.TryGetProperty(coinId, out var coinEl) || coinEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                TryGetDecimal(coinEl, "usd", out var usdPrice);
                TryGetDecimal(coinEl, "try", out var tryPrice);

                if (usdPrice <= 0m && tryPrice <= 0m)
                {
                    continue;
                }

                if (tryPrice <= 0m && usdPrice > 0m && currentUsdTry > 0m)
                {
                    tryPrice = Math.Round(usdPrice * currentUsdTry, 4);
                }

                if (usdPrice <= 0m && tryPrice > 0m && currentUsdTry > 0m)
                {
                    usdPrice = Math.Round(tryPrice / currentUsdTry, 4);
                }

                double changePct = 0.0;
                if (!TryGetDouble(coinEl, "try_24h_change", out changePct))
                {
                    TryGetDouble(coinEl, "usd_24h_change", out changePct);
                }

                if (!double.IsFinite(changePct))
                {
                    changePct = 0.0;
                }

                quotes.Add(new AssetQuote
                {
                    Symbol = symbol,
                    AssetClass = AssetClass.Crypto,
                    Currency = "USD",
                    Price = Math.Round(usdPrice, 4),
                    PriceTry = Math.Round(tryPrice, 4),
                    ChangePercent = Math.Round(changePct, 2),
                    Source = SourceName,
                    UpdatedAtUtc = now,
                });
            }

            return (quotes, quotes.Count == 0 ? "Geçerli kripto fiyat kaydı bulunamadı." : null);
        }
        catch (JsonException)
        {
            return ([], "Geçersiz JSON yanıtı alındı.");
        }
    }

    private static bool TryExtractErrorFromRoot(JsonElement root, out string message)
    {
        if (root.TryGetProperty("status", out var statusEl)
            && statusEl.ValueKind == JsonValueKind.Object
            && statusEl.TryGetProperty("error_message", out var errMsg)
            && errMsg.ValueKind == JsonValueKind.String)
        {
            message = errMsg.GetString() ?? "Bilinmeyen CoinGecko hatası.";
            return true;
        }

        if (root.TryGetProperty("error", out var errEl) && errEl.ValueKind == JsonValueKind.String)
        {
            message = errEl.GetString() ?? "Bilinmeyen CoinGecko hatası.";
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
                   && TryExtractErrorFromRoot(doc.RootElement, out var msg)
                ? msg
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGetDecimal(JsonElement obj, string name, out decimal value)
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

        return el.ValueKind == JsonValueKind.String
               && decimal.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryGetDouble(JsonElement obj, string name, out double value)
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

        return el.ValueKind == JsonValueKind.String
               && double.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}
