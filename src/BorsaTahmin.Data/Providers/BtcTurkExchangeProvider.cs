using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// BtcTurk kullanıcı API anahtarını yalnızca HTTP başlıkları (<c>X-PCK</c>, <c>X-Stamp</c>, <c>X-Signature</c>)
/// ve yerel Base64-çözülmüş HMAC-SHA256 imza ile doğrular; hiçbir gizli anahtar URL'de gönderilmez.
/// </summary>
public sealed class BtcTurkExchangeProvider(
    HttpClient httpClient,
    ILogger<BtcTurkExchangeProvider> logger) : IUserCryptoExchangeProvider
{
    private const string BalancesEndpoint = "https://api.btcturk.com/api/v1/users/balances";

    public string ExchangeName => "BtcTurk";

    public string Description =>
        "X-PCK, X-Stamp ve yerel HMAC-SHA256 imza (X-Signature) başlıklarıyla canlı salt okunur BtcTurk bakiyeleri çekilir.";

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
            return new ExchangeBalanceResult(false, "BtcTurk API anahtarı (Public Key) en az 8 karakter olmalıdır.", []);
        }

        if (string.IsNullOrWhiteSpace(secret))
        {
            return new ExchangeBalanceResult(false, "BtcTurk API Secret (Private Key) boş olamaz.", []);
        }

        byte[] secretBytes;
        try
        {
            secretBytes = Convert.FromBase64String(secret);
        }
        catch (FormatException)
        {
            return new ExchangeBalanceResult(false, "BtcTurk API Secret geçerli bir Base64 dizgesi olmalıdır.", []);
        }

        try
        {
            var stamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
            var signature = ComputeSignatureBase64(secretBytes, key, stamp);

            using var request = new HttpRequestMessage(HttpMethod.Get, BalancesEndpoint);
            request.Headers.UserAgent.ParseAdd("BorsaTahmin/1.0");
            request.Headers.TryAddWithoutValidation("X-PCK", key);
            request.Headers.TryAddWithoutValidation("X-Stamp", stamp);
            request.Headers.TryAddWithoutValidation("X-Signature", signature);

            using var response = await httpClient.SendAsync(request, ct);
            var body = await response.Content.ReadAsStringAsync(ct);

            if (!response.IsSuccessStatusCode)
            {
                var err = TryExtractErrorMessage(body) ?? $"HTTP {(int)response.StatusCode}";
                var masked = CryptoExchangeProviderRegistry.MaskSecrets(err, key, secret);
                return new ExchangeBalanceResult(
                    false,
                    $"BtcTurk bakiye sorgusu başarısız: {masked}",
                    []);
            }

            var balances = ParseBalancesJson(body);
            var permissionNote = new ExchangePermissionCheck(
                Verified: false,
                IsReadOnlySafe: true,
                WarningMessage: "BtcTurk API izin bayraklarını otomatik bildirmez; anahtarınızda yalnızca okuma yetkisinin açık olduğundan emin olun.");

            return new ExchangeBalanceResult(
                true,
                $"BtcTurk bağlantısı başarılı. {balances.Count} sıfır olmayan varlık bulundu.",
                balances,
                permissionNote);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning("BtcTurk salt okunur bakiye isteği başarısız: {ErrorType}", ex.GetType().Name);
            return new ExchangeBalanceResult(
                false,
                CryptoExchangeProviderRegistry.MaskSecrets("BtcTurk servisine ulaşılamadı.", key, secret),
                []);
        }
    }

    internal static string ComputeSignatureBase64(byte[] decodedSecret, string apiKey, string unixMillisStamp)
    {
        var payloadBytes = Encoding.UTF8.GetBytes($"{apiKey}{unixMillisStamp}");
        var hash = HMACSHA256.HashData(decodedSecret, payloadBytes);
        return Convert.ToBase64String(hash);
    }

    internal static IReadOnlyList<ExchangeAssetBalance> ParseBalancesJson(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (!doc.RootElement.TryGetProperty("data", out var dataEl)
                || dataEl.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<ExchangeAssetBalance>();
            foreach (var item in dataEl.EnumerateArray())
            {
                var asset = item.TryGetProperty("asset", out var assetEl) ? assetEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(asset))
                {
                    continue;
                }

                var free = TryParseDecimal(item, "free");
                var locked = TryParseDecimal(item, "locked");
                var totalBalance = TryParseDecimal(item, "balance");

                if (free + locked <= 0m && totalBalance > 0m)
                {
                    free = totalBalance;
                }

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
                && doc.RootElement.TryGetProperty("message", out var msgEl)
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
