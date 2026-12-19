using System.Globalization;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Infrastructure;
using Microsoft.ML;
using Microsoft.ML.Data;
using Microsoft.ML.Transforms;
using Microsoft.ML.Transforms.Text;
using SentimentEnum = BorsaTahmin.Core.Models.Sentiment;

namespace BorsaTahmin.ML.Sentiment;

/// <summary>Türkçe haber başlıkları için ML.NET duygu analizi servisi (Aşama 1).</summary>
public sealed class SentimentService(ModelStore modelStore) : ISentimentService
{
    private readonly MLContext _ml = modelStore.Context;

    /// <summary>Son eğitimin ayrıntılı test değerlendirmesi (eğitim yapılmadıysa null). Trainer konsola basar.</summary>
    public DuyguDegerlendirmesi? SonDegerlendirme { get; private set; }

    public ModelMetrics TrainAndSaveModel(string dataPath) =>
        TrainAndSaveModel(dataPath, [Path.GetFileName(dataPath)]);

    public ModelMetrics TrainAndSaveModel(string dataPath, IReadOnlyList<string>? kaynakDosyalar)
    {
        if (!File.Exists(dataPath))
            throw new FileNotFoundException("Duygu eğitim veri dosyası bulunamadı.", dataPath);

        var satirlar = CsvOku(dataPath);
        return EgitVeKaydet(satirlar, kaynakDosyalar);
    }

    /// <summary>
    /// Etiket klasöründeki eğitim CSV dosyalarını seçer: etiketsiz şablonları (`ortak-*`) her zaman,
    /// adında `sentetik` geçen dosyaları ise <paramref name="sentetikDahil"/> false iken atlar.
    /// </summary>
    public static IReadOnlyList<string> EtiketDosyalariniSec(string klasor, bool sentetikDahil = false)
    {
        if (!Directory.Exists(klasor))
        {
            return [];
        }

        return Directory.GetFiles(klasor, "*.csv")
            .Where(yol =>
            {
                var ad = Path.GetFileName(yol);
                if (ad.StartsWith("ortak-", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                if (!sentetikDahil && ad.Contains("sentetik", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return true;
            })
            .OrderBy(yol => yol, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Bellekteki örneklerle doğrudan model eğitir (test ve demo için).</summary>
    public ModelMetrics EgitVeKaydet(IReadOnlyList<DuyguEgitimSatiri> hamSatirlar, IReadOnlyList<string>? kaynakDosyalar = null)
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

        var (trainList, testList) = StratifiedSplit(temizSatirlar, testFraction: 0.2, seed: 42);
        var classCounts = trainList
            .GroupBy(x => x.Label)
            .ToDictionary(g => g.Key, g => g.Count());
        int distinctClasses = Math.Max(1, classCounts.Count);
        foreach (var row in trainList)
        {
            row.Weight = MathF.Sqrt(trainList.Count / (float)(distinctClasses * classCounts[row.Label]));
        }

        var trainData = _ml.Data.LoadFromEnumerable(trainList);
        var testData = _ml.Data.LoadFromEnumerable(testList);

        // Kelime (1-2 gram) + Karakter (3-4 gram) n-gram öznitelikleri ve sınıf ağırlıklı SdcaMaximumEntropy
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
                featureColumnName: "Features",
                exampleWeightColumnName: nameof(DuyguEgitimSatiri.Weight)))
            .Append(_ml.Transforms.Conversion.MapKeyToValue("PredictedLabel"));

        var model = pipeline.Fit(trainData);
        var tahminler = model.Transform(testData);
        var eval = _ml.MulticlassClassification.Evaluate(tahminler, labelColumnName: "LabelKey");

        // NLP-06: karışıklık matrisinden sınıf bazında precision / recall / F1, makro-F1 ve bire karşı hepsi AUC.
        var degerlendirme = Degerlendir(eval, tahminler, trainList.Count, testList.Count, kaynakDosyalar, temizSatirlar.Count);
        SonDegerlendirme = degerlendirme;

        modelStore.Save(model, trainData.Schema, ModelStore.SentimentModel);

        var metrik = new ModelMetrics(
            ModelName: "Sentiment-SdcaMaxEnt",
            TrainedAt: degerlendirme.EgitimZamani,
            Accuracy: eval.MacroAccuracy,
            F1: Math.Round(degerlendirme.MakroF1, 6),
            Auc: Math.Round(degerlendirme.MakroAuc, 6));

        modelStore.WriteJson(ModelStore.SentimentEvaluation, degerlendirme);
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

    /// <summary>Etiket anahtarlarının özgün değerleri (0 Negatif, 1 Nötr, 2 Pozitif) anahtar sırasıyla.</summary>
    private static string[] SinifAdlari(DataViewSchema schema)
    {
        VBuffer<uint> degerler = default;
        schema["LabelKey"].GetKeyValues(ref degerler);
        return degerler.DenseValues()
            .Select(v => v switch
            {
                (uint)SentimentEnum.Negatif => "Negatif",
                (uint)SentimentEnum.Notr => "Nötr",
                (uint)SentimentEnum.Pozitif => "Pozitif",
                _ => v.ToString(CultureInfo.InvariantCulture),
            })
            .ToArray();
    }

    private static (List<DuyguEgitimSatiri> Train, List<DuyguEgitimSatiri> Test) StratifiedSplit(
        IReadOnlyList<DuyguEgitimSatiri> rows,
        double testFraction,
        int seed)
    {
        var rng = new Random(seed);
        var train = new List<DuyguEgitimSatiri>();
        var test = new List<DuyguEgitimSatiri>();

        foreach (var group in rows.GroupBy(r => r.Label).OrderBy(g => g.Key))
        {
            var shuffled = group.OrderBy(_ => rng.Next()).ToList();
            int testCount = shuffled.Count >= 2
                ? Math.Max(1, (int)Math.Round(shuffled.Count * testFraction))
                : 0;
            testCount = Math.Min(testCount, Math.Max(0, shuffled.Count - 1));

            test.AddRange(shuffled.Take(testCount));
            train.AddRange(shuffled.Skip(testCount));
        }

        return (train, test);
    }

    private DuyguDegerlendirmesi Degerlendir(
        MulticlassClassificationMetrics eval,
        IDataView tahminler,
        int egitimSayisi,
        int testSayisi,
        IReadOnlyList<string>? kaynakDosyalar,
        int toplamBaslikSayisi)
    {
        var cm = eval.ConfusionMatrix;
        int k = cm.NumberOfClasses;
        var adlar = SinifAdlari(tahminler.Schema);
        var matris = new List<IReadOnlyList<int>>(k);
        var sonuclar = new List<DuyguSinifSonucu>(k);

        for (int i = 0; i < k; i++)
        {
            matris.Add(Enumerable.Range(0, k).Select(j => (int)Math.Round(cm.Counts[i][j])).ToList());

            double tp = cm.Counts[i][i];
            double fn = Enumerable.Range(0, k).Where(j => j != i).Sum(j => cm.Counts[i][j]);
            double fp = Enumerable.Range(0, k).Where(j => j != i).Sum(j => cm.Counts[j][i]);
            double precision = tp + fp > 0 ? tp / (tp + fp) : 0.0;
            double recall = tp + fn > 0 ? tp / (tp + fn) : 0.0;
            double f1 = precision + recall > 0 ? 2.0 * precision * recall / (precision + recall) : 0.0;

            var ad = i < adlar.Length ? adlar[i] : i.ToString(CultureInfo.InvariantCulture);
            sonuclar.Add(new DuyguSinifSonucu(ad, (int)Math.Round(tp + fn), Math.Round(precision, 6), Math.Round(recall, 6), Math.Round(f1, 6)));
        }

        // Makro-F1: test setinde gerçek ya da tahmin olarak görünen sınıfların F1 ortalaması.
        var gorunen = sonuclar.Where((s, i) => s.Destek > 0 || Enumerable.Range(0, k).Any(j => cm.Counts[j][i] > 0)).ToList();
        double makroF1 = gorunen.Count > 0 ? gorunen.Average(s => s.F1) : 0.0;

        return new DuyguDegerlendirmesi(
            EgitimZamani: DateTime.UtcNow,
            EgitimSayisi: egitimSayisi,
            TestSayisi: testSayisi,
            Dogruluk: Math.Round(eval.MicroAccuracy, 6),
            MakroDogruluk: Math.Round(eval.MacroAccuracy, 6),
            MakroF1: Math.Round(makroF1, 6),
            MakroAuc: Math.Round(MakroAuc(tahminler, k), 6),
            LogLoss: Math.Round(eval.LogLoss, 6),
            Siniflar: adlar,
            SinifSonuclari: sonuclar,
            KarisiklikMatrisi: matris,
            KaynakDosyalar: kaynakDosyalar,
            ToplamBaslikSayisi: toplamBaslikSayisi);
    }

    /// <summary>
    /// Çok sınıflı AUC: her sınıf için "bu sınıf mı, değil mi" (bire karşı hepsi) AUC hesaplanır ve ortalaması alınır.
    /// AUC = rastgele bir pozitif örneğin skorunun rastgele bir negatifinkinden büyük olma olasılığı (eşitlik yarım sayılır).
    /// Test setinde hem pozitifi hem negatifi olmayan sınıf ortalamaya katılmaz.
    /// </summary>
    internal static double MakroAuc(IReadOnlyList<(int Sinif, float[] Skorlar)> satirlar, int sinifSayisi)
    {
        var auclar = new List<double>();
        for (int c = 0; c < sinifSayisi; c++)
        {
            var pozitif = satirlar.Where(r => r.Sinif == c).Select(r => r.Skorlar[c]).ToList();
            var negatif = satirlar.Where(r => r.Sinif != c).Select(r => r.Skorlar[c]).ToList();
            if (pozitif.Count == 0 || negatif.Count == 0)
            {
                continue;
            }

            double kazanc = 0;
            foreach (var p in pozitif)
            {
                foreach (var n in negatif)
                {
                    kazanc += p > n ? 1.0 : p == n ? 0.5 : 0.0;
                }
            }

            auclar.Add(kazanc / (pozitif.Count * (double)negatif.Count));
        }

        return auclar.Count > 0 ? auclar.Average() : 0.0;
    }

    private double MakroAuc(IDataView tahminler, int sinifSayisi)
    {
        // Anahtar değerleri 1'den başlar (0 = eksik); skor vektörünün sırası anahtar sırasıdır.
        var satirlar = _ml.Data.CreateEnumerable<SkorSatiri>(tahminler, reuseRowObject: false)
            .Where(r => r.LabelKey > 0 && r.Score.Length >= sinifSayisi)
            .Select(r => ((int)r.LabelKey - 1, r.Score))
            .ToList();
        return MakroAuc(satirlar, sinifSayisi);
    }

    private sealed class SkorSatiri
    {
        public uint LabelKey { get; set; }

        public float[] Score { get; set; } = [];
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
