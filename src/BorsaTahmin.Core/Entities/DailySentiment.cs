namespace BorsaTahmin.Core.Entities;

/// <summary>Bir hissenin bir işlem günündeki Günlük Duygu Skoru (NLP-04).</summary>
public sealed class DailySentiment
{
    public required string Symbol { get; set; }

    public DateOnly TradingDay { get; set; }

    /// <summary>S_d = (1/N_d) × Σ (P_poz − P_neg); −1 ile +1 arasında. Haber yoksa 0.</summary>
    public double Score { get; set; }

    /// <summary>O güne hizalanmış haber sayısı (N_d).</summary>
    public int NewsCount { get; set; }

    /// <summary>Skorun 3 günlük üstel ortalaması (NLP-09, opsiyonel).</summary>
    public double? Ema3 { get; set; }
}
