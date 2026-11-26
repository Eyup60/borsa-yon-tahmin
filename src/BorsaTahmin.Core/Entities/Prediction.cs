using BorsaTahmin.Core.Models;

namespace BorsaTahmin.Core.Entities;

/// <summary>Kaydedilen bir yön tahmini (ZS-06). Gerçekleşen yön ertesi gün fiyat gelince doldurulur.</summary>
public sealed class Prediction
{
    public long Id { get; set; }

    public required string Symbol { get; set; }

    /// <summary>Tahminin ait olduğu işlem günü.</summary>
    public DateOnly ForDate { get; set; }

    /// <summary>"A" (yalnızca fiyat) veya "B" (fiyat + duygu).</summary>
    public required string ModelName { get; set; }

    public Direction Direction { get; set; }

    public float Probability { get; set; }

    public DateTime CreatedAt { get; set; }

    public Direction? ActualDirection { get; set; }
}
