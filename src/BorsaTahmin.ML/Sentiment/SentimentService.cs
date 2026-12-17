using System.Globalization;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Infrastructure;
using Microsoft.ML;
using Microsoft.ML.Transforms;
using Microsoft.ML.Transforms.Text;
using SentimentEnum = BorsaTahmin.Core.Models.Sentiment;

namespace BorsaTahmin.ML.Sentiment;

/// <summary>Türkçe haber başlıkları için ML.NET duygu analizi servisi (Aşama 1).</summary>
public sealed class SentimentService(ModelStore modelStore) : ISentimentService
{
    private readonly MLContext _ml = modelStore.Context;

    public ModelMetrics TrainAndSaveModel(string dataPath)
    {
        if (!File.Exists(dataPath))
            throw new FileNotFoundException("Duygu eğitim veri dosyası bulunamadı.", dataPath);

        var satirlar = CsvOku(dataPath);
        return EgitVeKaydet(satirlar);
    }

    /// <summary>Bellekteki örneklerle doğrudan model eğitir (test ve demo için).</summary>
    public ModelMetrics EgitVeKaydet(IReadOnlyList<DuyguEgitimSatiri> hamSatirlar)
    {
        if (hamSatirlar.Count < 10)
            throw new ArgumentException("Eğitim için en az 10 etiketli haber başlığı gereklidir.", nameof(hamSatirlar));

        var temizSatirlar = hamSatirlar
            .Select(s => new DuyguEgitimSatiri
            {
                Headline = TextPreprocessor.Temizle(s.Headline),
                Label = s.Label
            })
            .Where(s => !string.IsNullOrWhiteSpace(s.Headline))
            .ToList();

        var tumVeri = _ml.Data.LoadFromEnumerable(temizSatirlar);
        var bolunmus = _ml.Data.TrainTestSplit(tumVeri, testFraction: 0.2, seed: 42);

        // Kelime (1-2 gram) + Karakter (3-4 gram) n-gram öznitelikleri ve SdcaMaximumEntropy
        var pipeline = _ml.Transforms.Conversion
            .MapValueToKey(
                outputColumnName: "LabelKey",
                inputColumnName: nameof(DuyguEgitimSatiri.Label),
                keyOrdinality: ValueToKeyMappingEstimator.KeyOrdinality.ByValue)
            .Append(_ml.Transforms.Text.FeaturizeText(
                outputColumnName: "Features",
                options: new TextFeaturizingEstimator.Options
                {
                    WordFeatureExtractor = new WordBagEstimator.Options
                    {
                        NgramLength = 2,
                        UseAllLengths = true
                    },
                    CharFeatureExtractor = new WordBagEstimator.Options
                    {
                        NgramLength = 4,
                        UseAllLengths = true
                    },
                    KeepDiacritics = true,
                    KeepNumbers = true
                },
                inputColumnNames: nameof(DuyguEgitimSatiri.Headline)))
            .Append(_ml.MulticlassClassification.Trainers.SdcaMaximumEntropy(
                labelColumnName: "LabelKey",
                featureColumnName: "Features"))
            .Append(_ml.Transforms.Conversion.MapKeyToValue("PredictedLabel"));

        var model = pipeline.Fit(bolunmus.TrainSet);
        var tahminler = model.Transform(bolunmus.TestSet);
        var eval = _ml.MulticlassClassification.Evaluate(tahminler, labelColumnName: "LabelKey");

        // NLP-06: Karışıklık matrisinden gerçek Makro-F1, sınıf bazında Precision / Recall hesabı
        var cm = eval.ConfusionMatrix;
        int sinifSayisi = cm.NumberOfClasses;
        double f1Toplam = 0.0;
        int gecerliSinif = 0;

        for (int i = 0; i < sinifSayisi; i++)
        {
            double tp = cm.Counts[i][i];
            double fp = 0.0;
            double fn = 0.0;

            for (int j = 0; j < sinifSayisi; j++)
            {
                if (j == i) continue;
                fp += cm.Counts[j][i];
                fn += cm.Counts[i][j];
            }

            double precision = (tp + fp) > 0 ? tp / (tp + fp) : 0.0;
            double recall = (tp + fn) > 0 ? tp / (tp + fn) : 0.0;
            double f1 = (precision + recall) > 0 ? (2.0 * precision * recall) / (precision + recall) : 0.0;

            if (tp + fn > 0 || tp + fp > 0)
            {
                f1Toplam += f1;
                gecerliSinif++;
            }
        }

        double makroF1 = gecerliSinif > 0 ? f1Toplam / gecerliSinif : 0.0;

        modelStore.Save(model, bolunmus.TrainSet.Schema, ModelStore.SentimentModel);

        var metrik = new ModelMetrics(
            ModelName: "Sentiment-SdcaMaxEnt",
            TrainedAt: DateTime.UtcNow,
            Accuracy: eval.MacroAccuracy,
            F1: Math.Round(makroF1, 6),
            Auc: Math.Max(0, 1.0 - eval.LogLoss));

        modelStore.WriteMetrics(ModelStore.SentimentMetrics, [metrik]);
        return metrik;
    }

    public SentimentResult PredictSentiment(string headline)
    {
        string temiz = TextPreprocessor.Temizle(headline);
        if (string.IsNullOrWhiteSpace(temiz))
            return new SentimentResult(SentimentEnum.Notr, 0f, 0f, 1f);

        var girdi = new DuyguEgitimSatiri { Headline = temiz };
        var cikti = modelStore.Predict<DuyguEgitimSatiri, DuyguTahminCiktisi>(ModelStore.SentimentModel, girdi);

        // KeyOrdinality.ByValue sayesinde Score dizisi: [0: Negatif, 1: Notr, 2: Pozitif]
        float pNeg = cikti.Score.Length > 0 ? cikti.Score[0] : 0f;
        float pNeu = cikti.Score.Length > 1 ? cikti.Score[1] : 0f;
        float pPos = cikti.Score.Length > 2 ? cikti.Score[2] : 0f;

        // NLP-07: En yüksek olasılık 0.50'nin altındaysa düşük güven -> Nötr
        float enYuksekOlasilik = Math.Max(pNeg, Math.Max(pNeu, pPos));
        SentimentEnum etiket;
        if (enYuksekOlasilik < 0.50f)
        {
            etiket = SentimentEnum.Notr;
        }
        else
        {
            etiket = Enum.IsDefined(typeof(SentimentEnum), (int)cikti.PredictedLabel)
                ? (SentimentEnum)cikti.PredictedLabel
                : SentimentEnum.Notr;
        }

        return new SentimentResult(etiket, pPos, pNeg, pNeu);
    }

    /// <summary>
    /// S_d = (1 / N_d) * Σ (P_poz - P_neg) formülüyle ilgili hisse ve işlem gününün duygu skorunu hesaplar (NLP-04).
    /// </summary>
    public DailySentiment CalculateDailySentiment(string symbol, DateOnly tradingDay, IEnumerable<NewsItem> newsItems)
    {
        var gununHaberleri = newsItems
            .Where(n => n.TradingDay == tradingDay &&
                        (string.Equals(n.Symbol, symbol, StringComparison.OrdinalIgnoreCase) || n.Symbol is null))
            .ToList();

        if (gununHaberleri.Count == 0)
        {
            return new DailySentiment
            {
                Symbol = symbol,
                TradingDay = tradingDay,
                Score = 0.0,
                NewsCount = 0
            };
        }

        double toplamFark = 0.0;
        foreach (var haber in gununHaberleri)
        {
            float pPos, pNeg;
            if (haber.PPos.HasValue && haber.PNeg.HasValue)
            {
                pPos = haber.PPos.Value;
                pNeg = haber.PNeg.Value;
            }
            else
            {
                var sonuc = PredictSentiment(haber.Headline);
                haber.PredictedLabel = sonuc.Label;
                haber.PPos = sonuc.PPos;
                haber.PNeg = sonuc.PNeg;
                haber.PNeu = sonuc.PNeu;
                pPos = sonuc.PPos;
                pNeg = sonuc.PNeg;
            }

            toplamFark += (pPos - pNeg);
        }

        double skor = Math.Clamp(toplamFark / gununHaberleri.Count, -1.0, 1.0);

        return new DailySentiment
        {
            Symbol = symbol,
            TradingDay = tradingDay,
            Score = Math.Round(skor, 6),
            NewsCount = gununHaberleri.Count
        };
    }

    private static List<DuyguEgitimSatiri> CsvOku(string yol)
    {
        var sonuc = new List<DuyguEgitimSatiri>();
        foreach (var satir in File.ReadLines(yol).Skip(1))
        {
            if (string.IsNullOrWhiteSpace(satir)) continue;

            int sonVirgul = satir.LastIndexOf(',');
            if (sonVirgul <= 0) continue;

            string baslik = satir[..sonVirgul].Trim().Trim('"');
            string etiketStr = satir[(sonVirgul + 1)..].Trim().Trim('"').ToLower(new CultureInfo("tr-TR"));

            uint? etiket = etiketStr switch
            {
                "0" or "negatif" or "negative" => (uint)SentimentEnum.Negatif,
                "1" or "notr" or "nötr" or "neutral" => (uint)SentimentEnum.Notr,
                "2" or "pozitif" or "positive" => (uint)SentimentEnum.Pozitif,
                _ => null
            };

            if (etiket.HasValue && !string.IsNullOrWhiteSpace(baslik))
                sonuc.Add(new DuyguEgitimSatiri { Headline = baslik, Label = etiket.Value });
        }

        return sonuc;
    }
}
