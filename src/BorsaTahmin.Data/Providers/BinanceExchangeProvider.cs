using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Binance kullanıcı API anahtarını yalnızca HTTP Header (<c>X-MBX-APIKEY</c>) ve yerel HMAC-SHA256 imza ile doğrular.
/// <c>apiSecret</c> hiçbir zaman ağ üzerinden gönderilmez.
/// Önce <c>/sapi/v1/account/apiRestrictions</c> ile para çekme, al-sat, vadeli, marjin ve transfer yetkilerinin
/// kapalı olduğu aktif olarak doğrulanır; riskli yetki tespit edilirse bağlantı reddedilir.
/// </summary>
public sealed class BinanceExchangeProvider(
    HttpClient httpClient,
    ILogger<BinanceExchangeProvider> logger) : IUserCryptoExchangeProvider
{
    private const string RestrictionsEndpoint = "https://api.binance.com/sapi/v1/account/apiRestrictions";
    private const string AccountEndpoint = "https://api.binance.com/api/v3/account";

    public string ExchangeName => "Binance";

    public string Description =>
        "X-MBX-APIKEY başlığı ve yerel HMAC-SHA256 imza ile yalnızca okuma yetkisi doğrulanıp canlı spot bakiyeler çekilir (para çekme/al-sat açıksa reddedilir).";

    public bool RequiresSecret => true;
    public bool SupportsLiveBalances => true;

    public async Task<ExchangeBalanceResult> FetchReadOnlyBalancesAsync(
        string apiKey,
        string? apiSecret,
        CancellationToken ct = default)
    {
        var key = apiKey?.Trim() ?? "";
        var secret = apiSecret?.Trim() ?? "";

        if (key.Length < 8)
        {
            return new ExchangeBalanceResult(false, "Binance API anahtarı en az 8 karakter olmalıdır.", []);
        }

        if (secret.Length < 8)
        {
            return new ExchangeBalanceResult(false, "Binance API Secret en az 8 karakter olmalıdır.", []);
        }

        try
        {
            // Adım 1: Aktif salt okunur (Read-Only) yetki denetimi
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var restrictionsQuery = $"timestamp={timestamp}&recvWindow=5000";
            var restrictionsSignature = ComputeHmacSha256Hex(secret, restrictionsQuery);
            var restrictionsUrl = $"{RestrictionsEndpoint}?{restrictionsQuery}&signature={restrictionsSignature}";

            using (var req = CreateSignedRequest(restrictionsUrl, key))
            using (var resp = await httpClient.SendAsync(req, ct))
            {
                var body = await resp.Content.ReadAsStringAsync(ct);
                if (!resp.IsSuccessStatusCode)
                {
                    var err = TryExtractErrorMessage(body) ?? $"HTTP {(int)resp.StatusCode}";
                    var masked = CryptoExchangeProviderRegistry.MaskSecrets(err, key, secret);
                    return new ExchangeBalanceResult(
                        false,
                        $"Binance yetki doğrulaması başarısız: {masked}",
                        []);
                }

                var permissionCheck = ParseApiRestrictionsJson(body);
                if (!permissionCheck.IsReadOnlySafe)
                {
                    return new ExchangeBalanceResult(
                        false,
                        permissionCheck.WarningMessage
                        ?? "Güvenlik reddi: Binance API anahtarında riskli yetkiler açık. Yalnızca 'Enable Reading' izinli anahtar kullanın.",
                        [],
                        permissionCheck);
                }
            }

            // Adım 2: Salt okunur canlı spot bakiyeler
            var balanceTimestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var accountQuery = $"timestamp={balanceTimestamp}&recvWindow=5000&omitZeroBalances=true";
            var accountSignature = ComputeHmacSha256Hex(secret, accountQuery);
            var accountUrl = $"{AccountEndpoint}?{accountQuery}&signature={accountSignature}";

            using var accountReq = CreateSignedRequest(accountUrl, key);
            using var accountResp = await httpClient.SendAsync(accountReq, ct);
            var accountBody = await accountResp.Content.ReadAsStringAsync(ct);
            if (!accountResp.IsSuccessStatusCode)
            {
                var err = TryExtractErrorMessage(accountBody) ?? $"HTTP {(int)accountResp.StatusCode}";
                var masked = CryptoExchangeProviderRegistry.MaskSecrets(err, key, secret);
                return new ExchangeBalanceResult(
                    false,
                    $"Binance bakiye sorgusu başarısız: {masked}",
                    []);
            }

            var balances = ParseAccountBalancesJson(accountBody);
            var safePermissions = new ExchangePermissionCheck(Verified: true, IsReadOnlySafe: true, WarningMessage: null);
            return new ExchangeBalanceResult(
                true,
                $"Binance bağlantısı doğrulandı (yalnızca okuma). {balances.Count} sıfır olmayan varlık bulundu.",
                balances,
                safePermissions);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("Binance salt okunur bakiye isteği başarısız: {ErrorType}", ex.GetType().Name);
            return new ExchangeBalanceResult(
                false,
                CryptoExchangeProviderRegistry.MaskSecrets("Binance servisine ulaşılamadı.", key, secret),
                []);
        }
    }

    internal static ExchangePermissionCheck ParseApiRestrictionsJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new ExchangePermissionCheck(false, false, "Binance yetki yanıtı geçersiz.");
            }

            var unsafeFlags = new List<string>();
            CheckFlag(root, "enableWithdrawals", "Para Çekme", unsafeFlags);
            CheckFlag(root, "enableSpotAndMarginTrading", "Spot/Marjin Al-Sat", unsafeFlags);
            CheckFlag(root, "enableFutures", "Vadeli İşlemler (Futures)", unsafeFlags);
            CheckFlag(root, "enableInternalTransfer", "İç Transfer", unsafeFlags);
            CheckFlag(root, "enableMargin", "Marjin", unsafeFlags);

            if (unsafeFlags.Count > 0)
            {
                var list = string.Join(", ", unsafeFlags);
                return new ExchangePermissionCheck(
                    Verified: true,
                    IsReadOnlySafe: false,
                    WarningMessage: $"Güvenlik reddi: Binance API anahtarında riskli izinler açık ({list}). Yalnızca 'Enable Reading' izinli anahtar bağlayın.");
            }

            return new ExchangePermissionCheck(Verified: true, IsReadOnlySafe: true, WarningMessage: null);
        }
        catch (JsonException)
        {
            return new ExchangePermissionCheck(false, false, "Binance yetki yanıtı çözümlenemedi.");
        }
    }

    internal static IReadOnlyList<ExchangeAssetBalance> ParseAccountBalancesJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("balances", out var balancesEl)
                || balancesEl.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<ExchangeAssetBalance>();
            foreach (var item in balancesEl.EnumerateArray())
            {
                var asset = item.TryGetProperty("asset", out var assetEl) ? assetEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(asset))
                {
                    continue;
                }

                var free = TryParseDecimal(item, "free");
                var locked = TryParseDecimal(item, "locked");
                if (free + locked > 0m)
                {
                    list.Add(new ExchangeAssetBalance(asset.Trim().ToUpperInvariant(), free, locked));
                }
            }

            return list
                .OrderByDescending(b => b.Total)
                .ThenBy(b => b.Asset, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static string ComputeHmacSha256Hex(string secret, string payload)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        var hash = HMACSHA256.HashData(keyBytes, payloadBytes);
        return Convert.ToHexStringLower(hash);
    }

    private static HttpRequestMessage CreateSignedRequest(string url, string apiKey)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("BorsaTahmin/1.0");
        request.Headers.TryAddWithoutValidation("X-MBX-APIKEY", apiKey);
        return request;
    }

    private static void CheckFlag(JsonElement root, string propertyName, string label, List<string> unsafeFlags)
    {
        if (root.TryGetProperty(propertyName, out var el) && el.ValueKind == JsonValueKind.True)
        {
            unsafeFlags.Add(label);
        }
    }

    private static decimal TryParseDecimal(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var el))
        {
            return 0m;
        }

        return el.ValueKind switch
        {
            JsonValueKind.Number => el.TryGetDecimal(out var num) ? num : 0m,
            JsonValueKind.String => decimal.TryParse(el.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var s)
                ? s
                : 0m,
            _ => 0m,
        };
    }

    private static string? TryExtractErrorMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("msg", out var msgEl)
                && msgEl.ValueKind == JsonValueKind.String)
            {
                return msgEl.GetString();
            }
        }
        catch (JsonException)
        {
            // Ham yanıt döndürülmez; üst katman HTTP durum kodunu kullanır.
        }

        return null;
    }
}
