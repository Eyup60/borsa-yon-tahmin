using System.Text.Json;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Sentiment;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;

namespace BorsaTahmin.Tests.ML;

/// <summary>Duygu modelinin değerlendirmesi (NLP-06): sınıf bazında sonuçlar, karışıklık matrisi ve makro AUC.</summary>
public sealed class SentimentEvaluationTests
{
    /// <summary>Skorlar sınıfları kusursuz ayırıyorsa AUC 1, hiç ayırmıyorsa 0,5; örneği olmayan sınıf atlanır.</summary>
    [Fact]
    public void MakroAuc_BilinenSkorlarlaDogruHesaplanir()
    {
        // 0 ve 1 sınıfları kusursuz ayrılıyor; 2. sınıfın test örneği yok (ortalamaya katılmaz).
        var kusursuz = new List<(int, float[])>
        {
            (0, [0.9f, 0.1f, 0f]), (0, [0.8f, 0.2f, 0f]),
            (1, [0.2f, 0.8f, 0f]), (1, [0.1f, 0.9f, 0f]),
        };
        Assert.Equal(1.0, SentimentService.MakroAuc(kusursuz, 3), 6);

        // Bütün skorlar eşit: model sınıfları ayıramıyor.
        var esit = new List<(int, float[])>
        {
            (0, [0.5f, 0.5f]), (1, [0.5f, 0.5f]), (0, [0.5f, 0.5f]), (1, [0.5f, 0.5f]),
        };
        Assert.Equal(0.5, SentimentService.MakroAuc(esit, 2), 6);
    }

    /// <summary>
    /// Eğitim; sınıf bazında precision/recall/F1 ve karışıklık matrisini sentiment_evaluation.json dosyasına yazar.
    /// Metrik dosyasındaki F1 makro-F1, AUC ise gerçek (bire karşı hepsi) makro AUC'dir.
    /// Örnek başlıklar testlere özel uydurmadır.
    /// </summary>
    [Fact]
    public void Egitim_AyrintiliDegerlendirmeyiYazar()
    {
        var folder = Path.Combine(Path.GetTempPath(), "borsa-duygu-" + Guid.NewGuid().ToString("N"));
        var store = new ModelStore(new MLContext(seed: 42),
            Options.Create(new AppOptions { UserDataDirectory = folder }), NullLogger<ModelStore>.Instance);
        var service = new SentimentService(store);

        var rows = new List<DuyguEgitimSatiri>();
        for (var i = 0; i < 25; i++)
        {
            rows.Add(new DuyguEgitimSatiri { Headline = $"Şirket {i}. çeyrekte rekor kâr açıkladı ve temettü artırdı", Label = 2 });
            rows.Add(new DuyguEgitimSatiri { Headline = $"Şirket {i}. çeyrekte zarar etti, soruşturma başlatıldı", Label = 0 });
            rows.Add(new DuyguEgitimSatiri { Headline = $"Genel kurul {i}. kez toplanacak, gündem açıklandı", Label = 1 });
        }

        try
        {
            var metrics = service.EgitVeKaydet(rows, ["ornek-dosya.csv"]);
            var evaluation = service.SonDegerlendirme;

            Assert.NotNull(evaluation);
            Assert.Equal(["Negatif", "Nötr", "Pozitif"], evaluation.Siniflar);
            Assert.Equal(3, evaluation.SinifSonuclari.Count);
            Assert.Equal(evaluation.TestSayisi, evaluation.KarisiklikMatrisi.Sum(r => r.Sum()));
            Assert.Equal(evaluation.TestSayisi, evaluation.SinifSonuclari.Sum(s => s.Destek));
            Assert.Equal(75, evaluation.EgitimSayisi + evaluation.TestSayisi);
            Assert.Equal(75, evaluation.ToplamBaslikSayisi);
            Assert.Equal(["ornek-dosya.csv"], evaluation.KaynakDosyalar);
            Assert.Equal(evaluation.MakroF1, metrics.F1, 6);
            Assert.Equal(evaluation.MakroAuc, metrics.Auc, 6);
            Assert.InRange(metrics.Auc, 0.0, 1.0);

            var json = File.ReadAllText(Path.Combine(store.ModelsDirectory, ModelStore.SentimentEvaluation));
            var fromFile = JsonSerializer.Deserialize<DuyguDegerlendirmesi>(json);
            Assert.NotNull(fromFile);
            Assert.Equal(evaluation.TestSayisi, fromFile.TestSayisi);
            Assert.Equal(["ornek-dosya.csv"], fromFile.KaynakDosyalar);
            Assert.Equal(75, fromFile.ToplamBaslikSayisi);
            Assert.Equal(3, fromFile.KarisiklikMatrisi.Count);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public void EtiketDosyalariniSec_SentetikVeOrtakDosyalariniVarsayilanOlarakAtlar()
    {
        var folder = Path.Combine(Path.GetTempPath(), "borsa-etiket-sec-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "eyup.csv"), "Baslik,Etiket\n");
            File.WriteAllText(Path.Combine(folder, "kadir.csv"), "Baslik,Etiket\n");
            File.WriteAllText(Path.Combine(folder, "sentetik-ornekler.csv"), "Baslik,Etiket\n");
            File.WriteAllText(Path.Combine(folder, "ortak-50.csv"), "Baslik,Etiket\n");

            var varsayilan = SentimentService.EtiketDosyalariniSec(folder, sentetikDahil: false)
                .Select(Path.GetFileName)
                .ToList();
            Assert.Equal(["eyup.csv", "kadir.csv"], varsayilan);

            var sentetikli = SentimentService.EtiketDosyalariniSec(folder, sentetikDahil: true)
                .Select(Path.GetFileName)
                .ToList();
            Assert.Equal(["eyup.csv", "kadir.csv", "sentetik-ornekler.csv"], sentetikli);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }

    [Fact]
    public void EgitVeKaydet_DengesizVerideKatmanliBolmeIleTumSiniflarTestteYerAlir()
    {
        var folder = Path.Combine(Path.GetTempPath(), "borsa-duygu-strat-" + Guid.NewGuid().ToString("N"));
        var store = new ModelStore(new MLContext(seed: 42),
            Options.Create(new AppOptions { UserDataDirectory = folder }), NullLogger<ModelStore>.Instance);
        var service = new SentimentService(store);

        var rows = new List<DuyguEgitimSatiri>();
        for (var i = 0; i < 60; i++)
            rows.Add(new DuyguEgitimSatiri { Headline = $"Şirket genel kurul gündemi {i} maddesini duyurdu", Label = 1 });
        for (var i = 0; i < 23; i++)
            rows.Add(new DuyguEgitimSatiri { Headline = $"Şirket {i} yeni sipariş ve kâr artışı açıkladı", Label = 2 });
        for (var i = 0; i < 17; i++)
            rows.Add(new DuyguEgitimSatiri { Headline = $"Şirket {i} zarar ve soruşturma nedeniyle düştü", Label = 0 });

        try
        {
            service.EgitVeKaydet(rows, ["dengesiz-test.csv"]);
            var eval = service.SonDegerlendirme;

            Assert.NotNull(eval);
            Assert.Equal(3, eval.SinifSonuclari.Count);
            Assert.All(eval.SinifSonuclari, s => Assert.True(s.Destek > 0));
            Assert.Equal(100, eval.EgitimSayisi + eval.TestSayisi);
        }
        finally
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, recursive: true);
            }
        }
    }
}
