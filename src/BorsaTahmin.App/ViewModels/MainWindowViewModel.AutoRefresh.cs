using BorsaTahmin.App.Messages;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Data.Persistence;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App.ViewModels;

/// <summary>
/// Ekranın otomatik yenilenmesi: veriler arka planda (Verileri Güncelle ya da zamanlanmış güncelleme) veritabanına
/// yazıldıkça açık pencere de kendiliğinden güncellenir. Ağa çıkılmaz, yalnızca yerel veritabanı okunur.
/// Ekran yalnızca veri gerçekten değiştiyse yenilenir; böylece grafikteki yakınlaştırma her dakika sıfırlanmaz.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private readonly IMarketDataRepository _repository;
    private readonly IMessenger _messenger;
    private readonly ILogger<MainWindowViewModel> _logger;

    private string? _priceState;
    private string? _newsState;
    private DateTime? _lastCheck;
    private bool _refreshing;

    /// <summary>Ekranın kendiliğinden yenilenme aralığı (appsettings.json: AutoRefreshSeconds). Sıfırsa kapalıdır.</summary>
    public TimeSpan AutoRefreshInterval { get; }

    /// <summary>
    /// Veritabanındaki fiyat ve haberleri son bakışla karşılaştırır, değişen panelleri yeniler.
    /// Fiyat ya da model değiştiyse bütün paneller, yalnızca haber geldiyse haber paneli ve tahmin kartı yenilenir.
    /// Bir değişiklik bulup ekranı yenilediyse true döner.
    /// </summary>
    public async Task<bool> RefreshFromDatabaseAsync(CancellationToken ct = default)
    {
        // Elle başlatılan güncelleme sürerken ya da önceki tur bitmeden yeni tur başlamaz.
        if (_refreshing || DataSources.IsSyncing)
        {
            return false;
        }

        _refreshing = true;
        try
        {
            Errors.CheckNetwork();

            var previousModelStatus = _modelStatus;
            UpdateModelStatus();
            var modelChanged = previousModelStatus != _modelStatus;

            var priceState = await ReadPriceStateAsync(ct);
            var newsState = await ReadNewsStateAsync(ct);
            var refreshed = false;

            if (priceState != _priceState || modelChanged)
            {
                // Hisse listesi, grafik, haberler ve tahmin kartı bu mesajla kendini yeniden yükler.
                _messenger.Send(new DataRefreshedMessage());
                refreshed = true;
            }
            else if (newsState != _newsState && StockList.SelectedStock?.Symbol is { } symbol)
            {
                await News.LoadAsync(symbol, ct);
                await Prediction.PredictForSymbolAsync(symbol, ct);
                refreshed = true;
            }

            _priceState = priceState;
            _newsState = newsState;

            if (SelectedPageIndex == 2)
            {
                await DataSources.LoadAsync(ct);
            }

            return refreshed;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex)
        {
            // Arka plandaki bir okuma hatası kullanıcıyı her dakika rahatsız etmesin; günlüğe yazılır, sonraki turda yeniden denenir.
            _logger.LogWarning(ex, "Ekran otomatik yenilenemedi");
            return false;
        }
        finally
        {
            _lastCheck = DateTime.Now;
            OnPropertyChanged(nameof(StatusText));
            _refreshing = false;
        }
    }

    private async Task CaptureDataStateAsync()
    {
        try
        {
            _priceState = await ReadPriceStateAsync(CancellationToken.None);
            _newsState = await ReadNewsStateAsync(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Başlangıç veri durumu okunamadı");
        }
    }

    /// <summary>Her hissenin son günlük çubuğu (tarih, kapanış, hacim): gün içinde kapanış değişince de fark edilir.</summary>
    private async Task<string> ReadPriceStateAsync(CancellationToken ct)
    {
        var from = DateOnly.FromDateTime(DateTime.Today.AddDays(-10));
        var parts = new List<string>();
        if (_repository is SqliteMarketDataRepository sqliteRepo)
        {
            var allBars = await sqliteRepo.GetPricesForSymbolsAsync(StockList.Stocks.Select(s => s.Symbol), from, ct);
            foreach (var stock in StockList.Stocks)
            {
                parts.Add(allBars.TryGetValue(stock.Symbol, out var bars) && bars.Count > 0
                    ? $"{stock.Symbol}:{bars[^1].Date:O}:{bars[^1].Close}:{bars[^1].Volume}"
                    : $"{stock.Symbol}:-");
            }

            return string.Join('|', parts);
        }

        foreach (var stock in StockList.Stocks)
        {
            var bars = await _repository.GetPricesAsync(stock.Symbol, from, ct);
            parts.Add(bars.Count == 0 ? $"{stock.Symbol}:-" : $"{stock.Symbol}:{bars[^1].Date:O}:{bars[^1].Close}:{bars[^1].Volume}");
        }

        return string.Join('|', parts);
    }

    /// <summary>Seçili hisse için en yeni haber ve duygu etiketi (yeni haber ya da yeni skorlanmış haber fark edilir).</summary>
    private async Task<string> ReadNewsStateAsync(CancellationToken ct)
    {
        if (StockList.SelectedStock?.Symbol is not { } symbol)
        {
            return "";
        }

        var latest = await _repository.GetRecentNewsAsync(symbol, 1, ct);
        return latest.Count == 0 ? $"{symbol}:-" : $"{symbol}:{latest[0].Id}:{latest[0].Url}:{latest[0].PredictedLabel}";
    }
}
