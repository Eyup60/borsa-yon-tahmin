using BorsaTahmin.Core.Wealth;

namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Kurumsal sözleşme veya mTLS sertifikası gerektiren sağlayıcılar (Matriks, Açık Bankacılık) için
/// anahtar biçimi doğrulaması yapan ve şifreli kasa durumunu raporlayan sağlayıcı.
/// </summary>
public sealed class InstitutionalApiKeyProvider(string providerKey, string displaySourceName)
    : ISystemApiKeyProvider
{
    public const string MatriksKeyEnvName = "MATRIKS_API_KEY";
    public const string OpenBankingClientIdEnvName = "OPEN_BANKING_CLIENT_ID";

    public string ProviderKey { get; } = providerKey;
    public string DisplaySourceName { get; } = displaySourceName;
    public bool SupportsLiveQuotes => false;
    public bool ProvidesFxRates => false;
    public int Priority => 0;

    public Task<ApiKeyTestResult> TestConnectionAsync(
        string apiKey,
        string? apiSecret = null,
        CancellationToken ct = default)
    {
        var trimmed = apiKey?.Trim() ?? "";
        if (trimmed.Length < 6)
        {
            return Task.FromResult(new ApiKeyTestResult(
                false,
                $"{DisplaySourceName} hatası: Anahtar en az 6 karakter olmalıdır."));
        }

        return Task.FromResult(new ApiKeyTestResult(
            true,
            $"{DisplaySourceName} anahtar biçimi doğrulandı; kurumsal/mTLS uç noktası bağlandığında canlı akışta kullanılmak üzere AES-256-GCM kasasında hazır."));
    }

    public Task<ExternalMarketFetchResult> FetchMarketDataAsync(
        string apiKey,
        decimal currentUsdTry,
        CancellationToken ct = default) =>
        Task.FromResult(new ExternalMarketFetchResult([], [], null));
}
