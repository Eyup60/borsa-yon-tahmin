namespace BorsaTahmin.Core.Wealth;

/// <summary>Kullanıcının tüm varlıklarını 4 ana grupta toplayan üst kategori.</summary>
public enum AssetCategoryGroup
{
    GelenekselVeLikit = 0,
    SermayePiyasasi = 1,
    EmtiaVeDegerliMadenler = 2,
    UzunVadeliVeAlternatif = 3,
}

/// <summary>Desteklenen 14 finansal varlık sınıfı.</summary>
public enum AssetClass
{
    Cash = 0,
    TermDeposit = 1,
    Forex = 2,
    EquityTr = 3,
    EquityUs = 4,
    FundTefas = 5,
    Etf = 6,
    BondSukuk = 7,
    DerivativeViop = 8,
    Gold = 9,
    Commodity = 10,
    BesOks = 11,
    Crypto = 12,
    Crowdfunding = 13,
}

public enum WealthPortfolioType
{
    Investment = 0,
    Cash = 1,
    Retirement = 2,
    Debt = 3,
}

public enum WealthTransactionType
{
    Buy = 0,
    Sell = 1,
    Deposit = 2,
    Withdraw = 3,
    Dividend = 4,
    Interest = 5,
    Fee = 6,
    Split = 7,
}

public enum ApiConnectionScope
{
    SystemProvider = 0,
    UserExchangeReadOnly = 1,
}

public sealed class WealthPortfolio
{
    public Guid Id { get; set; }
    public string UserEmail { get; set; } = "";
    public string Name { get; set; } = "";
    public WealthPortfolioType PortfolioType { get; set; } = WealthPortfolioType.Investment;
    public bool IsIncludedInNetWorth { get; set; } = true;
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class WealthAsset
{
    public Guid Id { get; set; }
    public string Symbol { get; set; } = "";
    public string Name { get; set; } = "";
    public AssetClass AssetClass { get; set; }
    public string Currency { get; set; } = "TRY";
    public string DataSource { get; set; } = "MANUAL";
    public bool IsCustom { get; set; }
}

/// <summary>
/// Çoklu varlık işlem defteri (append-only). Her işlem gerçekleştiği para birimi ve işlem anındaki kur kilidiyle (FxRateToTry) saklanır.
/// </summary>
public sealed class WealthTransaction
{
    public Guid Id { get; set; }
    public Guid PortfolioId { get; set; }
    public Guid AssetId { get; set; }
    public WealthTransactionType TransactionType { get; set; }
    public decimal Quantity { get; set; }
    public decimal UnitPrice { get; set; }
    public decimal FeeAmount { get; set; }
    public string TransactionCurrency { get; set; } = "TRY";
    public decimal FxRateToTry { get; set; } = 1m;
    public DateTime ExecutedAtUtc { get; set; }
    public string? Notes { get; set; }

    // Vadeli mevduat / KKM / BES ek alanları
    public decimal? AnnualInterestRate { get; set; }
    public int? MaturityDays { get; set; }
    public decimal? WithholdingTaxRate { get; set; }
    public decimal? StateContributionRate { get; set; }
}

public sealed class AssetQuote
{
    public string Symbol { get; set; } = "";
    public AssetClass AssetClass { get; set; }
    public string Currency { get; set; } = "TRY";
    public decimal Price { get; set; }
    public decimal PriceTry { get; set; }
    public double ChangePercent { get; set; }
    public string Source { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class FxRate
{
    public string BaseCurrency { get; set; } = "USD";
    public string TargetCurrency { get; set; } = "TRY";
    public decimal Rate { get; set; }
    public DateOnly RateDate { get; set; }
    public string Source { get; set; } = "";
    public DateTime UpdatedAtUtc { get; set; }
}

public sealed class WealthLiability
{
    public Guid Id { get; set; }
    public string UserEmail { get; set; } = "";
    public Guid PortfolioId { get; set; }
    public string Title { get; set; } = "";
    public string Currency { get; set; } = "TRY";
    public decimal PrincipalAmount { get; set; }
    public decimal InterestRate { get; set; }
    public int RemainingInstallments { get; set; }
    public decimal MonthlyPayment { get; set; }
    public DateOnly NextPaymentDate { get; set; }
    public DateTime CreatedAtUtc { get; set; }
}

public sealed class ApiConnection
{
    public Guid Id { get; set; }
    public string UserEmail { get; set; } = "";
    public string ProviderName { get; set; } = "";
    public ApiConnectionScope Scope { get; set; }
    public string MaskedKey { get; set; } = "";
    public string EncryptedPayload { get; set; } = "";
    public bool IsReadOnlyConfirmed { get; set; }
    public DateTime UpdatedAtUtc { get; set; }
}

public static class WealthAssetMetadata
{
    public static AssetCategoryGroup GetGroup(AssetClass assetClass) => assetClass switch
    {
        AssetClass.Cash or AssetClass.TermDeposit or AssetClass.Forex => AssetCategoryGroup.GelenekselVeLikit,
        AssetClass.EquityTr or AssetClass.EquityUs or AssetClass.FundTefas or AssetClass.Etf or AssetClass.BondSukuk or AssetClass.DerivativeViop => AssetCategoryGroup.SermayePiyasasi,
        AssetClass.Gold or AssetClass.Commodity => AssetCategoryGroup.EmtiaVeDegerliMadenler,
        _ => AssetCategoryGroup.UzunVadeliVeAlternatif,
    };

    public static string GetGroupDisplayName(AssetCategoryGroup group) => group switch
    {
        AssetCategoryGroup.GelenekselVeLikit => "1. Geleneksel ve Likit Varlıklar",
        AssetCategoryGroup.SermayePiyasasi => "2. Sermaye Piyasası ve Yatırım",
        AssetCategoryGroup.EmtiaVeDegerliMadenler => "3. Emtia ve Değerli Madenler",
        AssetCategoryGroup.UzunVadeliVeAlternatif => "4. Uzun Vadeli ve Alternatif",
        _ => group.ToString(),
    };

    public static string GetAssetClassDisplayName(AssetClass assetClass) => assetClass switch
    {
        AssetClass.Cash => "Nakit / Vadesiz Hesap",
        AssetClass.TermDeposit => "Vadeli Mevduat / KKM",
        AssetClass.Forex => "Döviz (USD / EUR / GBP)",
        AssetClass.EquityTr => "BIST Hisse Senedi",
        AssetClass.EquityUs => "ABD / Yabancı Hisse",
        AssetClass.FundTefas => "Yatırım Fonu (TEFAS)",
        AssetClass.Etf => "Borsa Yatırım Fonu (ETF/BYF)",
        AssetClass.BondSukuk => "Tahvil / Bono / Sukuk",
        AssetClass.DerivativeViop => "VİOP / Türev / Varant",
        AssetClass.Gold => "Altın (Gram / Çeyrek / S1)",
        AssetClass.Commodity => "Diğer Değerli Maden / Emtia",
        AssetClass.BesOks => "BES / OKS",
        AssetClass.Crypto => "Kripto Para",
        AssetClass.Crowdfunding => "Kitle Fonlaması / Girişim",
        _ => assetClass.ToString(),
    };

    public static string GetDefaultCurrency(AssetClass assetClass) => assetClass switch
    {
        AssetClass.EquityUs or AssetClass.Etf or AssetClass.Forex or AssetClass.Commodity => "USD",
        _ => "TRY",
    };

    public static string GetTransactionTypeDisplayName(WealthTransactionType txType) => txType switch
    {
        WealthTransactionType.Buy => "ALIM",
        WealthTransactionType.Sell => "SATIM",
        WealthTransactionType.Deposit => "YATIRMA",
        WealthTransactionType.Withdraw => "ÇEKİM",
        WealthTransactionType.Dividend => "TEMETTÜ",
        WealthTransactionType.Interest => "FAİZ",
        WealthTransactionType.Fee => "KOMİSYON",
        WealthTransactionType.Split => "BÖLÜNME",
        _ => txType.ToString(),
    };
}
