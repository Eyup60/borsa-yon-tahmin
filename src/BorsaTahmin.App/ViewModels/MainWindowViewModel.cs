using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Ana pencere: panel ViewModel'lerini bir araya getirir (ALT-06). Diğer paneller eklendikçe buraya eklenir.</summary>
public sealed partial class MainWindowViewModel(
    StockListViewModel stockList,
    ChartViewModel chart,
    ModelStore models,
    ILogger<MainWindowViewModel> logger) : ObservableObject
{
    public StockListViewModel StockList { get; } = stockList;

    public ChartViewModel Chart { get; } = chart;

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

        UpdateStatus();
        try
        {
            await StockList.LoadAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Başlangıç verileri yüklenemedi");
            StartupError = "Başlangıç verileri yüklenemedi. Ayrıntılar günlükte.";
        }
    }

    private void UpdateStatus()
    {
        var sentiment = models.HasModel(ModelStore.SentimentModel) ? "yüklü" : "yok";
        var direction = models.HasModel(ModelStore.DirectionModelB) ? "yüklü" : "yok";
        StatusText = $"Duygu modeli: {sentiment} · Yön modeli: {direction}";
    }
}
