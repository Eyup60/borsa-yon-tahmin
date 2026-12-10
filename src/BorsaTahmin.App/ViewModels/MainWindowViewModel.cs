using System.ComponentModel;
using BorsaTahmin.App.Services;
using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Ana pencere: panel ViewModel'lerini bir araya getirir (ALT-06).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    internal static readonly string[] PageTitles = ["Genel Bakış", "Model Karşılaştırma", "Veri Kaynakları"];

    private readonly ModelStore _models;
    private string _modelStatus = "";

    /// <summary>Sol menüde seçili sayfa: 0 Genel Bakış, 1 Model Karşılaştırma, 2 Veri Kaynakları.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private int _selectedPageIndex;

    public MainWindowViewModel(
        StockListViewModel stockList,
        ChartViewModel chart,
        PredictionPanelViewModel prediction,
        NewsSentimentViewModel news,
        DataSourcesViewModel dataSources,
        AssistantViewModel assistant,
        AlertMonitor alerts,
        ModelStore models,
        ErrorHandler errors)
    {
        StockList = stockList;
        Chart = chart;
        Prediction = prediction;
        News = news;
        DataSources = dataSources;
        Assistant = assistant;
        Alerts = alerts;
        Errors = errors;
        _models = models;

        // Fiyatlar her yenilendiğinde akıllı uyarılar denetlenir.
        StockList.QuotesRefreshed += () => _ = Alerts.CheckAsync(StockList.Stocks);

        Errors.PropertyChanged += OnConnectionInputChanged;
        Chart.PropertyChanged += OnConnectionInputChanged;
        Assistant.PageRequested += page => SelectedPageIndex = page;
    }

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
    public string StatusText => $"{(Errors.IsOffline ? "Çevrimdışı" : "Çevrimiçi")} · {_modelStatus}";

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

        var sentiment = _models.HasModel(ModelStore.SentimentModel) ? "yüklü" : "yok";
        var direction = _models.HasModel(ModelStore.DirectionModelB) ? "yüklü" : "yok";
        _modelStatus = $"Duygu modeli: {sentiment} · Yön modeli: {direction}";

        Errors.CheckNetwork();
        OnPropertyChanged(nameof(StatusText));
        await DataSources.LoadAsync();
        await Errors.RunAsync("Başlangıç verileri", StockList.LoadAsync);
    }

    partial void OnSelectedPageIndexChanged(int value)
    {
        if (value == 1)
        {
            Prediction.RefreshMetrics();
        }
        else if (value == 2)
        {
            _ = DataSources.LoadAsync();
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

