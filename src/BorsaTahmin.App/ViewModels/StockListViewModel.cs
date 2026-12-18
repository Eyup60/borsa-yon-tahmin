using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia;
using BorsaTahmin.App.Messages;
using BorsaTahmin.App.Services;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Persistence;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.ViewModels;

/// <summary>Sol paneldeki hisse listesi (UI-02).</summary>
public sealed partial class StockListViewModel : ViewModelBase, IRecipient<DataRefreshedMessage>
{
    private readonly IMarketDataRepository _repository;
    private readonly IUserSettingsStore _settings;
    private readonly AppOptions _options;
    private readonly ILogger<StockListViewModel> _logger;

    public StockListViewModel(
        IMessenger messenger,
        IMarketDataRepository repository,
        IUserSettingsStore settings,
        IOptions<AppOptions> options,
        ILogger<StockListViewModel> logger)
        : base(messenger)
    {
        _repository = repository;
        _settings = settings;
        _options = options.Value;
        _logger = logger;
    }

    public ObservableCollection<StockItemViewModel> Stocks { get; } = [];

    [ObservableProperty]
    private StockItemViewModel? _selectedStock;

    partial void OnSelectedStockChanged(StockItemViewModel? value)
    {
        if (value is null)
        {
            return;
        }

        var settings = _settings.Load();
        settings.LastSymbol = value.Symbol;
        _settings.Save(settings);
        Messenger.Send(new SelectedStockChangedMessage(value.Symbol));
    }

    public async Task LoadAsync(CancellationToken ct = default)
    {
        Stocks.Clear();
        foreach (var stock in _options.Stocks)
        {
            Stocks.Add(new StockItemViewModel(stock.Symbol, stock.Name, stock.IsIndex));
        }

        await RefreshQuotesAsync(ct);

        var lastSymbol = _settings.Load().LastSymbol;
        SelectedStock = Stocks.FirstOrDefault(s => s.Symbol == lastSymbol) ?? Stocks.FirstOrDefault();
    }

    public async void Receive(DataRefreshedMessage message) => await RefreshQuotesAsync();

    /// <summary>Fiyat özetleri her yenilendiğinde yayınlanır; akıllı uyarılar bunu dinler.</summary>
    public event Action? QuotesRefreshed;

    /// <summary>Son kapanışı, günlük değişimi ve son 30 günün mini grafiğini yerel veritabanından okur.</summary>
    public async Task RefreshQuotesAsync(CancellationToken ct = default)
    {
        var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-30));
        if (_repository is SqliteMarketDataRepository sqliteRepo)
        {
            try
            {
                var allBars = await sqliteRepo.GetPricesForSymbolsAsync(Stocks.Select(s => s.Symbol), from, ct);
                foreach (var item in Stocks)
                {
                    if (allBars.TryGetValue(item.Symbol, out var bars))
                    {
                        ApplyBarsToItem(item, bars);
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Toplu fiyat özeti okunamadı");
            }

            QuotesRefreshed?.Invoke();
            return;
        }

        foreach (var item in Stocks)
        {
            try
            {
                var bars = await _repository.GetPricesAsync(item.Symbol, from, ct);
                ApplyBarsToItem(item, bars);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Fiyat özeti okunamadı: {Symbol}", item.Symbol);
            }
        }

        QuotesRefreshed?.Invoke();
    }

    private static void ApplyBarsToItem(StockItemViewModel item, IReadOnlyList<PriceBar> bars)
    {
        if (bars.Count == 0)
        {
            return;
        }

        var last = bars[^1];
        item.LastClose = last.Close;
        item.LastDate = last.Date;
        // Mini grafik: x = gün sırası, y = −kapanış (ekranda y aşağı doğru artar). Polyline kutuya sığdırır.
        item.Sparkline = bars.Select((b, i) => new Point(i, -(double)b.Close)).ToList();
        if (bars.Count >= 2 && bars[^2].Close != 0)
        {
            item.ChangePercent = (double)((last.Close - bars[^2].Close) / bars[^2].Close * 100);
        }
    }
}

/// <summary>Listedeki bir hisse satırı.</summary>
public sealed partial class StockItemViewModel(string symbol, string name, bool isIndex) : ObservableObject
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    public string Symbol { get; } = symbol;

    public string Name { get; } = name;

    public bool IsIndex { get; } = isIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastCloseText))]
    private decimal? _lastClose;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChangeText), nameof(IsUp), nameof(IsDown))]
    private double? _changePercent;

    /// <summary>Son fiyatın tarihi (son işlem günü).</summary>
    [ObservableProperty]
    private DateOnly? _lastDate;

    /// <summary>Üst şeritteki mini grafik için son 30 günün kapanışları.</summary>
    [ObservableProperty]
    private IList<Point> _sparkline = [];

    // Bilgisayarın bölge ayarı ne olursa olsun Türkçe biçim: 1.234,56 ve %1,2
    public string LastCloseText => LastClose is { } value ? value.ToString("N2", Turkish) : "—";

    public string ChangeText => ChangePercent is { } c ? string.Format(Turkish, "{0} %{1:0.0}", c >= 0 ? "▲" : "▼", Math.Abs(c)) : "";

    public bool IsUp => ChangePercent >= 0;

    public bool IsDown => ChangePercent < 0;
}
