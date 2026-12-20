using BorsaTahmin.Core.Wealth;

namespace BorsaTahmin.Data.Providers;

/// <summary>Sistem API anahtarı bağlantı testi sonucu.</summary>
public sealed record ApiKeyTestResult(bool Ok, string Message);

/// <summary>Harici bir sistem API sağlayıcısından çekilen kur ve fiyat kayıtları.</summary>
public sealed record ExternalMarketFetchResult(
    IReadOnlyList<FxRate> FxRates,
    IReadOnlyList<AssetQuote> Quotes,
    string? ErrorMessage);

/// <summary>
/// Strategy deseni: Her sistem API anahtarı sağlayıcısı aynı arayüzü uygular;
/// yeni bir API eklemek için yalnızca bu sözleşmeyi uygulayıp DI'a kaydetmek yeterlidir.
/// </summary>
public interface ISystemApiKeyProvider
{
    string ProviderKey { get; }
    string DisplaySourceName { get; }
    bool SupportsLiveQuotes { get; }
    bool ProvidesFxRates { get; }
    int Priority { get; }

    Task<ApiKeyTestResult> TestConnectionAsync(string apiKey, string? apiSecret = null, CancellationToken ct = default);

    Task<ExternalMarketFetchResult> FetchMarketDataAsync(string apiKey, decimal currentUsdTry, CancellationToken ct = default);
}

/// <summary>Kayıtlı tüm <see cref="ISystemApiKeyProvider"/> örneklerini yöneten kayıt defteri.</summary>
public sealed class SystemApiProviderRegistry
{
    private readonly Dictionary<string, ISystemApiKeyProvider> _byKey;

    public SystemApiProviderRegistry(IEnumerable<ISystemApiKeyProvider> providers)
    {
        All = providers
            .OrderBy(p => p.Priority)
            .ThenBy(p => p.ProviderKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

        _byKey = new Dictionary<string, ISystemApiKeyProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in All)
        {
            _byKey[provider.ProviderKey] = provider;
        }
    }

    public IReadOnlyList<ISystemApiKeyProvider> All { get; }

    public ISystemApiKeyProvider? Find(string? providerKey) =>
        !string.IsNullOrWhiteSpace(providerKey) && _byKey.TryGetValue(providerKey.Trim(), out var found)
            ? found
            : null;

    internal static string MaskSecret(string message, string secret) =>
        string.IsNullOrWhiteSpace(secret) ? message : message.Replace(secret, "***", StringComparison.Ordinal);
}
