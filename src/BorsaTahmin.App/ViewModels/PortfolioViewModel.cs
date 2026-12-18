using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Options;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Simülasyon portföyü: sanal bakiye, alım–satım emirleri, açık pozisyonlar ve işlem geçmişi.</summary>
public sealed partial class PortfolioViewModel : ViewModelBase, IRecipient<DataRefreshedMessage>
{
    internal static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly AuthViewModel _auth;
    private readonly IPortfolioService _portfolioService;
    private readonly StockListViewModel _stockList;
    private readonly AppOptions _options;
    private readonly ILogger<PortfolioViewModel> _logger;

    private UserPortfolioSnapshot? _snapshot;

    public PortfolioViewModel(
        IMessenger messenger,
        AuthViewModel auth,
        IPortfolioService portfolioService,
        StockListViewModel stockList,
        IOptions<AppOptions> options,
        ILogger<PortfolioViewModel> logger) : base(messenger)
    {
        _auth = auth;
        _portfolioService = portfolioService;
        _stockList = stockList;
        _options = options.Value;
        _logger = logger;

        TradableSymbols = _options.Stocks
            .Where(s => !s.IsIndex && !string.IsNullOrWhiteSpace(s.Symbol))
            .Select(s => s.Symbol)
            .ToList();

        _selectedSymbol = TradableSymbols.FirstOrDefault() ?? "THYAO";

        _auth.PropertyChanged += OnAuthPropertyChanged;
        _stockList.QuotesRefreshed += OnQuotesRefreshed;

        Refresh();
    }

    public IReadOnlyList<string> TradableSymbols { get; }

    public ObservableCollection<PortfolioPositionItemViewModel> Positions { get; } = [];

    public ObservableCollection<PortfolioTransactionItemViewModel> Transactions { get; } = [];

    [ObservableProperty]
    private bool _hasPositions;

    [ObservableProperty]
    private bool _hasTransactions;

    [ObservableProperty]
    private string _totalValueText = "100.000,00 TL";

    [ObservableProperty]
    private string _cashBalanceText = "100.000,00 TL";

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
    [NotifyPropertyChangedFor(nameof(IsSellMode), nameof(SubmitTradeButtonText), nameof(OrderTotalText), nameof(OrderPreviewHint))]
    private bool _isBuyMode = true;

    public bool IsSellMode => !IsBuyMode;

    public string SubmitTradeButtonText => IsBuyMode ? "Hisse Al" : "Hisse Sat";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedStockName), nameof(SelectedStockMarketPriceText), nameof(SelectedStockOwnedText), nameof(OrderTotalText), nameof(OrderPreviewHint))]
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

    [ObservableProperty]
    private bool _isResetConfirming;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExecuteTradeCommand))]
    [NotifyCanExecuteChangedFor(nameof(DepositQuickCashCommand))]
    [NotifyCanExecuteChangedFor(nameof(ConfirmResetCommand))]
    private bool _isBusy;

    public string SelectedStockName => FindStockOption(SelectedSymbol)?.Name ?? SelectedSymbol;

    public string SelectedStockMarketPriceText
    {
        get
        {
            var price = ResolveMarketPrice(SelectedSymbol);
            return price is { } p
                ? $"Son kapanış: {FormatMoney(p)}"
                : "Son kapanış: — (fiyatı elle girebilirsiniz)";
        }
    }

    public string SelectedStockOwnedText
    {
        get
        {
            var qty = GetOwnedQuantity(SelectedSymbol);
            return qty > 0 ? $"Eldeki: {qty:N0} adet" : "Eldeki: 0 adet";
        }
    }

    public string OrderTotalText
    {
        get
        {
            if (TryParseQuantity(QuantityText, out var qty) && TryParsePrice(UnitPriceText, out var price))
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
            var cash = _snapshot?.CashBalance ?? LocalPortfolioService.DefaultInitialCash;
            if (!TryParseQuantity(QuantityText, out var qty) || !TryParsePrice(UnitPriceText, out var price))
            {
                return IsBuyMode
                    ? $"Kullanılabilir nakit: {FormatMoney(cash)}"
                    : SelectedStockOwnedText;
            }

            var total = Math.Round(qty * price, 2);
            if (IsBuyMode)
            {
                var remaining = cash - total;
                return remaining >= 0
                    ? $"İşlem sonrası nakit: {FormatMoney(remaining)}"
                    : $"Nakit yetersiz (eksik: {FormatMoney(-remaining)})";
            }

            var pos = _snapshot?.Positions.FirstOrDefault(p =>
                string.Equals(p.Symbol, SelectedSymbol, StringComparison.OrdinalIgnoreCase));
            if (pos is null || pos.Quantity < qty)
            {
                return $"Yetersiz adet ({SelectedStockOwnedText})";
            }

            var estPnl = Math.Round((price - pos.AverageCost) * qty, 2);
            return $"Tahmini K/Z: {FormatSignedMoney(estPnl)}";
        }
    }

    public void Receive(DataRefreshedMessage message) => Refresh();

    public void Refresh()
    {
        var email = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            _snapshot = null;
            Positions.Clear();
            Transactions.Clear();
            HasPositions = false;
            HasTransactions = false;
            TotalValueText = FormatMoney(LocalPortfolioService.DefaultInitialCash);
            CashBalanceText = FormatMoney(LocalPortfolioService.DefaultInitialCash);
            HoldingsValueText = FormatMoney(0m);
            TotalPnlText = "0,00 TL (%0,00)";
            IsTotalPnlPositive = false;
            IsTotalPnlNegative = false;
            RealizedPnlText = "Gerçekleşen K/Z: 0,00 TL";
            IsResetConfirming = false;
            ClearFeedback();
            NotifyOrderDerivedProperties();
            return;
        }

        _snapshot = _portfolioService.GetPortfolio(email);

        Positions.Clear();
        decimal holdingsValue = 0m;

        foreach (var pos in _snapshot.Positions)
        {
            var marketPrice = ResolveMarketPrice(pos.Symbol) ?? pos.AverageCost;
            var marketValue = Math.Round(pos.Quantity * marketPrice, 2);
            var costBasis = pos.Quantity * pos.AverageCost;
            var pnl = Math.Round(marketValue - costBasis, 2);
            var pnlPct = costBasis > 0m ? (double)(pnl / costBasis * 100m) : 0.0;
            holdingsValue += marketValue;

            Positions.Add(new PortfolioPositionItemViewModel(
                pos.Symbol,
                FindStockOption(pos.Symbol)?.Name ?? pos.Symbol,
                pos.Quantity,
                pos.AverageCost,
                marketPrice,
                marketValue,
                pnl,
                pnlPct));
        }

        HasPositions = Positions.Count > 0;

        Transactions.Clear();
        decimal realizedSum = 0m;
        foreach (var tx in _snapshot.Transactions)
        {
            if (tx.RealizedPnl.HasValue)
            {
                realizedSum += tx.RealizedPnl.Value;
            }
        }

        foreach (var tx in _snapshot.Transactions.Take(50))
        {
            Transactions.Add(new PortfolioTransactionItemViewModel(tx));
        }

        HasTransactions = Transactions.Count > 0;

        var totalValue = Math.Round(_snapshot.CashBalance + holdingsValue, 2);
        var totalPnl = Math.Round(totalValue - _snapshot.InitialCash, 2);
        var totalPnlPct = _snapshot.InitialCash > 0m ? (double)(totalPnl / _snapshot.InitialCash * 100m) : 0.0;

        TotalValueText = FormatMoney(totalValue);
        CashBalanceText = FormatMoney(_snapshot.CashBalance);
        HoldingsValueText = FormatMoney(holdingsValue);
        TotalPnlText = $"{FormatSignedMoney(totalPnl)} ({FormatSignedPercent(totalPnlPct)})";
        IsTotalPnlPositive = totalPnl > 0m;
        IsTotalPnlNegative = totalPnl < 0m;
        RealizedPnlText = $"Gerçekleşen K/Z: {FormatSignedMoney(realizedSum)}";

        if (string.IsNullOrWhiteSpace(UnitPriceText) && ResolveMarketPrice(SelectedSymbol) is { } latestPrice)
        {
            UnitPriceText = latestPrice.ToString("0.00", Turkish);
        }

        NotifyOrderDerivedProperties();
    }

    partial void OnSelectedSymbolChanged(string value)
    {
        if (ResolveMarketPrice(value) is { } price)
        {
            UnitPriceText = price.ToString("0.00", Turkish);
        }

        ClearFeedback();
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
        ClearFeedback();
    }

    [RelayCommand]
    private void AddQuantity(string deltaText)
    {
        if (!int.TryParse(deltaText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var delta) || delta <= 0)
        {
            return;
        }

        var current = TryParseQuantity(QuantityText, out var q) ? q : 0;
        QuantityText = (current + delta).ToString(CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void UseMaxQuantity()
    {
        if (IsBuyMode)
        {
            if (!TryParsePrice(UnitPriceText, out var price) || price <= 0m)
            {
                return;
            }

            var cash = _snapshot?.CashBalance ?? LocalPortfolioService.DefaultInitialCash;
            var maxQty = (int)Math.Floor(cash / price);
            QuantityText = Math.Max(0, maxQty).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            QuantityText = GetOwnedQuantity(SelectedSymbol).ToString(CultureInfo.InvariantCulture);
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
            SetError("Lütfen bir hisse seçin.");
            return;
        }

        if (!TryParseQuantity(QuantityText, out var quantity))
        {
            SetError("Adet 0'dan büyük bir tam sayı olmalıdır.");
            return;
        }

        if (!TryParsePrice(UnitPriceText, out var unitPrice))
        {
            SetError("Geçerli bir birim fiyat girin (ör. 290,50).");
            return;
        }

        IsBusy = true;
        try
        {
            var result = IsBuyMode
                ? await _portfolioService.BuyAsync(email, SelectedSymbol, quantity, unitPrice, ct)
                : await _portfolioService.SellAsync(email, SelectedSymbol, quantity, unitPrice, ct);

            if (!result.Success)
            {
                SetError(result.ErrorMessage ?? "İşlem gerçekleştirilemedi.");
                return;
            }

            Refresh();
            var total = Math.Round(quantity * unitPrice, 2);
            IsError = false;
            FeedbackMessage = IsBuyMode
                ? $"{SelectedSymbol} için {quantity:N0} adet alım yapıldı ({FormatMoney(total)})."
                : $"{SelectedSymbol} için {quantity:N0} adet satım yapıldı ({FormatMoney(total)}).";

            _logger.LogInformation("Portföy işlemi tamamlandı: {Mode} {Symbol} x{Quantity} @ {Price}",
                IsBuyMode ? "ALIM" : "SATIM", SelectedSymbol, quantity, unitPrice);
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

        IsBuyMode = false;
        SelectedSymbol = item.Symbol;
        QuantityText = item.Quantity.ToString(CultureInfo.InvariantCulture);
        UnitPriceText = item.CurrentPrice.ToString("0.00", Turkish);
        ClearFeedback();
    }

    [RelayCommand(CanExecute = nameof(CanExecuteAction))]
    private async Task DepositQuickCashAsync(CancellationToken ct = default)
    {
        ClearFeedback();
        var email = _auth.CurrentUserEmail;
        if (string.IsNullOrWhiteSpace(email))
        {
            SetError("Önce oturum açmalısınız.");
            return;
        }

        IsBusy = true;
        try
        {
            var result = await _portfolioService.DepositCashAsync(email, 10_000m, ct);
            if (!result.Success)
            {
                SetError(result.ErrorMessage ?? "Nakit eklenemedi.");
                return;
            }

            Refresh();
            IsError = false;
            FeedbackMessage = "Portföye +10.000,00 TL sanal nakit eklendi.";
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

            Refresh();
            IsError = false;
            FeedbackMessage = $"Portföy {FormatMoney(LocalPortfolioService.DefaultInitialCash)} bakiyeye sıfırlandı.";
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

    private decimal? ResolveMarketPrice(string? symbol) =>
        _stockList.Stocks.FirstOrDefault(s => string.Equals(s.Symbol, symbol, StringComparison.OrdinalIgnoreCase))?.LastClose;

    private int GetOwnedQuantity(string? symbol) =>
        _snapshot?.Positions.FirstOrDefault(p => string.Equals(p.Symbol, symbol, StringComparison.OrdinalIgnoreCase))?.Quantity ?? 0;

    private void NotifyOrderDerivedProperties()
    {
        OnPropertyChanged(nameof(SelectedStockName));
        OnPropertyChanged(nameof(SelectedStockMarketPriceText));
        OnPropertyChanged(nameof(SelectedStockOwnedText));
        OnPropertyChanged(nameof(OrderTotalText));
        OnPropertyChanged(nameof(OrderPreviewHint));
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

public sealed record PortfolioPositionItemViewModel(
    string Symbol,
    string Name,
    int Quantity,
    decimal AverageCost,
    decimal CurrentPrice,
    decimal MarketValue,
    decimal Pnl,
    double PnlPercent)
{
    public string QuantityText => string.Format(PortfolioViewModel.Turkish, "{0:N0}", Quantity);

    public string AverageCostText => string.Format(PortfolioViewModel.Turkish, "{0:N2}", AverageCost);

    public string CurrentPriceText => string.Format(PortfolioViewModel.Turkish, "{0:N2}", CurrentPrice);

    public string MarketValueText => PortfolioViewModel.FormatMoney(MarketValue);

    public string PnlText => $"{PortfolioViewModel.FormatSignedMoney(Pnl)} ({PortfolioViewModel.FormatSignedPercent(PnlPercent)})";

    public bool IsUp => Pnl > 0m;

    public bool IsDown => Pnl < 0m;
}

public sealed class PortfolioTransactionItemViewModel(PortfolioTransaction tx)
{
    public string TimestampText => tx.TimestampUtc.ToLocalTime().ToString("dd.MM HH:mm", PortfolioViewModel.Turkish);

    public string TypeText => tx.Type switch
    {
        TradeType.Buy => "ALIM",
        TradeType.Sell => "SATIM",
        TradeType.Deposit => "NAKİT",
        _ => "—"
    };

    public bool IsBuy => tx.Type == TradeType.Buy;

    public bool IsSell => tx.Type == TradeType.Sell;

    public string SymbolText => string.IsNullOrWhiteSpace(tx.Symbol) ? "TL" : tx.Symbol;

    public string QuantityText => tx.Quantity > 0
        ? string.Format(PortfolioViewModel.Turkish, "{0:N0}", tx.Quantity)
        : "—";

    public string UnitPriceText => tx.UnitPrice > 0m
        ? string.Format(PortfolioViewModel.Turkish, "{0:N2}", tx.UnitPrice)
        : "—";

    public string TotalAmountText => PortfolioViewModel.FormatMoney(tx.TotalAmount);

    public string RealizedPnlText => tx.RealizedPnl is { } pnl
        ? PortfolioViewModel.FormatSignedMoney(pnl)
        : "—";

    public bool IsPnlUp => tx.RealizedPnl > 0m;

    public bool IsPnlDown => tx.RealizedPnl < 0m;
}
