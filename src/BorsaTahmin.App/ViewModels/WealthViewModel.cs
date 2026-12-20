using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Providers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.ViewModels;

/// <summary>
/// Çoklu varlık, çoklu para birimi (TRY/USD/EUR), tarihsel kur kilidi, vadeli mevduat/BES, kredi/borç ve şifreli API bağlantıları ekranı.
/// Açılış yükünü sıfırda tutmak için yalnızca "Varlıklarım" sekmesi açıldığında tembel yüklenir.
/// </summary>
public sealed partial class WealthViewModel : ViewModelBase, IRecipient<DataRefreshedMessage>
{
    internal static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly AuthViewModel _auth;
    private readonly IPortfolioService _portfolioService;
    private readonly IWealthRepository _wealthRepo;
    private readonly IMultiAssetQuoteService _quoteService;
    private readonly ISecureApiConnectionStore _apiStore;
    private readonly SystemApiProviderRegistry? _apiProviderRegistry;
    private readonly CryptoExchangeProviderRegistry? _exchangeProviderRegistry;
    private readonly ILogger<WealthViewModel> _logger;

    private bool _loaded;
    private IReadOnlyList<WealthAsset> _allAssets = [];
    private Dictionary<Guid, WealthAsset> _assetMap = [];
    private List<ComputedWealthHolding> _allComputedHoldings = [];
    private List<WealthTransaction> _allLoadedTransactions = [];
    private List<PortfolioTransaction> _portfolioTransactions = [];
    private IReadOnlyDictionary<string, decimal> _fxToTry = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyDictionary<string, AssetQuote> _quotesBySymbol = new Dictionary<string, AssetQuote>(StringComparer.OrdinalIgnoreCase);

    public event Action? OpenBistOverviewRequested;

    public WealthViewModel(
        IMessenger messenger,
        AuthViewModel auth,
        IPortfolioService portfolioService,
        IWealthRepository wealthRepo,
        IMultiAssetQuoteService quoteService,
        ISecureApiConnectionStore apiStore,
        ILogger<WealthViewModel> logger,
        SystemApiProviderRegistry? apiProviderRegistry = null,
        CryptoExchangeProviderRegistry? exchangeProviderRegistry = null) : base(messenger)
    {
        _auth = auth;
        _portfolioService = portfolioService;
        _wealthRepo = wealthRepo;
        _quoteService = quoteService;
        _apiStore = apiStore;
        _apiProviderRegistry = apiProviderRegistry;
        _exchangeProviderRegistry = exchangeProviderRegistry;
        _logger = logger;

        AssetClassOptions = Enum.GetValues<AssetClass>()
            .Select(c => new WealthAssetClassChoice(c, WealthAssetMetadata.GetAssetClassDisplayName(c)))
            .ToList();
        _selectedAssetClassOption = AssetClassOptions.First(c => c.AssetClass == AssetClass.EquityTr);

        TransactionTypeOptions = Enum.GetValues<WealthTransactionType>()
            .Select(t => new WealthTxTypeChoice(t, WealthAssetMetadata.GetTransactionTypeDisplayName(t)))
            .ToList();
        _selectedTxTypeOption = TransactionTypeOptions[0];

        BaseCurrencies = ["TRY", "USD", "EUR"];
        LiabilityCurrencies = ["TRY", "USD", "EUR"];
        CustomAssetCurrencies = ["TRY", "USD", "EUR", "GBP"];
        SystemProviderNames =
        [
            "TCMB_EVDS_API_KEY",
            "MATRIKS_API_KEY",
            "TWELVE_DATA_API_KEY",
            "COINGECKO_API_KEY",
            "EXCHANGERATE_API_KEY",
            "OPEN_BANKING_CLIENT_ID",
        ];
        ExchangeNames = ["Binance", "BtcTurk", "Paribu", "Coinbase"];

        QuickFilters.Add(new WealthQuickFilterItem("All", "Tümü", null) { IsActive = true });
        QuickFilters.Add(new WealthQuickFilterItem("EquityTr", "BIST Hisse", AssetClass.EquityTr));
        QuickFilters.Add(new WealthQuickFilterItem("EquityUs", "ABD Hisse", AssetClass.EquityUs));
        QuickFilters.Add(new WealthQuickFilterItem("FundTefas", "TEFAS", AssetClass.FundTefas));
        QuickFilters.Add(new WealthQuickFilterItem("Forex", "Döviz", AssetClass.Forex));
        QuickFilters.Add(new WealthQuickFilterItem("Gold", "Altın", AssetClass.Gold));
        QuickFilters.Add(new WealthQuickFilterItem("Crypto", "Kripto", AssetClass.Crypto));
        QuickFilters.Add(new WealthQuickFilterItem("TermDeposit", "Mevduat/KKM", AssetClass.TermDeposit));
        QuickFilters.Add(new WealthQuickFilterItem("BesOks", "BES/OKS", AssetClass.BesOks));
        QuickFilters.Add(new WealthQuickFilterItem("Cash", "Nakit", AssetClass.Cash));

        _auth.PropertyChanged += OnAuthPropertyChanged;
    }

    public ObservableCollection<WealthQuickFilterItem> QuickFilters { get; } = [];

    public IReadOnlyList<string> BaseCurrencies { get; }
    public IReadOnlyList<string> LiabilityCurrencies { get; }
    public IReadOnlyList<string> CustomAssetCurrencies { get; }
    public IReadOnlyList<string> SystemProviderNames { get; }
    public IReadOnlyList<string> ExchangeNames { get; }
    public IReadOnlyList<WealthAssetClassChoice> AssetClassOptions { get; }
    public IReadOnlyList<WealthTxTypeChoice> TransactionTypeOptions { get; }

    public ObservableCollection<WealthPortfolioItem> Portfolios { get; } = [];
    public ObservableCollection<WealthAsset> FilteredAssets { get; } = [];
    public ObservableCollection<LiveTickerItemViewModel> LiveTickers { get; } = [];
    public ObservableCollection<CategorySummaryItemViewModel> CategorySummaries { get; } = [];
    public ObservableCollection<WealthHoldingItemViewModel> Holdings { get; } = [];
    public ObservableCollection<WealthHoldingItemViewModel> DepositAndBesHoldings { get; } = [];
    public ObservableCollection<WealthTransactionRowViewModel> Transactions { get; } = [];
    public ObservableCollection<WealthLiabilityItemViewModel> Liabilities { get; } = [];
    public ObservableCollection<ApiConnectionItemViewModel> ApiConnections { get; } = [];
    public ObservableCollection<ExchangeBalanceItemViewModel> ExchangeBalances { get; } = [];
    public ObservableCollection<SavedCardItemViewModel> SavedCards { get; } = [];

    [ObservableProperty]
    private WealthPortfolioItem? _selectedPortfolioFilter;

    [ObservableProperty]
    private string _newPortfolioName = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTryBase))]
    private string _selectedBaseCurrency = "TRY";

    public bool IsTryBase => string.Equals(SelectedBaseCurrency, "TRY", StringComparison.OrdinalIgnoreCase);

    // 4 KPI Kartı
    [ObservableProperty]
    private string _netWorthText = "0,00 TL";

    [ObservableProperty]
    private string _totalAssetsText = "0,00 TL";

    [ObservableProperty]
    private string _totalLiabilitiesText = "0,00 TL";

    [ObservableProperty]
    private string _totalPnlText = "0,00 TL (%0,00)";

    [ObservableProperty]
    private bool _isTotalPnlPositive;

    [ObservableProperty]
    private bool _isTotalPnlNegative;

    [ObservableProperty]
    private string _fxStatusSummary = "Kurlar: TCMB XML / Yahoo bekleniyor";

    // Alt sekmeler (0: Varlıklar & İşlemler, 1: Mevduat & BES, 2: Borç & Krediler, 3: Veri Kaynakları & API)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAssetsTab), nameof(IsDepositsBesTab), nameof(IsLiabilitiesTab), nameof(IsApiSourcesTab), nameof(ActiveSectionKey))]
    private int _activeTabIndex;

    public bool IsAssetsTab => ActiveTabIndex == 0;
    public bool IsDepositsBesTab => ActiveTabIndex == 1;
    public bool IsLiabilitiesTab => ActiveTabIndex == 2;
    public bool IsApiSourcesTab => ActiveTabIndex == 3;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveCategoryFilter), nameof(ActiveCategoryFilterTitle), nameof(IsBistFilterActive), nameof(HoldingsSectionTitle), nameof(EmptyHoldingsMessage), nameof(ActiveSectionKey))]
    private AssetClass? _selectedFilterAssetClass;

    public bool HasActiveCategoryFilter => SelectedFilterAssetClass.HasValue;

    public string ActiveCategoryFilterTitle => SelectedFilterAssetClass is { } cls
        ? WealthAssetMetadata.GetAssetClassDisplayName(cls)
        : "Tüm Varlıklar";

    public bool IsBistFilterActive => SelectedFilterAssetClass == AssetClass.EquityTr;

    public string HoldingsSectionTitle => SelectedFilterAssetClass is { } cls
        ? $"{WealthAssetMetadata.GetAssetClassDisplayName(cls)} Pozisyonları"
        : "Çoklu Varlık Pozisyonları (Orijinal Döviz + Tarihsel Kur Kilitli TL K/Z)";

    public string EmptyHoldingsMessage => SelectedFilterAssetClass is { } cls
        ? $"{WealthAssetMetadata.GetAssetClassDisplayName(cls)} kategorisinde henüz pozisyon yok. Sol panelden işlem ekleyebilir veya \"Tümünü Göster\" ile tüm varlıklarınıza dönebilirsiniz."
        : "Henüz varlık işlemi eklenmedi. Sol panelden BIST, ABD hissesi, döviz, altın, kripto, TEFAS veya mevduat/BES kaydı girebilirsiniz.";

    public string ActiveSectionKey => ActiveTabIndex switch
    {
        1 => "DepositsBesTab",
        2 => "Liabilities",
        3 => "ApiSources",
        _ => SelectedFilterAssetClass?.ToString() ?? "All",
    };

    // İşlem Ekleme Formu
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSelectedTermDeposit), nameof(IsSelectedBesOks))]
    private WealthAssetClassChoice _selectedAssetClassOption;

    public bool IsSelectedTermDeposit => SelectedAssetClassOption.AssetClass == AssetClass.TermDeposit;
    public bool IsSelectedBesOks => SelectedAssetClassOption.AssetClass == AssetClass.BesOks;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimatedTotalText))]
    private WealthAsset? _selectedAsset;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RequiresCardPayment), nameof(ShowSavedCardPicker), nameof(ShowCardNewFields), nameof(SubmitTransactionButtonText))]
    private WealthTxTypeChoice _selectedTxTypeOption;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimatedTotalText))]
    private string _txQuantityText = "1";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimatedTotalText))]
    private string _txUnitPriceText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimatedTotalText))]
    private string _txFeeText = "0";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimatedTotalText))]
    private string _txCurrencyText = "TRY";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EstimatedTotalText))]
    private string _txFxRateText = "1,00";

    [ObservableProperty]
    private string _txNotes = "";

    // Kartla varlık alımı / yatırma alanları (Portföy ile ortak SavedCards)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowSavedCardPicker), nameof(ShowCardNewFields))]
    private bool _hasSavedCards;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseSavedCard), nameof(ShowSavedCardPicker), nameof(ShowCardNewFields))]
    private bool _useNewCard = true;

    public bool UseSavedCard => !UseNewCard;

    public bool RequiresCardPayment => SelectedTxTypeOption.TxType is WealthTransactionType.Buy or WealthTransactionType.Deposit;

    public bool ShowSavedCardPicker => RequiresCardPayment && HasSavedCards;

    public bool ShowCardNewFields => RequiresCardPayment && (!HasSavedCards || UseNewCard);

    public string SubmitTransactionButtonText => SelectedTxTypeOption.TxType switch
    {
        WealthTransactionType.Buy => "Kart ile Varlık Al",
        WealthTransactionType.Deposit => "Kart ile Yatır",
        WealthTransactionType.Sell => "Varlık Sat",
        _ => "İşlemi Deftere Kaydet",
    };

    public string EstimatedTotalText
    {
        get
        {
            if (!TryParseDecimal(TxQuantityText, out var qty) || qty <= 0m
                || !TryParseDecimal(TxUnitPriceText, out var price) || price < 0m)
            {
                return "0,00 TL";
            }

            var fee = TryParseDecimal(TxFeeText, out var f) && f >= 0m ? f : 0m;
            var totalNative = Math.Round((qty * price) + fee, 2);
            var currency = string.IsNullOrWhiteSpace(TxCurrencyText)
                ? (SelectedAsset?.Currency ?? "TRY")
                : TxCurrencyText.Trim().ToUpperInvariant();
            if (string.Equals(currency, "TRY", StringComparison.OrdinalIgnoreCase))
            {
                return FormatMoney(totalNative, "TRY");
            }

            var fx = TryParseDecimal(TxFxRateText, out var r) && r > 0m
                ? r
                : WealthCalculators.ResolveCurrencyRate(currency, _fxToTry);
            var totalTry = Math.Round(totalNative * fx, 2);
            return $"{FormatMoney(totalNative, currency)} ({FormatMoney(totalTry, "TRY")})";
        }
    }

    [ObservableProperty]
    private SavedCardItemViewModel? _selectedSavedCard;

    [ObservableProperty]
    private string _cardHolderName = "";

    [ObservableProperty]
    private string _cardNumber = "";

    [ObservableProperty]
    private string _cardExpiry = "";

    [ObservableProperty]
    private string _cardCvv = "";

    [ObservableProperty]
    private string _cardNickname = "";

    [ObservableProperty]
    private bool _saveCard = true;

    [ObservableProperty]
    private string _txInterestRateText = "45";

    [ObservableProperty]
    private string _txMaturityDaysText = "32";

    [ObservableProperty]
    private string _txWithholdingTaxText = "10";

    [ObservableProperty]
    private string _txStateContributionText = "30";

    // Özel Varlık Ekleme
    [ObservableProperty]
    private bool _showCustomAssetForm;

    [ObservableProperty]
    private string _customAssetSymbol = "";

    [ObservableProperty]
    private string _customAssetName = "";

    [ObservableProperty]
    private string _customAssetCurrency = "TRY";

    // Vadeli Mevduat / KKM Hesaplayıcı (Sekme 1)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SimGrossInterestText), nameof(SimTaxText), nameof(SimNetInterestText), nameof(SimMaturityTotalText))]
    private string _simPrincipalText = "100000";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SimGrossInterestText), nameof(SimTaxText), nameof(SimNetInterestText), nameof(SimMaturityTotalText))]
    private string _simAnnualRateText = "45";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SimGrossInterestText), nameof(SimTaxText), nameof(SimNetInterestText), nameof(SimMaturityTotalText))]
    private string _simDaysText = "32";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SimGrossInterestText), nameof(SimTaxText), nameof(SimNetInterestText), nameof(SimMaturityTotalText))]
    private string _simWithholdingTaxText = "10";

    public string SimGrossInterestText => FormatMoney(CalculateSim().GrossInterest, "TRY");
    public string SimTaxText => FormatMoney(CalculateSim().WithholdingTax, "TRY");
    public string SimNetInterestText => FormatMoney(CalculateSim().NetInterest, "TRY");
    public string SimMaturityTotalText => FormatMoney(CalculateSim().MaturityTotal, "TRY");

    // Borç & Kredi Formu (Sekme 2)
    [ObservableProperty]
    private string _liabilityTitle = "";

    [ObservableProperty]
    private string _selectedLiabilityCurrency = "TRY";

    [ObservableProperty]
    private string _liabilityPrincipalText = "";

    [ObservableProperty]
    private string _liabilityRateText = "3,29";

    [ObservableProperty]
    private string _liabilityInstallmentsText = "12";

    [ObservableProperty]
    private string _liabilityMonthlyText = "";

    // API Bağlantıları Formu (Sekme 3)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedSystemProviderDescription))]
    private string _selectedSystemProviderName = "TCMB_EVDS_API_KEY";

    public string SelectedSystemProviderDescription => SelectedSystemProviderName switch
    {
        "TCMB_EVDS_API_KEY" => "Resmî TCMB EVDS döviz satış kurlarını (USD, EUR, GBP, CHF) canlı çeker; kayıtlıysa ExchangeRate-API üzerinde önceliklidir.",
        "MATRIKS_API_KEY" => "Lisanslı kurumsal BIST, VİOP ve KAP akışı içindir. Anahtar biçimi doğrulanır ve şifreli kasada saklanır; prototipte Yahoo Finance kullanılır.",
        "TWELVE_DATA_API_KEY" => "ABD hisseleri ve SPY ETF için canlı REST API anahtarıdır (kayıtlıysa Twelve Data öncelikli kullanılır, yoksa Yahoo Finance devreye girer).",
        "COINGECKO_API_KEY" => "Kripto paraları (BTC, ETH, USDT, USDC, SOL, AVAX, XRP) canlı CoinGecko API'sinden çeker; yoksa BtcTurk/Binance kullanılır.",
        "EXCHANGERATE_API_KEY" => "USD, EUR, GBP ve CHF kurlarını canlı ExchangeRate-API v6 servisinden çeker; hata veya boş yanıtta TCMB XML korunur.",
        "OPEN_BANKING_CLIENT_ID" => "TCMB lisanslı Açık Bankacılık (HBHS) entegratörleri içindir. mTLS sertifikası gerektirdiği için anahtar biçimi doğrulanır ve şifreli kasada saklanır.",
        _ => "Kurumsal veya yedek veri sağlayıcı API anahtarını yerel AES-256-GCM kasasında saklar.",
    };

    [ObservableProperty]
    private string _systemApiKeyInput = "";

    [ObservableProperty]
    private string _systemApiSecretInput = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedExchangeDescription))]
    private string _selectedExchangeName = "Binance";

    public string SelectedExchangeDescription =>
        _exchangeProviderRegistry?.Find(SelectedExchangeName)?.Description
        ?? SelectedExchangeName switch
        {
            "Binance" => "X-MBX-APIKEY başlığı ve yerel HMAC-SHA256 imza ile yalnızca okuma yetkisi doğrulanıp canlı spot bakiyeler çekilir (para çekme/al-sat açıksa reddedilir).",
            "BtcTurk" => "X-PCK, X-Stamp ve yerel HMAC-SHA256 imza (X-Signature) başlıklarıyla canlı salt okunur BtcTurk bakiyeleri çekilir.",
            _ => "Anahtar biçimi doğrulanır ve yerel AES-256-GCM + işletim sistemi kasasında şifreli saklanır.",
        };

    [ObservableProperty]
    private bool _hasExchangeBalances;

    [ObservableProperty]
    private string _exchangeBalancesTitle = "Canlı Borsa Bakiyeleri (Salt Okunur)";

    [ObservableProperty]
    private string _exchangeApiKeyInput = "";

    [ObservableProperty]
    private string _exchangeApiSecretInput = "";

    [ObservableProperty]
    private bool _exchangeReadOnlyConfirmed;

    // Görünüm durum bayrakları
    [ObservableProperty]
    private bool _hasHoldings;

    [ObservableProperty]
    private bool _hasTransactions;

    [ObservableProperty]
    private bool _hasDepositOrBes;

    [ObservableProperty]
    private bool _hasLiabilities;

    [ObservableProperty]
    private bool _hasApiConnections;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    private string? _feedbackMessage;

    [ObservableProperty]
    private bool _isError;

    public bool HasFeedback => !string.IsNullOrWhiteSpace(FeedbackMessage);

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SyncLiveQuotesCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddTransactionCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddCustomAssetCommand))]
    [NotifyCanExecuteChangedFor(nameof(CreatePortfolioCommand))]
    [NotifyCanExecuteChangedFor(nameof(AddLiabilityCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveSystemApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestSystemApiKeyCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestSavedConnectionCommand))]
    [NotifyCanExecuteChangedFor(nameof(TestUserExchangeCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveUserExchangeCommand))]
    private bool _isBusy;

    public void Receive(DataRefreshedMessage message)
    {
        if (_loaded)
        {
            _ = RefreshAsync();
        }
    }

    public Task EnsureLoadedAsync(CancellationToken ct = default)
    {
        if (_loaded)
        {
            return Task.CompletedTask;
        }

        return RefreshAsync(ct);
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        try
        {
            var email = CurrentUserEmail;
            await _wealthRepo.EnsureSeedCatalogAsync(ct);
            var defaultPortfolio = await _wealthRepo.EnsureDefaultPortfolioAsync(email, ct);

            var portfoliosTask = _wealthRepo.GetPortfoliosAsync(email, ct);
            var assetsTask = _wealthRepo.GetAssetsAsync(ct);
            var fxTask = _wealthRepo.GetFxRatesAsync(ct);
            var quotesTask = _wealthRepo.GetAssetQuotesAsync(ct);
            var liabilitiesTask = _wealthRepo.GetLiabilitiesAsync(email, ct);
            var connectionsTask = _apiStore.GetConnectionsAsync(email, ct);

            await Task.WhenAll(portfoliosTask, assetsTask, fxTask, quotesTask, liabilitiesTask, connectionsTask);

            var portfolioList = await portfoliosTask;
            _allAssets = await assetsTask;
            var fxList = await fxTask;
            var quoteList = await quotesTask;
            var liabilityList = await liabilitiesTask;
            var connectionList = await connectionsTask;

            var fxMap = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["TRY"] = 1m };
            foreach (var r in fxList)
            {
                if (r.Rate > 0m)
                {
                    fxMap[r.BaseCurrency] = r.Rate;
                }
            }
            _fxToTry = fxMap;

            var quoteMap = new Dictionary<string, AssetQuote>(StringComparer.OrdinalIgnoreCase);
            foreach (var q in quoteList)
            {
                quoteMap[q.Symbol] = q;
            }
            _quotesBySymbol = quoteMap;

            UpdateFxSummary(fxList);
            UpdateLiveTickers(fxMap, quoteMap);

            var prevPortfolioId = SelectedPortfolioFilter?.Id;
            Portfolios.Clear();
            Portfolios.Add(new WealthPortfolioItem(null, "Tüm Portföyler"));
            foreach (var p in portfolioList)
            {
                Portfolios.Add(new WealthPortfolioItem(p.Id, p.Name));
            }
            SelectedPortfolioFilter = Portfolios.FirstOrDefault(p => p.Id == prevPortfolioId) ?? Portfolios[0];

            ApplyAssetClassFilter();

            var filterId = SelectedPortfolioFilter?.Id;
            var txList = await _wealthRepo.GetTransactionsAsync(email, filterId, ct);
            var assetMap = _allAssets.ToDictionary(a => a.Id);

            var ledger = WealthCalculators.ComputeLedgerSummary(txList, assetMap, quoteMap, fxMap);
            var computedHoldings = ledger.Holdings.ToList();

            var stockPortfolio = _portfolioService.GetPortfolio(email);
            bool includeStockPortfolio = SelectedPortfolioFilter?.Id is null || SelectedPortfolioFilter.Id == defaultPortfolio.Id;
            if (includeStockPortfolio)
            {
                MergeStockPortfolioPositions(computedHoldings, stockPortfolio, defaultPortfolio.Id, assetMap, quoteMap);
                _portfolioTransactions = stockPortfolio.Transactions
                    .Where(t => t.Type != TradeType.Deposit && !string.IsNullOrWhiteSpace(t.Symbol))
                    .ToList();
            }
            else
            {
                _portfolioTransactions = [];
            }

            _assetMap = assetMap;
            _allLoadedTransactions = txList.ToList();
            _allComputedHoldings = computedHoldings;

            // Mevduat/BES alt sekmesi küresel tutulur; ana pozisyon ve defter seçili kategori filtresine göre güncellenir.
            DepositAndBesHoldings.Clear();
            foreach (var h in computedHoldings)
            {
                if (h.AssetClass is AssetClass.TermDeposit or AssetClass.BesOks)
                {
                    DepositAndBesHoldings.Add(new WealthHoldingItemViewModel(h));
                }
            }
            HasDepositOrBes = DepositAndBesHoldings.Count > 0;

            ApplyHoldingsAndTransactionsFilter();

            // 4 Ana Kategori Özeti & Nakit Satış Geliri
            decimal stockCashTry = includeStockPortfolio ? stockPortfolio.CashBalance : 0m;
            decimal sellCashTry = Math.Round(stockCashTry + ledger.CashProceedsFromSellsTry, 2);
            decimal holdingsTotalTry = computedHoldings.Sum(h => h.MarketValueTry);
            decimal wealthHoldingsOnlyTry = ledger.Holdings.Sum(h => h.MarketValueTry);
            decimal stockOpenMvTry = includeStockPortfolio ? Math.Round(holdingsTotalTry - wealthHoldingsOnlyTry, 2) : 0m;

            decimal totalAssetsTry = Math.Round(holdingsTotalTry + sellCashTry, 2);
            decimal stockTotalPnlTry = includeStockPortfolio
                ? Math.Round((stockCashTry + stockOpenMvTry) - stockPortfolio.InitialCash, 2)
                : 0m;
            decimal wealthTotalPnlTry = Math.Round(ledger.Holdings.Sum(h => h.UnrealizedPnlTry) + ledger.TotalRealizedPnlTry, 2);
            decimal totalPnlTry = Math.Round(stockTotalPnlTry + wealthTotalPnlTry, 2);
            decimal totalInvestedTry = (includeStockPortfolio ? stockPortfolio.InitialCash : 0m) + ledger.TotalInvestedTry;

            CategorySummaries.Clear();
            foreach (var grp in Enum.GetValues<AssetCategoryGroup>())
            {
                var grpItems = computedHoldings.Where(h => h.Group == grp).ToList();
                var valTry = grpItems.Sum(h => h.MarketValueTry) + (grp == AssetCategoryGroup.GelenekselVeLikit ? sellCashTry : 0m);
                var share = totalAssetsTry > 0m ? (double)(valTry / totalAssetsTry * 100m) : 0.0;
                CategorySummaries.Add(new CategorySummaryItemViewModel(
                    WealthAssetMetadata.GetGroupDisplayName(grp),
                    FormatConverted(valTry, fxMap),
                    string.Create(Turkish, $"%{share:0.0} pay · {grpItems.Count} varlık")));
            }

            // Borçlar & Krediler
            Liabilities.Clear();
            decimal totalLiabilitiesTry = 0m;
            foreach (var l in liabilityList)
            {
                var rate = WealthCalculators.ResolveCurrencyRate(l.Currency, fxMap);
                var principalTry = Math.Round(l.PrincipalAmount * rate, 2);
                totalLiabilitiesTry += principalTry;
                Liabilities.Add(new WealthLiabilityItemViewModel(l, principalTry));
            }
            HasLiabilities = Liabilities.Count > 0;

            // API Bağlantıları
            ApiConnections.Clear();
            foreach (var conn in connectionList)
            {
                ApiConnections.Add(new ApiConnectionItemViewModel(conn));
            }
            HasApiConnections = ApiConnections.Count > 0;

            // KPI değerleri (seçili baz para birimi)
            var netWorthTry = Math.Round(totalAssetsTry - totalLiabilitiesTry, 2);
            var pnlPct = totalInvestedTry > 0m ? (double)(totalPnlTry / totalInvestedTry * 100m) : 0.0;

            NetWorthText = FormatConverted(netWorthTry, fxMap);
            TotalAssetsText = FormatConverted(totalAssetsTry, fxMap);
            TotalLiabilitiesText = FormatConverted(totalLiabilitiesTry, fxMap);
            TotalPnlText = $"{FormatConvertedSigned(totalPnlTry, fxMap)} ({FormatSignedPercent(pnlPct)})";
            IsTotalPnlPositive = totalPnlTry > 0m;
            IsTotalPnlNegative = totalPnlTry < 0m;

            RefreshSavedCards();
            _loaded = true;
            _ = defaultPortfolio;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Varlıklarım verileri yüklenemedi");
            SetError("Varlık verileri yüklenirken hata oluştu.");
        }
    }

    partial void OnSelectedBaseCurrencyChanged(string value)
    {
        if (_loaded)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnSelectedPortfolioFilterChanged(WealthPortfolioItem? value)
    {
        if (_loaded && value is not null)
        {
            _ = RefreshAsync();
        }
    }

    partial void OnSelectedAssetClassOptionChanged(WealthAssetClassChoice value)
    {
        ApplyAssetClassFilter();
    }

    partial void OnSelectedAssetChanged(WealthAsset? value)
    {
        if (value is null)
        {
            return;
        }

        TxCurrencyText = value.Currency;
        var fx = WealthCalculators.ResolveCurrencyRate(value.Currency, _fxToTry);
        TxFxRateText = fx.ToString("0.0000", Turkish);

        if (_quotesBySymbol.TryGetValue(value.Symbol, out var quote) && quote.Price > 0m)
        {
            decimal nativePrice = string.Equals(quote.Currency, "TRY", StringComparison.OrdinalIgnoreCase)
                                  && !string.Equals(value.Currency, "TRY", StringComparison.OrdinalIgnoreCase)
                                  && fx > 0m
                ? quote.Price / fx
                : quote.Price;
            TxUnitPriceText = nativePrice.ToString("0.00", Turkish);
        }
        else if (value.AssetClass is AssetClass.Cash or AssetClass.TermDeposit or AssetClass.BesOks or AssetClass.Forex)
        {
            TxUnitPriceText = "1,00";
        }
        else
        {
            TxUnitPriceText = string.Empty;
        }
    }

    [RelayCommand]
    private void SelectAssetsTab() => ActiveTabIndex = 0;

    [RelayCommand]
    private void SelectDepositsBesTab() => ActiveTabIndex = 1;

    [RelayCommand]
    private void SelectLiabilitiesTab() => ActiveTabIndex = 2;

    [RelayCommand]
    private void SelectApiSourcesTab() => ActiveTabIndex = 3;

    [RelayCommand]
    private void ClearCategoryFilter() => SelectedFilterAssetClass = null;

    [RelayCommand]
    private void SelectQuickFilter(string? key)
    {
        if (string.IsNullOrWhiteSpace(key) || string.Equals(key, "All", StringComparison.OrdinalIgnoreCase))
        {
            SelectedFilterAssetClass = null;
            return;
        }

        if (Enum.TryParse<AssetClass>(key, ignoreCase: true, out var cls))
        {
            SelectedFilterAssetClass = cls;
            var match = AssetClassOptions.FirstOrDefault(c => c.AssetClass == cls);
            if (match is not null)
            {
                SelectedAssetClassOption = match;
            }
        }
    }

    [RelayCommand]
    private void OpenBistOverview() => OpenBistOverviewRequested?.Invoke();

    public async Task OpenSectionAsync(string? key, CancellationToken ct = default)
    {
        await EnsureLoadedAsync(ct);

        if (string.IsNullOrWhiteSpace(key) || string.Equals(key, "All", StringComparison.OrdinalIgnoreCase))
        {
            ActiveTabIndex = 0;
            SelectedFilterAssetClass = null;
            return;
        }

        if (string.Equals(key, "DepositsBesTab", StringComparison.OrdinalIgnoreCase))
        {
            ActiveTabIndex = 1;
            SelectedFilterAssetClass = null;
            return;
        }

        if (string.Equals(key, "Liabilities", StringComparison.OrdinalIgnoreCase))
        {
            ActiveTabIndex = 2;
            SelectedFilterAssetClass = null;
            return;
        }

        if (string.Equals(key, "ApiSources", StringComparison.OrdinalIgnoreCase))
        {
            ActiveTabIndex = 3;
            SelectedFilterAssetClass = null;
            return;
        }

        if (Enum.TryParse<AssetClass>(key, ignoreCase: true, out var cls))
        {
            ActiveTabIndex = 0;
            SelectedFilterAssetClass = cls;
            var match = AssetClassOptions.FirstOrDefault(c => c.AssetClass == cls);
            if (match is not null)
            {
                SelectedAssetClassOption = match;
            }
        }
    }

    partial void OnSelectedFilterAssetClassChanged(AssetClass? value)
    {
        if (_loaded)
        {
            ApplyHoldingsAndTransactionsFilter();
        }
        SyncQuickFilterStates();
    }

    [RelayCommand]
    private void ToggleCustomAssetForm() => ShowCustomAssetForm = !ShowCustomAssetForm;

    [RelayCommand]
    private void SelectUseSavedCard()
    {
        if (HasSavedCards)
        {
            UseNewCard = false;
        }
    }

    [RelayCommand]
    private void SelectUseNewCard() => UseNewCard = true;

    public void RefreshSavedCards()
    {
        var cards = _portfolioService.GetPortfolio(CurrentUserEmail).Cards;
        var prevId = SelectedSavedCard?.Id;

        SavedCards.Clear();
        foreach (var card in cards)
        {
            SavedCards.Add(new SavedCardItemViewModel(card));
        }

        HasSavedCards = SavedCards.Count > 0;
        if (HasSavedCards)
        {
            SelectedSavedCard = SavedCards.FirstOrDefault(c => c.Id == prevId) ?? SavedCards[0];
            var hasTypedNewCard = !string.IsNullOrWhiteSpace(CardHolderName) || !string.IsNullOrWhiteSpace(CardNumber);
            if (!hasTypedNewCard)
            {
                UseNewCard = false;
            }
        }
        else
        {
            SelectedSavedCard = null;
            UseNewCard = true;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SyncLiveQuotesAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        IsBusy = true;
        try
        {
            var report = await _quoteService.SyncQuotesAndFxAsync(ct);
            await RefreshAsync(ct);
            var sourcesText = report.ActiveSources.Count > 0 ? string.Join(", ", report.ActiveSources) : "Yerel";
            IsError = false;
            FeedbackMessage = report.Warnings.Count == 0
                ? $"Canlı kurlar ve fiyatlar güncellendi ({report.UpdatedFxCount} kur, {report.UpdatedQuoteCount} fiyat · {sourcesText})."
                : $"Güncellendi ({report.UpdatedFxCount} kur, {report.UpdatedQuoteCount} fiyat · {sourcesText}) — {report.Warnings[0]}";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Canlı piyasa verileri güncellenemedi");
            SetError("Canlı kur/fiyat güncellemesi sırasında bağlantı hatası oluştu.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task CreatePortfolioAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        if (string.IsNullOrWhiteSpace(NewPortfolioName))
        {
            SetError("Yeni portföy/cüzdan adı girin (ör. Emeklilik veya ABD Borsası).");
            return;
        }

        IsBusy = true;
        try
        {
            var created = await _wealthRepo.CreatePortfolioAsync(CurrentUserEmail, NewPortfolioName, WealthPortfolioType.Investment, true, ct);
            NewPortfolioName = "";
            await RefreshAsync(ct);
            SelectedPortfolioFilter = Portfolios.FirstOrDefault(p => p.Id == created.Id);
            IsError = false;
            FeedbackMessage = $"\"{created.Name}\" portföyü oluşturuldu.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task AddCustomAssetAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        if (string.IsNullOrWhiteSpace(CustomAssetSymbol) || string.IsNullOrWhiteSpace(CustomAssetName))
        {
            SetError("Özel varlık için sembol/kod ve ad girin.");
            return;
        }

        IsBusy = true;
        try
        {
            var created = await _wealthRepo.UpsertCustomAssetAsync(
                CustomAssetSymbol,
                CustomAssetName,
                SelectedAssetClassOption.AssetClass,
                CustomAssetCurrency,
                ct);

            CustomAssetSymbol = "";
            CustomAssetName = "";
            ShowCustomAssetForm = false;
            await RefreshAsync(ct);
            SelectedAsset = FilteredAssets.FirstOrDefault(a => a.Id == created.Id);
            IsError = false;
            FeedbackMessage = $"{created.Symbol} ({created.Name}) kataloğa eklendi.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task AddTransactionAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        if (SelectedAsset is null)
        {
            SetError("Lütfen bir varlık seçin.");
            return;
        }

        if (!TryParseDecimal(TxQuantityText, out var qty) || qty <= 0m)
        {
            SetError("Miktar / Adet 0'dan büyük olmalıdır.");
            return;
        }

        if (!TryParseDecimal(TxUnitPriceText, out var price) || price < 0m)
        {
            SetError("Geçerli bir birim fiyat girin.");
            return;
        }

        var fee = TryParseDecimal(TxFeeText, out var f) && f >= 0m ? f : 0m;
        var fxRate = TryParseDecimal(TxFxRateText, out var r) && r > 0m
            ? r
            : WealthCalculators.ResolveCurrencyRate(TxCurrencyText, _fxToTry);

        decimal? annualRate = null;
        int? days = null;
        decimal? tax = null;
        if (IsSelectedTermDeposit)
        {
            if (TryParseDecimal(TxInterestRateText, out var ir))
            {
                if (ir < 0m)
                {
                    SetError("Yıllık faiz oranı negatif olamaz.");
                    return;
                }

                annualRate = ir;
            }

            if (int.TryParse(TxMaturityDaysText?.Trim(), out var d))
            {
                if (d <= 0)
                {
                    SetError("Vade süresi 0'dan büyük gün olmalıdır.");
                    return;
                }

                days = d;
            }

            if (TryParseDecimal(TxWithholdingTaxText, out var t))
            {
                if (t is < 0m or > 100m)
                {
                    SetError("Stopaj oranı %0 ile %100 arasında olmalıdır.");
                    return;
                }

                tax = t;
            }
        }

        decimal? stateRate = null;
        if (IsSelectedBesOks && TryParseDecimal(TxStateContributionText, out var sr))
        {
            if (sr is < 0m or > 100m)
            {
                SetError("BES devlet katkısı oranı %0 ile %100 arasında olmalıdır.");
                return;
            }

            stateRate = sr;
        }

        IsBusy = true;
        try
        {
            var portfolioId = SelectedPortfolioFilter?.Id
                              ?? (await _wealthRepo.EnsureDefaultPortfolioAsync(CurrentUserEmail, ct)).Id;

            if (SelectedTxTypeOption.TxType is WealthTransactionType.Sell or WealthTransactionType.Withdraw)
            {
                var portfolioTxs = await _wealthRepo.GetTransactionsAsync(CurrentUserEmail, portfolioId, ct);
                var portfolioHoldings = WealthCalculators.ComputeHoldings(portfolioTxs, _assetMap, _quotesBySymbol, _fxToTry);
                var owned = portfolioHoldings
                    .FirstOrDefault(h => h.PortfolioId == portfolioId && h.AssetId == SelectedAsset.Id)
                    ?.TotalQuantity ?? 0m;

                if (owned < qty)
                {
                    SetError(string.Create(Turkish, $"Seçili portföyde işlem için yeterli {SelectedAsset.Symbol} miktarı yok (Eldeki: {owned:0.####})."));
                    return;
                }
            }

            string? paymentLabel = null;
            bool usedNewCard = false;
            if (RequiresCardPayment)
            {
                CardAuthorizationResult cardAuth;
                if (HasSavedCards && UseSavedCard)
                {
                    if (SelectedSavedCard is null)
                    {
                        SetError("Lütfen kayıtlı bir kart seçin.");
                        return;
                    }

                    cardAuth = await _portfolioService.AuthorizeSavedCardAsync(CurrentUserEmail, SelectedSavedCard.Id, ct);
                }
                else
                {
                    usedNewCard = true;
                    cardAuth = await _portfolioService.AuthorizeNewCardAsync(
                        CurrentUserEmail,
                        new PaymentCardInput(CardHolderName, CardNumber, CardExpiry, CardCvv, CardNickname),
                        SaveCard,
                        ct);
                }

                if (!cardAuth.Success)
                {
                    SetError(cardAuth.ErrorMessage ?? "Kart bilgileri doğrulanamadı.");
                    return;
                }

                paymentLabel = cardAuth.PaymentLabel;
            }

            var userNote = string.IsNullOrWhiteSpace(TxNotes) ? null : TxNotes.Trim();
            var finalNotes = paymentLabel is null
                ? userNote
                : userNote is null
                    ? $"Kart: {paymentLabel}"
                    : $"{userNote} · Kart: {paymentLabel}";

            await _wealthRepo.AddTransactionAsync(new WealthTransaction
            {
                PortfolioId = portfolioId,
                AssetId = SelectedAsset.Id,
                TransactionType = SelectedTxTypeOption.TxType,
                Quantity = qty,
                UnitPrice = price,
                FeeAmount = fee,
                TransactionCurrency = string.IsNullOrWhiteSpace(TxCurrencyText) ? SelectedAsset.Currency : TxCurrencyText.Trim().ToUpperInvariant(),
                FxRateToTry = fxRate,
                ExecutedAtUtc = DateTime.UtcNow,
                Notes = finalNotes,
                AnnualInterestRate = annualRate,
                MaturityDays = days,
                WithholdingTaxRate = tax,
                StateContributionRate = stateRate,
            }, ct);

            if (usedNewCard)
            {
                CardHolderName = "";
                CardNumber = "";
                CardExpiry = "";
                CardCvv = "";
                CardNickname = "";
            }

            var symbol = SelectedAsset.Symbol;
            var txName = SelectedTxTypeOption.DisplayName;
            TxNotes = "";
            await RefreshAsync(ct);
            IsError = false;
            FeedbackMessage = paymentLabel is not null
                ? string.Create(Turkish, $"{symbol} için {txName} işlemi {paymentLabel} kartı ile tamamlandı (kur: {fxRate:0.00} TL).")
                : string.Create(Turkish, $"{symbol} için {txName} işlemi deftere kaydedildi (kur: {fxRate:0.00} TL).");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task DeleteTransactionAsync(WealthTransactionRowViewModel? row, CancellationToken ct = default)
    {
        if (row is null || !row.CanDelete)
        {
            return;
        }

        await _wealthRepo.DeleteTransactionAsync(row.Id, ct);
        await RefreshAsync(ct);
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task AddLiabilityAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        if (string.IsNullOrWhiteSpace(LiabilityTitle))
        {
            SetError("Kredi veya borç başlığı girin (ör. Konut Kredisi).");
            return;
        }

        if (!TryParseDecimal(LiabilityPrincipalText, out var principal) || principal <= 0m)
        {
            SetError("Kalan anapara tutarı 0'dan büyük olmalıdır.");
            return;
        }

        var rate = TryParseDecimal(LiabilityRateText, out var r) ? r : 0m;
        if (rate < 0m)
        {
            SetError("Faiz oranı negatif olamaz.");
            return;
        }
        var installments = int.TryParse(LiabilityInstallmentsText?.Trim(), out var ins) && ins >= 0 ? ins : 1;
        var monthly = TryParseDecimal(LiabilityMonthlyText, out var m) && m > 0m
            ? m
            : installments > 0 ? Math.Round(principal / installments, 2) : principal;

        IsBusy = true;
        try
        {
            var portfolioId = SelectedPortfolioFilter?.Id
                              ?? (await _wealthRepo.EnsureDefaultPortfolioAsync(CurrentUserEmail, ct)).Id;

            await _wealthRepo.AddLiabilityAsync(new WealthLiability
            {
                UserEmail = CurrentUserEmail,
                PortfolioId = portfolioId,
                Title = LiabilityTitle.Trim(),
                Currency = SelectedLiabilityCurrency,
                PrincipalAmount = principal,
                InterestRate = rate,
                RemainingInstallments = installments,
                MonthlyPayment = monthly,
                NextPaymentDate = DateOnly.FromDateTime(DateTime.Today.AddMonths(1)),
            }, ct);

            LiabilityTitle = "";
            LiabilityPrincipalText = "";
            LiabilityMonthlyText = "";
            await RefreshAsync(ct);
            IsError = false;
            FeedbackMessage = "Kredi / borç kaydı eklendi.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task PayInstallmentAsync(WealthLiabilityItemViewModel? item, CancellationToken ct = default)
    {
        if (item is null)
        {
            return;
        }

        if (await _wealthRepo.PayLiabilityInstallmentAsync(item.Id, ct))
        {
            await RefreshAsync(ct);
            IsError = false;
            FeedbackMessage = $"{item.Title} için 1 taksit ödendi.";
        }
    }

    [RelayCommand]
    private async Task DeleteLiabilityAsync(WealthLiabilityItemViewModel? item, CancellationToken ct = default)
    {
        if (item is null)
        {
            return;
        }

        await _wealthRepo.DeleteLiabilityAsync(item.Id, ct);
        await RefreshAsync(ct);
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SaveSystemApiKeyAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        if (string.IsNullOrWhiteSpace(SystemApiKeyInput))
        {
            SetError("Sistem API anahtarını girin.");
            return;
        }

        IsBusy = true;
        try
        {
            var providerName = SelectedSystemProviderName;
            await _apiStore.SaveConnectionAsync(
                CurrentUserEmail,
                providerName,
                ApiConnectionScope.SystemProvider,
                SystemApiKeyInput,
                SystemApiSecretInput,
                isReadOnlyConfirmed: true,
                ct);

            SystemApiKeyInput = "";
            SystemApiSecretInput = "";

            var provider = _apiProviderRegistry?.Find(providerName);
            if (provider is { SupportsLiveQuotes: true })
            {
                var syncReport = await _quoteService.SyncQuotesAndFxAsync(ct);
                await RefreshAsync(ct);
                IsError = false;
                if (syncReport.ActiveSources.Contains(provider.DisplaySourceName, StringComparer.OrdinalIgnoreCase))
                {
                    FeedbackMessage = $"{providerName} şifrelenip kaydedildi ve canlı veriler {provider.DisplaySourceName} üzerinden güncellendi.";
                }
                else
                {
                    var warn = syncReport.Warnings.FirstOrDefault(w => w.Contains(provider.DisplaySourceName, StringComparison.OrdinalIgnoreCase));
                    FeedbackMessage = warn is not null
                        ? $"{providerName} kaydedildi ancak canlı çekim uyarı verdi: {warn}"
                        : $"{providerName} anahtarı AES-256-GCM ile şifrelenip kaydedildi.";
                }
            }
            else
            {
                await RefreshAsync(ct);
                IsError = false;
                FeedbackMessage = $"{providerName} anahtarı AES-256-GCM ile şifrelenip kaydedildi.";
            }
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task TestSystemApiKeyAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        var providerName = SelectedSystemProviderName;
        var provider = _apiProviderRegistry?.Find(providerName);
        if (provider is null)
        {
            SetError($"{providerName} sağlayıcısı yapılandırılmadı.");
            return;
        }

        IsBusy = true;
        try
        {
            var usingInputKey = !string.IsNullOrWhiteSpace(SystemApiKeyInput);
            var key = usingInputKey
                ? SystemApiKeyInput.Trim()
                : await _apiStore.ResolveSystemApiKeyAsync(providerName, CurrentUserEmail, ct);
            var secret = usingInputKey ? SystemApiSecretInput : null;

            if (string.IsNullOrWhiteSpace(key))
            {
                SetError($"Önce {providerName} girin veya kaydedin.");
                return;
            }

            var testResult = await provider.TestConnectionAsync(key, secret, ct);
            if (!testResult.Ok)
            {
                SetError(testResult.Message);
                return;
            }

            if (usingInputKey)
            {
                IsError = false;
                FeedbackMessage = provider.SupportsLiveQuotes
                    ? $"{testResult.Message} Kullanmak için 'Şifreli Kaydet' düğmesine basın."
                    : testResult.Message;
            }
            else if (provider.SupportsLiveQuotes)
            {
                await _quoteService.SyncQuotesAndFxAsync(ct);
                await RefreshAsync(ct);
                IsError = false;
                FeedbackMessage = $"{testResult.Message} Veriler {provider.DisplaySourceName} kaynağından güncellendi.";
            }
            else
            {
                IsError = false;
                FeedbackMessage = testResult.Message;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Provider} bağlantı testi sırasında hata oluştu", providerName);
            SetError($"{providerName} bağlantı testi sırasında hata oluştu.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task TestSavedConnectionAsync(ApiConnectionItemViewModel? item, CancellationToken ct = default)
    {
        if (item is null)
        {
            return;
        }

        ClearFeedback();
        IsBusy = true;
        try
        {
            if (item.Scope != ApiConnectionScope.SystemProvider)
            {
                var exchangeProvider = _exchangeProviderRegistry?.Find(item.ProviderName);
                if (exchangeProvider is null)
                {
                    IsError = false;
                    FeedbackMessage = $"{item.ProviderName} Read-Only borsa anahtarı AES-256-GCM ile şifreli kasada kayıtlıdır.";
                    return;
                }

                var decryptedExchange = await _apiStore.DecryptConnectionAsync(CurrentUserEmail, item.Id, ct);
                if (decryptedExchange is null || string.IsNullOrWhiteSpace(decryptedExchange.ApiKey))
                {
                    SetError($"{item.ProviderName} anahtarı çözülemedi.");
                    return;
                }

                var exchangeResult = await exchangeProvider.FetchReadOnlyBalancesAsync(
                    decryptedExchange.ApiKey,
                    decryptedExchange.ApiSecret,
                    ct);

                if (!exchangeResult.Ok)
                {
                    ClearExchangeBalances();
                    SetError(exchangeResult.Message);
                    return;
                }

                ApplyExchangeBalances(exchangeProvider.ExchangeName, exchangeResult.Balances);
                IsError = false;
                FeedbackMessage = exchangeResult.Permissions?.WarningMessage is { Length: > 0 } warn
                    ? $"{exchangeResult.Message} Not: {warn}"
                    : exchangeResult.Message;
                return;
            }

            var provider = _apiProviderRegistry?.Find(item.ProviderName);
            if (provider is null)
            {
                SetError($"{item.ProviderName} sağlayıcısı yapılandırılmadı.");
                return;
            }

            var decrypted = await _apiStore.DecryptConnectionAsync(CurrentUserEmail, item.Id, ct);
            if (decrypted is null || string.IsNullOrWhiteSpace(decrypted.ApiKey))
            {
                SetError($"{item.ProviderName} anahtarı çözülemedi.");
                return;
            }

            var testResult = await provider.TestConnectionAsync(decrypted.ApiKey, decrypted.ApiSecret, ct);
            if (!testResult.Ok)
            {
                SetError(testResult.Message);
                return;
            }

            if (provider.SupportsLiveQuotes)
            {
                await _quoteService.SyncQuotesAndFxAsync(ct);
                await RefreshAsync(ct);
                IsError = false;
                FeedbackMessage = $"{testResult.Message} Veriler {provider.DisplaySourceName} kaynağından güncellendi.";
            }
            else
            {
                IsError = false;
                FeedbackMessage = testResult.Message;
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Kayıtlı bağlantı testi başarısız: {Provider}", item.ProviderName);
            SetError($"{item.ProviderName} bağlantı testi sırasında hata oluştu.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task TestUserExchangeAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        var exchangeName = SelectedExchangeName;
        var provider = _exchangeProviderRegistry?.Find(exchangeName);
        if (provider is null)
        {
            SetError($"{exchangeName} sağlayıcısı yapılandırılmadı.");
            return;
        }

        IsBusy = true;
        try
        {
            string? key;
            string? secret;

            if (!string.IsNullOrWhiteSpace(ExchangeApiKeyInput))
            {
                key = ExchangeApiKeyInput.Trim();
                secret = ExchangeApiSecretInput;
            }
            else
            {
                var saved = ApiConnections.FirstOrDefault(c =>
                    c.Scope == ApiConnectionScope.UserExchangeReadOnly
                    && string.Equals(c.ProviderName, exchangeName, StringComparison.OrdinalIgnoreCase));
                if (saved is null)
                {
                    SetError($"Önce {exchangeName} API anahtarını girin veya kaydedin.");
                    return;
                }

                var decrypted = await _apiStore.DecryptConnectionAsync(CurrentUserEmail, saved.Id, ct);
                key = decrypted?.ApiKey;
                secret = decrypted?.ApiSecret;
            }

            if (string.IsNullOrWhiteSpace(key))
            {
                SetError($"Önce {exchangeName} API anahtarını girin veya kaydedin.");
                return;
            }

            var result = await provider.FetchReadOnlyBalancesAsync(key, secret, ct);
            if (!result.Ok)
            {
                ClearExchangeBalances();
                SetError(result.Message);
                return;
            }

            ApplyExchangeBalances(provider.ExchangeName, result.Balances);
            IsError = false;
            FeedbackMessage = result.Permissions?.WarningMessage is { Length: > 0 } warn
                ? $"{result.Message} Not: {warn}"
                : result.Message;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "{Exchange} bağlantı testi sırasında hata oluştu", exchangeName);
            SetError($"{exchangeName} bağlantı testi sırasında hata oluştu.");
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task SaveUserExchangeAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        if (string.IsNullOrWhiteSpace(ExchangeApiKeyInput))
        {
            SetError("Borsa API Anahtarını (Key) girin.");
            return;
        }

        if (!ExchangeReadOnlyConfirmed)
        {
            SetError("Güvenlik gereği yalnızca 'Sadece Okuma (Read-Only)' izinli anahtar kullandığınızı onaylamalısınız.");
            return;
        }

        IsBusy = true;
        try
        {
            var exchangeName = SelectedExchangeName;
            var provider = _exchangeProviderRegistry?.Find(exchangeName);
            ExchangeBalanceResult? verifiedResult = null;

            if (provider is { SupportsLiveBalances: true })
            {
                verifiedResult = await provider.FetchReadOnlyBalancesAsync(
                    ExchangeApiKeyInput,
                    ExchangeApiSecretInput,
                    ct);

                if (!verifiedResult.Ok)
                {
                    ClearExchangeBalances();
                    SetError(verifiedResult.Message);
                    return;
                }
            }

            await _apiStore.SaveConnectionAsync(
                CurrentUserEmail,
                exchangeName,
                ApiConnectionScope.UserExchangeReadOnly,
                ExchangeApiKeyInput,
                ExchangeApiSecretInput,
                ExchangeReadOnlyConfirmed,
                ct);

            ExchangeApiKeyInput = "";
            ExchangeApiSecretInput = "";
            ExchangeReadOnlyConfirmed = false;
            await RefreshAsync(ct);

            if (verifiedResult is not null)
            {
                ApplyExchangeBalances(exchangeName, verifiedResult.Balances);
            }

            IsError = false;
            FeedbackMessage = verifiedResult is not null
                ? verifiedResult.Permissions?.WarningMessage is { Length: > 0 } warn
                    ? $"{exchangeName} doğrulandı ve şifrelenerek kaydedildi. {verifiedResult.Balances.Count} varlık yüklendi. Not: {warn}"
                    : $"{exchangeName} (Read-Only) doğrulandı, AES-256-GCM ile şifrelenerek kaydedildi ve {verifiedResult.Balances.Count} varlık yüklendi."
                : $"{exchangeName} (Read-Only) bağlantısı AES-256-GCM ile şifrelenerek kaydedildi.";
        }
        catch (Exception ex)
        {
            SetError(ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void ClearExchangeBalances()
    {
        ExchangeBalances.Clear();
        HasExchangeBalances = false;
    }

    private void ApplyExchangeBalances(string exchangeName, IReadOnlyList<ExchangeAssetBalance> balances)
    {
        ExchangeBalances.Clear();
        foreach (var b in balances)
        {
            var unitTry = ResolveExchangeAssetTryPrice(b.Asset);
            var totalTry = unitTry > 0m ? Math.Round(b.Total * unitTry, 2) : 0m;
            ExchangeBalances.Add(new ExchangeBalanceItemViewModel(b, totalTry));
        }

        ExchangeBalancesTitle = $"{exchangeName} — Canlı Borsa Bakiyeleri (Salt Okunur)";
        HasExchangeBalances = ExchangeBalances.Count > 0;
    }

    private decimal ResolveExchangeAssetTryPrice(string asset)
    {
        if (string.Equals(asset, "TRY", StringComparison.OrdinalIgnoreCase)
            || string.Equals(asset, "TL", StringComparison.OrdinalIgnoreCase))
        {
            return 1m;
        }

        if (_quotesBySymbol.TryGetValue(asset, out var quote) && quote.PriceTry > 0m)
        {
            return quote.PriceTry;
        }

        if (_fxToTry.TryGetValue(asset, out var fx) && fx > 0m)
        {
            return fx;
        }

        if (asset.Equals("USDT", StringComparison.OrdinalIgnoreCase)
            || asset.Equals("USDC", StringComparison.OrdinalIgnoreCase)
            || asset.Equals("FDUSD", StringComparison.OrdinalIgnoreCase))
        {
            return _fxToTry.TryGetValue("USD", out var usd) ? usd : 0m;
        }

        return 0m;
    }

    [RelayCommand]
    private async Task DeleteConnectionAsync(ApiConnectionItemViewModel? item, CancellationToken ct = default)
    {
        if (item is null)
        {
            return;
        }

        await _apiStore.DeleteConnectionAsync(CurrentUserEmail, item.Id, ct);
        await RefreshAsync(ct);
    }

    private string CurrentUserEmail =>
        string.IsNullOrWhiteSpace(_auth.CurrentUserEmail) ? "guest@local" : _auth.CurrentUserEmail;

    private bool CanRun() => !IsBusy;

    private void OnAuthPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AuthViewModel.IsAuthenticated) or nameof(AuthViewModel.CurrentUserEmail))
        {
            _loaded = false;
            RefreshSavedCards();
        }
    }

    private static void MergeStockPortfolioPositions(
        List<ComputedWealthHolding> holdings,
        UserPortfolioSnapshot stockPortfolio,
        Guid defaultPortfolioId,
        IReadOnlyDictionary<Guid, WealthAsset> assetMap,
        IReadOnlyDictionary<string, AssetQuote> quoteMap)
    {
        foreach (var pos in stockPortfolio.Positions)
        {
            if (pos.Quantity <= 0)
            {
                continue;
            }

            decimal currentPriceTry = quoteMap.TryGetValue(pos.Symbol, out var quote) && quote.PriceTry > 0m
                ? quote.PriceTry
                : pos.AverageCost;

            var idx = holdings.FindIndex(h =>
                h.AssetClass == AssetClass.EquityTr
                && string.Equals(h.Symbol, pos.Symbol, StringComparison.OrdinalIgnoreCase));

            if (idx >= 0)
            {
                var existing = holdings[idx];
                var mergedQty = existing.TotalQuantity + pos.Quantity;
                var existingCostTry = existing.TotalQuantity * existing.AvgCostTry;
                var stockCostTry = pos.Quantity * pos.AverageCost;
                var mergedCostTry = existingCostTry + stockCostTry;
                var mergedAvgCostTry = mergedQty > 0m ? Math.Round(mergedCostTry / mergedQty, 4) : 0m;
                var priceTry = existing.CurrentPriceNative > 0m ? existing.CurrentPriceNative : currentPriceTry;
                var mvTry = Math.Round(mergedQty * priceTry, 2);
                var pnlTry = Math.Round(mvTry - mergedCostTry, 2);
                var pnlPct = mergedCostTry > 0m ? (double)(pnlTry / mergedCostTry * 100m) : 0.0;

                holdings[idx] = existing with
                {
                    TotalQuantity = mergedQty,
                    AvgCostNative = mergedAvgCostTry,
                    AvgCostTry = mergedAvgCostTry,
                    CurrentPriceNative = priceTry,
                    MarketValueNative = mvTry,
                    MarketValueTry = mvTry,
                    UnrealizedPnlNative = pnlTry,
                    UnrealizedPnlPercentNative = pnlPct,
                    UnrealizedPnlTry = pnlTry,
                    UnrealizedPnlPercentTry = pnlPct,
                };
            }
            else
            {
                var assetMatch = assetMap.Values.FirstOrDefault(a =>
                    a.AssetClass == AssetClass.EquityTr
                    && string.Equals(a.Symbol, pos.Symbol, StringComparison.OrdinalIgnoreCase));
                var mvTry = Math.Round(pos.Quantity * currentPriceTry, 2);
                var costTry = pos.Quantity * pos.AverageCost;
                var pnlTry = Math.Round(mvTry - costTry, 2);
                var pnlPct = costTry > 0m ? (double)(pnlTry / costTry * 100m) : 0.0;

                holdings.Add(new ComputedWealthHolding(
                    defaultPortfolioId,
                    assetMatch?.Id ?? Guid.Empty,
                    pos.Symbol,
                    assetMatch?.Name ?? pos.Symbol,
                    AssetClass.EquityTr,
                    AssetCategoryGroup.SermayePiyasasi,
                    "TRY",
                    pos.Quantity,
                    pos.AverageCost,
                    pos.AverageCost,
                    currentPriceTry,
                    1m,
                    mvTry,
                    mvTry,
                    pnlTry,
                    pnlPct,
                    pnlTry,
                    pnlPct,
                    0m,
                    0m,
                    0m));
            }
        }
    }

    private void ApplyHoldingsAndTransactionsFilter()
    {
        Holdings.Clear();
        IEnumerable<ComputedWealthHolding> filteredHoldings = SelectedFilterAssetClass is { } cls
            ? _allComputedHoldings.Where(h => h.AssetClass == cls)
            : _allComputedHoldings;

        foreach (var h in filteredHoldings)
        {
            Holdings.Add(new WealthHoldingItemViewModel(h));
        }
        HasHoldings = Holdings.Count > 0;

        Transactions.Clear();
        IEnumerable<WealthTransaction> filteredTx = SelectedFilterAssetClass is { } txCls
            ? _allLoadedTransactions.Where(tx => _assetMap.TryGetValue(tx.AssetId, out var asset) && asset.AssetClass == txCls)
            : _allLoadedTransactions;

        var rows = new List<WealthTransactionRowViewModel>();
        foreach (var tx in filteredTx)
        {
            var sym = _assetMap.TryGetValue(tx.AssetId, out var a) ? a.Symbol : "—";
            rows.Add(new WealthTransactionRowViewModel(tx, sym));
        }

        if (SelectedFilterAssetClass is null or AssetClass.EquityTr)
        {
            foreach (var ptx in _portfolioTransactions)
            {
                rows.Add(WealthTransactionRowViewModel.FromPortfolioTransaction(ptx));
            }
        }

        foreach (var row in rows.OrderByDescending(r => r.TimestampUtc).Take(60))
        {
            Transactions.Add(row);
        }
        HasTransactions = Transactions.Count > 0;
    }

    private void SyncQuickFilterStates()
    {
        foreach (var item in QuickFilters)
        {
            item.IsActive = item.AssetClass == SelectedFilterAssetClass;
        }
    }

    private void ApplyAssetClassFilter()
    {
        var prevAssetId = SelectedAsset?.Id;
        var cls = SelectedAssetClassOption.AssetClass;
        FilteredAssets.Clear();

        IEnumerable<WealthAsset> assets = _allAssets.Where(a => a.AssetClass == cls);
        if (cls == AssetClass.Gold)
        {
            assets = assets
                .OrderBy(a => a.Symbol.ToUpperInvariant() switch
                {
                    "XAU_GR" => 0,
                    "XAU_CEYREK" => 1,
                    "XAU_TAM" => 2,
                    "ALTIN.S1" => 3,
                    _ => 4,
                })
                .ThenBy(a => a.Symbol, StringComparer.OrdinalIgnoreCase);
        }

        foreach (var asset in assets)
        {
            FilteredAssets.Add(asset);
        }

        if (FilteredAssets.Count > 0)
        {
            SelectedAsset = FilteredAssets.FirstOrDefault(a => a.Id == prevAssetId) ?? FilteredAssets[0];
        }
    }

    private TermDepositCalculation CalculateSim()
    {
        var principal = TryParseDecimal(SimPrincipalText, out var p) ? p : 0m;
        var rate = TryParseDecimal(SimAnnualRateText, out var r) ? r : 0m;
        var days = int.TryParse(SimDaysText?.Trim(), out var d) ? d : 0;
        var tax = TryParseDecimal(SimWithholdingTaxText, out var t) ? t : 10m;
        return WealthCalculators.CalculateTermDepositNetReturn(principal, rate, days, tax);
    }

    private void UpdateFxSummary(IReadOnlyList<FxRate> fxList)
    {
        if (fxList.Count == 0)
        {
            FxStatusSummary = "Canlı kur henüz çekilmedi — sağ üstten \"Kurları & Fiyatları Güncelle\"ye basın.";
            return;
        }

        var parts = fxList.Select(r => string.Create(Turkish, $"{r.BaseCurrency}: {r.Rate:N2} ₺")).ToList();
        var src = fxList[0].Source;
        FxStatusSummary = string.Create(Turkish, $"{src} ({fxList[0].RateDate:dd.MM.yyyy}): ") + string.Join(" · ", parts);
    }

    private void UpdateLiveTickers(IReadOnlyDictionary<string, decimal> fxMap, IReadOnlyDictionary<string, AssetQuote> quoteMap)
    {
        LiveTickers.Clear();
        string[] highlightSymbols = ["USD", "EUR", "GBP", "XAU_GR", "XAU_CEYREK", "ALTIN.S1", "BTC", "ETH", "AAPL"];
        foreach (var sym in highlightSymbols)
        {
            if (quoteMap.TryGetValue(sym, out var q))
            {
                string valText = string.Equals(q.Currency, "USD", StringComparison.OrdinalIgnoreCase) && q.AssetClass != AssetClass.Forex
                    ? string.Create(Turkish, $"${q.Price:N2}")
                    : string.Create(Turkish, $"{q.PriceTry:N2} TL");
                LiveTickers.Add(new LiveTickerItemViewModel(sym, valText, q.ChangePercent, q.Source));
            }
            else if (fxMap.TryGetValue(sym, out var rate))
            {
                LiveTickers.Add(new LiveTickerItemViewModel(sym, string.Create(Turkish, $"{rate:N2} TL"), 0.0, "Kur"));
            }
        }
    }

    private string FormatConverted(decimal amountTry, IReadOnlyDictionary<string, decimal> fxMap)
    {
        var rate = WealthCalculators.ResolveCurrencyRate(SelectedBaseCurrency, fxMap);
        var converted = rate > 0m ? amountTry / rate : amountTry;
        return FormatMoney(converted, SelectedBaseCurrency);
    }

    private string FormatConvertedSigned(decimal amountTry, IReadOnlyDictionary<string, decimal> fxMap)
    {
        var rate = WealthCalculators.ResolveCurrencyRate(SelectedBaseCurrency, fxMap);
        var converted = rate > 0m ? amountTry / rate : amountTry;
        var sign = converted > 0m ? "+" : converted < 0m ? "-" : "";
        return $"{sign}{FormatMoney(Math.Abs(converted), SelectedBaseCurrency)}";
    }

    internal static string FormatMoney(decimal amount, string currency) => currency.ToUpperInvariant() switch
    {
        "USD" => string.Format(Turkish, "${0:N2}", amount),
        "EUR" => string.Format(Turkish, "€{0:N2}", amount),
        "GBP" => string.Format(Turkish, "£{0:N2}", amount),
        _ => string.Format(Turkish, "{0:N2} TL", amount),
    };

    private static string FormatSignedPercent(double percent) => percent switch
    {
        > 0.0001 => string.Format(Turkish, "+%{0:0.00}", percent),
        < -0.0001 => string.Format(Turkish, "-%{0:0.00}", Math.Abs(percent)),
        _ => "%0,00",
    };

    internal static bool TryParseDecimal(string? input, out decimal value)
    {
        value = 0m;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var cleaned = input.Trim().Replace(" ", "");
        if (cleaned.Contains(',') && cleaned.Contains('.'))
        {
            return decimal.TryParse(cleaned, NumberStyles.Number, Turkish, out value);
        }

        if (cleaned.Contains(','))
        {
            return decimal.TryParse(cleaned, NumberStyles.Number, Turkish, out value);
        }

        return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out value);
    }

    private void SetError(string message)
    {
        IsError = true;
        FeedbackMessage = message;
    }

    private void ClearFeedback()
    {
        IsError = false;
        FeedbackMessage = null;
    }
}

public sealed record WealthAssetClassChoice(AssetClass AssetClass, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record WealthTxTypeChoice(WealthTransactionType TxType, string DisplayName)
{
    public override string ToString() => DisplayName;
}

public sealed record WealthPortfolioItem(Guid? Id, string Name)
{
    public override string ToString() => Name;
}

public sealed record LiveTickerItemViewModel(string Symbol, string PriceText, double ChangePercent, string Source)
{
    public string ChangeText => ChangePercent switch
    {
        > 0.001 => string.Create(WealthViewModel.Turkish, $"▲ %{ChangePercent:0.0}"),
        < -0.001 => string.Create(WealthViewModel.Turkish, $"▼ %{Math.Abs(ChangePercent):0.0}"),
        _ => "—",
    };

    public bool IsUp => ChangePercent > 0.001;
    public bool IsDown => ChangePercent < -0.001;
}

public sealed record CategorySummaryItemViewModel(string Title, string ValueText, string DetailText);

public sealed class WealthHoldingItemViewModel(ComputedWealthHolding h)
{
    public string Symbol => h.Symbol;
    public string Name => h.Name;
    public string ClassName => WealthAssetMetadata.GetAssetClassDisplayName(h.AssetClass);
    public string QuantityText => string.Format(WealthViewModel.Turkish, "{0:N4}", h.TotalQuantity).TrimEnd('0').TrimEnd(',');
    public string AvgCostNativeText => WealthViewModel.FormatMoney(h.AvgCostNative, h.Currency);
    public string AvgCostTryText => WealthViewModel.FormatMoney(h.AvgCostTry, "TRY");
    public string MarketValueNativeText => WealthViewModel.FormatMoney(h.MarketValueNative, h.Currency);
    public string MarketValueTryText => WealthViewModel.FormatMoney(h.MarketValueTry, "TRY");
    public string PnlNativeText => string.Equals(h.Currency, "TRY", StringComparison.OrdinalIgnoreCase)
        ? "—"
        : string.Create(WealthViewModel.Turkish, $"{(h.UnrealizedPnlNative >= 0 ? "+" : "-")}{WealthViewModel.FormatMoney(Math.Abs(h.UnrealizedPnlNative), h.Currency)} (%{h.UnrealizedPnlPercentNative:0.0})");
    public string PnlTryText => string.Create(WealthViewModel.Turkish, $"{(h.UnrealizedPnlTry >= 0 ? "+" : "-")}{WealthViewModel.FormatMoney(Math.Abs(h.UnrealizedPnlTry), "TRY")} (%{h.UnrealizedPnlPercentTry:0.0})");
    public string ExtraNote => h.AssetClass switch
    {
        AssetClass.TermDeposit when h.ProjectedNetYieldTry > 0m => $"Vade Net Faiz: +{WealthViewModel.FormatMoney(h.ProjectedNetYieldTry, "TRY")}",
        AssetClass.BesOks when h.StateContributionTry > 0m => $"Devlet Katkısı: +{WealthViewModel.FormatMoney(h.StateContributionTry, "TRY")}",
        _ => "",
    };

    public bool IsUp => h.UnrealizedPnlTry > 0m;
    public bool IsDown => h.UnrealizedPnlTry < 0m;
}

public sealed class WealthTransactionRowViewModel
{
    public WealthTransactionRowViewModel(WealthTransaction tx, string symbol)
    {
        Id = tx.Id;
        TimestampUtc = tx.ExecutedAtUtc;
        TimestampText = tx.ExecutedAtUtc.ToLocalTime().ToString("dd.MM HH:mm", WealthViewModel.Turkish);
        TypeText = WealthAssetMetadata.GetTransactionTypeDisplayName(tx.TransactionType);
        Symbol = symbol;
        QuantityText = string.Format(WealthViewModel.Turkish, "{0:N4}", tx.Quantity).TrimEnd('0').TrimEnd(',');
        UnitPriceText = WealthViewModel.FormatMoney(tx.UnitPrice, tx.TransactionCurrency);
        FxRateText = string.Format(WealthViewModel.Turkish, "{0:N2} ₺", tx.FxRateToTry);
        TotalTryText = WealthViewModel.FormatMoney(Math.Round(tx.Quantity * tx.UnitPrice * tx.FxRateToTry, 2), "TRY");
        Notes = tx.Notes ?? "—";
        HasNotes = !string.IsNullOrWhiteSpace(tx.Notes);
        IsPositiveFlow = tx.TransactionType is WealthTransactionType.Buy or WealthTransactionType.Deposit or WealthTransactionType.Dividend or WealthTransactionType.Interest;
        CanDelete = true;
    }

    private WealthTransactionRowViewModel(PortfolioTransaction tx)
    {
        Id = tx.Id;
        TimestampUtc = tx.TimestampUtc;
        TimestampText = tx.TimestampUtc.ToLocalTime().ToString("dd.MM HH:mm", WealthViewModel.Turkish);
        TypeText = tx.Type switch
        {
            TradeType.Buy => "ALIM",
            TradeType.Sell => "SATIM",
            _ => "YÜKLEME",
        };
        Symbol = string.IsNullOrWhiteSpace(tx.Symbol) ? "TRY" : tx.Symbol;
        QuantityText = tx.Quantity > 0 ? string.Format(WealthViewModel.Turkish, "{0:N0}", tx.Quantity) : "—";
        UnitPriceText = WealthViewModel.FormatMoney(tx.UnitPrice, "TRY");
        FxRateText = "1,00 ₺";
        TotalTryText = WealthViewModel.FormatMoney(tx.TotalAmount, "TRY");
        var paymentLabel = string.IsNullOrWhiteSpace(tx.PaymentMethod) ? "Portföy" : $"Portföy · {tx.PaymentMethod}";
        Notes = paymentLabel;
        HasNotes = true;
        IsPositiveFlow = tx.Type is TradeType.Buy or TradeType.Deposit;
        CanDelete = false;
    }

    public static WealthTransactionRowViewModel FromPortfolioTransaction(PortfolioTransaction tx) => new(tx);

    public Guid Id { get; }
    public DateTime TimestampUtc { get; }
    public string TimestampText { get; }
    public string TypeText { get; }
    public string Symbol { get; }
    public string QuantityText { get; }
    public string UnitPriceText { get; }
    public string FxRateText { get; }
    public string TotalTryText { get; }
    public string Notes { get; }
    public bool HasNotes { get; }
    public bool IsPositiveFlow { get; }
    public bool CanDelete { get; }
}

public sealed class WealthLiabilityItemViewModel(WealthLiability l, decimal principalTry)
{
    public Guid Id => l.Id;
    public string Title => l.Title;
    public string PrincipalNativeText => WealthViewModel.FormatMoney(l.PrincipalAmount, l.Currency);
    public string PrincipalTryText => WealthViewModel.FormatMoney(principalTry, "TRY");
    public string MonthlyText => string.Create(WealthViewModel.Turkish, $"{WealthViewModel.FormatMoney(l.MonthlyPayment, l.Currency)}/ay (%{l.InterestRate:0.00})");
    public string InstallmentInfoText => string.Create(WealthViewModel.Turkish, $"{l.RemainingInstallments} taksit · {l.NextPaymentDate:dd.MM.yyyy}");
}

public sealed class ApiConnectionItemViewModel(ApiConnection c)
{
    public Guid Id => c.Id;
    public ApiConnectionScope Scope => c.Scope;
    public string ProviderName => c.ProviderName;
    public string ScopeText => c.Scope == ApiConnectionScope.SystemProvider ? "Sistem (.env)" : "Borsa (Read-Only)";
    public string MaskedKey => c.MaskedKey;
    public string StatusText => c.IsReadOnlyConfirmed ? "AES-256 Şifreli · Salt Okunur" : "AES-256 Şifreli";
}

public sealed class ExchangeBalanceItemViewModel(ExchangeAssetBalance balance, decimal totalValueTry)
{
    public string Asset => balance.Asset;
    public string FreeText => FormatCryptoAmount(balance.Free);
    public string LockedText => FormatCryptoAmount(balance.Locked);
    public string TotalText => FormatCryptoAmount(balance.Total);
    public string TotalTryText => totalValueTry > 0m ? WealthViewModel.FormatMoney(totalValueTry, "TRY") : "—";

    private static string FormatCryptoAmount(decimal value)
    {
        if (value == 0m)
        {
            return "0";
        }

        var formatted = string.Format(WealthViewModel.Turkish, "{0:N8}", value);
        return formatted.TrimEnd('0').TrimEnd(',');
    }
}

public sealed partial class WealthQuickFilterItem(string key, string label, AssetClass? assetClass) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;
    public AssetClass? AssetClass { get; } = assetClass;

    [ObservableProperty]
    private bool _isActive;
}
