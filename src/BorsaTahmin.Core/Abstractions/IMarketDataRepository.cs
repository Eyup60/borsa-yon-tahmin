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
}
