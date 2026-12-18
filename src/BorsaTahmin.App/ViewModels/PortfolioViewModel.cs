using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Simülasyon portföyü: 0 TL başlangıç nakdi, kart bilgileriyle hisse alımı, kayıtlı kart yönetimi, pozisyonlar ve işlem geçmişi.</summary>
public sealed partial class PortfolioViewModel : ViewModelBase, IRecipient<DataRefreshedMessage>
{
    internal static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private static readonly string[] CoreWealthSymbols =
        ["XAU_GR", "XAU_CEYREK", "XAU_TAM", "ALTIN.S1", "USD", "EUR", "GBP", "BTC", "ETH", "AAPL"];

    private readonly AuthViewModel _auth;
    private readonly IPortfolioService _portfolioService;
    private readonly StockListViewModel _stockList;
    private readonly AppOptions _options;
    private readonly ILogger<PortfolioViewModel> _logger;
    private readonly IWealthRepository? _wealthRepo;
    private readonly HashSet<string> _bistSymbols;

    private UserPortfolioSnapshot? _snapshot;
    private int _wealthLoadVersion;
    private Dictionary<string, WealthAsset> _wealthAssetsBySymbol = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<Guid, WealthAsset> _wealthAssetsById = [];
    private Dictionary<string, AssetQuote> _wealthQuotesBySymbol = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, decimal> _wealthFxToTry = new(StringComparer.OrdinalIgnoreCase);
    private List<ComputedWealthHolding> _wealthHoldings = [];
    private List<WealthTransaction> _wealthTransactions = [];
    private WealthLedgerSummary _wealthLedger = new([], new Dictionary<Guid, decimal>(), 0m, 0m, 0m);
    private PortfolioPositionItemViewModel? _activeWealthSellTarget;
    private bool _syncingTradableAsset;

    public PortfolioViewModel(
        IMessenger messenger,
        AuthViewModel auth,
        IPortfolioService portfolioService,
        StockListViewModel stockList,
        IOptions<AppOptions> options,
        ILogger<PortfolioViewModel> logger,
        IWealthRepository? wealthRepo = null) : base(messenger)
    {
        _auth = auth;
        _portfolioService = portfolioService;
        _stockList = stockList;
        _options = options.Value;
        _logger = logger;
        _wealthRepo = wealthRepo;

        var initialSymbols = _options.Stocks
            .Where(s => !s.IsIndex && !string.IsNullOrWhiteSpace(s.Symbol))
            .Select(s => s.Symbol)
            .ToList();
        _bistSymbols = new HashSet<string>(initialSymbols, StringComparer.OrdinalIgnoreCase);
        TradableSymbols = new ObservableCollection<string>(initialSymbols);

        _selectedSymbol = TradableSymbols.FirstOrDefault() ?? "THYAO";

        _auth.PropertyChanged += OnAuthPropertyChanged;
        _stockList.QuotesRefreshed += OnQuotesRefreshed;

        Refresh();
    }

    public ObservableCollection<string> TradableSymbols { get; }

    public ObservableCollection<TradableAssetItem> TradableAssets { get; } = [];

    [ObservableProperty]
    private TradableAssetItem? _selectedTradableAsset;

    public ObservableCollection<PortfolioPositionItemViewModel> Positions { get; } = [];

    public ObservableCollection<PortfolioTransactionItemViewModel> Transactions { get; } = [];

    public ObservableCollection<SavedCardItemViewModel> SavedCards { get; } = [];

    [ObservableProperty]
    private bool _hasPositions;

    [ObservableProperty]
    private bool _hasTransactions;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoSavedCards), nameof(ShowOrderNewCardFields), nameof(SavedCardsHeaderText))]
    private bool _hasSavedCards;

    public bool HasNoSavedCards => !HasSavedCards;

    public string SavedCardsHeaderText => $"Kayıtlı Kartlarım ({SavedCards.Count})";

    [ObservableProperty]
    private string _totalValueText = "0,00 TL";

    [ObservableProperty]
    private string _cashBalanceText = "0,00 TL";

    [ObservableProperty]
    private string _holdingsValueText = "0,00 TL";

    [ObservableProperty]
    private string _totalPnlText = "0,00 TL (%0,00)";

    [ObservableProperty]
    private bool _isTotalPnlPositive;

    [ObservableProperty]
    private bool _isTotalPnlNegative;

    [ObservableProperty]
    private string _realizedPnlText = "Gerçekleşen K/Z: 0,00 TL";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSellMode), nameof(ShowOrderNewCardFields), nameof(SubmitTradeButtonText), nameof(OrderTotalText), nameof(OrderPreviewHint))]
    private bool _isBuyMode = true;

    public bool IsSellMode => !IsBuyMode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UseSavedCardForOrder), nameof(ShowOrderNewCardFields))]
    private bool _useNewCardForOrder = true;

    public bool UseSavedCardForOrder => !UseNewCardForOrder;

    public bool ShowOrderNewCardFields => IsBuyMode && (!HasSavedCards || UseNewCardForOrder);

    [ObservableProperty]
    private SavedCardItemViewModel? _selectedOrderCard;

    [ObservableProperty]
    private string _orderCardHolderName = "";

    [ObservableProperty]
    private string _orderCardNumber = "";

    [ObservableProperty]
    private string _orderCardExpiry = "";

    [ObservableProperty]
    private string _orderCardCvv = "";

    [ObservableProperty]
    private string _orderCardNickname = "";

    [ObservableProperty]
    private bool _saveOrderCard = true;

    private bool IsSelectedSymbolWealthAsset =>
        (_activeWealthSellTarget is not null && string.Equals(_activeWealthSellTarget.Symbol, SelectedSymbol, StringComparison.OrdinalIgnoreCase))
        || (!string.IsNullOrWhiteSpace(SelectedSymbol)
            && !_bistSymbols.Contains(SelectedSymbol)
            && _wealthAssetsBySymbol.ContainsKey(SelectedSymbol));

    public string SubmitTradeButtonText => (IsBuyMode, IsSelectedSymbolWealthAsset) switch
    {
        (true, true) => "Kart ile Varlık Al",
        (true, false) => "Kart ile Hisse Al",
        (false, true) => "Varlık Sat",
        (false, false) => "Hisse Sat",
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedStockName), nameof(SelectedStockMarketPriceText), nameof(SelectedStockOwnedText), nameof(OrderTotalText), nameof(OrderPreviewHint), nameof(SubmitTradeButtonText))]
    private string _selectedSymbol;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OrderTotalText), nameof(OrderPreviewHint))]
    private string _quantityText = "10";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OrderTotalText), nameof(OrderPreviewHint))]
    private string _unitPriceText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedback))]
    private string? _feedbackMessage;

    [ObservableProperty]
    private bool _isError;

    public bool HasFeedback => !string.IsNullOrWhiteSpace(FeedbackMessage);

    // Kayıtlı kartlarım / yeni kart ekleme alanları (sağ üst)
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
    [NotifyPropertyChangedFor(nameof(HasCardFeedback))]
    private string? _cardFeedbackMessage;

    [ObservableProperty]
    private bool _isCardError;

    public bool HasCardFeedback => !string.IsNullOrWhiteSpace(CardFeedbackMessage);

    [ObservableProperty]
    private bool _isResetConfirming;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExecuteTradeCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveNewCardCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSavedCardCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmResetCommand))]
    private bool _isBusy;

    public string SelectedStockName =>
        FindStockOption(SelectedSymbol)?.Name
        ?? (_wealthAssetsBySymbol.TryGetValue(SelectedSymbol ?? string.Empty, out var asset) ? asset.Name : null)
        ?? SelectedSymbol
        ?? string.Empty;

    public string SelectedStockMarketPriceText
    {
        get
        {
            var price = ResolveMarketPrice(SelectedSymbol);
            return price is { } p
                ? $"Güncel fiyat: {FormatMoney(p)}"
                : "Güncel fiyat: — (fiyatı elle girebilirsiniz)";
        }
    }

    public string SelectedStockOwnedText
    {
        get
        {
            var qty = GetOwnedQuantity(SelectedSymbol);
            return qty > 0m ? $"Eldeki: {FormatEditableQuantity(qty)}" : "Eldeki: 0";
        }
    }

    public string OrderTotalText
    {
        get
        {
            if (TryParseDecimalQuantity(QuantityText, out var qty) && TryParsePrice(UnitPriceText, out var price))
            {
                return FormatMoney(Math.Round(qty * price, 2));
            }

            return "—";
        }
    }

    public string OrderPreviewHint
    {
        get
        {
            if (!TryParseDecimalQuantity(QuantityText, out var qty) || !TryParsePrice(UnitPriceText, out var price))
            {
                return IsBuyMode
                    ? "Alım tutarı seçilen veya girilen karttan tahsil edilir."
                    : SelectedStockOwnedText;
            }

            var total = Math.Round(qty * price, 2);
            if (IsBuyMode)
            {
                return $"Karttan tahsil edilecek tutar: {FormatMoney(total)}";
            }

            var ownedQty = GetOwnedQuantity(SelectedSymbol);
            if (ownedQty < qty)
            {
                return $"Yetersiz miktar ({SelectedStockOwnedText})";
            }

            var avgCost = GetAverageCostTry(SelectedSymbol);
            var estPnl = Math.Round((price - avgCost) * qty, 2);
            return $"Tahmini K/Z: {FormatSignedMoney(estPnl)}";
        }
    }

    public void Receive(DataRefreshedMessage message) => Refresh();

    public void Refresh()
    {
        RefreshStockSnapshotCore();
        if (_wealthRepo is not null && !string.IsNullOrWhiteSpace(_auth.CurrentUserEmail))
        {
            _ = RefreshWealthCoreAsync();
        }
    }

    public async Task RefreshAsync(CancellationToken ct = default)
    {
        RefreshStockSnapshotCore();
        await RefreshWealthCoreAsync(ct);
    }

    private void RefreshStockSnapshotCore()
    {
        var email = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            _snapshot = null;
            ClearWealthCaches();
            Positions.Clear();
            Transactions.Clear();
            SavedCards.Clear();
            SelectedOrderCard = null;
            UseNewCardForOrder = true;
            HasPositions = false;
            HasTransactions = false;
            HasSavedCards = false;
            TotalValueText = FormatMoney(LocalPortfolioService.DefaultInitialCash);
            CashBalanceText = FormatMoney(LocalPortfolioService.DefaultInitialCash);
            HoldingsValueText = FormatMoney(0m);
            TotalPnlText = "0,00 TL (%0,00)";
            IsTotalPnlPositive = false;
            IsTotalPnlNegative = false;
            RealizedPnlText = "Gerçekleşen K/Z: 0,00 TL";
            IsResetConfirming = false;
            ClearFeedback();
            ClearCardFeedback();
            NotifyOrderDerivedProperties();
            return;
        }

        _snapshot = _portfolioService.GetPortfolio(email);

        var prevOrderCardId = SelectedOrderCard?.Id;
        var hadCardsBefore = SavedCards.Count > 0;

        SavedCards.Clear();
        foreach (var card in _snapshot.Cards)
        {
            SavedCards.Add(new SavedCardItemViewModel(card));
        }

        HasSavedCards = SavedCards.Count > 0;
        OnPropertyChanged(nameof(SavedCardsHeaderText));

        if (HasSavedCards)
        {
            SelectedOrderCard = SavedCards.FirstOrDefault(c => c.Id == prevOrderCardId) ?? SavedCards[0];
            if (!hadCardsBefore)
            {
                UseNewCardForOrder = false;
            }
        }
        else
        {
            SelectedOrderCard = null;
            UseNewCardForOrder = true;
        }

        RebuildMergedPositionsTransactionsAndKpis();

        if (string.IsNullOrWhiteSpace(UnitPriceText) && ResolveMarketPrice(SelectedSymbol) is { } latestPrice)
        {
            UnitPriceText = latestPrice.ToString("0.00", Turkish);
        }

        NotifyOrderDerivedProperties();
    }

    private async Task RefreshWealthCoreAsync(CancellationToken ct = default)
    {
        var version = Interlocked.Increment(ref _wealthLoadVersion);
        var email = _auth.CurrentUserEmail;
        if (_wealthRepo is null || string.IsNullOrWhiteSpace(email))
        {
            ClearWealthCaches();
            RebuildMergedPositionsTransactionsAndKpis();
            NotifyOrderDerivedProperties();
            return;
        }

        try
        {
            await _wealthRepo.EnsureSeedCatalogAsync(ct);

            var assetsTask = _wealthRepo.GetAssetsAsync(ct);
            var fxTask = _wealthRepo.GetFxRatesAsync(ct);
            var quotesTask = _wealthRepo.GetAssetQuotesAsync(ct);
            var txTask = _wealthRepo.GetTransactionsAsync(email, null, ct);

            await Task.WhenAll(assetsTask, fxTask, quotesTask, txTask);

            if (version != _wealthLoadVersion)
            {
                return;
            }

            var assets = await assetsTask;
            var fxList = await fxTask;
            var quoteList = await quotesTask;
            var txList = await txTask;

            var fxMap = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["TRY"] = 1m };
            foreach (var r in fxList)
            {
                if (r.Rate > 0m)
                {
                    fxMap[r.BaseCurrency] = r.Rate;
                }
            }

            var quoteMap = new Dictionary<string, AssetQuote>(StringComparer.OrdinalIgnoreCase);
            foreach (var q in quoteList)
            {
                quoteMap[q.Symbol] = q;
            }

            var assetById = assets.ToDictionary(a => a.Id);
            var assetBySymbol = new Dictionary<string, WealthAsset>(StringComparer.OrdinalIgnoreCase);
            foreach (var a in assets)
            {
                assetBySymbol[a.Symbol] = a;
            }

            var ledger = WealthCalculators.ComputeLedgerSummary(txList, assetById, quoteMap, fxMap);
            var holdings = ledger.Holdings.ToList();

            _wealthFxToTry = fxMap;
            _wealthQuotesBySymbol = quoteMap;
            _wealthAssetsById = assetById;
            _wealthAssetsBySymbol = assetBySymbol;
            _wealthLedger = ledger;
            _wealthHoldings = holdings;
            _wealthTransactions = txList.ToList();

            SyncTradableSymbols(holdings, assetBySymbol);
            RebuildMergedPositionsTransactionsAndKpis();

            if (string.IsNullOrWhiteSpace(UnitPriceText) && ResolveMarketPrice(SelectedSymbol) is { } latestPrice)
            {
                UnitPriceText = latestPrice.ToString("0.00", Turkish);
            }

            NotifyOrderDerivedProperties();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Varlıklarım pozisyonları Portföy ekranıyla birleştirilemedi");
        }
    }

    private void ClearWealthCaches()
    {
        _wealthFxToTry = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        _wealthQuotesBySymbol = new Dictionary<string, AssetQuote>(StringComparer.OrdinalIgnoreCase);
        _wealthAssetsById = [];
        _wealthAssetsBySymbol = new Dictionary<string, WealthAsset>(StringComparer.OrdinalIgnoreCase);
        _wealthHoldings = [];
        _wealthTransactions = [];
        _wealthLedger = new([], new Dictionary<Guid, decimal>(), 0m, 0m, 0m);
        _activeWealthSellTarget = null;
    }

    private void SyncTradableSymbols(IReadOnlyList<ComputedWealthHolding> holdings, IReadOnlyDictionary<string, WealthAsset> assetBySymbol)
    {
        var currentSelected = SelectedSymbol;
        foreach (var sym in CoreWealthSymbols)
        {
            if (assetBySymbol.ContainsKey(sym) && !TradableSymbols.Contains(sym))
            {
                TradableSymbols.Add(sym);
            }
        }

        foreach (var h in holdings)
        {
            if (!TradableSymbols.Contains(h.Symbol))
            {
                TradableSymbols.Add(h.Symbol);
            }
        }

        if (!string.IsNullOrWhiteSpace(currentSelected) && !string.Equals(SelectedSymbol, currentSelected, StringComparison.Ordinal))
        {
            SelectedSymbol = currentSelected;
        }
    }

    private void RebuildMergedPositionsTransactionsAndKpis()
    {
        Positions.Clear();
        decimal stockHoldingsValue = 0m;
        decimal wealthHoldingsValue = 0m;

        if (_snapshot is not null)
        {
            foreach (var pos in _snapshot.Positions)
            {
                var marketPrice = ResolveMarketPrice(pos.Symbol) ?? pos.AverageCost;
                var marketValue = Math.Round(pos.Quantity * marketPrice, 2);
                var costBasis = pos.Quantity * pos.AverageCost;
                var pnl = Math.Round(marketValue - costBasis, 2);
                var pnlPct = costBasis > 0m ? (double)(pnl / costBasis * 100m) : 0.0;
                stockHoldingsValue += marketValue;

                Positions.Add(new PortfolioPositionItemViewModel(
                    pos.Symbol,
                    FindStockOption(pos.Symbol)?.Name ?? pos.Symbol,
                    pos.Quantity,
                    pos.AverageCost,
                    marketPrice,
                    marketValue,
                    pnl,
                    pnlPct,
                    CategoryLabel: "BIST Hisse",
                    IsWealthPosition: false));
            }
        }

        foreach (var h in _wealthHoldings)
        {
            var currentPriceTry = Math.Round(h.CurrentPriceNative * h.CurrentFxToTry, 2);
            wealthHoldingsValue += h.MarketValueTry;

            Positions.Add(new PortfolioPositionItemViewModel(
                h.Symbol,
                h.Name,
                h.TotalQuantity,
                h.AvgCostTry,
                currentPriceTry,
                h.MarketValueTry,
                h.UnrealizedPnlTry,
                h.UnrealizedPnlPercentTry,
                CategoryLabel: WealthAssetMetadata.GetAssetClassDisplayName(h.AssetClass),
                IsWealthPosition: true,
                WealthAssetId: h.AssetId,
                WealthPortfolioId: h.PortfolioId,
                Currency: h.Currency,
                CurrentFxToTry: h.CurrentFxToTry,
                CurrentPriceNative: h.CurrentPriceNative));
        }

        HasPositions = Positions.Count > 0;

        Transactions.Clear();
        decimal realizedSum = 0m;
        var mergedTransactions = new List<PortfolioTransactionItemViewModel>();

        if (_snapshot is not null)
        {
            foreach (var tx in _snapshot.Transactions)
            {
                if (tx.RealizedPnl.HasValue)
                {
                    realizedSum += tx.RealizedPnl.Value;
                }

                mergedTransactions.Add(new PortfolioTransactionItemViewModel(tx));
            }
        }

        foreach (var wtx in _wealthTransactions)
        {
            var sym = _wealthAssetsById.TryGetValue(wtx.AssetId, out var a) ? a.Symbol : "—";
            decimal? wRealized = _wealthLedger.RealizedPnlByTransactionId.TryGetValue(wtx.Id, out var pnlVal)
                ? pnlVal
                : null;
            mergedTransactions.Add(PortfolioTransactionItemViewModel.FromWealthTransaction(wtx, sym, wRealized));
        }

        foreach (var item in mergedTransactions.OrderByDescending(t => t.TimestampUtc).Take(50))
        {
            Transactions.Add(item);
        }

        HasTransactions = Transactions.Count > 0;

        var stockCashBalance = _snapshot?.CashBalance ?? LocalPortfolioService.DefaultInitialCash;
        var wealthCashBalance = _wealthLedger.CashProceedsFromSellsTry;
        var cashBalance = Math.Round(stockCashBalance + wealthCashBalance, 2);
        var stockInitialCash = _snapshot?.InitialCash ?? LocalPortfolioService.DefaultInitialCash;
        var totalHoldingsValue = Math.Round(stockHoldingsValue + wealthHoldingsValue, 2);
        var totalValue = Math.Round(cashBalance + totalHoldingsValue, 2);

        var stockPnl = Math.Round((stockCashBalance + stockHoldingsValue) - stockInitialCash, 2);
        var wealthUnrealizedPnl = _wealthHoldings.Sum(h => h.UnrealizedPnlTry);
        var wealthRealizedPnl = _wealthLedger.TotalRealizedPnlTry;
        var totalPnl = Math.Round(stockPnl + wealthUnrealizedPnl + wealthRealizedPnl, 2);
        var totalCostBase = stockInitialCash + _wealthLedger.TotalInvestedTry;
        var totalPnlPct = totalCostBase > 0m ? (double)(totalPnl / totalCostBase * 100m) : 0.0;
        var totalRealizedPnl = Math.Round(realizedSum + wealthRealizedPnl, 2);

        TotalValueText = FormatMoney(totalValue);
        CashBalanceText = FormatMoney(cashBalance);
        HoldingsValueText = FormatMoney(totalHoldingsValue);
        TotalPnlText = $"{FormatSignedMoney(totalPnl)} ({FormatSignedPercent(totalPnlPct)})";
        IsTotalPnlPositive = totalPnl > 0m;
        IsTotalPnlNegative = totalPnl < 0m;
        RealizedPnlText = $"Gerçekleşen K/Z: {FormatSignedMoney(totalRealizedPnl)}";

        RebuildTradableAssets();
    }

    private void RebuildTradableAssets()
    {
        var ownedBySymbol = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
        var nameBySymbol = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var orderedSymbols = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var pos in Positions)
        {
            if (pos.Quantity > 0m)
            {
                ownedBySymbol[pos.Symbol] = ownedBySymbol.GetValueOrDefault(pos.Symbol) + pos.Quantity;
            }

            if (!nameBySymbol.ContainsKey(pos.Symbol) && !string.IsNullOrWhiteSpace(pos.Name))
            {
                nameBySymbol[pos.Symbol] = pos.Name;
            }

            if (seen.Add(pos.Symbol))
            {
                orderedSymbols.Add(pos.Symbol);
            }
        }

        foreach (var sym in TradableSymbols)
        {
            if (seen.Add(sym))
            {
                orderedSymbols.Add(sym);
            }

            if (!nameBySymbol.ContainsKey(sym))
            {
                var optName = FindStockOption(sym)?.Name;
                var assetName = _wealthAssetsBySymbol.TryGetValue(sym, out var wa) ? wa.Name : null;
                nameBySymbol[sym] = optName ?? assetName ?? sym;
            }
        }

        var items = orderedSymbols
            .Select((sym, idx) => new
            {
                Index = idx,
                Item = new TradableAssetItem(
                    sym,
                    nameBySymbol.GetValueOrDefault(sym, sym),
                    ownedBySymbol.GetValueOrDefault(sym, 0m)),
            })
            .OrderByDescending(x => x.Item.OwnedQuantity > 0m)
            .ThenBy(x => x.Index)
            .Select(x => x.Item)
            .ToList();

        _syncingTradableAsset = true;
        try
        {
            TradableAssets.Clear();
            foreach (var item in items)
            {
                TradableAssets.Add(item);
            }

            SelectedTradableAsset = TradableAssets.FirstOrDefault(x =>
                string.Equals(x.Symbol, SelectedSymbol, StringComparison.OrdinalIgnoreCase))
                ?? TradableAssets.FirstOrDefault();
        }
        finally
        {
            _syncingTradableAsset = false;
        }
    }

    partial void OnSelectedTradableAssetChanged(TradableAssetItem? value)
    {
        if (_syncingTradableAsset || value is null)
        {
            return;
        }

        _syncingTradableAsset = true;
        try
        {
            SelectedSymbol = value.Symbol;
        }
        finally
        {
            _syncingTradableAsset = false;
        }
    }

    partial void OnSelectedSymbolChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (_activeWealthSellTarget is not null && !string.Equals(_activeWealthSellTarget.Symbol, value, StringComparison.OrdinalIgnoreCase))
        {
            _activeWealthSellTarget = null;
        }

        if (!_syncingTradableAsset)
        {
            _syncingTradableAsset = true;
            try
            {
                SelectedTradableAsset = TradableAssets.FirstOrDefault(x =>
                    string.Equals(x.Symbol, value, StringComparison.OrdinalIgnoreCase));
            }
            finally
            {
                _syncingTradableAsset = false;
            }
        }

        UnitPriceText = ResolveMarketPrice(value) is { } price
            ? price.ToString("0.00", Turkish)
            : string.Empty;

        ClearFeedback();
        OnPropertyChanged(nameof(SubmitTradeButtonText));
        NotifyOrderDerivedProperties();
    }

    [RelayCommand]
    private void SelectBuyMode()
    {
        IsBuyMode = true;
        ClearFeedback();
    }

    [RelayCommand]
    private void SelectSellMode()
    {
        IsBuyMode = false;
        if (GetOwnedQuantity(SelectedSymbol) <= 0m && Positions.Count > 0)
        {
            PrepareSellPosition(Positions[0]);
            return;
        }

        ClearFeedback();
    }

    [RelayCommand]
    private void SelectUseSavedCardForOrder()
    {
        if (HasSavedCards)
        {
            UseNewCardForOrder = false;
            SelectedOrderCard ??= SavedCards[0];
        }
        ClearFeedback();
    }

    [RelayCommand]
    private void SelectUseNewCardForOrder()
    {
        UseNewCardForOrder = true;
        ClearFeedback();
    }

    [RelayCommand]
    private void AddQuantity(string deltaText)
    {
        if (!int.TryParse(deltaText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var delta) || delta <= 0)
        {
            return;
        }

        var current = TryParseDecimalQuantity(QuantityText, out var q) ? q : 0m;
        QuantityText = FormatEditableQuantity(current + delta);
    }

    [RelayCommand]
    private void UseMaxQuantity()
    {
        if (!IsBuyMode)
        {
            QuantityText = FormatEditableQuantity(GetOwnedQuantity(SelectedSymbol));
        }
    }

    [RelayCommand]
    private void UseLatestPrice()
    {
        if (ResolveMarketPrice(SelectedSymbol) is { } price)
        {
            UnitPriceText = price.ToString("0.00", Turkish);
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task ExecuteTradeAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        var email = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            SetError("İşlem yapabilmek için oturum açmalısınız.");
            return;
        }

        if (string.IsNullOrWhiteSpace(SelectedSymbol))
        {
            SetError("Lütfen bir hisse veya varlık seçin.");
            return;
        }

        if (!TryParsePrice(UnitPriceText, out var unitPrice))
        {
            SetError("Geçerli bir birim fiyat girin (ör. 290,50).");
            return;
        }

        if (IsSelectedSymbolWealthAsset && _wealthRepo is not null)
        {
            await ExecuteWealthTradeAsync(email, unitPrice, ct);
            return;
        }

        if (!TryParseQuantity(QuantityText, out var quantity))
        {
            SetError("Adet 0'dan büyük bir tam sayı olmalıdır.");
            return;
        }

        IsBusy = true;
        try
        {
            TradeResult result;
            if (!IsBuyMode)
            {
                result = await _portfolioService.SellAsync(email, SelectedSymbol, quantity, unitPrice, ct);
            }
            else if (HasSavedCards && !UseNewCardForOrder && SelectedOrderCard is not null)
            {
                result = await _portfolioService.BuyWithSavedCardAsync(email, SelectedOrderCard.Id, SelectedSymbol, quantity, unitPrice, ct);
            }
            else
            {
                var input = new PaymentCardInput(OrderCardHolderName, OrderCardNumber, OrderCardExpiry, OrderCardCvv, OrderCardNickname);
                result = await _portfolioService.BuyWithNewCardAsync(email, input, SaveOrderCard, SelectedSymbol, quantity, unitPrice, ct);
                if (result.Success)
                {
                    ClearOrderCardInputs();
                }
            }

            if (!result.Success)
            {
                if (!IsBuyMode && GetOwnedQuantity(SelectedSymbol) < quantity)
                {
                    SetError(BuildInsufficientOwnedMessage(SelectedSymbol));
                }
                else
                {
                    SetError(result.ErrorMessage ?? "İşlem gerçekleştirilemedi.");
                }
                return;
            }

            await RefreshAsync(ct);
            var total = Math.Round(quantity * unitPrice, 2);
            IsError = false;
            FeedbackMessage = !IsBuyMode
                ? string.Create(Turkish, $"{SelectedSymbol} için {quantity:N0} adet satım yapıldı ({FormatMoney(total)}).")
                : string.Create(Turkish, $"{SelectedSymbol} için {quantity:N0} adet alım karttan gerçekleştirildi ({FormatMoney(total)}).");

            _logger.LogInformation("Portföy işlemi tamamlandı: {Mode} {Symbol} x{Quantity} @ {Price}",
                IsBuyMode ? "KART-ALIM" : "SATIM", SelectedSymbol, quantity, unitPrice);
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task ExecuteWealthTradeAsync(string email, decimal unitPriceTry, CancellationToken ct)
    {
        if (!TryParseDecimalQuantity(QuantityText, out var qty))
        {
            SetError("Miktar / Adet 0'dan büyük olmalıdır.");
            return;
        }

        var targetAsset = (_activeWealthSellTarget?.WealthAssetId is { } assetId && _wealthAssetsById.TryGetValue(assetId, out var aById))
            ? aById
            : (_wealthAssetsBySymbol.TryGetValue(SelectedSymbol, out var aBySym) ? aBySym : null);
        if (targetAsset is null)
        {
            SetError("Seçilen varlık kataloğu bulunamadı.");
            return;
        }

        var fxRate = WealthCalculators.ResolveCurrencyRate(targetAsset.Currency, _wealthFxToTry);
        if (fxRate <= 0m)
        {
            fxRate = 1m;
        }

        decimal unitPriceNative;
        if (string.Equals(targetAsset.Currency, "TRY", StringComparison.OrdinalIgnoreCase))
        {
            unitPriceNative = Math.Round(unitPriceTry, 4);
        }
        else if (_wealthQuotesBySymbol.TryGetValue(targetAsset.Symbol, out var q)
                 && q.Price > 0m
                 && Math.Abs(unitPriceTry - Math.Round(q.Price * fxRate, 2)) <= 0.01m)
        {
            unitPriceNative = q.Price;
        }
        else if (_activeWealthSellTarget is not null
                 && _activeWealthSellTarget.CurrentPriceNative > 0m
                 && Math.Abs(unitPriceTry - Math.Round(_activeWealthSellTarget.CurrentPriceNative * fxRate, 2)) <= 0.01m)
        {
            unitPriceNative = _activeWealthSellTarget.CurrentPriceNative;
        }
        else
        {
            unitPriceNative = Math.Round(unitPriceTry / fxRate, 6);
        }

        IsBusy = true;
        try
        {
            if (IsBuyMode)
            {
                CardAuthorizationResult cardAuth;
                bool usedNewCard = false;
                if (HasSavedCards && !UseNewCardForOrder && SelectedOrderCard is not null)
                {
                    cardAuth = await _portfolioService.AuthorizeSavedCardAsync(email, SelectedOrderCard.Id, ct);
                }
                else
                {
                    usedNewCard = true;
                    var input = new PaymentCardInput(OrderCardHolderName, OrderCardNumber, OrderCardExpiry, OrderCardCvv, OrderCardNickname);
                    cardAuth = await _portfolioService.AuthorizeNewCardAsync(email, input, SaveOrderCard, ct);
                }

                if (!cardAuth.Success)
                {
                    SetError(cardAuth.ErrorMessage ?? "Kart bilgileri doğrulanamadı.");
                    return;
                }

                if (usedNewCard)
                {
                    ClearOrderCardInputs();
                }

                var defaultPortfolio = await _wealthRepo!.EnsureDefaultPortfolioAsync(email, ct);
                await _wealthRepo.AddTransactionAsync(new WealthTransaction
                {
                    PortfolioId = defaultPortfolio.Id,
                    AssetId = targetAsset.Id,
                    TransactionType = WealthTransactionType.Buy,
                    Quantity = qty,
                    UnitPrice = unitPriceNative,
                    TransactionCurrency = targetAsset.Currency,
                    FxRateToTry = fxRate,
                    ExecutedAtUtc = DateTime.UtcNow,
                    Notes = $"Kart: {cardAuth.PaymentLabel}",
                }, ct);

                await RefreshAsync(ct);
                var totalTry = Math.Round(qty * unitPriceTry, 2);
                IsError = false;
                FeedbackMessage = $"{SelectedSymbol} için {FormatEditableQuantity(qty)} alım {cardAuth.PaymentLabel} kartı ile gerçekleştirildi ({FormatMoney(totalTry)}).";
            }
            else
            {
                var matchingHoldings = _activeWealthSellTarget?.WealthPortfolioId is { } targetPortfolioId
                    ? _wealthHoldings.Where(h => h.PortfolioId == targetPortfolioId && h.AssetId == targetAsset.Id).ToList()
                    : _wealthHoldings.Where(h => h.AssetId == targetAsset.Id).ToList();

                var owned = matchingHoldings.Sum(h => h.TotalQuantity);
                if (owned < qty)
                {
                    SetError(BuildInsufficientOwnedMessage(SelectedSymbol));
                    return;
                }

                var remaining = qty;
                foreach (var holding in matchingHoldings)
                {
                    if (remaining <= 0m)
                    {
                        break;
                    }

                    var chunk = Math.Min(remaining, holding.TotalQuantity);
                    if (chunk <= 0m)
                    {
                        continue;
                    }

                    await _wealthRepo!.AddTransactionAsync(new WealthTransaction
                    {
                        PortfolioId = holding.PortfolioId,
                        AssetId = targetAsset.Id,
                        TransactionType = WealthTransactionType.Sell,
                        Quantity = chunk,
                        UnitPrice = unitPriceNative,
                        TransactionCurrency = targetAsset.Currency,
                        FxRateToTry = fxRate,
                        ExecutedAtUtc = DateTime.UtcNow,
                        Notes = "Portföyden satım",
                    }, ct);

                    remaining = Math.Round(remaining - chunk, 6);
                }

                _activeWealthSellTarget = null;
                await RefreshAsync(ct);
                var totalProceedsTry = Math.Round(qty * unitPriceTry, 2);
                IsError = false;
                FeedbackMessage = $"{SelectedSymbol} için {FormatEditableQuantity(qty)} satım yapıldı ({FormatMoney(totalProceedsTry)}).";
            }
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void PrepareSellPosition(PortfolioPositionItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        _activeWealthSellTarget = item.IsWealthPosition ? item : null;
        if (!TradableSymbols.Contains(item.Symbol))
        {
            TradableSymbols.Add(item.Symbol);
        }

        IsBuyMode = false;
        SelectedSymbol = item.Symbol;
        QuantityText = FormatEditableQuantity(item.Quantity);
        UnitPriceText = item.CurrentPrice.ToString("0.00", Turkish);
        ClearFeedback();
        OnPropertyChanged(nameof(SubmitTradeButtonText));
        NotifyOrderDerivedProperties();
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task SaveNewCardAsync(CancellationToken ct = default)
    {
        ClearCardFeedback();
        var email = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            SetCardError("Önce oturum açmalısınız.");
            return;
        }

        IsBusy = true;
        try
        {
            var input = new PaymentCardInput(CardHolderName, CardNumber, CardExpiry, CardCvv, CardNickname);
            var result = await _portfolioService.SaveCardAsync(email, input, ct);
            if (!result.Success)
            {
                SetCardError(result.ErrorMessage ?? "Kart kaydedilemedi.");
                return;
            }

            ClearCardInputs();
            Refresh();
            IsCardError = false;
            CardFeedbackMessage = "Kartınız sisteme güvenli (maskelenmiş) şekilde kaydedildi.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task DeleteSavedCardAsync(SavedCardItemViewModel? item, CancellationToken ct = default)
    {
        ClearCardFeedback();
        if (item is null)
        {
            return;
        }

        var email = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            SetCardError("Önce oturum açmalısınız.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _portfolioService.DeleteCardAsync(email, item.Id, ct);
            if (!result.Success)
            {
                SetCardError(result.ErrorMessage ?? "Kart silinemedi.");
                return;
            }

            Refresh();
            IsCardError = false;
            CardFeedbackMessage = $"{item.Nickname} ({item.MaskedNumber}) kayıtlı kartlardan silindi.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void RequestReset() => IsResetConfirming = true;

    [RelayCommand]
    private void CancelReset() => IsResetConfirming = false;

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task ConfirmResetAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        ClearCardFeedback();
        var email = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            IsResetConfirming = false;
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _portfolioService.ResetAsync(email, ct);
            IsResetConfirming = false;
            if (!result.Success)
            {
                SetError(result.ErrorMessage ?? "Portföy sıfırlanamadı.");
                return;
            }

            if (_wealthRepo is not null)
            {
                await _wealthRepo.ClearTransactionsAsync(email, ct);
            }

            await RefreshAsync(ct);
            IsError = false;
            FeedbackMessage = "Portföy 0,00 TL bakiyeye sıfırlandı (kayıtlı kartlarınız korundu).";
        }
        finally
        {
            IsBusy = false;
        }
    }

    internal static bool TryParsePrice(string? input, out decimal price)
    {
        price = 0m;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var cleaned = input.Trim().Replace(" ", "");
        if (cleaned.Contains(',') && cleaned.Contains('.'))
        {
            if (decimal.TryParse(cleaned, NumberStyles.Number, Turkish, out price))
            {
                return price > 0m;
            }
        }
        else if (cleaned.Contains(','))
        {
            if (decimal.TryParse(cleaned, NumberStyles.Number, Turkish, out price))
            {
                return price > 0m;
            }
        }
        else if (decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out price))
        {
            return price > 0m;
        }

        return false;
    }

    private static bool TryParseQuantity(string? input, out int quantity)
    {
        quantity = 0;
        return !string.IsNullOrWhiteSpace(input)
               && int.TryParse(input.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out quantity)
               && quantity > 0;
    }

    private static bool TryParseDecimalQuantity(string? input, out decimal quantity)
    {
        quantity = 0m;
        if (string.IsNullOrWhiteSpace(input))
        {
            return false;
        }

        var cleaned = input.Trim().Replace(" ", "");
        if (cleaned.Contains(',') && cleaned.Contains('.'))
        {
            return decimal.TryParse(cleaned, NumberStyles.Number, Turkish, out quantity) && quantity > 0m;
        }

        if (cleaned.Contains(','))
        {
            return decimal.TryParse(cleaned, NumberStyles.Number, Turkish, out quantity) && quantity > 0m;
        }

        return decimal.TryParse(cleaned, NumberStyles.Number, CultureInfo.InvariantCulture, out quantity) && quantity > 0m;
    }

    internal static string FormatEditableQuantity(decimal quantity) =>
        quantity == Math.Truncate(quantity)
            ? quantity.ToString("0", CultureInfo.InvariantCulture)
            : quantity.ToString("0.####", Turkish);

    private bool CanExecuteAction() => !IsBusy;

    private void OnAuthPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AuthViewModel.IsAuthenticated) or nameof(AuthViewModel.CurrentUserEmail))
        {
            Refresh();
        }
    }

    private void OnQuotesRefreshed() => Refresh();

    private StockOption? FindStockOption(string? symbol) =>
        _options.Stocks.FirstOrDefault(s => string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase));

    private decimal? ResolveMarketPrice(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return null;
        }

        var stockClose = _stockList.Stocks.FirstOrDefault(s => string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase))?.LastClose;
        if (stockClose.HasValue)
        {
            return stockClose.Value;
        }

        if (_wealthQuotesBySymbol.TryGetValue(symbol, out var q) && q.PriceTry > 0m)
        {
            return q.PriceTry;
        }

        if (_wealthFxToTry.TryGetValue(symbol, out var fxRate) && fxRate > 0m)
        {
            return fxRate;
        }

        if (_wealthAssetsBySymbol.TryGetValue(symbol, out var asset)
            && asset.AssetClass is AssetClass.Cash or AssetClass.TermDeposit or AssetClass.BesOks)
        {
            return 1m;
        }

        return null;
    }

    private decimal GetOwnedQuantity(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return 0m;
        }

        if (IsSelectedSymbolWealthAsset)
        {
            return _activeWealthSellTarget?.WealthPortfolioId is { } wpId
                ? _wealthHoldings.Where(h => h.PortfolioId == wpId && string.Equals(h.Symbol, symbol, StringComparison.OrdinalIgnoreCase)).Sum(h => h.TotalQuantity)
                : _wealthHoldings.Where(h => string.Equals(h.Symbol, symbol, StringComparison.OrdinalIgnoreCase)).Sum(h => h.TotalQuantity);
        }

        return _snapshot?.Positions.FirstOrDefault(p => string.Equals(p.Symbol, symbol, StringComparison.OrdinalIgnoreCase))?.Quantity ?? 0m;
    }

    private decimal GetAverageCostTry(string? symbol)
    {
        if (string.IsNullOrWhiteSpace(symbol))
        {
            return 0m;
        }

        if (IsSelectedSymbolWealthAsset)
        {
            var holding = _activeWealthSellTarget?.WealthPortfolioId is { } wpId
                ? _wealthHoldings.FirstOrDefault(h => h.PortfolioId == wpId && string.Equals(h.Symbol, symbol, StringComparison.OrdinalIgnoreCase))
                : _wealthHoldings.FirstOrDefault(h => string.Equals(h.Symbol, symbol, StringComparison.OrdinalIgnoreCase));
            return holding?.AvgCostTry ?? 0m;
        }

        return _snapshot?.Positions.FirstOrDefault(p => string.Equals(p.Symbol, symbol, StringComparison.OrdinalIgnoreCase))?.AverageCost ?? 0m;
    }

    private string BuildInsufficientOwnedMessage(string symbol)
    {
        if (Positions.Count > 0)
        {
            var ownedList = string.Join(", ", Positions.Take(3).Select(p => $"{p.Symbol} ({FormatEditableQuantity(p.Quantity)})"));
            return $"{symbol} için elinizde yeterli miktar yok. Elinizdeki varlıklar: {ownedList}. Satmak için listeden elinizdeki varlığı seçin veya sağdaki Açık Pozisyonlar'dan 'Sat' düğmesine tıklayın.";
        }

        return $"{symbol} için elinizde satılacak miktar yok. Alım yapmak için üstten 'Alım' sekmesine geçin.";
    }

    private void NotifyOrderDerivedProperties()
    {
        OnPropertyChanged(nameof(SelectedStockName));
        OnPropertyChanged(nameof(SelectedStockMarketPriceText));
        OnPropertyChanged(nameof(SelectedStockOwnedText));
        OnPropertyChanged(nameof(OrderTotalText));
        OnPropertyChanged(nameof(OrderPreviewHint));
    }

    private void ClearCardInputs()
    {
        CardHolderName = "";
        CardNumber = "";
        CardExpiry = "";
        CardCvv = "";
        CardNickname = "";
    }

    private void ClearOrderCardInputs()
    {
        OrderCardHolderName = "";
        OrderCardNumber = "";
        OrderCardExpiry = "";
        OrderCardCvv = "";
        OrderCardNickname = "";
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

    private void SetCardError(string message)
    {
        IsCardError = true;
        CardFeedbackMessage = message;
    }

    private void ClearCardFeedback()
    {
        IsCardError = false;
        CardFeedbackMessage = null;
    }

    internal static string FormatMoney(decimal amount) =>
        string.Format(Turkish, "{0:N2} TL", amount);

    internal static string FormatSignedMoney(decimal amount) => amount switch
    {
        > 0m => string.Format(Turkish, "+{0:N2} TL", amount),
        < 0m => string.Format(Turkish, "-{0:N2} TL", Math.Abs(amount)),
        _ => "0,00 TL"
    };

    internal static string FormatSignedPercent(double percent) => percent switch
    {
        > 0.0001 => string.Format(Turkish, "+%{0:0.00}", percent),
        < -0.0001 => string.Format(Turkish, "-%{0:0.00}", Math.Abs(percent)),
        _ => "%0,00"
    };
}

public sealed record SavedCardItemViewModel(SavedPaymentCard Card)
{
    public Guid Id => Card.Id;

    public string Nickname => Card.Nickname;

    public string CardHolderName => Card.CardHolderName;

    public string Brand => Card.Brand;

    public string MaskedNumber => Card.MaskedNumber;

    public string ExpiryText => Card.ExpiryText;

    public string DisplayLabel => $"{Card.Nickname} · {Card.MaskedNumber} (SKT {Card.ExpiryText})";

    public override string ToString() => DisplayLabel;
}

public sealed record PortfolioPositionItemViewModel(
    string Symbol,
    string Name,
    decimal Quantity,
    decimal AverageCost,
    decimal CurrentPrice,
    decimal MarketValue,
    decimal Pnl,
    double PnlPercent,
    string CategoryLabel = "BIST Hisse",
    bool IsWealthPosition = false,
    Guid? WealthAssetId = null,
    Guid? WealthPortfolioId = null,
    string Currency = "TRY",
    decimal CurrentFxToTry = 1m,
    decimal CurrentPriceNative = 0m)
{
    public string SubtitleText => string.Equals(CategoryLabel, "BIST Hisse", StringComparison.Ordinal)
        ? Name
        : $"{Name} · {CategoryLabel}";

    public string QuantityText => Quantity == Math.Truncate(Quantity)
        ? string.Format(PortfolioViewModel.Turkish, "{0:N0}", Quantity)
        : string.Format(PortfolioViewModel.Turkish, "{0:N4}", Quantity).TrimEnd('0').TrimEnd(',');

    public string AverageCostText => string.Format(PortfolioViewModel.Turkish, "{0:N2}", AverageCost);

    public string CurrentPriceText => string.Format(PortfolioViewModel.Turkish, "{0:N2}", CurrentPrice);

    public string MarketValueText => PortfolioViewModel.FormatMoney(MarketValue);

    public string PnlText => $"{PortfolioViewModel.FormatSignedMoney(Pnl)} ({PortfolioViewModel.FormatSignedPercent(PnlPercent)})";

    public bool IsUp => Pnl > 0m;

    public bool IsDown => Pnl < 0m;
}

public sealed class PortfolioTransactionItemViewModel
{
    public PortfolioTransactionItemViewModel(PortfolioTransaction tx)
    {
        TimestampUtc = tx.TimestampUtc;
        TimestampText = tx.TimestampUtc.ToLocalTime().ToString("dd.MM HH:mm", PortfolioViewModel.Turkish);
        TypeText = tx.Type switch
        {
            TradeType.Buy => "ALIM",
            TradeType.Sell => "SATIM",
            TradeType.Deposit => "YÜKLEME",
            _ => "—"
        };
        IsBuy = tx.Type == TradeType.Buy;
        IsSell = tx.Type == TradeType.Sell;
        SymbolText = string.IsNullOrWhiteSpace(tx.Symbol) ? "TL" : tx.Symbol;
        QuantityText = tx.Quantity > 0
            ? string.Format(PortfolioViewModel.Turkish, "{0:N0}", tx.Quantity)
            : "—";
        UnitPriceText = tx.UnitPrice > 0m
            ? string.Format(PortfolioViewModel.Turkish, "{0:N2}", tx.UnitPrice)
            : "—";
        TotalAmountText = PortfolioViewModel.FormatMoney(tx.TotalAmount);
        PaymentMethodText = string.IsNullOrWhiteSpace(tx.PaymentMethod)
            ? (tx.Type == TradeType.Deposit ? "Kart" : "Nakit Bakiye")
            : tx.PaymentMethod;
        RealizedPnlText = tx.RealizedPnl is { } pnl
            ? PortfolioViewModel.FormatSignedMoney(pnl)
            : "—";
        IsPnlUp = tx.RealizedPnl > 0m;
        IsPnlDown = tx.RealizedPnl < 0m;
    }

    private PortfolioTransactionItemViewModel(
        DateTime timestampUtc,
        string typeText,
        bool isBuy,
        bool isSell,
        string symbolText,
        string quantityText,
        string unitPriceText,
        string totalAmountText,
        string paymentMethodText,
        decimal? realizedPnlTry = null)
    {
        TimestampUtc = timestampUtc;
        TimestampText = timestampUtc.ToLocalTime().ToString("dd.MM HH:mm", PortfolioViewModel.Turkish);
        TypeText = typeText;
        IsBuy = isBuy;
        IsSell = isSell;
        SymbolText = symbolText;
        QuantityText = quantityText;
        UnitPriceText = unitPriceText;
        TotalAmountText = totalAmountText;
        PaymentMethodText = paymentMethodText;
        RealizedPnlText = realizedPnlTry is { } pnl
            ? PortfolioViewModel.FormatSignedMoney(pnl)
            : "—";
        IsPnlUp = realizedPnlTry > 0m;
        IsPnlDown = realizedPnlTry < 0m;
    }

    public static PortfolioTransactionItemViewModel FromWealthTransaction(WealthTransaction tx, string symbol, decimal? realizedPnlTry = null)
    {
        var qtyText = tx.Quantity == Math.Truncate(tx.Quantity)
            ? string.Format(PortfolioViewModel.Turkish, "{0:N0}", tx.Quantity)
            : string.Format(PortfolioViewModel.Turkish, "{0:N4}", tx.Quantity).TrimEnd('0').TrimEnd(',');
        var fx = tx.FxRateToTry > 0m ? tx.FxRateToTry : 1m;
        var unitTry = Math.Round(tx.UnitPrice * fx, 2);
        var totalTry = Math.Round(tx.Quantity * tx.UnitPrice * fx, 2);
        var payment = ExtractPaymentMethod(tx.Notes);
        return new PortfolioTransactionItemViewModel(
            tx.ExecutedAtUtc,
            WealthAssetMetadata.GetTransactionTypeDisplayName(tx.TransactionType),
            tx.TransactionType is WealthTransactionType.Buy or WealthTransactionType.Deposit or WealthTransactionType.Dividend or WealthTransactionType.Interest,
            tx.TransactionType is WealthTransactionType.Sell or WealthTransactionType.Withdraw or WealthTransactionType.Fee,
            symbol,
            qtyText,
            unitTry > 0m ? string.Format(PortfolioViewModel.Turkish, "{0:N2}", unitTry) : "—",
            PortfolioViewModel.FormatMoney(totalTry),
            payment,
            realizedPnlTry);
    }

    private static string ExtractPaymentMethod(string? notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return "Varlık Defteri";
        }

        const string prefix = "Kart:";
        var idx = notes.IndexOf(prefix, StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            return notes[(idx + prefix.Length)..].Trim();
        }

        return notes.Trim();
    }

    public DateTime TimestampUtc { get; }
    public string TimestampText { get; }
    public string TypeText { get; }
    public bool IsBuy { get; }
    public bool IsSell { get; }
    public string SymbolText { get; }
    public string QuantityText { get; }
    public string UnitPriceText { get; }
    public string TotalAmountText { get; }
    public string PaymentMethodText { get; }
    public string RealizedPnlText { get; }
    public bool IsPnlUp { get; }
    public bool IsPnlDown { get; }
}

public sealed record TradableAssetItem(string Symbol, string Name, decimal OwnedQuantity)
{
    public string DisplayLabel => OwnedQuantity > 0m
        ? $"{Symbol} · {Name} (Eldeki: {PortfolioViewModel.FormatEditableQuantity(OwnedQuantity)})"
        : $"{Symbol} · {Name}";

    public override string ToString() => DisplayLabel;
}
