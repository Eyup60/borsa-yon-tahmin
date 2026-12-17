using BorsaTahmin.Core.Configuration;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Sentiment;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using Xunit;

namespace BorsaTahmin.Tests.ML;

public sealed class SentimentTests
{
    private static ModelStore CreateModelStore()
    {
        return new ModelStore(
            new MLContext(seed: 42),
            Options.Create(new AppOptions()),
            NullLogger<ModelStore>.Instance);
    }

    [Theory]
    [InlineData("İŞLEM", "işlem")]
    [InlineData("IŞIK", "ışık")]
    public void Temizle_TurkceKucukHarfeCevirir(string girdi, string beklenen)
    {
        var sonuc = TextPreprocessor.Temizle(girdi);
        Assert.Equal(beklenen, sonuc);
    }

    [Fact]
    public void Temizle_DegilVeYuzdeIsaretiniKorur()
    {
        var sonuc = TextPreprocessor.Temizle("Şirket %15 büyüdü ancak kâr yeterli değil.");
        Assert.Contains("değil", sonuc);
        Assert.Contains("%15", sonuc);
    }

    [Fact]
    public void CalculateDailySentiment_BeklenenSkoruHesaplar()
    {
        var service = new SentimentService(CreateModelStore());
        var gun = new DateOnly(2026, 12, 16);

        var haberler = new List<NewsItem>
        {
            new()
            {
                Symbol = "THYAO",
                TradingDay = gun,
                Headline = "Haber 1",
                Source = "Test",
                Url = "https://example.com/1",
                PPos = 0.8f,
                PNeg = 0.1f,
                PNeu = 0.1f
            },
            new()
            {
                Symbol = "THYAO",
                TradingDay = gun,
                Headline = "Haber 2",
                Source = "Test",
                Url = "https://example.com/2",
                PPos = 0.2f,
                PNeg = 0.6f,
                PNeu = 0.2f
            }
        };

        var sonuc = service.CalculateDailySentiment("THYAO", gun, haberler);

        // ((0.8 - 0.1) + (0.2 - 0.6)) / 2 = (0.7 - 0.4) / 2 = 0.15
        Assert.Equal(0.15, sonuc.Score, precision: 2);
        Assert.Equal(2, sonuc.NewsCount);
    }

    [Fact]
    public void CalculateDailySentiment_HaberYoksaSifirDoner()
    {
        var service = new SentimentService(CreateModelStore());
        var gun = new DateOnly(2026, 12, 16);

        var sonuc = service.CalculateDailySentiment("THYAO", gun, []);

        Assert.Equal(0.0, sonuc.Score);
        Assert.Equal(0, sonuc.NewsCount);
    }
}
