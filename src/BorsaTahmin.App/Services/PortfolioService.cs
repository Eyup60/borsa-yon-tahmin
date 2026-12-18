using System.Text.Json;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.Services;

public enum TradeType
{
    Buy,
    Sell,
    Deposit,
}

public sealed record PortfolioPosition(string Symbol, int Quantity, decimal AverageCost);

public sealed record PortfolioTransaction(
    Guid Id,
    DateTime TimestampUtc,
    TradeType Type,
    string? Symbol,
    int Quantity,
    decimal UnitPrice,
    decimal TotalAmount,
    decimal? RealizedPnl);

public sealed record UserPortfolioSnapshot(
    string Email,
    decimal InitialCash,
    decimal CashBalance,
    IReadOnlyList<PortfolioPosition> Positions,
    IReadOnlyList<PortfolioTransaction> Transactions);

public sealed record TradeResult(bool Success, string? ErrorMessage = null, UserPortfolioSnapshot? Snapshot = null);

public interface IPortfolioService
{
    UserPortfolioSnapshot GetPortfolio(string email);

    Task<TradeResult> BuyAsync(string email, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default);

    Task<TradeResult> SellAsync(string email, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default);

    Task<TradeResult> DepositCashAsync(string email, decimal amount, CancellationToken ct = default);

    Task<TradeResult> ResetAsync(string email, CancellationToken ct = default);

    Task DeletePortfolioAsync(string email, CancellationToken ct = default);
}

/// <summary>
/// Giriş yapan kullanıcılar için yerel simülasyon portföyü, alım–satım ve nakit işlemlerini yönetir.
/// Veriler kullanıcı veri klasöründeki portfolios.json dosyasında saklanır.
/// </summary>
public sealed class LocalPortfolioService(IOptions<AppOptions> options, ILogger<LocalPortfolioService> logger) : IPortfolioService
{
    public const decimal DefaultInitialCash = 100_000m;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Lock _gate = new();

    private string PortfoliosFilePath => Path.Combine(options.Value.ResolveUserDataDirectory(), "portfolios.json");

    public UserPortfolioSnapshot GetPortfolio(string email)
    {
        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return new UserPortfolioSnapshot("", DefaultInitialCash, DefaultInitialCash, [], []);
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var found = portfolios.FirstOrDefault(p => string.Equals(p.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                return found is null ? CreateEmptySnapshot(normalizedEmail) : ToSnapshot(found);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Portföy bilgileri okunamadı: {Email}", normalizedEmail);
                return CreateEmptySnapshot(normalizedEmail);
            }
        }
    }

    public Task<TradeResult> BuyAsync(string email, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new TradeResult(false, "Aktif kullanıcı oturumu bulunamadı."));
        }

        var normalizedSymbol = NormalizeSymbol(symbol);
        if (string.IsNullOrWhiteSpace(normalizedSymbol))
        {
            return Task.FromResult(new TradeResult(false, "Geçerli bir hisse sembolü seçin."));
        }

        if (quantity <= 0)
        {
            return Task.FromResult(new TradeResult(false, "Alım adedi 0'dan büyük bir tam sayı olmalıdır."));
        }

        if (unitPrice <= 0)
        {
            return Task.FromResult(new TradeResult(false, "Birim fiyat 0'dan büyük olmalıdır."));
        }

        var totalCost = Math.Round(quantity * unitPrice, 2);

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);

                if (totalCost > record.CashBalance)
                {
                    return Task.FromResult(new TradeResult(false, "Yetersiz nakit bakiye."));
                }

                record.CashBalance = Math.Round(record.CashBalance - totalCost, 2);

                var position = record.Positions.FirstOrDefault(p =>
                    string.Equals(p.Symbol, normalizedSymbol, StringComparison.OrdinalIgnoreCase));
                if (position is null)
                {
                    record.Positions.Add(new StoredPosition
                    {
                        Symbol = normalizedSymbol,
                        Quantity = quantity,
                        AverageCost = Math.Round(unitPrice, 4),
                    });
                }
                else
                {
                    var totalQty = position.Quantity + quantity;
                    var weightedCost = ((position.Quantity * position.AverageCost) + (quantity * unitPrice)) / totalQty;
                    position.Quantity = totalQty;
                    position.AverageCost = Math.Round(weightedCost, 4);
                }

                record.Transactions.Add(new StoredTransaction
                {
                    Id = Guid.NewGuid(),
                    TimestampUtc = DateTime.UtcNow,
                    Type = TradeType.Buy,
                    Symbol = normalizedSymbol,
                    Quantity = quantity,
                    UnitPrice = Math.Round(unitPrice, 4),
                    TotalAmount = totalCost,
                    RealizedPnl = null,
                });

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Alım işlemi kaydedilirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Alım işlemi kaydedilemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> SellAsync(string email, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new TradeResult(false, "Aktif kullanıcı oturumu bulunamadı."));
        }

        var normalizedSymbol = NormalizeSymbol(symbol);
        if (string.IsNullOrWhiteSpace(normalizedSymbol))
        {
            return Task.FromResult(new TradeResult(false, "Geçerli bir hisse sembolü seçin."));
        }

        if (quantity <= 0)
        {
            return Task.FromResult(new TradeResult(false, "Satım adedi 0'dan büyük bir tam sayı olmalıdır."));
        }

        if (unitPrice <= 0)
        {
            return Task.FromResult(new TradeResult(false, "Birim fiyat 0'dan büyük olmalıdır."));
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);

                var position = record.Positions.FirstOrDefault(p =>
                    string.Equals(p.Symbol, normalizedSymbol, StringComparison.OrdinalIgnoreCase));
                if (position is null || position.Quantity < quantity)
                {
                    return Task.FromResult(new TradeResult(false, "Satmak için yeterli hisse adediniz yok."));
                }

                var totalProceeds = Math.Round(quantity * unitPrice, 2);
                var realizedPnl = Math.Round((unitPrice - position.AverageCost) * quantity, 2);

                record.CashBalance = Math.Round(record.CashBalance + totalProceeds, 2);
                position.Quantity -= quantity;
                if (position.Quantity <= 0)
                {
                    record.Positions.Remove(position);
                }

                record.Transactions.Add(new StoredTransaction
                {
                    Id = Guid.NewGuid(),
                    TimestampUtc = DateTime.UtcNow,
                    Type = TradeType.Sell,
                    Symbol = normalizedSymbol,
                    Quantity = quantity,
                    UnitPrice = Math.Round(unitPrice, 4),
                    TotalAmount = totalProceeds,
                    RealizedPnl = realizedPnl,
                });

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Satım işlemi kaydedilirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Satım işlemi kaydedilemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> DepositCashAsync(string email, decimal amount, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new TradeResult(false, "Aktif kullanıcı oturumu bulunamadı."));
        }

        var rounded = Math.Round(amount, 2);
        if (rounded <= 0)
        {
            return Task.FromResult(new TradeResult(false, "Eklenecek nakit tutarı 0'dan büyük olmalıdır."));
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);

                record.InitialCash = Math.Round(record.InitialCash + rounded, 2);
                record.CashBalance = Math.Round(record.CashBalance + rounded, 2);
                record.Transactions.Add(new StoredTransaction
                {
                    Id = Guid.NewGuid(),
                    TimestampUtc = DateTime.UtcNow,
                    Type = TradeType.Deposit,
                    Symbol = null,
                    Quantity = 0,
                    UnitPrice = 0,
                    TotalAmount = rounded,
                    RealizedPnl = null,
                });

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Nakit ekleme işlemi kaydedilirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Nakit eklenemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> ResetAsync(string email, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new TradeResult(false, "Aktif kullanıcı oturumu bulunamadı."));
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);
                record.InitialCash = DefaultInitialCash;
                record.CashBalance = DefaultInitialCash;
                record.Positions.Clear();
                record.Transactions.Clear();

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Portföy sıfırlanırken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Portföy sıfırlanamadı. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task DeletePortfolioAsync(string email, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var removed = portfolios.RemoveAll(p => string.Equals(p.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (removed > 0)
                {
                    SaveAllLocked(portfolios);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Portföy silinemedi: {Email}", normalizedEmail);
            }
        }

        return Task.CompletedTask;
    }

    private static bool TryNormalizeEmail(string? email, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        normalized = email.Trim().ToLowerInvariant();
        return true;
    }

    private static string NormalizeSymbol(string? symbol) =>
        string.IsNullOrWhiteSpace(symbol) ? string.Empty : symbol.Trim().ToUpperInvariant();

    private static UserPortfolioSnapshot CreateEmptySnapshot(string email) =>
        new(email, DefaultInitialCash, DefaultInitialCash, [], []);

    private static UserPortfolioSnapshot ToSnapshot(StoredPortfolio record) =>
        new(
            record.Email,
            record.InitialCash,
            record.CashBalance,
            record.Positions
                .OrderBy(p => p.Symbol, StringComparer.OrdinalIgnoreCase)
                .Select(p => new PortfolioPosition(p.Symbol, p.Quantity, p.AverageCost))
                .ToList(),
            record.Transactions
                .OrderByDescending(t => t.TimestampUtc)
                .Select(t => new PortfolioTransaction(
                    t.Id,
                    t.TimestampUtc,
                    t.Type,
                    t.Symbol,
                    t.Quantity,
                    t.UnitPrice,
                    t.TotalAmount,
                    t.RealizedPnl))
                .ToList());

    private static StoredPortfolio GetOrCreateLocked(List<StoredPortfolio> portfolios, string normalizedEmail)
    {
        var existing = portfolios.FirstOrDefault(p => string.Equals(p.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }

        var created = new StoredPortfolio
        {
            Email = normalizedEmail,
            InitialCash = DefaultInitialCash,
            CashBalance = DefaultInitialCash,
        };
        portfolios.Add(created);
        return created;
    }

    private List<StoredPortfolio> LoadAllLocked()
    {
        if (!File.Exists(PortfoliosFilePath))
        {
            return [];
        }

        var json = File.ReadAllText(PortfoliosFilePath);
        return string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<StoredPortfolio>>(json, JsonOptions) ?? [];
    }

    private void SaveAllLocked(List<StoredPortfolio> portfolios)
    {
        var dir = Path.GetDirectoryName(PortfoliosFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(PortfoliosFilePath, JsonSerializer.Serialize(portfolios, JsonOptions));
    }

    private sealed class StoredPortfolio
    {
        public required string Email { get; set; }

        public decimal InitialCash { get; set; } = DefaultInitialCash;

        public decimal CashBalance { get; set; } = DefaultInitialCash;

        public List<StoredPosition> Positions { get; set; } = [];

        public List<StoredTransaction> Transactions { get; set; } = [];
    }

    private sealed class StoredPosition
    {
        public required string Symbol { get; set; }

        public int Quantity { get; set; }

        public decimal AverageCost { get; set; }
    }

    private sealed class StoredTransaction
    {
        public Guid Id { get; set; }

        public DateTime TimestampUtc { get; set; }

        public TradeType Type { get; set; }

        public string? Symbol { get; set; }

        public int Quantity { get; set; }

        public decimal UnitPrice { get; set; }

        public decimal TotalAmount { get; set; }

        public decimal? RealizedPnl { get; set; }
    }
}
