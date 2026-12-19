using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Mum + hacim grafiği (UI-03). Çizimi PriceChartView yapar; bu sınıf yalnızca veriyi hazırlar.</summary>
public sealed partial class ChartViewModel(
    IMessenger messenger,
    IMarketDataRepository repository,
    ILogger<ChartViewModel> logger)
    : ViewModelBase(messenger), IRecipient<SelectedStockChangedMessage>, IRecipient<DataRefreshedMessage>
{
    /// <summary>Fare bu kadar günden uzaktaysa bilgi kutusu gösterilmez (ör. grafiğin boş kenarı).</summary>
    private const int MaxHoverDistanceDays = 5;

    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private string? _symbol;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasData))]
    private IReadOnlyList<PriceBar> _bars = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSentimentOverlay))]
    private IReadOnlyList<DailySentiment> _sentiments = [];

    [ObservableProperty]
    private bool _showSentimentAxis = true;

    public bool HasSentimentOverlay => Sentiments.Count > 0;

    [ObservableProperty]
    private string _selectedRange = "6A";

    [ObservableProperty]
    private string _title = "Hisse seçin";

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>Veri yüklenirken true (UI-10).</summary>
    [ObservableProperty]
    private bool _isLoading;

    /// <summary>Farenin üzerinde olduğu günün OHLCV bilgisi; fare grafikte değilse null (UI-03).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HoverDisplay))]
    private string? _hoverText;

    public bool HasData => Bars.Count > 0;

    public string HoverDisplay => HoverText ?? "Ayrıntı için fareyi bir mumun üzerine getirin.";

    public async void Receive(SelectedStockChangedMessage message) => await LoadAsync(message.Symbol);

    public async void Receive(DataRefreshedMessage message)
    {
        if (_symbol is not null)
        {
            await LoadAsync(_symbol);
        }
    }

    /// <summary>Grafiğin üstündeki aralık sekmeleri.</summary>
    public IReadOnlyList<string> Ranges { get; } = ["1A", "3A", "6A", "1Y", "2Y"];

    /// <summary>Aralık sekmesi değişince grafik yeniden yüklenir (LoadAsync hataları kendi içinde yakalar).</summary>
    partial void OnSelectedRangeChanged(string value)
    {
        if (_symbol is not null)
        {
            _ = LoadAsync(_symbol);
        }
    }

    public async Task LoadAsync(string symbol, CancellationToken ct = default)
    {
        _symbol = symbol;
        Title = $"{symbol} · {RangeLabel(SelectedRange)}";
        HoverText = null;
        IsLoading = true;
        try
        {
            var from = RangeStart(SelectedRange, DateTime.Today);
            Bars = await repository.GetPricesAsync(symbol, from, ct);
            Sentiments = await repository.GetDailySentimentsAsync(symbol, from, ct);
            ErrorMessage = null;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Fiyatlar yüklenemedi: {Symbol}", symbol);
            Bars = [];
            Sentiments = [];
            ErrorMessage = "Fiyatlar yüklenemedi.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    /// <summary>
    /// Fare konumundaki tarihe en yakın günü bulur ve bilgi kutusunu günceller. Görünüm, dikey çizgiyi
    /// döndürülen günün üzerine taşır. <paramref name="pointerDate"/> null ise kutu gizlenir.
    /// </summary>
    public PriceBar? UpdateHover(DateTime? pointerDate)
    {
        var bar = pointerDate is { } date ? FindNearestBar(Bars, DateOnly.FromDateTime(date)) : null;
        if (bar is null)
        {
            HoverText = null;
            return null;
        }

        var sentiment = Sentiments.FirstOrDefault(s => s.TradingDay == bar.Date);
        HoverText = sentiment is null
            ? FormatBar(bar)
            : sentiment.Ema3 is { } ema && double.IsFinite(ema)
                ? string.Create(Turkish, $"{FormatBar(bar)} · Duygu {sentiment.Score:+0.00;-0.00;0.00} ({sentiment.NewsCount} haber) · EMA3 {ema:+0.00;-0.00;0.00}")
                : string.Create(Turkish, $"{FormatBar(bar)} · Duygu {sentiment.Score:+0.00;-0.00;0.00} ({sentiment.NewsCount} haber)");
        return bar;
    }

    /// <summary>Tarih sıralı listede verilen güne en yakın çubuğu ikili aramayla bulur.</summary>
    internal static PriceBar? FindNearestBar(IReadOnlyList<PriceBar> bars, DateOnly date)
    {
        if (bars.Count == 0)
        {
            return null;
        }

        int low = 0, high = bars.Count - 1;
        while (low < high)
        {
            var mid = (low + high) / 2;
            if (bars[mid].Date < date)
            {
                low = mid + 1;
            }
            else
            {
                high = mid;
            }
        }

        // low: tarihi date'e eşit veya büyük ilk çubuk (yoksa son çubuk). Bir öncekiyle karşılaştır.
        var nearest = bars[low];
        if (low > 0 && date.DayNumber - bars[low - 1].Date.DayNumber <= Math.Abs(nearest.Date.DayNumber - date.DayNumber))
        {
            nearest = bars[low - 1];
        }

        return Math.Abs(nearest.Date.DayNumber - date.DayNumber) <= MaxHoverDistanceDays ? nearest : null;
    }

    internal static string FormatBar(PriceBar bar) => string.Format(
        Turkish,
        "{0:dd.MM.yyyy ddd} · Açılış {1:N2} · Yüksek {2:N2} · Düşük {3:N2} · Kapanış {4:N2} · Hacim {5:N0}",
        bar.Date.ToDateTime(TimeOnly.MinValue), bar.Open, bar.High, bar.Low, bar.Close, bar.Volume);

    internal static DateOnly RangeStart(string range, DateTime today) => DateOnly.FromDateTime(range switch
    {
        "1A" => today.AddMonths(-1),
        "3A" => today.AddMonths(-3),
        "1Y" => today.AddYears(-1),
        "2Y" => today.AddYears(-2),
        _ => today.AddMonths(-6),
    });

    internal static string RangeLabel(string range) => range switch
    {
        "1A" => "son 1 ay",
        "3A" => "son 3 ay",
        "1Y" => "son 1 yıl",
        "2Y" => "son 2 yıl",
        _ => "son 6 ay",
    };
}
