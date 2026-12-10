using System.Globalization;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.Services;

/// <summary>Bir akıllı uyarı. <paramref name="Key"/> aynı uyarının iki kez gösterilmesini önler.</summary>
public sealed record MarketAlert(string Key, string Title, string Message, bool IsWarning = false);

/// <summary>
/// Akıllı uyarılar: fiyatlar her yenilendiğinde kuralları dener, yeni bir durum varsa <see cref="AlertRaised"/> yayınlar;
/// ana pencere bunu sağ üstte kısa bir bildirim olarak gösterir. Uyarılar bilgi verir, al-sat önermez (SPK).
/// Kurallar:
/// <list type="bullet">
/// <item>Son işlem günündeki değişim eşiği (varsayılan %3) aşarsa.</item>
/// <item>Yön modelinin tahmini bir önceki işlem gününe göre ters döndüyse.</item>
/// <item>Son fiyat birkaç işlem gününden (varsayılan 2) eskiyse.</item>
/// </list>
/// İşlem günü hesabında hafta sonları atlanır; resmî tatiller hesaba katılmaz.
/// </summary>
public sealed class AlertMonitor(IOptions<AppOptions> options, IDirectionPredictor predictor, ILogger<AlertMonitor> logger)
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    private readonly HashSet<string> _shown = [];

    public event Action<MarketAlert>? AlertRaised;

    /// <summary>Kuralları dener ve daha önce gösterilmemiş uyarıları yayınlar.</summary>
    public async Task CheckAsync(IReadOnlyList<StockItemViewModel> stocks, CancellationToken ct = default)
    {
        IReadOnlyList<MarketAlert> alerts;
        try
        {
            alerts = await EvaluateAsync(stocks, DateOnly.FromDateTime(DateTime.Today), ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Akıllı uyarılar denetlenemedi");
            return;
        }

        foreach (var alert in alerts.Where(a => _shown.Add(a.Key)))
        {
            AlertRaised?.Invoke(alert);
        }
    }

    internal async Task<IReadOnlyList<MarketAlert>> EvaluateAsync(
        IReadOnlyList<StockItemViewModel> stocks, DateOnly today, CancellationToken ct)
    {
        var settings = options.Value.Alerts;
        var alerts = new List<MarketAlert>();
        if (!settings.Enabled)
        {
            return alerts;
        }

        foreach (var stock in stocks)
        {
            if (stock.LastDate is not { } date)
            {
                continue;
            }

            if (stock.ChangePercent is { } change && Math.Abs(change) >= settings.PriceChangePercent)
            {
                alerts.Add(new MarketAlert(
                    $"hareket:{stock.Symbol}:{date}",
                    $"{stock.Symbol} {(change > 0 ? "▲" : "▼")} %{Math.Abs(change).ToString("0.0", Turkish)}",
                    $"{stock.Symbol} son işlem gününde ({date.ToString("dd.MM", Turkish)}) %{Math.Abs(change).ToString("0.0", Turkish)} " +
                    $"{(change > 0 ? "yükseldi" : "düştü")}."));
            }

            if (await DirectionFlipAsync(stock.Symbol, date, ct) is { } flip)
            {
                alerts.Add(flip);
            }
        }

        // Veriler eskiyse tek bir uyarı (hiç veri yoksa ekranda zaten "Henüz veri yok" yazıyor).
        var latest = stocks.Select(s => s.LastDate).Where(d => d is not null).Max();
        if (latest is { } last && TradingDaysBetween(last, today) >= settings.StaleTradingDays)
        {
            alerts.Add(new MarketAlert(
                $"eski:{last}",
                "Veriler güncel değil",
                $"Son fiyatlar {last.ToString("dd.MM.yyyy", Turkish)} tarihli; {TradingDaysBetween(last, today)} işlem günü geride. " +
                "Veri Kaynakları sayfasından güncelleyebilirsiniz.",
                IsWarning: true));
        }

        return alerts;
    }

    /// <summary><paramref name="from"/> ile <paramref name="to"/> arasındaki (ikisi de hariç) hafta içi gün sayısı.</summary>
    internal static int TradingDaysBetween(DateOnly from, DateOnly to)
    {
        var count = 0;
        for (var day = from.AddDays(1); day < to; day = day.AddDays(1))
        {
            if (day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            {
                count++;
            }
        }

        return count;
    }

    internal static DateOnly PreviousTradingDay(DateOnly date)
    {
        var day = date.AddDays(-1);
        while (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    private async Task<MarketAlert?> DirectionFlipAsync(string symbol, DateOnly date, CancellationToken ct)
    {
        try
        {
            var now = await predictor.PredictNextDayAsync(symbol, date, ct: ct);
            var before = await predictor.PredictNextDayAsync(symbol, PreviousTradingDay(date), ct: ct);
            if (now.Direction == before.Direction)
            {
                return null;
            }

            return new MarketAlert(
                $"yon:{symbol}:{date}",
                $"{symbol} tahmini değişti",
                $"Model {now.ModelName}: {symbol} için tahmin {Label(before.Direction)} → {Label(now.Direction)} " +
                $"({now.ForDate.ToString("dd.MM", Turkish)}). Yatırım tavsiyesi değildir.");
        }
        catch (Exception ex) when (ex is ModelNotFoundException or InvalidOperationException)
        {
            return null; // model yoksa ya da yeterli fiyat geçmişi yoksa bu kural atlanır, diğer uyarılar sürer
        }
    }

    private static string Label(Direction direction) => direction == Direction.Yukselis ? "Yükseliş" : "Düşüş";
}
