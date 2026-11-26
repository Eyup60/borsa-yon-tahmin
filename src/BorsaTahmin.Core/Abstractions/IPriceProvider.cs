using BorsaTahmin.Core.Entities;

namespace BorsaTahmin.Core.Abstractions;

/// <summary>Günlük fiyat verisi sağlayıcısı.</summary>
public interface IPriceProvider
{
    /// <summary>Kaynağın görünen adı.</summary>
    string SourceName { get; }

    /// <summary>Bir hissenin günlük OHLCV verisini çeker. <paramref name="from"/> null ise tüm geçmiş istenir.</summary>
    Task<IReadOnlyList<PriceBar>> FetchPricesAsync(string symbol, DateOnly? from = null, CancellationToken ct = default);
}
