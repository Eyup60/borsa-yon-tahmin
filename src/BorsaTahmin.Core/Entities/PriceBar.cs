namespace BorsaTahmin.Core.Entities;

/// <summary>Bir hissenin günlük OHLCV çubuğu (Prices tablosu). Fiyatlar TL cinsindendir.</summary>
public sealed class PriceBar
{
    public long Id { get; set; }

    public required string Symbol { get; set; }

    public DateOnly Date { get; set; }

    public decimal Open { get; set; }

    public decimal High { get; set; }

    public decimal Low { get; set; }

    public decimal Close { get; set; }

    /// <summary>Bölünme ve bedelsiz sermaye artırımlarına göre düzeltilmiş kapanış; hesaplarda bu kullanılır.</summary>
    public decimal AdjClose { get; set; }

    public long Volume { get; set; }
}
