using System.ComponentModel;
using System.Globalization;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Ana pencere: panel ViewModel'lerini bir araya getirir (ALT-06).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    internal static readonly string[] PageTitles = ["Genel Bakış", "Model Karşılaştırma", "Veri Kaynakları", "Profil", "Portföy", "Varlıklarım", "Hesaplamalar & Formüller"];

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly ModelStore _models;
    private string _modelStatus = "";
    private readonly bool _isWealthEnabled;

    /// <summary>Sol menüde seçili sayfa: 0 Genel Bakış, 1 Model Karşılaştırma, 2 Veri Kaynakları, 3 Profil, 4 Portföy, 5 Varlıklarım, 6 Hesaplamalar.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private int _selectedPageIndex;

    public MainWindowViewModel(
        AuthViewModel auth,
        ProfileViewModel profile,
        PortfolioViewModel portfolio,
        WealthViewModel wealth,
        StockListViewModel stockList,
        ChartViewModel chart,
        PredictionPanelViewModel prediction,
        NewsSentimentViewModel news,
        DataSourcesViewModel dataSources,
        AssistantViewModel assistant,
        AlertMonitor alerts,
        ModelStore models,
        ErrorHandler errors,
        IMarketDataRepository repository,
        IMessenger messenger,
        IOptions<AppOptions> options,
        ILogger<MainWindowViewModel> logger,
        AppGuideViewModel? guide = null,
        MethodologyViewModel? methodology = null)
    {
        Auth = auth;
        Profile = profile;
        Portfolio = portfolio;
        Wealth = wealth;
        StockList = stockList;
        Chart = chart;
        Prediction = prediction;
        News = news;
        DataSources = dataSources;
        Assistant = assistant;
        Alerts = alerts;
        Errors = errors;
        Guide = guide ?? new AppGuideViewModel();
        Methodology = methodology ?? new MethodologyViewModel(messenger, repository, options, Microsoft.Extensions.Logging.Abstractions.NullLogger<MethodologyViewModel>.Instance);
        _models = models;
        _repository = repository;
        _messenger = messenger;
        _logger = logger;
        _isWealthEnabled = options.Value.Features.Wealth;
        AutoRefreshInterval = TimeSpan.FromSeconds(Math.Max(0, options.Value.AutoRefreshSeconds));

        // Fiyatlar her yenilendiğinde akıllı uyarılar yalnızca oturum açıkken denetlenir.
        StockList.QuotesRefreshed += () =>
        {
            if (Auth.IsAuthenticated)
            {
                _ = Alerts.CheckAsync(StockList.Stocks);
            }
        };

        Errors.PropertyChanged += OnConnectionInputChanged;
        Chart.PropertyChanged += OnConnectionInputChanged;
        Auth.PropertyChanged += OnAuthStateChanged;
        Wealth.PropertyChanged += OnWealthPropertyChanged;
        Wealth.OpenBistOverviewRequested += () => SelectedPageIndex = 0;
        Assistant.PageRequested += page => SelectedPageIndex = page;
        Assistant.WealthSectionRequested += key => _ = OpenWealthCategoryCommand.ExecuteAsync(key);
        Guide.PageNavigationRequested += page => SelectedPageIndex = page;
    }

    public IReadOnlyList<WealthMenuItemViewModel> TraditionalMenuItems { get; } =
    [
        new("Cash", "Nakit & Vadesiz Hesaplar"),
        new("TermDeposit", "Vadeli Mevduat & KKM"),
        new("Forex", "Döviz (USD / EUR / GBP)"),
    ];

    public IReadOnlyList<WealthMenuItemViewModel> CapitalMarketsMenuItems { get; } =
    [
        new("EquityTr", "BIST Hisse Pozisyonları"),
        new("EquityUs", "ABD & Yabancı Hisseler"),
        new("FundTefas", "Yatırım Fonları (TEFAS)"),
        new("Etf", "ETF / BYF"),
        new("BondSukuk", "Tahvil, Bono & Sukuk"),
        new("DerivativeViop", "VİOP & Türev Ürünler"),
    ];

    public IReadOnlyList<WealthMenuItemViewModel> CommoditiesMenuItems { get; } =
    [
        new("Gold", "Altın (Gram / Çeyrek / S1)"),
        new("Commodity", "Gümüş, Platin & Petrol"),
    ];

    public IReadOnlyList<WealthMenuItemViewModel> AlternativeMenuItems { get; } =
    [
        new("BesOks", "BES & OKS"),
        new("Crypto", "Kripto Paralar (BTC / ETH)"),
        new("Crowdfunding", "Kitle Fonlaması & Girişim"),
    ];

    public IReadOnlyList<WealthMenuItemViewModel> WealthUtilityMenuItems { get; } =
    [
        new("DepositsBesTab", "Mevduat / BES Hesaplayıcı"),
        new("Liabilities", "Borç & Krediler"),
        new("ApiSources", "API & Veri Kaynakları"),
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StocksMenuChevron))]
    private bool _isStocksMenuExpanded = true;

    public string StocksMenuChevron => IsStocksMenuExpanded ? "▾" : "▸";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TraditionalMenuChevron))]
    private bool _isTraditionalMenuExpanded;

    public string TraditionalMenuChevron => IsTraditionalMenuExpanded ? "▾" : "▸";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CapitalMarketsMenuChevron))]
    private bool _isCapitalMarketsMenuExpanded;

    public string CapitalMarketsMenuChevron => IsCapitalMarketsMenuExpanded ? "▾" : "▸";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CommoditiesMenuChevron))]
    private bool _isCommoditiesMenuExpanded;

    public string CommoditiesMenuChevron => IsCommoditiesMenuExpanded ? "▾" : "▸";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AlternativeMenuChevron))]
    private bool _isAlternativeMenuExpanded;

    public string AlternativeMenuChevron => IsAlternativeMenuExpanded ? "▾" : "▸";

    public bool IsWealthEnabled => _isWealthEnabled;

    [ObservableProperty]
    private bool _isBistWealthMenuActive;

    public AuthViewModel Auth { get; }

    public ProfileViewModel Profile { get; }

    public PortfolioViewModel Portfolio { get; }

    public WealthViewModel Wealth { get; }

    public StockListViewModel StockList { get; }

    public ChartViewModel Chart { get; }

    /// <summary>Yön tahmin kartı (UI-06) ve Model Karşılaştırma sayfası (UI-07) — Ali.</summary>
    public PredictionPanelViewModel Prediction { get; }

    /// <summary>Haber başlıkları ve günlük duygu skoru paneli (UI-04, UI-05) — Kadir Efe.</summary>
    public NewsSentimentViewModel News { get; }

    /// <summary>Veri kaynakları ve güncelleme sayfası (UI-01, UI-08) — Alperen.</summary>
    public DataSourcesViewModel DataSources { get; }

    /// <summary>Sağ alttaki yardım asistanı.</summary>
    public AssistantViewModel Assistant { get; }

    /// <summary>Akıllı uyarılar; ana pencere sağ üstte bildirim olarak gösterir.</summary>
    public AlertMonitor Alerts { get; }

    /// <summary>Hata şeridi ve çevrimdışı durumu (ALT-04). Panel ViewModel'leri de aynı nesneyi kullanır.</summary>
    public ErrorHandler Errors { get; }

    /// <summary>Uygulama içi Enter ile ilerleyen adım adım rehber ViewModel'i.</summary>
    public AppGuideViewModel Guide { get; }

    /// <summary>Matematiksel hesaplamalar ve duygu skoru metodoloji ekranı.</summary>
    public MethodologyViewModel Methodology { get; }

    public string PageTitle => PageTitles[Math.Clamp(SelectedPageIndex, 0, PageTitles.Length - 1)];

    /// <summary>Her zaman görünür sorumluluk reddi (UI-09).</summary>
    public string Disclaimer => "⚠ Bu uygulama akademik amaçlıdır; tahminler yatırım tavsiyesi değildir.";

    /// <summary>Alt çubuk: bağlantı ve model durumu (UI-09).</summary>
    public string StatusText =>
        $"{(Errors.IsOffline ? "Çevrimdışı" : "Çevrimiçi")} · {_modelStatus}" +
        (_lastCheck is { } at ? $" · Son kontrol {at.ToString("HH:mm", Turkish)}" : "");

    /// <summary>Çevrimdışı iken üst çubukta görünür (UC-7); çevrimiçi iken null.</summary>
    public string? OfflineWarning => !Errors.IsOffline
        ? null
        : Chart.Bars.Count > 0
            ? string.Create(Turkish, $"Çevrimdışı — kayıtlı veriler gösteriliyor (son veri: {Chart.Bars[^1].Date:dd.MM.yyyy})")
            : "Çevrimdışı — kayıtlı veriler gösteriliyor";

    /// <summary>Pencere açılınca çağrılır: mesaj dinleyicileri etkinleşir, veriler yerel veritabanından yüklenir.</summary>
    public async Task InitializeAsync()
    {
        StockList.IsActive = true;
        Chart.IsActive = true;
        Prediction.IsActive = true;
        News.IsActive = true;
        DataSources.IsActive = true;
        Portfolio.IsActive = true;
        Wealth.IsActive = true;
        Methodology.IsActive = true;

        UpdateModelStatus();

        Errors.CheckNetwork();
        await DataSources.LoadAsync();
        await Errors.RunAsync("Başlangıç verileri", StockList.LoadAsync);

        // Otomatik yenileme ilk turda ekranı boşuna yeniden çizmesin: başlangıçtaki veri durumu kaydedilir.
        await CaptureDataStateAsync();

        if (Auth.IsAuthenticated)
        {
            Guide.ShowPromptIfFirstTime();
        }
    }

    /// <summary>
    /// Alt çubuktaki model durumu (UI-09). Modelin sürümü, Trainer'ın metrik dosyasına yazdığı eğitim tarihidir;
    /// metrik dosyası yoksa yalnızca "yüklü" yazılır.
    /// </summary>
    private void UpdateModelStatus()
    {
        _modelStatus = $"Duygu modeli: {DescribeModel(ModelStore.SentimentModel, ModelStore.SentimentMetrics)} · " +
                       $"Yön modeli: {DescribeModel(ModelStore.DirectionModelB, ModelStore.DirectionMetrics)}";
        OnPropertyChanged(nameof(StatusText));
    }

    private string DescribeModel(string modelFile, string metricsFile)
    {
        if (!_models.HasModel(modelFile))
        {
            return "yok";
        }

        var trainedAt = _models.ReadMetrics(metricsFile).Select(m => m.TrainedAt).DefaultIfEmpty().Max();
        return trainedAt == default
            ? "yüklü"
            : $"{trainedAt.ToLocalTime().ToString("dd.MM.yyyy HH:mm", Turkish)} sürümü";
    }

    partial void OnSelectedPageIndexChanged(int value)
    {
        if (value == 1)
        {
            // Model bu arada Trainer ile yeniden eğitilmiş olabilir.
            Prediction.RefreshMetrics();
            UpdateModelStatus();
        }
        else if (value == 2)
        {
            _ = DataSources.LoadAsync();
        }
        else if (value == 3 && !Auth.IsGuest)
        {
            Profile.Load();
        }
        else if (value == 4 && !Auth.IsGuest)
        {
            _ = Portfolio.RefreshAsync();
        }
        else if (value == 5 && !Auth.IsGuest)
        {
            if (!IsWealthEnabled)
            {
                SelectedPageIndex = 0;
                return;
            }

            Wealth.RefreshSavedCards();
            _ = Wealth.RefreshAsync();
        }
        else if (value == 6)
        {
            _ = Methodology.RefreshAsync();
        }

        SyncWealthMenuActiveState();
    }

    [RelayCommand]
    private void OpenProfile() => SelectedPageIndex = 3;

    [RelayCommand]
    private void OpenPortfolio() => SelectedPageIndex = 4;

    [RelayCommand]
    private void OpenWealth()
    {
        if (!IsWealthEnabled)
        {
            return;
        }

        SelectedPageIndex = 5;
    }

    [RelayCommand]
    private void OpenMethodology() => SelectedPageIndex = 6;

    [RelayCommand]
    private void ToggleStocksMenu() => IsStocksMenuExpanded = !IsStocksMenuExpanded;

    [RelayCommand]
    private void ToggleTraditionalMenu() => IsTraditionalMenuExpanded = !IsTraditionalMenuExpanded;

    [RelayCommand]
    private void ToggleCapitalMarketsMenu() => IsCapitalMarketsMenuExpanded = !IsCapitalMarketsMenuExpanded;

    [RelayCommand]
    private void ToggleCommoditiesMenu() => IsCommoditiesMenuExpanded = !IsCommoditiesMenuExpanded;

    [RelayCommand]
    private void ToggleAlternativeMenu() => IsAlternativeMenuExpanded = !IsAlternativeMenuExpanded;

    [RelayCommand]
    private async Task OpenWealthCategoryAsync(string? key)
    {
        if (!IsWealthEnabled)
        {
            return;
        }

        SelectedPageIndex = 5;
        ExpandMenuGroupForKey(key);
        if (!Auth.IsGuest)
        {
            await Wealth.OpenSectionAsync(key);
        }

        SyncWealthMenuActiveState();
    }

    private void ExpandMenuGroupForKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        if (key.Equals("Cash", StringComparison.OrdinalIgnoreCase)
            || key.Equals("TermDeposit", StringComparison.OrdinalIgnoreCase)
            || key.Equals("Forex", StringComparison.OrdinalIgnoreCase))
        {
            IsTraditionalMenuExpanded = true;
        }
        else if (key.Equals("EquityTr", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("EquityUs", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("FundTefas", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("Etf", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("BondSukuk", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("DerivativeViop", StringComparison.OrdinalIgnoreCase))
        {
            IsCapitalMarketsMenuExpanded = true;
            if (key.Equals("EquityTr", StringComparison.OrdinalIgnoreCase))
            {
                IsStocksMenuExpanded = true;
            }
        }
        else if (key.Equals("Gold", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("Commodity", StringComparison.OrdinalIgnoreCase))
        {
            IsCommoditiesMenuExpanded = true;
        }
        else if (key.Equals("BesOks", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("Crypto", StringComparison.OrdinalIgnoreCase)
                 || key.Equals("Crowdfunding", StringComparison.OrdinalIgnoreCase))
        {
            IsAlternativeMenuExpanded = true;
        }
    }

    private void OnWealthPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(WealthViewModel.ActiveSectionKey)
            or nameof(WealthViewModel.SelectedFilterAssetClass)
            or nameof(WealthViewModel.ActiveTabIndex))
        {
            SyncWealthMenuActiveState();
        }
    }

    private void SyncWealthMenuActiveState()
    {
        var activeKey = SelectedPageIndex == 5 ? Wealth.ActiveSectionKey : null;
        UpdateGroupItems(TraditionalMenuItems, activeKey);
        UpdateGroupItems(CapitalMarketsMenuItems, activeKey);
        UpdateGroupItems(CommoditiesMenuItems, activeKey);
        UpdateGroupItems(AlternativeMenuItems, activeKey);
        UpdateGroupItems(WealthUtilityMenuItems, activeKey);
        IsBistWealthMenuActive = string.Equals(activeKey, "EquityTr", StringComparison.OrdinalIgnoreCase);
    }

    private static void UpdateGroupItems(IReadOnlyList<WealthMenuItemViewModel> items, string? activeKey)
    {
        foreach (var item in items)
        {
            item.IsActive = activeKey is not null && string.Equals(item.Key, activeKey, StringComparison.OrdinalIgnoreCase);
        }
    }

    private void OnAuthStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(AuthViewModel.IsAuthenticated))
        {
            return;
        }

        if (Auth.IsAuthenticated)
        {
            Guide.ShowPromptIfFirstTime();
        }
        else
        {
            SelectedPageIndex = 0;
            Guide.HideTemporary();
        }
    }

    private void OnConnectionInputChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ErrorHandler.IsOffline) or nameof(ChartViewModel.Bars))
        {
            OnPropertyChanged(nameof(StatusText));
            OnPropertyChanged(nameof(OfflineWarning));
        }
    }
}

public sealed partial class WealthMenuItemViewModel(string key, string label) : ObservableObject
{
    public string Key { get; } = key;
    public string Label { get; } = label;

    [ObservableProperty]
    private bool _isActive;
}

