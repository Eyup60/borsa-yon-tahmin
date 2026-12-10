using System.Collections.ObjectModel;
using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Seçili hissenin haber başlıklarını, duygu etiketlerini ve günlük duygu özetini yönetir (UI-04, UI-05).</summary>
public sealed partial class NewsSentimentViewModel : ObservableRecipient,
    IRecipient<SelectedStockChangedMessage>,
    IRecipient<DataRefreshedMessage>
{
    /// <summary>Sayılar ve tarihler, bilgisayarın dil ayarından bağımsız olarak Türkçe biçimlenir.</summary>
    internal static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly IMarketDataRepository _repository;
    private readonly ISentimentService _sentimentService;
    private readonly ILogger<NewsSentimentViewModel> _logger;

    public NewsSentimentViewModel(
        IMarketDataRepository repository,
        ISentimentService sentimentService,
        IMessenger messenger,
        ILogger<NewsSentimentViewModel> logger) : base(messenger)
    {
        _repository = repository;
        _sentimentService = sentimentService;
        _logger = logger;
    }

    public NewsSentimentViewModel() : base(WeakReferenceMessenger.Default)
    {
        _repository = null!;
        _sentimentService = null!;
        _logger = NullLogger<NewsSentimentViewModel>.Instance;
    }

    public ObservableCollection<NewsHeadlineItemViewModel> NewsItems { get; } = [];

    [ObservableProperty]
    private string _selectedSymbol = "THYAO";

    [ObservableProperty]
    private string _dailyScoreSummary = "Günlük Duygu Skoru (S_d): 0,00 (0 haber)";

    [ObservableProperty]
    private string _statusMessage = "Haber verisi bekleniyor.";

    [ObservableProperty]
    private bool _hasNews;

    public void Receive(SelectedStockChangedMessage message)
    {
        SelectedSymbol = message.Symbol;
        _ = LoadAsync(message.Symbol);
    }

    public void Receive(DataRefreshedMessage message)
    {
        if (!string.IsNullOrWhiteSpace(SelectedSymbol))
            _ = LoadAsync(SelectedSymbol);
    }

    public async Task LoadAsync(string symbol, CancellationToken ct = default)
    {
        if (_repository is null) return;

        try
        {
            var bugun = DateOnly.FromDateTime(DateTime.Today);
            var duyguGecmisi = await _repository.GetDailySentimentsAsync(symbol, bugun.AddDays(-14), ct);
            var sonDuygu = duyguGecmisi.LastOrDefault();

            DailyScoreSummary = sonDuygu is not null
                ? string.Create(Turkish, $"Son İşlem Günü ({sonDuygu.TradingDay:dd.MM}): S_d = {sonDuygu.Score:+0.00;-0.00;0.00} ({sonDuygu.NewsCount} haber)")
                : "Günlük Duygu Skoru (S_d): 0,00 (veri yok)";

            var haberler = await _repository.GetRecentNewsAsync(symbol, 30, ct);
            NewsItems.Clear();

            foreach (var haber in haberler)
            {
                var etiket = haber.PredictedLabel ?? haber.ManualLabel;
                float guven = 0f;

                if (etiket is null && _sentimentService is not null)
                {
                    try
                    {
                        var tahmin = _sentimentService.PredictSentiment(haber.Headline);
                        etiket = tahmin.Label;
                        guven = Math.Max(tahmin.PPos, Math.Max(tahmin.PNeg, tahmin.PNeu));
                    }
                    catch (ModelNotFoundException)
                    {
                        etiket = Sentiment.Notr;
                    }
                }
                else if (etiket is not null)
                {
                    guven = Math.Max(haber.PPos ?? 0f, Math.Max(haber.PNeg ?? 0f, haber.PNeu ?? 0f));
                }

                NewsItems.Add(new NewsHeadlineItemViewModel(
                    haber.Headline,
                    haber.Source,
                    haber.TradingDay,
                    etiket ?? Sentiment.Notr,
                    guven));
            }

            HasNews = NewsItems.Count > 0;
            StatusMessage = HasNews
                ? $"{symbol} için {NewsItems.Count} haber listelendi."
                : $"{symbol} için kayıtlı haber başlığı bulunamadı.";
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Haber duygu listesi yüklenirken hata oluştu: {Symbol}", symbol);
            StatusMessage = "Haberler yüklenirken hata oluştu.";
        }
    }
}

public sealed record NewsHeadlineItemViewModel(
    string Headline,
    string Source,
    DateOnly TradingDay,
    Sentiment Label,
    float Confidence)
{
    public string BadgeText => Label switch
    {
        Sentiment.Pozitif => Confidence > 0 ? string.Create(NewsSentimentViewModel.Turkish, $"Pozitif ({Confidence:P0})") : "Pozitif",
        Sentiment.Negatif => Confidence > 0 ? string.Create(NewsSentimentViewModel.Turkish, $"Negatif ({Confidence:P0})") : "Negatif",
        _ => Confidence > 0 ? string.Create(NewsSentimentViewModel.Turkish, $"Nötr ({Confidence:P0})") : "Nötr"
    };

    // Etiket renkleri görünümde (App.axaml: Border.badge.pozitif / .negatif) tanımlıdır; koyu temaya uyar.
    public bool IsPositive => Label == Sentiment.Pozitif;

    public bool IsNegative => Label == Sentiment.Negatif;

    public string MetaText => string.Create(NewsSentimentViewModel.Turkish, $"{Source} · {TradingDay:dd.MM.yyyy}");
}
