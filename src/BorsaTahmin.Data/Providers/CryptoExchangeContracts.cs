namespace BorsaTahmin.Data.Providers;

/// <summary>Kullanıcının kripto borsasındaki salt okunur tek bir varlık bakiyesi.</summary>
public sealed record ExchangeAssetBalance(string Asset, decimal Free, decimal Locked)
{
    public decimal Total => Free + Locked;
}

/// <summary>Borsa API anahtarının salt okunur (Read-Only) güvenlik izin kontrolü sonucu.</summary>
public sealed record ExchangePermissionCheck(bool Verified, bool IsReadOnlySafe, string? WarningMessage);

/// <summary>Kullanıcı kripto borsa bağlantısı testi ve salt okunur bakiye sorgu sonucu.</summary>
public sealed record ExchangeBalanceResult(
    bool Ok,
    string Message,
    IReadOnlyList<ExchangeAssetBalance> Balances,
    ExchangePermissionCheck? Permissions = null);

/// <summary>
/// Strategy deseni: Her kullanıcı kripto borsa sağlayıcısı (Binance, BtcTurk, Paribu, Coinbase)
/// aynı salt okunur sözleşmeyi uygular; yeni bir borsa eklemek için bu arayüzü uygulayıp DI'a kaydetmek yeterlidir.
/// </summary>
public interface IUserCryptoExchangeProvider
{
    string ExchangeName { get; }
    string Description { get; }
    bool RequiresSecret { get; }
    bool SupportsLiveBalances { get; }

    Task<ExchangeBalanceResult> FetchReadOnlyBalancesAsync(
        string apiKey,
        string? apiSecret,
        CancellationToken ct = default);
}

/// <summary>Kayıtlı tüm <see cref="IUserCryptoExchangeProvider"/> sağlayıcılarını yöneten kayıt defteri.</summary>
public sealed class CryptoExchangeProviderRegistry
{
    private readonly Dictionary<string, IUserCryptoExchangeProvider> _byName;

    public CryptoExchangeProviderRegistry(IEnumerable<IUserCryptoExchangeProvider> providers)
    {
        All = providers.ToList();
        _byName = new Dictionary<string, IUserCryptoExchangeProvider>(StringComparer.OrdinalIgnoreCase);
        foreach (var provider in All)
        {
            _byName[provider.ExchangeName] = provider;
        }
    }

    public IReadOnlyList<IUserCryptoExchangeProvider> All { get; }

    public IUserCryptoExchangeProvider? Find(string? exchangeName) =>
        !string.IsNullOrWhiteSpace(exchangeName) && _byName.TryGetValue(exchangeName.Trim(), out var found)
            ? found
            : null;

    internal static string MaskSecrets(string message, params string?[] secrets)
    {
        if (string.IsNullOrEmpty(message))
        {
            return message;
        }

        var result = message;
        foreach (var secret in secrets)
        {
            if (!string.IsNullOrWhiteSpace(secret))
            {
                result = result.Replace(secret.Trim(), "***", StringComparison.Ordinal);
            }
        }

        return result;
    }
}
