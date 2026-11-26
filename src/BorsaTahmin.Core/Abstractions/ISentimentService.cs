using BorsaTahmin.Core.Models;

namespace BorsaTahmin.Core.Abstractions;

/// <summary>Türkçe haber başlıkları için duygu modeli (Aşama 1).</summary>
public interface ISentimentService
{
    /// <summary>Etiketli veriden modeli eğitir, kaydeder ve metriklerini döndürür.</summary>
    ModelMetrics TrainAndSaveModel(string dataPath);

    /// <summary>Bir başlığın duygusunu ve üç sınıfın olasılığını döndürür.</summary>
    SentimentResult PredictSentiment(string headline);
}
