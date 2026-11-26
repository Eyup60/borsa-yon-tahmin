using BorsaTahmin.Core.Entities;

namespace BorsaTahmin.Core.Abstractions;

/// <summary>
/// Yerel SQLite veritabanına erişim (Repository deseni). Uygulamasını veri katmanı yazar;
/// arayüz yalnızca bu sözleşmeyi kullanır. Gereken diğer yöntemler buraya eklenir.
/// </summary>
public interface IMarketDataRepository
{
    /// <summary>Bir hissenin <paramref name="from"/> tarihinden itibaren günlük fiyatları, eskiden yeniye.</summary>
    Task<IReadOnlyList<PriceBar>> GetPricesAsync(string symbol, DateOnly from, CancellationToken ct = default);
}
