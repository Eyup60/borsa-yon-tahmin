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
    internal static readonly string[] PageTitles = ["Genel Bakış", "Model Karşılaştırma", "Veri Kaynakları", "Profil", "Portföy"];

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly ModelStore _models;
    private string _modelStatus = "";

    /// <summary>Sol menüde seçili sayfa: 0 Genel Bakış, 1 Model Karşılaştırma, 2 Veri Kaynakları, 3 Profil, 4 Portföy.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private int _selectedPageIndex;

    public MainWindowViewModel(
        AuthViewModel auth,
        ProfileViewModel profile,
        PortfolioViewModel portfolio,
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
        ILogger<MainWindowViewModel> logger)
    {
        Auth = auth;
        Profile = profile;
        Portfolio = portfolio;
        StockList = stockList;
        Chart = chart;
        Prediction = prediction;
        News = news;
        DataSources = dataSources;
        Assistant = assistant;
        Alerts = alerts;
        Errors = errors;
        _models = models;
        _repository = repository;
        _messenger = messenger;
        _logger = logger;
        AutoRefreshInterval = TimeSpan.FromSeconds(Math.Max(0, options.Value.AutoRefreshSeconds));

        // Fiyatlar her yenilendiğinde akıllı uyarılar denetlenir.
        StockList.QuotesRefreshed += () => _ = Alerts.CheckAsync(StockList.Stocks);

        Errors.PropertyChanged += OnConnectionInputChanged;
        Chart.PropertyChanged += OnConnectionInputChanged;
        Auth.PropertyChanged += OnAuthStateChanged;
        Assistant.PageRequested += page => SelectedPageIndex = page;
    }

    public AuthViewModel Auth { get; }

    public ProfileViewModel Profile { get; }

    public PortfolioViewModel Portfolio { get; }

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
            ? $"Çevrimdışı — kayıtlı veriler gösteriliyor (son veri: {Chart.Bars[^1].Date:dd.MM.yyyy})"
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

        UpdateModelStatus();

        Errors.CheckNetwork();
        await DataSources.LoadAsync();
        await Errors.RunAsync("Başlangıç verileri", StockList.LoadAsync);
        Portfolio.Refresh();

        // Otomatik yenileme ilk turda ekranı boşuna yeniden çizmesin: başlangıçtaki veri durumu kaydedilir.
        await CaptureDataStateAsync();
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
        else if (value == 3)
        {
            Profile.Load();
        }
        else if (value == 4)
        {
            Portfolio.Refresh();
        }
    }

    [RelayCommand]
    private void OpenProfile() => SelectedPageIndex = 3;

    [RelayCommand]
    private void OpenPortfolio() => SelectedPageIndex = 4;

    private void OnAuthStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AuthViewModel.IsAuthenticated) && !Auth.IsAuthenticated)
        {
            SelectedPageIndex = 0;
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

