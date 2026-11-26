using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;

namespace BorsaTahmin.App.Services;

/// <summary>
/// Veri katmanı henüz kaydedilmediğinde kullanılan boş repository (Null Object deseni).
/// Uygulama veri olmadan da açılır ve "Henüz veri yok" gösterir. Veri katmanı gerçek
/// <see cref="IMarketDataRepository"/>'yi DI'a kaydedince bu sınıf devreden çıkar (AppHost'ta TryAdd).
/// </summary>
public sealed class EmptyMarketDataRepository : IMarketDataRepository
{
    public Task<IReadOnlyList<PriceBar>> GetPricesAsync(string symbol, DateOnly from, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PriceBar>>([]);
}
