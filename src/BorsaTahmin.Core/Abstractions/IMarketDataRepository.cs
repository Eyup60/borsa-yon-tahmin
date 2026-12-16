using BorsaTahmin.Core.Entities;

namespace BorsaTahmin.Core.Abstractions;

public interface IMarketDataRepository
{
    /// <summary>Bir hissenin <paramref name="from"/> tarihinden itibaren günlük fiyatları, eskiden yeniye.</summary>
    Task<IReadOnlyList<PriceBar>> GetPricesAsync(string symbol, DateOnly from, CancellationToken ct = default);

    /// <summary>Bir hissenin <paramref name="from"/> tarihinden itibaren günlük duygu skorları (NLP-04).</summary>
    Task<IReadOnlyList<DailySentiment>> GetDailySentimentsAsync(string symbol, DateOnly from, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<DailySentiment>>([]);

    /// <summary>Bir hissenin güncel haber başlıklarını yeniden eskiye döndürür (UI-04).</summary>
    Task<IReadOnlyList<NewsItem>> GetRecentNewsAsync(string symbol, int limit = 30, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<NewsItem>>([]);

    /// <summary>Üretilen yön tahminini veritabanındaki Predictions tablosuna kaydeder/günceller (ZS-06).</summary>
    Task SavePredictionAsync(Prediction prediction, CancellationToken ct = default)
        => Task.CompletedTask;

    /// <summary>Bir hissenin kaydedilmiş tahmin geçmişini yeniden eskiye döndürür (ZS-06).</summary>
    Task<IReadOnlyList<Prediction>> GetPredictionsAsync(string symbol, int limit = 30, CancellationToken ct = default)
        => Task.FromResult<IReadOnlyList<Prediction>>([]);

    /// <summary>Yeni kapanış fiyatları geldiğinde geçmiş tahminlerin gerçekleşen yönünü (ActualDirection) doldurur (ZS-06).</summary>
    Task UpdateActualDirectionsAsync(string symbol, IReadOnlyList<PriceBar> prices, CancellationToken ct = default)
        => Task.CompletedTask;
}
