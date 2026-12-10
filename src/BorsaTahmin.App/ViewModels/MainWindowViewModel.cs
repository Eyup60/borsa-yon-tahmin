using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Ana pencere: panel ViewModel'lerini bir araya getirir (ALT-06).</summary>
public sealed partial class MainWindowViewModel : ObservableObject
{
    [ActivatorUtilitiesConstructor]
    public MainWindowViewModel(
        StockListViewModel stockList,
        ChartViewModel chart,
        PredictionPanelViewModel prediction,
        NewsSentimentViewModel news,
        ModelStore models,
        ILogger<MainWindowViewModel> logger)
    {
        StockList = stockList;
        Chart = chart;
        Prediction = prediction;
        News = news;
        _models = models;
        _logger = logger;
    }

    public MainWindowViewModel(
        StockListViewModel stockList,
        ChartViewModel chart,
        ModelStore models,
        ILogger<MainWindowViewModel> logger)
        : this(stockList, chart, new PredictionPanelViewModel(), new NewsSentimentViewModel(), models, logger)
    {
    }

    private readonly ModelStore _models;
    private readonly ILogger<MainWindowViewModel> _logger;

    public StockListViewModel StockList { get; }

    public ChartViewModel Chart { get; }

    public PredictionPanelViewModel Prediction { get; }

    public NewsSentimentViewModel News { get; }

    /// <summary>Her zaman görünür sorumluluk reddi (UI-09).</summary>
    public string Disclaimer => "⚠ Bu uygulama akademik amaçlıdır; tahminler yatırım tavsiyesi değildir.";

    [ObservableProperty]
    private string _statusText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStartupError))]
    private string? _startupError;

    public bool HasStartupError => StartupError is not null;

    public void ReportStartupError(string message) => StartupError = message;

    /// <summary>Pencere açılınca çağrılır: mesaj dinleyicileri etkinleşir, veriler yüklenir.</summary>
    public async Task InitializeAsync()
    {
        StockList.IsActive = true;
        Chart.IsActive = true;
        Prediction.IsActive = true;
        News.IsActive = true;

        UpdateStatus();
        try
        {
            await StockList.LoadAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Başlangıç verileri yüklenemedi");
            StartupError = "Başlangıç verileri yüklenemedi. Ayrıntılar günlükte.";
        }
    }

    private void UpdateStatus()
    {
        var sentiment = _models.HasModel(ModelStore.SentimentModel) ? "yüklü" : "yok";
        var direction = _models.HasModel(ModelStore.DirectionModelB) ? "yüklü" : "yok";
        StatusText = $"Duygu modeli: {sentiment} · Yön modeli: {direction}";
    }
}
