using System.Globalization;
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

public sealed record PaymentCardInput(
    string CardHolderName,
    string CardNumber,
    string ExpiryText,
    string Cvv,
    string? Nickname = null);

public sealed record SavedPaymentCard(
    Guid Id,
    string Nickname,
    string CardHolderName,
    string Brand,
    string Last4,
    string MaskedNumber,
    int ExpiryMonth,
    int ExpiryYear,
    DateTime CreatedAtUtc)
{
    public string ExpiryText => $"{ExpiryMonth:00}/{ExpiryYear % 100:00}";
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
    decimal? RealizedPnl,
    string? PaymentMethod = null);

public sealed record UserPortfolioSnapshot(
    string Email,
    decimal InitialCash,
    decimal CashBalance,
    IReadOnlyList<PortfolioPosition> Positions,
    IReadOnlyList<PortfolioTransaction> Transactions,
    IReadOnlyList<SavedPaymentCard>? SavedCards = null)
{
    public IReadOnlyList<SavedPaymentCard> Cards => SavedCards ?? [];
}

public sealed record TradeResult(bool Success, string? ErrorMessage = null, UserPortfolioSnapshot? Snapshot = null);

public sealed record CardAuthorizationResult(
    bool Success,
    string? PaymentLabel = null,
    string? ErrorMessage = null,
    UserPortfolioSnapshot? Snapshot = null);

public interface IPortfolioService
{
    UserPortfolioSnapshot GetPortfolio(string email);

    Task<CardAuthorizationResult> AuthorizeSavedCardAsync(string email, Guid cardId, CancellationToken ct = default);

    Task<CardAuthorizationResult> AuthorizeNewCardAsync(string email, PaymentCardInput card, bool saveCard, CancellationToken ct = default);

    Task<TradeResult> BuyAsync(string email, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default);

    Task<TradeResult> BuyWithSavedCardAsync(string email, Guid cardId, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default);

    Task<TradeResult> BuyWithNewCardAsync(string email, PaymentCardInput card, bool saveCard, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default);

    Task<TradeResult> SellAsync(string email, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default);

    Task<TradeResult> DepositCashAsync(string email, decimal amount, CancellationToken ct = default);

    Task<TradeResult> DepositWithSavedCardAsync(string email, Guid cardId, decimal amount, CancellationToken ct = default);

    Task<TradeResult> DepositWithNewCardAsync(string email, PaymentCardInput card, decimal amount, bool saveCard, CancellationToken ct = default);

    Task<TradeResult> SaveCardAsync(string email, PaymentCardInput card, CancellationToken ct = default);

    Task<TradeResult> DeleteCardAsync(string email, Guid cardId, CancellationToken ct = default);

    Task<TradeResult> ResetAsync(string email, CancellationToken ct = default);

    Task DeletePortfolioAsync(string email, CancellationToken ct = default);
}

/// <summary>
/// Giriş yapan kullanıcılar için yerel simülasyon portföyü, kart yönetimi ve alım–satım işlemlerini yürütür.
/// Güvenlik gereği diskteki portfolios.json dosyasına asla tam kart numarası veya CVV yazılmaz; yalnızca maskelenmiş son 4 hane saklanır.
/// </summary>
public sealed class LocalPortfolioService(IOptions<AppOptions> options, ILogger<LocalPortfolioService> logger) : IPortfolioService
{
    public const decimal DefaultInitialCash = 0m;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Lock _gate = new();

    private string PortfoliosFilePath => Path.Combine(options.Value.ResolveUserDataDirectory(), "portfolios.json");

    public UserPortfolioSnapshot GetPortfolio(string email)
    {
        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return new UserPortfolioSnapshot("", DefaultInitialCash, DefaultInitialCash, [], [], []);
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

    public Task<CardAuthorizationResult> AuthorizeSavedCardAsync(string email, Guid cardId, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new CardAuthorizationResult(false, ErrorMessage: "Aktif kullanıcı oturumu bulunamadı."));
        }

        if (cardId == Guid.Empty)
        {
            return Task.FromResult(new CardAuthorizationResult(false, ErrorMessage: "Lütfen kayıtlı bir kart seçin."));
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);
                var card = record.SavedCards.FirstOrDefault(c => c.Id == cardId);
                if (card is null)
                {
                    return Task.FromResult(new CardAuthorizationResult(false, ErrorMessage: "Seçilen kayıtlı kart bulunamadı."));
                }

                if (IsCardExpired(card.ExpiryMonth, card.ExpiryYear))
                {
                    return Task.FromResult(new CardAuthorizationResult(false, ErrorMessage: "Seçilen kartın son kullanma tarihi dolmuş."));
                }

                return Task.FromResult(new CardAuthorizationResult(
                    true,
                    PaymentLabel: $"{card.Brand} •••• {card.Last4}",
                    Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Kayıtlı kart doğrulanırken dosya hatası oluştu");
                return Task.FromResult(new CardAuthorizationResult(false, ErrorMessage: "Kart bilgisi okunamadı. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<CardAuthorizationResult> AuthorizeNewCardAsync(string email, PaymentCardInput card, bool saveCard, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new CardAuthorizationResult(false, ErrorMessage: "Aktif kullanıcı oturumu bulunamadı."));
        }

        if (!TryValidateCard(card, out var validatedCard, out var cardError))
        {
            return Task.FromResult(new CardAuthorizationResult(false, ErrorMessage: cardError));
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);

                if (saveCard)
                {
                    UpsertSavedCardLocked(record, validatedCard);
                    SaveAllLocked(portfolios);
                }

                return Task.FromResult(new CardAuthorizationResult(
                    true,
                    PaymentLabel: $"{validatedCard.Brand} •••• {validatedCard.Last4}",
                    Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Yeni kart doğrulanırken dosya hatası oluştu");
                return Task.FromResult(new CardAuthorizationResult(false, ErrorMessage: "Kart işlemi tamamlanamadı. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> BuyAsync(string email, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!ValidateOrderInputs(email, symbol, quantity, unitPrice, isBuy: true, out var normalizedEmail, out var normalizedSymbol, out var validationError))
        {
            return Task.FromResult(new TradeResult(false, validationError));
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
                    return Task.FromResult(new TradeResult(
                        false,
                        "Yetersiz nakit bakiye. Kartla bakiye yükleyebilir veya kartla doğrudan alım yapabilirsiniz."));
                }

                record.CashBalance = Math.Round(record.CashBalance - totalCost, 2);
                ApplyBuyPositionAndTransactionLocked(record, normalizedSymbol, quantity, unitPrice, totalCost, "Nakit Bakiye");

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

    public Task<TradeResult> BuyWithSavedCardAsync(string email, Guid cardId, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!ValidateOrderInputs(email, symbol, quantity, unitPrice, isBuy: true, out var normalizedEmail, out var normalizedSymbol, out var validationError))
        {
            return Task.FromResult(new TradeResult(false, validationError));
        }

        if (cardId == Guid.Empty)
        {
            return Task.FromResult(new TradeResult(false, "Lütfen geçerli bir kayıtlı kart seçin."));
        }

        var totalCost = Math.Round(quantity * unitPrice, 2);

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);
                var card = record.SavedCards.FirstOrDefault(c => c.Id == cardId);
                if (card is null)
                {
                    return Task.FromResult(new TradeResult(false, "Seçilen kayıtlı kart bulunamadı."));
                }

                if (IsCardExpired(card.ExpiryMonth, card.ExpiryYear))
                {
                    return Task.FromResult(new TradeResult(false, "Seçilen kartın son kullanma tarihi dolmuş."));
                }

                record.InitialCash = Math.Round(record.InitialCash + totalCost, 2);
                ApplyBuyPositionAndTransactionLocked(record, normalizedSymbol, quantity, unitPrice, totalCost, $"{card.Brand} •••• {card.Last4}");

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Kartlı alım işlemi kaydedilirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Kartlı alım işlemi kaydedilemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> BuyWithNewCardAsync(string email, PaymentCardInput card, bool saveCard, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!ValidateOrderInputs(email, symbol, quantity, unitPrice, isBuy: true, out var normalizedEmail, out var normalizedSymbol, out var validationError))
        {
            return Task.FromResult(new TradeResult(false, validationError));
        }

        if (!TryValidateCard(card, out var validatedCard, out var cardError))
        {
            return Task.FromResult(new TradeResult(false, cardError));
        }

        var totalCost = Math.Round(quantity * unitPrice, 2);

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);

                if (saveCard)
                {
                    UpsertSavedCardLocked(record, validatedCard);
                }

                record.InitialCash = Math.Round(record.InitialCash + totalCost, 2);
                ApplyBuyPositionAndTransactionLocked(record, normalizedSymbol, quantity, unitPrice, totalCost, $"{validatedCard.Brand} •••• {validatedCard.Last4}");

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Yeni kart ile alım işlemi kaydedilirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Kartlı alım işlemi kaydedilemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> SellAsync(string email, string symbol, int quantity, decimal unitPrice, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!ValidateOrderInputs(email, symbol, quantity, unitPrice, isBuy: false, out var normalizedEmail, out var normalizedSymbol, out var validationError))
        {
            return Task.FromResult(new TradeResult(false, validationError));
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
                    PaymentMethod = "Nakit Bakiye",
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

                ApplyDepositLocked(record, rounded, "Sanal Transfer");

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

    public Task<TradeResult> DepositWithSavedCardAsync(string email, Guid cardId, decimal amount, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new TradeResult(false, "Aktif kullanıcı oturumu bulunamadı."));
        }

        if (cardId == Guid.Empty)
        {
            return Task.FromResult(new TradeResult(false, "Lütfen geçerli bir kayıtlı kart seçin."));
        }

        var rounded = Math.Round(amount, 2);
        if (rounded <= 0)
        {
            return Task.FromResult(new TradeResult(false, "Yüklenecek tutar 0'dan büyük olmalıdır."));
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);
                var card = record.SavedCards.FirstOrDefault(c => c.Id == cardId);
                if (card is null)
                {
                    return Task.FromResult(new TradeResult(false, "Seçilen kayıtlı kart bulunamadı."));
                }

                if (IsCardExpired(card.ExpiryMonth, card.ExpiryYear))
                {
                    return Task.FromResult(new TradeResult(false, "Seçilen kartın son kullanma tarihi dolmuş."));
                }

                ApplyDepositLocked(record, rounded, $"{card.Brand} •••• {card.Last4}");

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Kayıtlı kart ile bakiye yüklenirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Bakiye yüklenemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> DepositWithNewCardAsync(string email, PaymentCardInput card, decimal amount, bool saveCard, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new TradeResult(false, "Aktif kullanıcı oturumu bulunamadı."));
        }

        var rounded = Math.Round(amount, 2);
        if (rounded <= 0)
        {
            return Task.FromResult(new TradeResult(false, "Yüklenecek tutar 0'dan büyük olmalıdır."));
        }

        if (!TryValidateCard(card, out var validatedCard, out var cardError))
        {
            return Task.FromResult(new TradeResult(false, cardError));
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);

                if (saveCard)
                {
                    UpsertSavedCardLocked(record, validatedCard);
                }

                ApplyDepositLocked(record, rounded, $"{validatedCard.Brand} •••• {validatedCard.Last4}");

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Yeni kart ile bakiye yüklenirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Bakiye yüklenemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> SaveCardAsync(string email, PaymentCardInput card, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new TradeResult(false, "Aktif kullanıcı oturumu bulunamadı."));
        }

        if (!TryValidateCard(card, out var validatedCard, out var cardError))
        {
            return Task.FromResult(new TradeResult(false, cardError));
        }

        lock (_gate)
        {
            try
            {
                var portfolios = LoadAllLocked();
                var record = GetOrCreateLocked(portfolios, normalizedEmail);
                UpsertSavedCardLocked(record, validatedCard);

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Kart kaydedilirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Kart kaydedilemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<TradeResult> DeleteCardAsync(string email, Guid cardId, CancellationToken ct = default)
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
                var removed = record.SavedCards.RemoveAll(c => c.Id == cardId);
                if (removed == 0)
                {
                    return Task.FromResult(new TradeResult(false, "Silinecek kart bulunamadı."));
                }

                SaveAllLocked(portfolios);
                return Task.FromResult(new TradeResult(true, Snapshot: ToSnapshot(record)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Kart silinirken dosya hatası oluştu");
                return Task.FromResult(new TradeResult(false, "Kart silinemedi. Lütfen tekrar deneyin."));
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

    private static bool ValidateOrderInputs(
        string email,
        string symbol,
        int quantity,
        decimal unitPrice,
        bool isBuy,
        out string normalizedEmail,
        out string normalizedSymbol,
        out string error)
    {
        normalizedSymbol = NormalizeSymbol(symbol);
        error = string.Empty;

        if (!TryNormalizeEmail(email, out normalizedEmail))
        {
            error = "Aktif kullanıcı oturumu bulunamadı.";
            return false;
        }

        if (string.IsNullOrWhiteSpace(normalizedSymbol))
        {
            error = "Geçerli bir hisse sembolü seçin.";
            return false;
        }

        if (quantity <= 0)
        {
            error = isBuy
                ? "Alım adedi 0'dan büyük bir tam sayı olmalıdır."
                : "Satım adedi 0'dan büyük bir tam sayı olmalıdır.";
            return false;
        }

        if (unitPrice <= 0)
        {
            error = "Birim fiyat 0'dan büyük olmalıdır.";
            return false;
        }

        return true;
    }

    private static void ApplyBuyPositionAndTransactionLocked(
        StoredPortfolio record,
        string normalizedSymbol,
        int quantity,
        decimal unitPrice,
        decimal totalCost,
        string paymentMethod)
    {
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
            PaymentMethod = paymentMethod,
        });
    }

    private static void ApplyDepositLocked(StoredPortfolio record, decimal amount, string paymentMethod)
    {
        record.InitialCash = Math.Round(record.InitialCash + amount, 2);
        record.CashBalance = Math.Round(record.CashBalance + amount, 2);
        record.Transactions.Add(new StoredTransaction
        {
            Id = Guid.NewGuid(),
            TimestampUtc = DateTime.UtcNow,
            Type = TradeType.Deposit,
            Symbol = null,
            Quantity = 0,
            UnitPrice = 0,
            TotalAmount = amount,
            RealizedPnl = null,
            PaymentMethod = paymentMethod,
        });
    }

    private static void UpsertSavedCardLocked(StoredPortfolio record, ValidatedCard card)
    {
        var existing = record.SavedCards.FirstOrDefault(c =>
            string.Equals(c.Brand, card.Brand, StringComparison.OrdinalIgnoreCase)
            && string.Equals(c.Last4, card.Last4, StringComparison.Ordinal)
            && c.ExpiryMonth == card.ExpiryMonth
            && c.ExpiryYear == card.ExpiryYear);

        if (existing is not null)
        {
            existing.CardHolderName = card.CardHolderName;
            existing.Nickname = card.Nickname;
            return;
        }

        record.SavedCards.Add(new StoredPaymentCard
        {
            Id = Guid.NewGuid(),
            Nickname = card.Nickname,
            CardHolderName = card.CardHolderName,
            Brand = card.Brand,
            Last4 = card.Last4,
            MaskedNumber = card.MaskedNumber,
            ExpiryMonth = card.ExpiryMonth,
            ExpiryYear = card.ExpiryYear,
            CreatedAtUtc = DateTime.UtcNow,
        });
    }

    internal static bool TryValidateCard(PaymentCardInput input, out ValidatedCard validated, out string error)
    {
        validated = default!;
        error = string.Empty;

        var holder = input.CardHolderName?.Trim() ?? string.Empty;
        if (holder.Length < 3)
        {
            error = "Kart üzerindeki ad soyad en az 3 karakter olmalıdır.";
            return false;
        }

        var rawNumber = input.CardNumber?.Trim() ?? string.Empty;
        var digits = new List<char>(16);
        foreach (var ch in rawNumber)
        {
            if (ch is ' ' or '-')
            {
                continue;
            }

            if (ch is < '0' or > '9')
            {
                error = "Kart numarası yalnızca 16 rakamdan oluşmalıdır.";
                return false;
            }

            digits.Add(ch);
        }

        if (digits.Count != 16)
        {
            error = "Kart numarası 16 haneli olmalıdır.";
            return false;
        }

        var cleanNumber = new string(digits.ToArray());

        if (!TryParseExpiry(input.ExpiryText, out var month, out var year))
        {
            error = "Son kullanma tarihini AA/YY formatında girin (ör. 08/29).";
            return false;
        }

        if (IsCardExpired(month, year))
        {
            error = "Kartın son kullanma tarihi geçmiş görünüyor.";
            return false;
        }

        var rawCvv = input.Cvv?.Trim() ?? string.Empty;
        if (rawCvv.Length is < 3 or > 4 || rawCvv.Any(ch => ch is < '0' or > '9'))
        {
            error = "Güvenlik kodu (CVV) 3 veya 4 haneli rakam olmalıdır.";
            return false;
        }

        var brand = DetectCardBrand(cleanNumber);
        var last4 = cleanNumber[^4..];
        var masked = $"{cleanNumber[..4]} •••• •••• {last4}";
        var nickname = string.IsNullOrWhiteSpace(input.Nickname)
            ? $"{brand} •••• {last4}"
            : input.Nickname.Trim();

        validated = new ValidatedCard(holder, brand, last4, masked, month, year, nickname);
        return true;
    }

    private static bool TryParseExpiry(string? text, out int month, out int year)
    {
        month = 0;
        year = 0;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var cleaned = text.Trim().Replace(" ", "");
        if (cleaned.Length == 4 && cleaned.All(c => c is >= '0' and <= '9'))
        {
            cleaned = $"{cleaned[..2]}/{cleaned[2..]}";
        }

        var parts = cleaned.Split(['/', '-', '.'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2)
        {
            return false;
        }

        if (!int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out month) || month is < 1 or > 12)
        {
            return false;
        }

        if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedYear))
        {
            return false;
        }

        year = parts[1].Length == 2 ? 2000 + parsedYear : parsedYear;
        return year is >= 2000 and <= 2100;
    }

    private static bool IsCardExpired(int month, int year)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        return year < today.Year || (year == today.Year && month < today.Month);
    }

    private static string DetectCardBrand(string digits)
    {
        if (digits.StartsWith('4'))
        {
            return "Visa";
        }

        if (digits.StartsWith("9792", StringComparison.Ordinal) || digits.StartsWith("65", StringComparison.Ordinal))
        {
            return "Troy";
        }

        if (int.TryParse(digits[..2], NumberStyles.None, CultureInfo.InvariantCulture, out var p2) && p2 is >= 51 and <= 55)
        {
            return "Mastercard";
        }

        if (int.TryParse(digits[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var p4) && p4 is >= 2221 and <= 2720)
        {
            return "Mastercard";
        }

        return "Banka Kartı";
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
        new(email, DefaultInitialCash, DefaultInitialCash, [], [], []);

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
                    t.RealizedPnl,
                    t.PaymentMethod))
                .ToList(),
            record.SavedCards
                .OrderByDescending(c => c.CreatedAtUtc)
                .Select(c => new SavedPaymentCard(
                    c.Id,
                    c.Nickname,
                    c.CardHolderName,
                    c.Brand,
                    c.Last4,
                    c.MaskedNumber,
                    c.ExpiryMonth,
                    c.ExpiryYear,
                    c.CreatedAtUtc))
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

    internal sealed record ValidatedCard(
        string CardHolderName,
        string Brand,
        string Last4,
        string MaskedNumber,
        int ExpiryMonth,
        int ExpiryYear,
        string Nickname);

    private sealed class StoredPortfolio
    {
        public required string Email { get; set; }

        public decimal InitialCash { get; set; } = DefaultInitialCash;

        public decimal CashBalance { get; set; } = DefaultInitialCash;

        public List<StoredPosition> Positions { get; set; } = [];

        public List<StoredTransaction> Transactions { get; set; } = [];

        public List<StoredPaymentCard> SavedCards { get; set; } = [];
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

        public string? PaymentMethod { get; set; }
    }

    private sealed class StoredPaymentCard
    {
        public Guid Id { get; set; }

        public required string Nickname { get; set; }

        public required string CardHolderName { get; set; }

        public required string Brand { get; set; }

        public required string Last4 { get; set; }

        public required string MaskedNumber { get; set; }

        public int ExpiryMonth { get; set; }

        public int ExpiryYear { get; set; }

        public DateTime CreatedAtUtc { get; set; }
    }
}
