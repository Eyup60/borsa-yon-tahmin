namespace BorsaTahmin.Core.Wealth;

public sealed record MultiAssetSyncReport(
    int UpdatedFxCount,
    int UpdatedQuoteCount,
    IReadOnlyList<string> ActiveSources,
    IReadOnlyList<string> Warnings);

public sealed record DecryptedApiConnection(
    Guid Id,
    string ProviderName,
    ApiConnectionScope Scope,
    string MaskedKey,
    string ApiKey,
    string? ApiSecret,
    bool IsReadOnlyConfirmed,
    DateTime UpdatedAtUtc);

public interface IWealthRepository
{
    Task<WealthPortfolio> EnsureDefaultPortfolioAsync(string userEmail, CancellationToken ct = default);

    Task<IReadOnlyList<WealthPortfolio>> GetPortfoliosAsync(string userEmail, CancellationToken ct = default);

    Task<WealthPortfolio> CreatePortfolioAsync(
        string userEmail,
        string name,
        WealthPortfolioType portfolioType,
        bool includeInNetWorth = true,
        CancellationToken ct = default);

    Task EnsureSeedCatalogAsync(CancellationToken ct = default);

    Task<IReadOnlyList<WealthAsset>> GetAssetsAsync(CancellationToken ct = default);

    Task<WealthAsset> UpsertCustomAssetAsync(
        string symbol,
        string name,
        AssetClass assetClass,
        string currency,
        CancellationToken ct = default);

    Task<IReadOnlyList<WealthTransaction>> GetTransactionsAsync(string userEmail, Guid? portfolioId = null, CancellationToken ct = default);

    Task<WealthTransaction> AddTransactionAsync(WealthTransaction transaction, CancellationToken ct = default);

    Task DeleteTransactionAsync(Guid transactionId, CancellationToken ct = default);

    Task ClearTransactionsAsync(string userEmail, CancellationToken ct = default);

    Task<IReadOnlyList<WealthLiability>> GetLiabilitiesAsync(string userEmail, CancellationToken ct = default);

    Task<WealthLiability> AddLiabilityAsync(WealthLiability liability, CancellationToken ct = default);

    Task<bool> PayLiabilityInstallmentAsync(Guid liabilityId, CancellationToken ct = default);

    Task DeleteLiabilityAsync(Guid liabilityId, CancellationToken ct = default);

    Task DeleteUserDataAsync(string userEmail, CancellationToken ct = default) => Task.CompletedTask;

    Task UpsertFxRatesAsync(IEnumerable<FxRate> rates, CancellationToken ct = default);

    Task<IReadOnlyList<FxRate>> GetFxRatesAsync(CancellationToken ct = default);

    Task UpsertAssetQuotesAsync(IEnumerable<AssetQuote> quotes, CancellationToken ct = default);

    Task<IReadOnlyList<AssetQuote>> GetAssetQuotesAsync(CancellationToken ct = default);
}

public interface IMultiAssetQuoteService
{
    Task<MultiAssetSyncReport> SyncQuotesAndFxAsync(CancellationToken ct = default);
}

public interface ISecureApiConnectionStore
{
    Task<IReadOnlyList<ApiConnection>> GetConnectionsAsync(string userEmail, CancellationToken ct = default);

    Task<ApiConnection> SaveConnectionAsync(
        string userEmail,
        string providerName,
        ApiConnectionScope scope,
        string apiKey,
        string? apiSecret,
        bool isReadOnlyConfirmed,
        CancellationToken ct = default);

    Task<DecryptedApiConnection?> DecryptConnectionAsync(string userEmail, Guid connectionId, CancellationToken ct = default);

    Task<string?> ResolveSystemApiKeyAsync(string envVarOrProviderName, string userEmail = "system", CancellationToken ct = default);

    Task DeleteConnectionAsync(string userEmail, Guid connectionId, CancellationToken ct = default);

    Task DeleteUserConnectionsAsync(string userEmail, CancellationToken ct = default) => Task.CompletedTask;
}
