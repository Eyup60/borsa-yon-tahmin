using Microsoft.ML.Data;

namespace BorsaTahmin.ML.Sentiment;

/// <summary>Eğitim CSV dosyasından okunan veya bellekte üretilen etiketli haber satırı.</summary>
public sealed class DuyguEgitimSatiri
{
    [LoadColumn(0)]
    public string Headline { get; set; } = string.Empty;

    /// <summary>0 = Negatif, 1 = Notr, 2 = Pozitif (Sentiment enum sırası).</summary>
    [LoadColumn(1)]
    public uint Label { get; set; }
}

/// <summary>ML.NET tahmin çıktısı.</summary>
public sealed class DuyguTahminCiktisi
{
    [ColumnName("PredictedLabel")]
    public uint PredictedLabel { get; set; }

    /// <summary>Key sırasına göre sınıf olasılıkları: [P(Negatif), P(Notr), P(Pozitif)].</summary>
    [ColumnName("Score")]
    public float[] Score { get; set; } = [];
}