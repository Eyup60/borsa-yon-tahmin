using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Persistence;

public sealed class SqliteWealthRepository(
    IDbContextFactory<BorsaDbContext> dbFactory,
    IOptions<AppOptions> options) : IWealthRepository
{
    private static readonly (string Symbol, string Name, AssetClass Class, string Currency, string Source)[] SeedAssets =
    [
        // 1. Geleneksel ve Likit Varlıklar
        ("TRY", "Türk Lirası (Nakit / Vadesiz)", AssetClass.Cash, "TRY", "MANUAL"),
        ("MEVDUAT_TL", "TL Vadeli Mevduat", AssetClass.TermDeposit, "TRY", "MANUAL"),
        ("KKM_TL", "Kur Korumalı Mevduat (KKM)", AssetClass.TermDeposit, "TRY", "MANUAL"),
        ("USD", "ABD Doları", AssetClass.Forex, "USD", "TCMB"),
        ("EUR", "Euro", AssetClass.Forex, "EUR", "TCMB"),
        ("GBP", "İngiliz Sterlini", AssetClass.Forex, "GBP", "TCMB"),
        ("CHF", "İsviçre Frangı", AssetClass.Forex, "CHF", "TCMB"),

        // 2. Sermaye Piyasası ve Yatırım Araçları — BIST (varsayılan hisseler)
        ("THYAO", "Türk Hava Yolları", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("ASELS", "Aselsan", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("GARAN", "Garanti BBVA", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("AKBNK", "Akbank", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("BIMAS", "BİM Birleşik Mağazalar", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("TUPRS", "Tüpraş", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("KCHOL", "Koç Holding", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("EREGL", "Ereğli Demir Çelik", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("SAHOL", "Sabancı Holding", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("SISE", "Şişecam", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("FROTO", "Ford Otosan", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("TCELL", "Turkcell", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("YKBNK", "Yapı Kredi", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("ISCTR", "İş Bankası C", AssetClass.EquityTr, "TRY", "YAHOO"),
        ("PGSUS", "Pegasus", AssetClass.EquityTr, "TRY", "YAHOO"),

        // ABD Hisseleri & ETF'ler
        ("AAPL", "Apple Inc.", AssetClass.EquityUs, "USD", "YAHOO"),
        ("MSFT", "Microsoft Corp.", AssetClass.EquityUs, "USD", "YAHOO"),
        ("NVDA", "NVIDIA Corp.", AssetClass.EquityUs, "USD", "YAHOO"),
        ("AMZN", "Amazon.com Inc.", AssetClass.EquityUs, "USD", "YAHOO"),
        ("GOOGL", "Alphabet Inc.", AssetClass.EquityUs, "USD", "YAHOO"),
        ("TSLA", "Tesla Inc.", AssetClass.EquityUs, "USD", "YAHOO"),
        ("SPY", "SPDR S&P 500 ETF", AssetClass.Etf, "USD", "YAHOO"),
        ("QQQ", "Invesco QQQ Trust (Nasdaq-100)", AssetClass.Etf, "USD", "YAHOO"),
        ("VOO", "Vanguard S&P 500 ETF", AssetClass.Etf, "USD", "YAHOO"),

        // Yatırım Fonları (TEFAS), Tahvil/Bono/Sukuk, VİOP
        ("AFT", "Ak Portföy Yeni Teknolojiler Fonu", AssetClass.FundTefas, "TRY", "TEFAS"),
        ("YAY", "Yapı Kredi Yabancı Teknoloji Fonu", AssetClass.FundTefas, "TRY", "TEFAS"),
        ("MAC", "Marmara Capital Hisse Senedi Fonu", AssetClass.FundTefas, "TRY", "TEFAS"),
        ("PPN", "Para Piyasası Fonu (TEFAS)", AssetClass.FundTefas, "TRY", "TEFAS"),
        ("DIBS_TL", "Devlet İç Borçlanma Senedi (DİBS)", AssetClass.BondSukuk, "TRY", "MANUAL"),
        ("EUROBOND_USD", "Hazine Eurobond (USD)", AssetClass.BondSukuk, "USD", "MANUAL"),
        ("SUKUK_TL", "Kira Sertifikası (Sukuk)", AssetClass.BondSukuk, "TRY", "MANUAL"),
        ("VIOP_XU030", "VİOP BIST 30 Vadeli Sözleşme", AssetClass.DerivativeViop, "TRY", "MANUAL"),

        // 3. Emtia ve Değerli Madenler
        ("XAU_GR", "Gram Altın (Has Altın)", AssetClass.Gold, "TRY", "YAHOO"),
        ("XAU_CEYREK", "Çeyrek Altın", AssetClass.Gold, "TRY", "YAHOO"),
        ("XAU_TAM", "Tam Altın", AssetClass.Gold, "TRY", "YAHOO"),
        ("ALTIN.S1", "Darphane Altın Sertifikası", AssetClass.Gold, "TRY", "YAHOO"),
        ("XAG_GR", "Gram Gümüş", AssetClass.Commodity, "TRY", "YAHOO"),
        ("XPT", "Platin (Ons)", AssetClass.Commodity, "USD", "YAHOO"),
        ("XPD", "Paladyum (Ons)", AssetClass.Commodity, "USD", "YAHOO"),
        ("BRENT", "Ham Petrol (WTI / Brent Varil)", AssetClass.Commodity, "USD", "YAHOO"),

        // 4. Uzun Vadeli Birikim ve Alternatif Varlıklar
        ("BES_STANDART", "BES Katılımcı + Devlet Katkısı Fonu", AssetClass.BesOks, "TRY", "TEFAS"),
        ("BTC", "Bitcoin", AssetClass.Crypto, "TRY", "BTCTURK"),
        ("ETH", "Ethereum", AssetClass.Crypto, "TRY", "BTCTURK"),
        ("USDT", "Tether USDt", AssetClass.Crypto, "TRY", "BTCTURK"),
        ("USDC", "USD Coin", AssetClass.Crypto, "TRY", "BTCTURK"),
        ("SOL", "Solana", AssetClass.Crypto, "TRY", "BTCTURK"),
        ("AVAX", "Avalanche", AssetClass.Crypto, "TRY", "BTCTURK"),
        ("XRP", "Ripple XRP", AssetClass.Crypto, "TRY", "BTCTURK"),
        ("STARTUP_PAY", "Paya Dayalı Kitle Fonlaması", AssetClass.Crowdfunding, "TRY", "MANUAL"),
    ];

    public async Task<WealthPortfolio> EnsureDefaultPortfolioAsync(string userEmail, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var existing = await db.WealthPortfolios
            .OrderBy(p => p.CreatedAtUtc)
            .FirstOrDefaultAsync(p => p.UserEmail == email, ct);
        if (existing is not null)
        {
            return existing;
        }

        var portfolio = new WealthPortfolio
        {
            Id = Guid.NewGuid(),
            UserEmail = email,
            Name = "Ana Portföy",
            PortfolioType = WealthPortfolioType.Investment,
            IsIncludedInNetWorth = true,
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.WealthPortfolios.Add(portfolio);
        await db.SaveChangesAsync(ct);
        return portfolio;
    }

    public async Task<IReadOnlyList<WealthPortfolio>> GetPortfoliosAsync(string userEmail, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.WealthPortfolios
            .AsNoTracking()
            .Where(p => p.UserEmail == email)
            .OrderBy(p => p.CreatedAtUtc)
            .ToListAsync(ct);
    }

    public async Task<WealthPortfolio> CreatePortfolioAsync(
        string userEmail,
        string name,
        WealthPortfolioType portfolioType,
        bool includeInNetWorth = true,
        CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Portföy adı boş olamaz.", nameof(name));
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var portfolio = new WealthPortfolio
        {
            Id = Guid.NewGuid(),
            UserEmail = email,
            Name = name.Trim(),
            PortfolioType = portfolioType,
            IsIncludedInNetWorth = includeInNetWorth,
            CreatedAtUtc = DateTime.UtcNow,
        };
        db.WealthPortfolios.Add(portfolio);
        await db.SaveChangesAsync(ct);
        return portfolio;
    }

    public async Task EnsureSeedCatalogAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existingSymbols = await db.WealthAssets
            .AsNoTracking()
            .Select(a => a.Symbol)
            .ToHashSetAsync(StringComparer.OrdinalIgnoreCase);

        var toAdd = new List<WealthAsset>();
        foreach (var (symbol, name, assetClass, currency, source) in SeedAssets)
        {
            if (existingSymbols.Add(symbol))
            {
                toAdd.Add(new WealthAsset
                {
                    Id = Guid.NewGuid(),
                    Symbol = symbol,
                    Name = name,
                    AssetClass = assetClass,
                    Currency = currency,
                    DataSource = source,
                    IsCustom = false,
                });
            }
        }

        foreach (var stock in options.Value.Stocks.Where(s => !s.IsIndex && !string.IsNullOrWhiteSpace(s.Symbol)))
        {
            var sym = stock.Symbol.Trim().ToUpperInvariant();
            if (existingSymbols.Add(sym))
            {
                toAdd.Add(new WealthAsset
                {
                    Id = Guid.NewGuid(),
                    Symbol = sym,
                    Name = string.IsNullOrWhiteSpace(stock.Name) ? sym : stock.Name,
                    AssetClass = AssetClass.EquityTr,
                    Currency = "TRY",
                    DataSource = "YAHOO",
                    IsCustom = false,
                });
            }
        }

        if (toAdd.Count > 0)
        {
            db.WealthAssets.AddRange(toAdd);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<IReadOnlyList<WealthAsset>> GetAssetsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.WealthAssets
            .AsNoTracking()
            .OrderBy(a => a.AssetClass)
            .ThenBy(a => a.Symbol)
            .ToListAsync(ct);
    }

    public async Task<WealthAsset> UpsertCustomAssetAsync(
        string symbol,
        string name,
        AssetClass assetClass,
        string currency,
        CancellationToken ct = default)
    {
        var normalizedSymbol = symbol.Trim().ToUpperInvariant();
        if (string.IsNullOrWhiteSpace(normalizedSymbol))
        {
            throw new ArgumentException("Varlık sembolü boş olamaz.", nameof(symbol));
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.WealthAssets.FirstOrDefaultAsync(a => a.Symbol == normalizedSymbol, ct);
        if (existing is not null)
        {
            existing.Name = string.IsNullOrWhiteSpace(name) ? normalizedSymbol : name.Trim();
            existing.AssetClass = assetClass;
            existing.Currency = string.IsNullOrWhiteSpace(currency) ? "TRY" : currency.Trim().ToUpperInvariant();
            await db.SaveChangesAsync(ct);
            return existing;
        }

        var created = new WealthAsset
        {
            Id = Guid.NewGuid(),
            Symbol = normalizedSymbol,
            Name = string.IsNullOrWhiteSpace(name) ? normalizedSymbol : name.Trim(),
            AssetClass = assetClass,
            Currency = string.IsNullOrWhiteSpace(currency) ? "TRY" : currency.Trim().ToUpperInvariant(),
            DataSource = "MANUAL",
            IsCustom = true,
        };
        db.WealthAssets.Add(created);
        await db.SaveChangesAsync(ct);
        return created;
    }

    public async Task<IReadOnlyList<WealthTransaction>> GetTransactionsAsync(string userEmail, Guid? portfolioId = null, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var portfolioIds = await db.WealthPortfolios
            .AsNoTracking()
            .Where(p => p.UserEmail == email && (!portfolioId.HasValue || p.Id == portfolioId.Value))
            .Select(p => p.Id)
            .ToListAsync(ct);

        if (portfolioIds.Count == 0)
        {
            return [];
        }

        return await db.WealthTransactions
            .AsNoTracking()
            .Where(t => portfolioIds.Contains(t.PortfolioId))
            .OrderByDescending(t => t.ExecutedAtUtc)
            .ToListAsync(ct);
    }

    public async Task<WealthTransaction> AddTransactionAsync(WealthTransaction transaction, CancellationToken ct = default)
    {
        if (transaction.Id == Guid.Empty)
        {
            transaction.Id = Guid.NewGuid();
        }

        if (transaction.ExecutedAtUtc == default)
        {
            transaction.ExecutedAtUtc = DateTime.UtcNow;
        }

        if (transaction.FxRateToTry <= 0m)
        {
            transaction.FxRateToTry = 1m;
        }

        transaction.TransactionCurrency = string.IsNullOrWhiteSpace(transaction.TransactionCurrency)
            ? "TRY"
            : transaction.TransactionCurrency.Trim().ToUpperInvariant();

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.WealthTransactions.Add(transaction);
        await db.SaveChangesAsync(ct);
        return transaction;
    }

    public async Task DeleteTransactionAsync(Guid transactionId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entity = await db.WealthTransactions.FindAsync([transactionId], ct);
        if (entity is not null)
        {
            db.WealthTransactions.Remove(entity);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task ClearTransactionsAsync(string userEmail, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var portfolioIds = await db.WealthPortfolios
            .AsNoTracking()
            .Where(p => p.UserEmail == email)
            .Select(p => p.Id)
            .ToListAsync(ct);

        if (portfolioIds.Count == 0)
        {
            return;
        }

        var rows = await db.WealthTransactions
            .Where(t => portfolioIds.Contains(t.PortfolioId))
            .ToListAsync(ct);
        if (rows.Count > 0)
        {
            db.WealthTransactions.RemoveRange(rows);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task<IReadOnlyList<WealthLiability>> GetLiabilitiesAsync(string userEmail, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var items = await db.WealthLiabilities
            .AsNoTracking()
            .Where(l => l.UserEmail == email)
            .ToListAsync(ct);

        return items
            .OrderBy(l => l.NextPaymentDate)
            .ThenByDescending(l => l.PrincipalAmount)
            .ToList();
    }

    public async Task<WealthLiability> AddLiabilityAsync(WealthLiability liability, CancellationToken ct = default)
    {
        if (liability.Id == Guid.Empty)
        {
            liability.Id = Guid.NewGuid();
        }

        liability.UserEmail = NormalizeEmail(liability.UserEmail);
        liability.Currency = string.IsNullOrWhiteSpace(liability.Currency) ? "TRY" : liability.Currency.Trim().ToUpperInvariant();
        if (liability.CreatedAtUtc == default)
        {
            liability.CreatedAtUtc = DateTime.UtcNow;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        db.WealthLiabilities.Add(liability);
        await db.SaveChangesAsync(ct);
        return liability;
    }

    public async Task<bool> PayLiabilityInstallmentAsync(Guid liabilityId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var liability = await db.WealthLiabilities.FindAsync([liabilityId], ct);
        if (liability is null || liability.PrincipalAmount <= 0m)
        {
            return false;
        }

        if (liability.RemainingInstallments > 0)
        {
            liability.RemainingInstallments--;
        }

        var paid = Math.Min(liability.PrincipalAmount, Math.Max(0m, liability.MonthlyPayment));
        liability.PrincipalAmount = Math.Max(0m, Math.Round(liability.PrincipalAmount - paid, 2));
        if (liability.PrincipalAmount <= 0m)
        {
            liability.RemainingInstallments = 0;
        }
        liability.NextPaymentDate = liability.NextPaymentDate.AddMonths(1);
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task DeleteUserDataAsync(string userEmail, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var portfolioIds = await db.WealthPortfolios
            .AsNoTracking()
            .Where(p => p.UserEmail == email)
            .Select(p => p.Id)
            .ToListAsync(ct);

        if (portfolioIds.Count > 0)
        {
            var txs = await db.WealthTransactions.Where(t => portfolioIds.Contains(t.PortfolioId)).ToListAsync(ct);
            if (txs.Count > 0)
            {
                db.WealthTransactions.RemoveRange(txs);
            }

            var portfolios = await db.WealthPortfolios.Where(p => p.UserEmail == email).ToListAsync(ct);
            if (portfolios.Count > 0)
            {
                db.WealthPortfolios.RemoveRange(portfolios);
            }
        }

        var liabilities = await db.WealthLiabilities.Where(l => l.UserEmail == email).ToListAsync(ct);
        if (liabilities.Count > 0)
        {
            db.WealthLiabilities.RemoveRange(liabilities);
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task DeleteLiabilityAsync(Guid liabilityId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entity = await db.WealthLiabilities.FindAsync([liabilityId], ct);
        if (entity is not null)
        {
            db.WealthLiabilities.Remove(entity);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task UpsertFxRatesAsync(IEnumerable<FxRate> rates, CancellationToken ct = default)
    {
        var list = rates.ToList();
        if (list.Count == 0)
        {
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var item in list)
        {
            var baseCurr = item.BaseCurrency.Trim().ToUpperInvariant();
            var targetCurr = item.TargetCurrency.Trim().ToUpperInvariant();
            var existing = await db.FxRates.FindAsync([baseCurr, targetCurr], ct);
            if (existing is null)
            {
                db.FxRates.Add(new FxRate
                {
                    BaseCurrency = baseCurr,
                    TargetCurrency = targetCurr,
                    Rate = item.Rate,
                    RateDate = item.RateDate,
                    Source = item.Source,
                    UpdatedAtUtc = item.UpdatedAtUtc == default ? DateTime.UtcNow : item.UpdatedAtUtc,
                });
            }
            else
            {
                existing.Rate = item.Rate;
                existing.RateDate = item.RateDate;
                existing.Source = item.Source;
                existing.UpdatedAtUtc = item.UpdatedAtUtc == default ? DateTime.UtcNow : item.UpdatedAtUtc;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<FxRate>> GetFxRatesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.FxRates
            .AsNoTracking()
            .OrderBy(r => r.BaseCurrency)
            .ToListAsync(ct);
    }

    public async Task UpsertAssetQuotesAsync(IEnumerable<AssetQuote> quotes, CancellationToken ct = default)
    {
        var list = quotes.ToList();
        if (list.Count == 0)
        {
            return;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        foreach (var item in list)
        {
            var symbol = item.Symbol.Trim().ToUpperInvariant();
            var existing = await db.AssetQuotes.FindAsync([symbol], ct);
            if (existing is null)
            {
                db.AssetQuotes.Add(new AssetQuote
                {
                    Symbol = symbol,
                    AssetClass = item.AssetClass,
                    Currency = item.Currency.Trim().ToUpperInvariant(),
                    Price = item.Price,
                    PriceTry = item.PriceTry,
                    ChangePercent = item.ChangePercent,
                    Source = item.Source,
                    UpdatedAtUtc = item.UpdatedAtUtc == default ? DateTime.UtcNow : item.UpdatedAtUtc,
                });
            }
            else
            {
                existing.AssetClass = item.AssetClass;
                existing.Currency = item.Currency.Trim().ToUpperInvariant();
                existing.Price = item.Price;
                existing.PriceTry = item.PriceTry;
                existing.ChangePercent = item.ChangePercent;
                existing.Source = item.Source;
                existing.UpdatedAtUtc = item.UpdatedAtUtc == default ? DateTime.UtcNow : item.UpdatedAtUtc;
            }
        }

        await db.SaveChangesAsync(ct);
    }

    public async Task<IReadOnlyList<AssetQuote>> GetAssetQuotesAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.AssetQuotes
            .AsNoTracking()
            .OrderBy(q => q.Symbol)
            .ToListAsync(ct);
    }

    private static string NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? "guest@local" : email.Trim().ToLowerInvariant();
}
