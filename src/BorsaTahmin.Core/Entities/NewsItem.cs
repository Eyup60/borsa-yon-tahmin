using BorsaTahmin.Core.Models;

namespace BorsaTahmin.Core.Entities;

/// <summary>
/// Bir haber başlığı (News tablosu). Veri politikası gereği yalnızca başlık, tarih, kaynak ve URL saklanır;
/// haber metni ve yazar bilgisi tutulmaz.
/// </summary>
public sealed class NewsItem
{
    public long Id { get; set; }

    /// <summary>İlgili hisse; <c>null</c> ise piyasa geneli haber (VR-06).</summary>
    public string? Symbol { get; set; }

    /// <summary>Yayın zamanı, Türkiye saatiyle (UTC+3).</summary>
    public DateTime PublishedAt { get; set; }

    /// <summary>Haberin etki ettiği işlem günü; <see cref="Abstractions.INewsProvider.AlignTradingDay"/> ile hesaplanır (VR-07).</summary>
    public DateOnly TradingDay { get; set; }

    public required string Headline { get; set; }

    public required string Source { get; set; }

    /// <summary>Tekil anahtar. URL yoksa içe aktarıcı "archive:{hash}" biçiminde bir değer üretir (VR-05).</summary>
    public required string Url { get; set; }

    /// <summary>Ekibin elle verdiği etiket (eğitim verisi).</summary>
    public Sentiment? ManualLabel { get; set; }

    /// <summary>Duygu modelinin tahmini (NLP-05).</summary>
    public Sentiment? PredictedLabel { get; set; }

    public float? PPos { get; set; }

    public float? PNeg { get; set; }

    public float? PNeu { get; set; }
}
