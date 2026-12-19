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

    /// <summary>Sınıf dengesizliğini yumuşatmak için yalnızca eğitim setinde hesaplanan örnek ağırlığı.</summary>
    public float Weight { get; set; } = 1f;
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
/// <summary>Bir duygu sınıfının test setindeki sonucu (NLP-06).</summary>
/// <param name="Destek">Test setinde bu sınıfa ait gerçek örnek sayısı.</param>
public sealed record DuyguSinifSonucu(string Sinif, int Destek, double Precision, double Recall, double F1);

/// <summary>
/// Duygu modelinin test setindeki ayrıntılı değerlendirmesi (NLP-06): Trainer konsoluna ve
/// sentiment_evaluation.json dosyasına yazılır.
/// </summary>
/// <param name="Dogruluk">Doğru tahmin oranı (micro accuracy).</param>
/// <param name="MakroDogruluk">Sınıf bazında recall ortalaması (macro accuracy).</param>
/// <param name="MakroAuc">Bire karşı hepsi (one-vs-rest) AUC değerlerinin sınıf ortalaması.</param>
/// <param name="KarisiklikMatrisi">Satır: gerçek sınıf, sütun: tahmin edilen sınıf (Siniflar sırasıyla).</param>
public sealed record DuyguDegerlendirmesi(
    DateTime EgitimZamani,
    int EgitimSayisi,
    int TestSayisi,
    double Dogruluk,
    double MakroDogruluk,
    double MakroF1,
    double MakroAuc,
    double LogLoss,
    IReadOnlyList<string> Siniflar,
    IReadOnlyList<DuyguSinifSonucu> SinifSonuclari,
    IReadOnlyList<IReadOnlyList<int>> KarisiklikMatrisi,
    IReadOnlyList<string>? KaynakDosyalar = null,
    int? ToplamBaslikSayisi = null);
