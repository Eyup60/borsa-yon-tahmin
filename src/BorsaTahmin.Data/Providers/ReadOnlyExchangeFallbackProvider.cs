namespace BorsaTahmin.Data.Providers;

/// <summary>
/// Henüz canlı bakiye adaptörü bulunmayan borsalar (Paribu, Coinbase) için
/// anahtar biçimi doğrulaması yapan ve anahtarın yerel AES-256-GCM + OS anahtar zincirinde korunduğunu dürüstçe bildiren sağlayıcı.
/// </summary>
public sealed class ReadOnlyExchangeFallbackProvider(string exchangeName, string description)
    : IUserCryptoExchangeProvider
{
    public string ExchangeName { get; } = exchangeName;
    public string Description { get; } = description;
    public bool RequiresSecret => false;
    public bool SupportsLiveBalances => false;

    public Task<ExchangeBalanceResult> FetchReadOnlyBalancesAsync(
        string apiKey,
        string? apiSecret,
        CancellationToken ct = default)
    {
        var key = apiKey?.Trim() ?? "";
        if (key.Length < 8)
        {
            return Task.FromResult(new ExchangeBalanceResult(
                false,
                $"{ExchangeName} API anahtarı en az 8 karakter olmalıdır.",
                []));
        }

        return Task.FromResult(new ExchangeBalanceResult(
            true,
            $"{ExchangeName} anahtar biçimi geçerli; canlı bakiye çekimi bu sürümde desteklenmiyor. Anahtar AES-256-GCM + işletim sistemi kasasında şifreli saklanır.",
            []));
    }
}
