using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Sentiment;

namespace BorsaTahmin.Tests.ML;

public sealed class LabelAgreementTests
{
    [Fact]
    public void TamUyumda_UyumOraniVeCohenKappaBirOlmali()
    {
        var a = new Dictionary<string, Sentiment>(StringComparer.OrdinalIgnoreCase)
        {
            ["THYAO rekor yolcu taşıdı"] = Sentiment.Pozitif,
            ["Şirkete idari ceza kesildi"] = Sentiment.Negatif,
            ["Genel kurul tarihi açıklandı"] = Sentiment.Notr,
        };
        var b = new Dictionary<string, Sentiment>(a, StringComparer.OrdinalIgnoreCase);

        var rapor = LabelAgreementCalculator.Hesapla(a, b);

        Assert.Equal(3, rapor.OrtakBaslikSayisi);
        Assert.Equal(3, rapor.EslesenSayisi);
        Assert.Equal(1.0, rapor.UyumOrani, 6);
        Assert.Equal(1.0, rapor.CohenKappa, 6);
        Assert.Empty(rapor.Anlasmazliklar);
    }

    [Fact]
    public void KismiUyumda_CohenKappaVeAnlasmazliklarDogruHesaplanir()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "borsa-agreement-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var csvA = Path.Combine(tempDir, "a.csv");
            var csvB = Path.Combine(tempDir, "b.csv");

            File.WriteAllLines(csvA,
            [
                "Baslik,Etiket",
                "\"THYAO yeni anlaşma imzaladı, kâr arttı\",2",
                "\"ASELS savunma ihalesi kazandı\",2",
                "\"Şirket zarar açıkladı\",0",
                "\"Merkez Bankası toplantı takvimi duyuruldu\",1",
            ]);

            File.WriteAllLines(csvB,
            [
                "Baslik,Etiket",
                "\"THYAO yeni anlaşma imzaladı, kâr arttı\",2",
                "\"ASELS savunma ihalesi kazandı\",1",
                "\"Şirket zarar açıkladı\",0",
                "\"Merkez Bankası toplantı takvimi duyuruldu\",1",
                "\"Ortak olmayan başlık\",2",
            ]);

            var rapor = LabelAgreementCalculator.HesaplaDosyalardan(csvA, csvB);

            // 4 ortak başlık: A=[2,2,0,1], B=[2,1,0,1] -> P_o = 3/4 = 0.75
            // P_e = (1/4 * 1/4) + (1/4 * 2/4) + (2/4 * 1/4) = 1/16 + 2/16 + 2/16 = 5/16 = 0.3125
            // Kappa = (0.75 - 0.3125) / (1 - 0.3125) = 0.4375 / 0.6875 = 7/11 = 0.636364
            Assert.Equal(4, rapor.OrtakBaslikSayisi);
            Assert.Equal(3, rapor.EslesenSayisi);
            Assert.Equal(0.75, rapor.UyumOrani, 6);
            Assert.Equal(7.0 / 11.0, rapor.CohenKappa, 5);

            var dis = Assert.Single(rapor.Anlasmazliklar);
            Assert.Contains("ASELS", dis.Baslik);
            Assert.Equal(Sentiment.Pozitif, dis.EtiketA);
            Assert.Equal(Sentiment.Notr, dis.EtiketB);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void OrtakBaslikYoksa_AnlamliHataFirlatir()
    {
        var a = new Dictionary<string, Sentiment> { ["Başlık 1"] = Sentiment.Notr };
        var b = new Dictionary<string, Sentiment> { ["Başlık 2"] = Sentiment.Pozitif };

        Assert.Throws<InvalidOperationException>(() => LabelAgreementCalculator.Hesapla(a, b));
    }
}
