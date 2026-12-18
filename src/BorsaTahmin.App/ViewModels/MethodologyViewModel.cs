using System.Collections.ObjectModel;
using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Features;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>
/// Uygulamadaki tüm matematiksel hesaplamaları, duygu skoru formüllerini ve seçili hissenin canlı
/// hesaplama dökümünü sunan "Hesaplamalar & Formüller" sayfasının ViewModel'i.
/// </summary>
public sealed partial class MethodologyViewModel :
    ViewModelBase,
    IRecipient<SelectedStockChangedMessage>,
    IRecipient<DataRefreshedMessage>
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IMarketDataRepository _repository;
    private readonly AppOptions _options;
    private readonly ILogger<MethodologyViewModel> _logger;
    private readonly IFeatureBuilder _featureBuilder;
    private bool _suppressSymbolRefresh;

    public MethodologyViewModel(
        IMessenger messenger,
        IMarketDataRepository repository,
        IOptions<AppOptions> options,
        ILogger<MethodologyViewModel> logger,
        IFeatureBuilder? featureBuilder = null)
        : base(messenger)
    {
        _repository = repository;
        _options = options.Value;
        _logger = logger;
        _featureBuilder = featureBuilder ?? new FeatureBuilder();

        AvailableSymbols = _options.Stocks.Select(s => s.Symbol).ToList();
        _selectedSymbol = AvailableSymbols.FirstOrDefault() ?? "THYAO";
        AllSections = BuildFormulaSections();
        ApplySectionFilter();
    }

    public IReadOnlyList<string> AvailableSymbols { get; }

    public IReadOnlyList<FormulaSectionViewModel> AllSections { get; }

    public ObservableCollection<FormulaSectionViewModel> VisibleSections { get; } = [];

    public ObservableCollection<LiveSentimentHeadlineItem> LiveSentimentHeadlines { get; } = [];

    public ObservableCollection<LiveMetricItem> LiveTechnicalMetrics { get; } = [];

    [ObservableProperty]
    private string _selectedSymbol;

    [ObservableProperty]
    [NotifyPropertyChangedFor(
        nameof(IsAllTab),
        nameof(IsSentimentTab),
        nameof(IsTechnicalTab),
        nameof(IsPredictionTab),
        nameof(IsPortfolioTab),
        nameof(IsWealthMathTab),
        nameof(ShowLiveSentimentPanel),
        nameof(ShowLiveTechnicalPanel),
        nameof(ShowLivePanels),
        nameof(LiveSentimentColumnSpan),
        nameof(LiveTechnicalColumn),
        nameof(LiveTechnicalColumnSpan))]
    private int _selectedSectionIndex;

    public bool IsAllTab => SelectedSectionIndex == 0;
    public bool IsSentimentTab => SelectedSectionIndex == 1;
    public bool IsTechnicalTab => SelectedSectionIndex == 2;
    public bool IsPredictionTab => SelectedSectionIndex == 3;
    public bool IsPortfolioTab => SelectedSectionIndex == 4;
    public bool IsWealthMathTab => SelectedSectionIndex == 5;

    public bool ShowLiveSentimentPanel => SelectedSectionIndex is 0 or 1;
    public bool ShowLiveTechnicalPanel => SelectedSectionIndex is 0 or 2;
    public bool ShowLivePanels => ShowLiveSentimentPanel || ShowLiveTechnicalPanel;
    public int LiveSentimentColumnSpan => ShowLiveTechnicalPanel ? 1 : 2;
    public int LiveTechnicalColumn => ShowLiveSentimentPanel ? 1 : 0;
    public int LiveTechnicalColumnSpan => ShowLiveSentimentPanel ? 1 : 2;

    [ObservableProperty]
    private string _liveSentimentHeaderText = "Seçili hisse için günlük duygu hesabı bekleniyor…";

    [ObservableProperty]
    private string _liveDailyScoreText = "—";

    [ObservableProperty]
    private string _liveEma3Text = "—";

    [ObservableProperty]
    private string _liveSentimentEquationText = "Örnek: S_d = (+0,77 − 0,64 + 0,00) / 3 = +0,0433";

    [ObservableProperty]
    private bool _hasLiveHeadlines;

    [ObservableProperty]
    private string _liveTechnicalHeaderText = "Seçili hisse için teknik gösterge hesabı bekleniyor…";

    [ObservableProperty]
    private string _liveCloseText = "—";

    [ObservableProperty]
    private string _liveDailyReturnText = "—";

    [ObservableProperty]
    private string _liveTechnicalStatusText = "Veriler yükleniyor…";

    [ObservableProperty]
    private bool _hasLiveTechnicalMetrics;

    [ObservableProperty]
    private bool _isLoading;

    partial void OnSelectedSectionIndexChanged(int value) => ApplySectionFilter();

    partial void OnSelectedSymbolChanged(string value)
    {
        if (_suppressSymbolRefresh || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        _ = RefreshAsync();
    }

    [RelayCommand]
    private void SelectAllTab() => SelectedSectionIndex = 0;

    [RelayCommand]
    private void SelectSentimentTab() => SelectedSectionIndex = 1;

    [RelayCommand]
    private void SelectTechnicalTab() => SelectedSectionIndex = 2;

    [RelayCommand]
    private void SelectPredictionTab() => SelectedSectionIndex = 3;

    [RelayCommand]
    private void SelectPortfolioTab() => SelectedSectionIndex = 4;

    [RelayCommand]
    private void SelectWealthMathTab() => SelectedSectionIndex = 5;

    public void Receive(SelectedStockChangedMessage message)
    {
        if (string.IsNullOrWhiteSpace(message.Symbol)
            || string.Equals(SelectedSymbol, message.Symbol, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _suppressSymbolRefresh = true;
        try
        {
            SelectedSymbol = message.Symbol;
        }
        finally
        {
            _suppressSymbolRefresh = false;
        }

        _ = RefreshAsync();
    }

    public void Receive(DataRefreshedMessage message) => _ = RefreshAsync();

    [RelayCommand]
    public async Task RefreshAsync(CancellationToken ct = default)
    {
        var symbol = string.IsNullOrWhiteSpace(SelectedSymbol)
            ? AvailableSymbols.FirstOrDefault() ?? "THYAO"
            : SelectedSymbol.Trim().ToUpperInvariant();

        IsLoading = true;
        try
        {
            var sentiments = await LoadLiveSentimentAsync(symbol, ct);
            await LoadLiveTechnicalAsync(symbol, sentiments, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // iptal edildi
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Canlı hesaplama dökümü hazırlanamadı: {Symbol}", symbol);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task<IReadOnlyList<DailySentiment>> LoadLiveSentimentAsync(string symbol, CancellationToken ct)
    {
        var sentimentFrom = DateOnly.FromDateTime(DateTime.Today.AddDays(-60));
        var newsTask = _repository.GetRecentNewsAsync(symbol, 30, ct);
        var sentimentsTask = _repository.GetDailySentimentsAsync(symbol, sentimentFrom, ct);
        await Task.WhenAll(newsTask, sentimentsTask);

        var recentNews = await newsTask;
        var sentiments = (await sentimentsTask).OrderBy(s => s.TradingDay).ToList();
        var latestSentiment = sentiments.LastOrDefault();

        var scoredNews = recentNews
            .Where(n => n.PPos.HasValue && n.PNeg.HasValue)
            .ToList();

        DateOnly? targetDay = latestSentiment?.TradingDay ?? scoredNews.FirstOrDefault()?.TradingDay;
        var dayScored = targetDay.HasValue
            ? scoredNews.Where(n => n.TradingDay == targetDay.Value).Take(5).ToList()
            : [];

        if (dayScored.Count == 0 && scoredNews.Count > 0)
        {
            dayScored = scoredNews.Take(5).ToList();
        }

        LiveSentimentHeadlines.Clear();
        var terms = new List<string>(dayScored.Count);
        double sumDiff = 0.0;

        foreach (var item in dayScored)
        {
            float pPos = item.PPos!.Value;
            float pNeg = item.PNeg!.Value;
            float pNeu = item.PNeu ?? Math.Max(0f, 1f - pPos - pNeg);
            float diff = pPos - pNeg;
            sumDiff += diff;

            var label = item.PredictedLabel ?? Sentiment.Notr;
            string labelText = label switch
            {
                Sentiment.Pozitif => "Pozitif",
                Sentiment.Negatif => "Negatif",
                _ => "Nötr",
            };

            float maxProb = Math.Max(pPos, Math.Max(pNeg, pNeu));
            string noteText = maxProb < 0.50f && label == Sentiment.Notr
                ? "Düşük güven (< %50) → Nötr"
                : string.Create(Turkish, $"{item.TradingDay:dd.MM.yyyy}");

            terms.Add(diff >= 0
                ? string.Create(Turkish, $"+{diff:0.00}")
                : string.Create(Turkish, $"−{Math.Abs(diff):0.00}"));

            LiveSentimentHeadlines.Add(new LiveSentimentHeadlineItem(
                Headline: item.Headline,
                LabelText: labelText,
                ProbabilitiesText: string.Create(Turkish, $"P_poz: {pPos:0.00} · P_neg: {pNeg:0.00} · P_nötr: {pNeu:0.00}"),
                DiffText: diff >= 0
                    ? string.Create(Turkish, $"+{diff:0.00}")
                    : string.Create(Turkish, $"−{Math.Abs(diff):0.00}"),
                IsPositive: label == Sentiment.Pozitif,
                IsNegative: label == Sentiment.Negatif,
                NoteText: noteText));
        }

        HasLiveHeadlines = LiveSentimentHeadlines.Count > 0;

        if (latestSentiment is not null)
        {
            LiveSentimentHeaderText = string.Create(
                Turkish,
                $"{symbol} · {latestSentiment.TradingDay:dd.MM.yyyy} işlem günü ({latestSentiment.NewsCount} haber)");
            LiveDailyScoreText = FormatSignedScore(latestSentiment.Score);
            LiveEma3Text = latestSentiment.Ema3 is { } ema ? FormatSignedScore(ema) : "—";
        }
        else if (dayScored.Count > 0)
        {
            LiveSentimentHeaderText = string.Create(
                Turkish,
                $"{symbol} · Son {dayScored.Count} skorlanmış haber başlığı");
            LiveDailyScoreText = FormatSignedScore(sumDiff / dayScored.Count);
            LiveEma3Text = "—";
        }
        else
        {
            LiveSentimentHeaderText = $"{symbol} · Henüz skorlanmış haber yok — örnek hesaplama gösteriliyor";
            LiveDailyScoreText = "—";
            LiveEma3Text = "—";
        }

        if (terms.Count > 0)
        {
            double sampleAvg = sumDiff / terms.Count;
            var expr = string.Join(" ", terms.Select((t, idx) => idx == 0 ? t : t.Replace("+", "+ ").Replace("−", "− ")));
            LiveSentimentEquationText = string.Create(
                Turkish,
                $"S_d = ({expr}) / {terms.Count} = {FormatSignedScore(sampleAvg, decimals: 3)}");
        }
        else
        {
            LiveSentimentEquationText = "Örnek: S_d = (+0,77 − 0,64 + 0,00) / 3 = +0,043";
        }

        return sentiments;
    }

    private async Task LoadLiveTechnicalAsync(
        string symbol,
        IReadOnlyList<DailySentiment> sentiments,
        CancellationToken ct)
    {
        var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-180));
        var barsTask = _repository.GetPricesAsync(symbol, from, ct);
        var indexSymbol = _options.Stocks.FirstOrDefault(s => s.IsIndex)?.Symbol ?? "XU100";
        var isIndex = string.Equals(symbol, indexSymbol, StringComparison.OrdinalIgnoreCase);
        var xu100Task = isIndex
            ? Task.FromResult<IReadOnlyList<PriceBar>>([])
            : _repository.GetPricesAsync(indexSymbol, from, ct);

        await Task.WhenAll(barsTask, xu100Task);

        var bars = (await barsTask).OrderBy(b => b.Date).ToList();
        var xu100Bars = await xu100Task;

        LiveTechnicalMetrics.Clear();

        if (bars.Count == 0)
        {
            LiveTechnicalHeaderText = $"{symbol} · Kayıtlı fiyat çubuğu bulunamadı";
            LiveCloseText = "—";
            LiveDailyReturnText = "—";
            LiveTechnicalStatusText = "Canlı teknik göstergeler için önce 'Verileri Güncelle' ile fiyat verisi çekin.";
            HasLiveTechnicalMetrics = false;
            return;
        }

        var last = bars[^1];
        LiveTechnicalHeaderText = string.Create(Turkish, $"{symbol} · Son işlem günü {last.Date:dd.MM.yyyy} ({bars.Count} gün veri)");
        LiveCloseText = string.Create(Turkish, $"{last.AdjClose:N2} {(isIndex ? "puan" : "TL")}");

        if (bars.Count >= 2 && bars[^2].AdjClose != 0m)
        {
            var prev = bars[^2].AdjClose;
            var r = (double)((last.AdjClose - prev) / prev);
            LiveDailyReturnText = FormatSignedPercent(r * 100.0);
        }
        else
        {
            LiveDailyReturnText = "—";
        }

        if (bars.Count < 20)
        {
            LiveTechnicalStatusText = $"Teknik göstergeler için en az 20 işlem günü gereklidir (mevcut: {bars.Count} gün).";
            HasLiveTechnicalMetrics = false;
            return;
        }

        var returns = bars.DailyReturns();
        var sma5Series = bars.Sma(5);
        var sma20Series = bars.Sma(20);
        var rsiSeries = bars.Rsi(14);
        var vol5Series = bars.Volatility(5);
        var volRatioSeries = bars.VolumeRatio(20);

        double sma5 = sma5Series[^1];
        double sma20 = sma20Series[^1];
        double smaRatio = sma20 != 0.0 ? sma5 / sma20 : 1.0;
        double rsi14 = rsiSeries[^1];
        float vol5 = vol5Series[^1];
        float volRatio = volRatioSeries[^1];
        float dailyRet = returns[^1];

        string prevCloseStr = bars.Count >= 2 ? bars[^2].AdjClose.ToString("N2", Turkish) : "—";
        LiveTechnicalMetrics.Add(new LiveMetricItem(
            "Günlük Getiri (r_t)",
            "(C_t − C_{t-1}) / C_{t-1}",
            FormatSignedPercent(dailyRet * 100.0),
            string.Create(Turkish, $"Önceki kapanış: {prevCloseStr}")));

        LiveTechnicalMetrics.Add(new LiveMetricItem(
            "SMA(5) / SMA(20)",
            "5g Ort. / 20g Ort.",
            string.Create(Turkish, $"{smaRatio:0.0000}"),
            string.Create(Turkish, $"SMA5: {sma5:N2} · SMA20: {sma20:N2}")));

        string rsiNote = rsi14 >= 70.0 ? "70 üstü · Aşırı alım bölgesi"
            : rsi14 <= 30.0 ? "30 altı · Aşırı satım bölgesi"
            : "30–70 · Dengeli bölge";
        LiveTechnicalMetrics.Add(new LiveMetricItem(
            "RSI(14)",
            "100 − 100 / (1 + RS)",
            string.Create(Turkish, $"{rsi14:0.0}"),
            rsiNote));

        LiveTechnicalMetrics.Add(new LiveMetricItem(
            "Volatilite (σ_5)",
            "5g getiri std. sapma",
            string.Create(Turkish, $"%{vol5 * 100f:0.00}"),
            "Son 5 işlem günü fiyat oynaklığı"));

        LiveTechnicalMetrics.Add(new LiveMetricItem(
            "Hacim Oranı (20g)",
            "V_t / Ort(V_20)",
            string.Create(Turkish, $"{volRatio:0.00}x"),
            string.Create(Turkish, $"Hacim: {last.Volume:N0}")));

        if (bars.Count >= 40)
        {
            var featureRow = _featureBuilder.TarihIcinTahminSatiriOlustur(
                symbol,
                bars,
                last.Date,
                sentiments,
                isIndex ? null : xu100Bars);

            if (featureRow is not null)
            {
                LiveTechnicalMetrics.Add(new LiveMetricItem(
                    "SSA Trendi (40g)",
                    "(Ĉ_{t+1} − C_t) / C_t",
                    FormatSignedPercent(featureRow.SsaTrend * 100.0),
                    featureRow.SsaTrend >= 0f ? "1 gün ileri eğilim pozitif" : "1 gün ileri eğilim negatif"));

                if (!isIndex)
                {
                    LiveTechnicalMetrics.Add(new LiveMetricItem(
                        "XU100 Getirisi",
                        "Endeks r_t",
                        FormatSignedPercent(featureRow.Xu100Getiri * 100.0),
                        "Aynı işlem günü BIST 100 getirisi"));
                }
            }

            LiveTechnicalStatusText = "Tüm teknik göstergeler ve 40 günlük SSA trendi son kapanışla hesaplandı.";
        }
        else
        {
            LiveTechnicalStatusText = $"Temel göstergeler hesaplandı (40g SSA trendi için {40 - bars.Count} gün daha veri gerekir).";
        }

        HasLiveTechnicalMetrics = LiveTechnicalMetrics.Count > 0;
    }

    private void ApplySectionFilter()
    {
        VisibleSections.Clear();
        IEnumerable<FormulaSectionViewModel> items = SelectedSectionIndex == 0
            ? AllSections
            : AllSections.Where(s => s.SectionIndex == SelectedSectionIndex);

        foreach (var section in items)
        {
            VisibleSections.Add(section);
        }
    }

    private static string FormatSignedScore(double value, int decimals = 2)
    {
        var fmt = decimals == 3 ? "0.000" : "0.00";
        if (Math.Abs(value) < 0.0005)
        {
            return "0," + new string('0', decimals);
        }

        return value > 0
            ? "+" + value.ToString(fmt, Turkish)
            : "−" + Math.Abs(value).ToString(fmt, Turkish);
    }

    private static string FormatSignedPercent(double percent) => percent switch
    {
        > 0.005 => "+" + string.Create(Turkish, $"%{percent:0.00}"),
        < -0.005 => "−" + string.Create(Turkish, $"%{Math.Abs(percent):0.00}"),
        _ => "%0,00",
    };

    private static IReadOnlyList<FormulaSectionViewModel> BuildFormulaSections() =>
    [
        new(
            SectionIndex: 1,
            Badge: "Aşama 1 · NLP",
            Title: "1. Duygu Analizi & Günlük Haber Skoru",
            Subtitle: "Finans RSS, KAP ve GDELT başlıklarının temizlenip puanlanması ve BIST seans takvimine hizalanması.",
            Items:
            [
                new(
                    "Sınıflandırma",
                    "Türkçe Duygu Sınıflandırma & Güven Eşiği",
                    "Etiket = argmax(P_poz, P_neg, P_nötr)    [max(P) < 0,50 ⇒ Nötr]",
                    "P_poz, P_neg, P_nötr ∈ [0, 1] ve P_poz + P_neg + P_nötr = 1",
                    "TextPreprocessor temizliği sonrasında kelime (1–2 gram) ve karakter (3–4 gram) n-gram öznitelikleriyle ML.NET SdcaMaximumEntropy modeli 3 sınıf olasılığı üretir. En yüksek olasılık %50 eşiğinin altındaysa düşük güvenli başlık otomatik Nötr kabul edilir.",
                    "P_poz = 0,82 · P_neg = 0,05 · P_nötr = 0,13 ⇒ max = 0,82 ≥ 0,50 ⇒ Pozitif (%82)"),
                new(
                    "Günlük Skor",
                    "Günlük Duygu Skoru (S_d)",
                    "S_d = Clamp( (1 / N_d) · Σ (P_poz,i − P_neg,i),  −1,  +1 )",
                    "N_d: O işlem gününe hizalanan hisse + genel piyasa haber sayısı; i = 1 … N_d",
                    "Her haberin pozitif ve negatif olasılık farkının günlük aritmetik ortalamasıdır. +1'e yaklaştıkça haber akışı olumlu, −1'e yaklaştıkça olumsuz, 0 civarında dengelidir.",
                    "3 haber: (+0,77) + (−0,64) + (0,00) = +0,13 ⇒ S_d = +0,13 / 3 = +0,043"),
                new(
                    "Yumuşatma",
                    "3 Günlük Üstel Hareketli Ortalama (EMA₃)",
                    "EMA₃(t) = 0,5 · S_d(t) + 0,5 · EMA₃(t − 1)    [α = 2 / (3 + 1) = 0,5]",
                    "EMA₃(0) = S_d(0); önceki 14 gün penceresindeki son skor baz alınır",
                    "Tek günlük sert haber sıçramalarını yumuşatarak son günlerdeki duygu birikimini takip eder.",
                    "Önceki EMA₃ = +0,20 ve bugün S_d = +0,40 ⇒ EMA₃ = 0,5·0,40 + 0,5·0,20 = +0,30"),
                new(
                    "Takvim Hizalaması",
                    "BIST 18:00 İşlem Günü Hizalaması",
                    "Yayın Saati ≥ 18:00 veya Tatil / Hafta Sonu ⇒ Sonraki İlk BIST İşlem Günü",
                    "Kesim saati: 18:00 (UTC+3); hafta sonları ve Türkiye resmî/dînî tatilleri atlanır",
                    "Borsa kapandıktan sonra gelen haberler bir sonraki açık işlem gününe yazılır; böylece ertesi gün tahmininde geleceğe ait bilginin geçmişe sızması (data leakage) önlenir.",
                    "Cuma 19:30 haberi → Pazartesi; 22 Nisan 18:05 haberi → 24 Nisan işlem gününe yazılır"),
            ]),
        new(
            SectionIndex: 2,
            Badge: "Zaman Serisi",
            Title: "2. Teknik Göstergeler & SSA Trendi",
            Subtitle: "Yalnızca [0..t] geçmiş penceresinden üretilen, fiyat ölçeğinden bağımsız 11 öznitelik.",
            Items:
            [
                new(
                    "Getiri & Gecikme",
                    "Günlük Getiri (r_t) ve Gecikmeler (r_{t−1} … r_{t−4})",
                    "r_t = (AdjClose_t − AdjClose_{t−1}) / AdjClose_{t−1}",
                    "AdjClose_t: t gününün düzeltilmiş kapanış fiyatı; önceki 4 günün getirisi lag olarak alınır",
                    "Hisse fiyat seviyesinden bağımsız günlük yüzdesel değişimdir. Son 4 güne ait gecikmeler kısa vadeli momentum hafızasını modele taşır.",
                    "300,00 TL → 306,00 TL ⇒ r_t = (306 − 300) / 300 = +0,0200 (+%2,00)"),
                new(
                    "Trend",
                    "Basit Hareketli Ortalama Oranı (SMA₅ / SMA₂₀)",
                    "SMA_k(t) = (1 / k) · Σ AdjClose_{t−j}   |   Oran = SMA₅(t) / SMA₂₀(t)",
                    "k = 5 (kısa pencere) ve k = 20 (orta pencere) kapanış ortalamaları",
                    "Kısa vadeli 5 günlük ortalama 20 günlük ortalamanın üzerindeyse (> 1,00) yükseliş ivmesi, altındaysa (< 1,00) zayıflama sinyali verir.",
                    "SMA₅ = 315,00 TL, SMA₂₀ = 300,00 TL ⇒ SMA₅ / SMA₂₀ = 1,0500"),
                new(
                    "Momentum",
                    "Göreceli Güç Endeksi (RSI₁₄)",
                    "RS = Ort. Kazanç₁₄ / Ort. Kayıp₁₄   |   RSI₁₄ = 100 − 100 / (1 + RS)",
                    "Son 14 işlem günündeki pozitif ve negatif günlük kapanış farklarının ortalaması",
                    "0–100 aralığında momentum ölçer (kazanç=0 ve kayıp=0 ise 50, kayıp=0 ise 100 döner). 70 üstü aşırı alım, 30 altı aşırı satım bölgesidir.",
                    "Ort. Kazanç = 2,40 TL, Ort. Kayıp = 1,20 TL ⇒ RS = 2,00 ⇒ RSI₁₄ = 66,7"),
                new(
                    "Risk & Hacim",
                    "5 Günlük Volatilite (σ₅) & 20 Günlük Hacim Oranı",
                    "σ₅ = √( (1 / 5) · Σ (r_{t−j} − r̄)² )   |   HacimOranı₂₀ = V_t / Ort(V_{t−19..t})",
                    "r̄: son 5 günlük getirilerin ortalaması; V_t: t günü işlem adedi",
                    "σ₅ son 5 gündeki fiyat oynaklığını, HacimOranı₂₀ ise bugünkü işlem hacminin son 20 gün ortalamasına göre artış/azalış katını ölçer.",
                    "Günlük hacim 15M, 20g ortalama 10M ⇒ HacimOranı₂₀ = 1,50x"),
                new(
                    "Ayrıştırma",
                    "SSA Trendi (Tekil Spektrum Ayrışımı — 40 Günlük Pencere)",
                    "SSA_trend = (Ĉ_{t+1} − AdjClose_t) / AdjClose_t    [Pencere = 40g, L = 10]",
                    "Ĉ_{t+1}: yalnızca son 40 işlem günü kapanışından ML.NET ForecastBySsa (veya Jacobi SVD yedeği) ile öngörülen 1 gün sonraki değer",
                    "Fiyat serisindeki gürültüyü ayırıp ana trend bileşeninden bir sonraki işlem günü için yüzdesel yönelim çıkarır.",
                    "Bugün 320,00 TL, SSA 1 gün öngörüsü 323,20 TL ⇒ SSA_trend = +%1,00"),
            ]),
        new(
            SectionIndex: 3,
            Badge: "Aşama 2 · ML.NET",
            Title: "3. Ertesi Gün Yön Tahmini & Model Karşılaştırma",
            Subtitle: "FastTree ikili sınıflandırıcılar, zaman sıralı bölme, Walk-Forward doğrulama ve metrikler.",
            Items:
            [
                new(
                    "Hedef Etiket",
                    "Hedef Değişken & Ertesi BIST İşlem Günü",
                    "y_t = 1 (Yükseliş) ⇔ AdjClose_{t+1} > AdjClose_t,   aksi hâlde 0 (Düşüş)",
                    "p = P(y_t = 1); Düşüş güveni = 1 − p; Hedef gün = BistIslemTakvimi.ErtesiIslemGunu(t)",
                    "Cuma kapanışından üretilen tahmin hafta sonu ve tatiller atlanarak doğrudan Pazartesi (sonraki ilk işlem günü) için kaydedilir.",
                    "P(Yükseliş) = 0,25 ⇒ Tahmin: ▼ Düşüş (%75,0 güven)"),
                new(
                    "Model A vs B",
                    "Strateji Mimarisi & Duygu Katkısı (B − A)",
                    "Model A = FastTree(Fiyat + SSA + XU100)   |   Model B = FastTree(Model A + S_d + N_d)",
                    "Zaman sıralı bölme: %70 eğitim / %15 doğrulama (hiperparametre seçimi) / %15 test + 4 kat Walk-Forward",
                    "İki model aynı fiyat verisi ve aynı hiperparametre havuzuyla eğitilir; tek fark Model B'nin S_d ve haber sayısı N_d sütunlarını kullanmasıdır.",
                    "Model A %54,0 · Model B %57,5 doğruluk ⇒ Duygu katkısı = +%3,5"),
                new(
                    "Değerlendirme",
                    "Doğruluk, F1 Skoru ve ROC AUC",
                    "Doğruluk = (TP + TN) / N   |   F1 = 2 · (P · R) / (P + R)   |   Δ = Metrik(B) − Metrik(A)",
                    "P = TP / (TP + FP) (Kesinlik); R = TP / (TP + FN) (Duyarlılık); AUC ∈ [0, 1]",
                    "Çoğunluk sınıfı ve dünkü yön (momentum) temel çizgilerine karşı test edilir; duygu skorunun tahmin kalitesine net katkısı Δ sütununda raporlanır.",
                    "P = 0,60 ve R = 0,75 ⇒ F1 = 2 · (0,60 · 0,75) / (0,60 + 0,75) = 0,6667"),
            ]),
        new(
            SectionIndex: 4,
            Badge: "Muhasebe",
            Title: "4. Portföy, Çoklu Varlık & Kâr/Zarar Hesapları",
            Subtitle: "Ağırlıklı ortalama maliyet, işlem anı tarihî kur kilidi ve net değer formülleri.",
            Items:
            [
                new(
                    "Maliyet",
                    "Ağırlıklı Ortalama Birim Maliyet",
                    "Ort_yeni = (Adet_eski · Ort_eski + Adet_yeni · Fiyat_yeni + Komisyon) / (Adet_eski + Adet_yeni)",
                    "Kısmi satımda kalan pozisyonun ortalama maliyeti değişmez; sıfırlanan pozisyon listeden kalkar",
                    "Farklı tarih ve fiyatlardan yapılan tüm alımları tek ağırlıklı birim maliyet altında toplar.",
                    "100 adet @ 200 TL + 100 adet @ 300 TL ⇒ 200 adet @ 250,00 TL ort. maliyet"),
                new(
                    "Kur Kilidi",
                    "Tarihî Kur Kilidi & İki Yönlü Açık K/Z (Döviz ve TL)",
                    "Maliyet_TL = Σ (Adet · Fiyat_döviz + Komisyon) · Kur_işlem   |   K/Z_TL = Değer_TL − Maliyet_TL",
                    "Güncel Değer_TL = Adet · Fiyat_güncel · Kur_güncel; K/Z_döviz = Değer_döviz − Maliyet_döviz",
                    "Yabancı para birimli varlıklarda alış anındaki kur işlem satırına kilitlenir; böylece saf döviz getirisi ile kur farkı dâhil TL getirisi ayrı ayrı hesaplanır.",
                    "1 AAPL @ 200$ (kur 40 TL = 8.000 TL); bugün 230$ (kur 50 TL = 11.500 TL) ⇒ +30$ (+%15) / +3.500 TL (+%43,8)"),
                new(
                    "Net Değer",
                    "Gerçekleşen K/Z & Net Değer (Varlık − Borç)",
                    "Gerçekleşen_TL = (Satılan · SatışFiyatı − Komisyon)·Kur_satış − Satılan·OrtMaliyet_TL",
                    "Net Değer = Σ Açık Varlıklar_TL + Satım Nakit Geliri − Σ Borç & Krediler_TL",
                    "Çoklu portföyde satılan toplam adet cüzdanlara bölünerek işlenir ve gerçekleşen kâr/zarar bilanço satırına yazılır.",
                    "50 adet @ 280 TL satım (ort. 250 TL) ⇒ +1.500,00 TL gerçekleşen kâr"),
            ]),
        new(
            SectionIndex: 5,
            Badge: "Piyasa & Birikim",
            Title: "5. Mevduat, BES & Altın/Emtia Dönüşümleri",
            Subtitle: "Stopaj kesintili mevduat getirisi, devlet katkısı orantısı ve Troy Ons dönüşüm sabitleri.",
            Items:
            [
                new(
                    "Mevduat / KKM",
                    "Vadeli Mevduat Net Faiz ve Stopaj Hesabı",
                    "Brüt = Anapara · (r / 100) · (Gün / 365)   |   Stopaj = Brüt · (s / 100)   |   Net = Brüt − Stopaj",
                    "r: yıllık basit faiz (%); Gün: vade günü; s: stopaj oranı (%); Vade Sonu = Anapara + Net",
                    "Bankaların yıllık basit faiz ve vergi kesintisi kurallarıyla net getiriyi ve vade sonu bakiyeyi hesaplar.",
                    "100.000 TL · %45 · 32 gün · %10 stopaj ⇒ Brüt 3.945,21 − Stopaj 394,52 = Net +3.550,69 TL"),
                new(
                    "BES / OKS",
                    "Devlet Katkısı & Kısmi Çekim Orantısı",
                    "Devlet Katkısı = Katılımcı Payı · (Oran / 100)    [Kısmi çekim ⇒ Katkı_yeni = Katkı · (Kalan / Önceki)]",
                    "Varsayılan devlet katkısı oranı: %30; kısmi çekimde kalan tutar oranında güncellenir",
                    "BES birikimlerinde katılımcı tutarına eklenen devlet katkısını ve kısmi çıkış sonrası kalan katkı hakkını tutarlı hesaplar.",
                    "40.000 TL katkı · %30 ⇒ +12.000 TL devlet katkısı; %40 çekilirse kalan katkı = 7.200 TL"),
                new(
                    "Değerli Maden",
                    "Ons Altın / Gümüş → Gram, Çeyrek, Tam & ALTIN.S1",
                    "Gram_TL = (Ons_USD / 31,1034768) · USD/TRY   |   Çeyrek = 1,63·Gr   |   Tam = 6,52·Gr   |   ALTIN.S1 = Gr / 100",
                    "1 Troy Ons = 31,1034768 gram; GC=F (Ons Altın) ve SI=F (Ons Gümüş) TCMB USD/TRY kuruyla çevrilir",
                    "Uluslararası emtia fiyatları TCMB günlük döviz kuruyla çarpılarak yerel gram altın, ziynet altın ve Darphane Altın Sertifikası (0,01 gr) değerine dönüştürülür.",
                    "Ons = 3.110,35 $, USD/TRY = 50,00 TL ⇒ Gram = 5.000,00 TL · Çeyrek = 8.150,00 TL · ALTIN.S1 = 50,00 TL"),
            ]),
    ];
}

public sealed record FormulaSectionViewModel(
    int SectionIndex,
    string Badge,
    string Title,
    string Subtitle,
    IReadOnlyList<FormulaItemViewModel> Items);

public sealed record FormulaItemViewModel(
    string Tag,
    string Title,
    string Formula,
    string Variables,
    string Explanation,
    string Example);

public sealed record LiveSentimentHeadlineItem(
    string Headline,
    string LabelText,
    string ProbabilitiesText,
    string DiffText,
    bool IsPositive,
    bool IsNegative,
    string NoteText);

public sealed record LiveMetricItem(
    string Name,
    string FormulaHint,
    string ValueText,
    string DetailText);
