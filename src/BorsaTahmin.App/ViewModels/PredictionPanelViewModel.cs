using System.Collections.ObjectModel;
using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BorsaTahmin.App.ViewModels;

public sealed record HisseKarsilastirmaItemViewModel(
    string Sembol,
    string OrnekText,
    string ModelAText,
    string ModelBText,
    string FarkText,
    bool IsPositiveGain);

public sealed record PredictionHistoryItemViewModel(
    DateOnly ForDate,
    Direction PredictedDirection,
    float Probability,
    Direction? ActualDirection)
{
    public string DateText => ForDate.ToString("dd.MM.yyyy", PredictionPanelViewModel.Turkish);

    public string PredictedText => PredictedDirection == Direction.Yukselis ? "▲ Yükseliş" : "▼ Düşüş";

    public string ProbabilityText => Probability.ToString("P0", PredictionPanelViewModel.Turkish);

    public string ActualText => ActualDirection switch
    {
        Direction.Yukselis => "▲ Yükseliş",
        Direction.Dusus => "▼ Düşüş",
        _ => "Bekliyor"
    };

    public bool IsHit => ActualDirection.HasValue && ActualDirection.Value == PredictedDirection;

    public bool IsMiss => ActualDirection.HasValue && ActualDirection.Value != PredictedDirection;

    public string ResultText => IsHit ? "İsabet" : IsMiss ? "Hata" : "Bekliyor";
}

/// <summary>
/// Sağ panel yön tahmin kartı (UI-06) ve Model A / Model B karşılaştırma sekmesi (UI-07).
/// </summary>
public sealed partial class PredictionPanelViewModel
    : ViewModelBase, IRecipient<SelectedStockChangedMessage>, IRecipient<DataRefreshedMessage>
{
    internal static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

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
    private string _testPeriodText = "Test dönemi bilgisi henüz yok";

    [ObservableProperty]
    private string _majorityBaselineText = "—";

    [ObservableProperty]
    private string _yesterdayBaselineText = "—";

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

    [ObservableProperty]
    private bool _isSentimentGainAccNegative;

    [ObservableProperty]
    private bool _isSentimentGainF1Negative;

    [ObservableProperty]
    private bool _isSentimentGainAucNegative;

    [ObservableProperty]
    private bool _hasStockBreakdown;

    [ObservableProperty]
    private bool _hasExtraAnalysis;

    [ObservableProperty]
    private string _algorithmSummaryText = "—";

    [ObservableProperty]
    private string _highConfidenceSummaryText = "—";

    [ObservableProperty]
    private string _fiveDayHorizonSummaryText = "—";

    public ObservableCollection<HisseKarsilastirmaItemViewModel> StockRows { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPredictionHistory))]
    private IReadOnlyList<Prediction> _historyPoints = [];

    public ObservableCollection<PredictionHistoryItemViewModel> PredictionHistory { get; } = [];

    public bool HasPredictionHistory => HistoryPoints.Count > 0;

    [ObservableProperty]
    private string _historySummaryText = "Henüz kaydedilmiş tahmin geçmişi yok.";

    public async void Receive(SelectedStockChangedMessage message) =>
        await PredictForSymbolAsync(message.Symbol, forceRecalculate: false);

    public async void Receive(DataRefreshedMessage message)
    {
        RefreshMetrics();
        if (!string.IsNullOrWhiteSpace(SelectedSymbol) && SelectedSymbol != "—")
        {
            await PredictForSymbolAsync(SelectedSymbol, forceRecalculate: true);
        }
    }

    [RelayCommand]
    private Task RefreshPredictionAsync() =>
        string.IsNullOrWhiteSpace(SelectedSymbol) || SelectedSymbol == "—"
            ? Task.CompletedTask
            : PredictForSymbolAsync(SelectedSymbol, forceRecalculate: true);

    public void RefreshMetrics()
    {
        if (_modelStore is null)
            return;

        var report = _modelStore.ReadComparisonReport();
        var metrics = _modelStore.ReadMetrics(ModelStore.DirectionMetrics);
        var modelA = report?.ModelAMetrik
            ?? metrics.FirstOrDefault(m => string.Equals(m.ModelName, ModelNames.A, StringComparison.OrdinalIgnoreCase));
        var modelB = report?.ModelBMetrik
            ?? metrics.FirstOrDefault(m => string.Equals(m.ModelName, ModelNames.B, StringComparison.OrdinalIgnoreCase));

        if (modelA is null && modelB is null)
        {
            HasMetrics = false;
            HasStockBreakdown = false;
            HasExtraAnalysis = false;
            StockRows.Clear();
            IsSentimentGainAccNegative = false;
            IsSentimentGainF1Negative = false;
            IsSentimentGainAucNegative = false;
            TrainedAtText = "Metrik bulunamadı (Trainer ile eğitin)";
            TestPeriodText = "Test dönemi bilgisi henüz yok";
            return;
        }

        HasMetrics = true;
        var sonEgitim = (modelB ?? modelA)!.TrainedAt.ToLocalTime();
        TrainedAtText = sonEgitim.ToString("dd.MM.yyyy HH:mm", Turkish);

        if (report is not null)
        {
            MajorityBaselineText = report.CogunlukSinifiBaselineAccuracy.ToString("P2", Turkish);
            YesterdayBaselineText = report.DunkuYonBaselineAccuracy.ToString("P2", Turkish);

            if (report.TestBaslangicTarihi.HasValue && report.TestBitisTarihi.HasValue)
            {
                TestPeriodText = $"{report.TestBaslangicTarihi.Value.ToString("dd.MM.yyyy", Turkish)} – {report.TestBitisTarihi.Value.ToString("dd.MM.yyyy", Turkish)} ({report.TestSayisi} test satırı)";
            }
            else
            {
                TestPeriodText = $"Zaman sıralı %70 / %15 / %15 bölmesi ({report.TestSayisi} test satırı)";
            }

            if (report.EgitimHaberKapsamaOrani > 0 || report.TestHaberKapsamaOrani > 0)
            {
                TestPeriodText += $" · Haber kapsama: Eğitim {report.EgitimHaberKapsamaOrani.ToString("P1", Turkish)} / Test {report.TestHaberKapsamaOrani.ToString("P1", Turkish)}";
            }

            StockRows.Clear();
            if (report.HisseBazliSonuclar is { Count: > 0 })
            {
                foreach (var h in report.HisseBazliSonuclar)
                {
                    double fark = h.DuyguKatkisi;
                    StockRows.Add(new HisseKarsilastirmaItemViewModel(
                        Sembol: h.Sembol,
                        OrnekText: h.TestOrnekSayisi.ToString(Turkish),
                        ModelAText: h.ModelAAccuracy.ToString("P2", Turkish),
                        ModelBText: h.ModelBAccuracy.ToString("P2", Turkish),
                        FarkText: $"{(fark >= 0 ? "+" : "")}{fark.ToString("P2", Turkish)}",
                        IsPositiveGain: fark >= 0));
                }

                HasStockBreakdown = true;
            }
            else
            {
                HasStockBreakdown = false;
            }

            if (report.YuksekGuven is not null || report.BesGunUfuk is not null ||
                report.SecilenAlgoritmaA is not null || report.SecilenAlgoritmaB is not null)
            {
                HasExtraAnalysis = true;
                AlgorithmSummaryText = $"{report.SecilenAlgoritmaA ?? "—"} / {report.SecilenAlgoritmaB ?? "—"}";

                if (report.YuksekGuven is { } yg)
                {
                    string txtA = yg.ModelAOrnekSayisi > 0
                        ? $"A: {yg.ModelAAccuracy.ToString("P2", Turkish)} ({yg.ModelAOrnekSayisi.ToString(Turkish)} örnek)"
                        : "A: örnek yok";
                    string txtB = yg.ModelBOrnekSayisi > 0
                        ? $"B: {yg.ModelBAccuracy.ToString("P2", Turkish)} ({yg.ModelBOrnekSayisi.ToString(Turkish)} örnek)"
                        : "B: örnek yok";
                    HighConfidenceSummaryText = $"≥ {yg.Esik.ToString("P0", Turkish)} güven · {txtA}  |  {txtB}";
                }
                else
                {
                    HighConfidenceSummaryText = "—";
                }

                if (report.BesGunUfuk is { } bg)
                {
                    FiveDayHorizonSummaryText =
                        $"Baseline: {bg.CogunlukBaselineAccuracy.ToString("P2", Turkish)}  |  A: {bg.ModelAAccuracy.ToString("P2", Turkish)}  |  B: {bg.ModelBAccuracy.ToString("P2", Turkish)} (AUC {bg.ModelBAuc.ToString("F4", Turkish)}, {bg.TestSayisi.ToString(Turkish)} test)";
                }
                else
                {
                    FiveDayHorizonSummaryText = "Yeterli 5 günlük etiket yok";
                }
            }
            else
            {
                HasExtraAnalysis = false;
            }
        }
        else
        {
            MajorityBaselineText = "—";
            YesterdayBaselineText = "—";
            TestPeriodText = "Zaman sıralı %70 eğitim / %15 doğrulama / %15 test bölmesi";
            HasStockBreakdown = false;
            HasExtraAnalysis = false;
            StockRows.Clear();
        }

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
            IsSentimentGainAccNegative = diffAcc < 0;
            IsSentimentGainF1Negative = diffF1 < 0;
            IsSentimentGainAucNegative = diffAuc < 0;
        }
    }

    public Task PredictForSymbolAsync(string symbol, CancellationToken ct = default) =>
        PredictForSymbolAsync(symbol, forceRecalculate: false, ct);

    public async Task PredictForSymbolAsync(string symbol, bool forceRecalculate, CancellationToken ct = default)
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
            await LoadPredictionHistoryAsync(symbol, ct);
            return;
        }

        IsLoading = true;
        try
        {
            var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-180));
            var bars = await _repository.GetPricesAsync(symbol, from, ct);
            if (bars.Count >= 2)
            {
                await _repository.UpdateActualDirectionsAsync(symbol, bars, ct);
            }

            if (bars.Count < 40)
            {
                SonuclariSifirla();
                TargetDateText = "Yetersiz geçmiş veri";
                StatusMessage = $"Tahmin için en az 40 işlem günü gerekli (mevcut: {bars.Count}).";
                await LoadPredictionHistoryAsync(symbol, ct);
                return;
            }

            var referansTarih = bars[^1].Date;
            var hedefTarih = BistIslemTakvimi.ErtesiIslemGunu(referansTarih);

            if (!forceRecalculate)
            {
                var existingPredictions = await _repository.GetPredictionsAsync(symbol, 30, ct);
                var modelBPath = _modelStore.FindModelPath(ModelStore.DirectionModelB);
                var modelBWriteUtc = modelBPath is not null ? File.GetLastWriteTimeUtc(modelBPath) : DateTime.MinValue;
                var cachedB = existingPredictions.FirstOrDefault(p =>
                    p.ForDate == hedefTarih
                    && string.Equals(p.ModelName, ModelNames.B, StringComparison.OrdinalIgnoreCase)
                    && p.CreatedAt >= modelBWriteUtc);

                var hasModelA = _modelStore.HasModel(ModelStore.DirectionModelA);
                var modelAPath = hasModelA ? _modelStore.FindModelPath(ModelStore.DirectionModelA) : null;
                var modelAWriteUtc = modelAPath is not null ? File.GetLastWriteTimeUtc(modelAPath) : DateTime.MinValue;
                var cachedA = hasModelA
                    ? existingPredictions.FirstOrDefault(p =>
                        p.ForDate == hedefTarih
                        && string.Equals(p.ModelName, ModelNames.A, StringComparison.OrdinalIgnoreCase)
                        && p.CreatedAt >= modelAWriteUtc)
                    : null;

                if (cachedB is not null && (!hasModelA || cachedA is not null))
                {
                    TargetDateText = $"Hedef işlem günü: {cachedB.ForDate.ToString("dd.MM.yyyy", Turkish)}";
                    ModelBDirection = cachedB.Direction;
                    ModelBDirectionText = FormatYon(cachedB.Direction);
                    ModelBProbabilityText = cachedB.Probability.ToString("P1", Turkish);

                    if (cachedA is not null)
                    {
                        ModelADirection = cachedA.Direction;
                        ModelADirectionText = FormatYon(cachedA.Direction);
                        ModelAProbabilityText = cachedA.Probability.ToString("P1", Turkish);
                    }
                    else
                    {
                        ModelADirection = null;
                        ModelADirectionText = "—";
                        ModelAProbabilityText = "—";
                    }

                    ApplyPredictionHistory(symbol, existingPredictions);
                    StatusMessage = "Kayıtlı güncel tahmin yüklendi.";
                    return;
                }
            }

            var predictor = _predictor;
            var sonucB = await Task.Run(() => predictor.PredictNextDayAsync(symbol, referansTarih, ModelNames.B, ct), ct);
            TargetDateText = $"Hedef işlem günü: {sonucB.ForDate.ToString("dd.MM.yyyy", Turkish)}";

            ModelBDirection = sonucB.Direction;
            ModelBDirectionText = FormatYon(sonucB.Direction);
            ModelBProbabilityText = sonucB.Probability.ToString("P1", Turkish);

            if (_modelStore.HasModel(ModelStore.DirectionModelA))
            {
                var sonucA = await Task.Run(() => predictor.PredictNextDayAsync(symbol, referansTarih, ModelNames.A, ct), ct);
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

            await LoadPredictionHistoryAsync(symbol, ct);
            StatusMessage = "Model B tahmini üretildi ve veritabanına kaydedildi.";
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

    public async Task LoadPredictionHistoryAsync(string symbol, CancellationToken ct = default)
    {
        if (_repository is null)
        {
            return;
        }

        try
        {
            var all = await _repository.GetPredictionsAsync(symbol, 30, ct);
            ApplyPredictionHistory(symbol, all);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Tahmin geçmişi yüklenemedi: {Symbol}", symbol);
        }
    }

    private void ApplyPredictionHistory(string symbol, IReadOnlyList<Prediction> all)
    {
        var modelBOnly = all
            .Where(p => string.Equals(p.ModelName, ModelNames.B, StringComparison.OrdinalIgnoreCase))
            .ToList();
        var selected = modelBOnly.Count > 0 ? modelBOnly : all.ToList();

        var orderedAsc = selected
            .OrderBy(p => p.ForDate)
            .ToList();
        HistoryPoints = orderedAsc;

        PredictionHistory.Clear();
        foreach (var p in orderedAsc.OrderByDescending(x => x.ForDate).Take(12))
        {
            PredictionHistory.Add(new PredictionHistoryItemViewModel(
                p.ForDate,
                p.Direction,
                p.Probability,
                p.ActualDirection));
        }

        if (orderedAsc.Count == 0)
        {
            HistorySummaryText = $"{symbol} için henüz kaydedilmiş tahmin geçmişi yok.";
            return;
        }

        var evaluated = orderedAsc.Where(p => p.ActualDirection.HasValue).ToList();
        if (evaluated.Count == 0)
        {
            HistorySummaryText = $"{symbol} · {orderedAsc.Count} tahmin (gerçekleşen kapanış bekleniyor)";
            return;
        }

        int hits = evaluated.Count(p => p.ActualDirection!.Value == p.Direction);
        double hitRate = (double)hits / evaluated.Count;
        HistorySummaryText = string.Create(
            Turkish,
            $"{symbol} · {orderedAsc.Count} tahmin · {hits}/{evaluated.Count} isabet ({hitRate:P1})");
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
