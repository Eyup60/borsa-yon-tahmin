using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BorsaTahmin.App.ViewModels;

/// <summary>
/// Sağ panel yön tahmin kartı (UI-06) ve Model A / Model B karşılaştırma sekmesi (UI-07).
/// </summary>
public sealed partial class PredictionPanelViewModel
    : ViewModelBase, IRecipient<SelectedStockChangedMessage>, IRecipient<DataRefreshedMessage>
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IDirectionPredictor? _predictor;
    private readonly IMarketDataRepository? _repository;
    private readonly ModelStore? _modelStore;
    private readonly ILogger<PredictionPanelViewModel> _logger;

    public PredictionPanelViewModel(
        IMessenger messenger,
        IDirectionPredictor predictor,
        IMarketDataRepository repository,
        ModelStore modelStore,
        ILogger<PredictionPanelViewModel> logger)
        : base(messenger)
    {
        _predictor = predictor;
        _repository = repository;
        _modelStore = modelStore;
        _logger = logger;
        RefreshMetrics();
    }

    internal PredictionPanelViewModel()
        : base(WeakReferenceMessenger.Default)
    {
        _logger = NullLogger<PredictionPanelViewModel>.Instance;
    }

    [ObservableProperty]
    private string _selectedSymbol = "—";

    [ObservableProperty]
    private string _targetDateText = "Hisse seçin";

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _statusMessage = "Hisse seçildiğinde ertesi işlem günü yön tahmini hesaplanır.";

    // Model B (Fiyat + Duygu — Ana Hibrit Model)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModelBUp), nameof(IsModelBDown))]
    private Direction? _modelBDirection;

    [ObservableProperty]
    private string _modelBDirectionText = "—";

    [ObservableProperty]
    private string _modelBProbabilityText = "—";

    public bool IsModelBUp => ModelBDirection == Direction.Yukselis;
    public bool IsModelBDown => ModelBDirection == Direction.Dusus;

    // Model A (Yalnızca Fiyat — Karşılaştırma Modeli)
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsModelAUp), nameof(IsModelADown))]
    private Direction? _modelADirection;

    [ObservableProperty]
    private string _modelADirectionText = "—";

    [ObservableProperty]
    private string _modelAProbabilityText = "—";

    public bool IsModelAUp => ModelADirection == Direction.Yukselis;
    public bool IsModelADown => ModelADirection == Direction.Dusus;

    // Model Karşılaştırma Metrikleri (UI-07)
    [ObservableProperty]
    private bool _hasMetrics;

    [ObservableProperty]
    private string _trainedAtText = "Henüz eğitilmedi";

    [ObservableProperty]
    private string _modelAAccuracyText = "—";

    [ObservableProperty]
    private string _modelAF1Text = "—";

    [ObservableProperty]
    private string _modelAAucText = "—";

    [ObservableProperty]
    private string _modelBAccuracyText = "—";

    [ObservableProperty]
    private string _modelBF1Text = "—";

    [ObservableProperty]
    private string _modelBAucText = "—";

    [ObservableProperty]
    private string _sentimentGainAccuracyText = "—";

    [ObservableProperty]
    private string _sentimentGainF1Text = "—";

    [ObservableProperty]
    private string _sentimentGainAucText = "—";

    public async void Receive(SelectedStockChangedMessage message) => await PredictForSymbolAsync(message.Symbol);

    public async void Receive(DataRefreshedMessage message)
    {
        RefreshMetrics();
        if (!string.IsNullOrWhiteSpace(SelectedSymbol) && SelectedSymbol != "—")
        {
            await PredictForSymbolAsync(SelectedSymbol);
        }
    }

    [RelayCommand]
    private Task RefreshPredictionAsync() =>
        string.IsNullOrWhiteSpace(SelectedSymbol) || SelectedSymbol == "—"
            ? Task.CompletedTask
            : PredictForSymbolAsync(SelectedSymbol);

    public void RefreshMetrics()
    {
        if (_modelStore is null)
            return;

        var metrics = _modelStore.ReadMetrics(ModelStore.DirectionMetrics);
        var modelA = metrics.FirstOrDefault(m => string.Equals(m.ModelName, ModelNames.A, StringComparison.OrdinalIgnoreCase));
        var modelB = metrics.FirstOrDefault(m => string.Equals(m.ModelName, ModelNames.B, StringComparison.OrdinalIgnoreCase));

        if (modelA is null && modelB is null)
        {
            HasMetrics = false;
            TrainedAtText = "Metrik bulunamadı (Trainer ile eğitin)";
            return;
        }

        HasMetrics = true;
        var sonEgitim = (modelB ?? modelA)!.TrainedAt.ToLocalTime();
        TrainedAtText = sonEgitim.ToString("dd.MM.yyyy HH:mm", Turkish);

        if (modelA is not null)
        {
            ModelAAccuracyText = modelA.Accuracy.ToString("P2", Turkish);
            ModelAF1Text = modelA.F1.ToString("F4", Turkish);
            ModelAAucText = modelA.Auc.ToString("F4", Turkish);
        }

        if (modelB is not null)
        {
            ModelBAccuracyText = modelB.Accuracy.ToString("P2", Turkish);
            ModelBF1Text = modelB.F1.ToString("F4", Turkish);
            ModelBAucText = modelB.Auc.ToString("F4", Turkish);
        }

        if (modelA is not null && modelB is not null)
        {
            double diffAcc = modelB.Accuracy - modelA.Accuracy;
            double diffF1 = modelB.F1 - modelA.F1;
            double diffAuc = modelB.Auc - modelA.Auc;

            SentimentGainAccuracyText = $"{(diffAcc >= 0 ? "+" : "")}{diffAcc.ToString("P2", Turkish)}";
            SentimentGainF1Text = $"{(diffF1 >= 0 ? "+" : "")}{diffF1.ToString("F4", Turkish)}";
            SentimentGainAucText = $"{(diffAuc >= 0 ? "+" : "")}{diffAuc.ToString("F4", Turkish)}";
        }
    }

    public async Task PredictForSymbolAsync(string symbol, CancellationToken ct = default)
    {
        SelectedSymbol = symbol;
        RefreshMetrics();

        if (_predictor is null || _repository is null || _modelStore is null)
            return;

        if (!_modelStore.HasModel(ModelStore.DirectionModelB))
        {
            SonuclariSifirla();
            TargetDateText = "Model yüklü değil";
            StatusMessage = "Önce BorsaTahmin.Trainer ile yön modelini eğitin.";
            return;
        }

        IsLoading = true;
        try
        {
            var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-180));
            var bars = await _repository.GetPricesAsync(symbol, from, ct);
            if (bars.Count < 40)
            {
                SonuclariSifirla();
                TargetDateText = "Yetersiz geçmiş veri";
                StatusMessage = $"Tahmin için en az 40 işlem günü gerekli (mevcut: {bars.Count}).";
                return;
            }

            var referansTarih = bars[^1].Date;
            TargetDateText = $"{referansTarih.ToString("dd.MM.yyyy", Turkish)} kapanışı sonrası";

            var sonucB = await _predictor.PredictNextDayAsync(symbol, referansTarih, ModelNames.B, ct);
            ModelBDirection = sonucB.Direction;
            ModelBDirectionText = FormatYon(sonucB.Direction);
            ModelBProbabilityText = sonucB.Probability.ToString("P1", Turkish);

            if (_modelStore.HasModel(ModelStore.DirectionModelA))
            {
                var sonucA = await _predictor.PredictNextDayAsync(symbol, referansTarih, ModelNames.A, ct);
                ModelADirection = sonucA.Direction;
                ModelADirectionText = FormatYon(sonucA.Direction);
                ModelAProbabilityText = sonucA.Probability.ToString("P1", Turkish);
            }
            else
            {
                ModelADirection = null;
                ModelADirectionText = "—";
                ModelAProbabilityText = "—";
            }

            StatusMessage = "Model B (fiyat + haber duygusu) aktif tahmin olarak gösteriliyor.";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Yön tahmini üretilemedi: {Symbol}", symbol);
            SonuclariSifirla();
            StatusMessage = "Tahmin hesaplanırken hata oluştu.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void SonuclariSifirla()
    {
        ModelBDirection = null;
        ModelBDirectionText = "—";
        ModelBProbabilityText = "—";
        ModelADirection = null;
        ModelADirectionText = "—";
        ModelAProbabilityText = "—";
    }

    private static string FormatYon(Direction yon) =>
        yon == Direction.Yukselis ? "▲ YÜKSELİŞ" : "▼ DÜŞÜŞ";
}
