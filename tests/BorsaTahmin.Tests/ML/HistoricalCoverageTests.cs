using System.Globalization;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using NSubstitute;

namespace BorsaTahmin.Tests.ML;

public sealed class HistoricalCoverageTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"borsa-cov-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void HaberliDonemiFiltrele_IlkHaberGunundenOncesiniAtlarVeKapsamaHesaplar()
    {
        Directory.CreateDirectory(_tempDir);
        var options = Options.Create(new AppOptions { UserDataDirectory = _tempDir });
        var modelStore = new ModelStore(new MLContext(seed: 42), options, NullLogger<ModelStore>.Instance);
        var repo = Substitute.For<IMarketDataRepository>();
        var predictor = new DirectionPredictor(modelStore, repo, options);

        var satirlar = new List<HibritOzellikSatiri>();
        var baslangic = new DateOnly(2025, 1, 2);
        var ilkHaberGunu = baslangic.AddDays(40);
        var rng = new Random(7);

        for (int i = 0; i < 100; i++)
        {
            var tarih = baslangic.AddDays(i);
            bool haberli = tarih >= ilkHaberGunu;
            float duygu = haberli ? (float)(rng.NextDouble() * 1.4 - 0.7) : 0f;
            float haberSayisi = haberli ? 2f : 0f;
            bool artis = haberli ? duygu >= 0f : i % 2 == 0;

            satirlar.Add(new HibritOzellikSatiri
            {
                Sembol = "THYAO",
                Tarih = tarih,
                GunlukGetiri = 0.01f * (i % 5 - 2),
                GetiriGecikme1 = 0.005f,
                GetiriGecikme2 = -0.002f,
                GetiriGecikme3 = 0.003f,
                GetiriGecikme4 = -0.001f,
                Sma5Sma20Orani = 1.01f,
                Rsi14 = 52f,
                Volatilite5 = 0.015f,
                HacimOrani20 = 1.1f,
                SsaTrend = 0.002f,
                Xu100Getiri = 0.004f,
                GunlukDuyguSkoru = duygu,
                HaberSayisi = haberSayisi,
                ErtesiGunYukselis = artis
            });
        }

        var tamSonuc = predictor.EgitKaydetVeKarsilastir(satirlar);
        Assert.True(tamSonuc.EgitimHaberKapsamaOrani < 0.50);
        Assert.Equal(1.0, tamSonuc.TestHaberKapsamaOrani, 3);

        var filtreli = DirectionPredictor.HaberliDonemiFiltrele(satirlar);
        Assert.Equal(60, filtreli.Count);
        Assert.Equal(ilkHaberGunu, filtreli[0].Tarih);

        var filtreliSonuc = predictor.EgitKaydetVeKarsilastir(filtreli);
        Assert.Equal(filtreliSonuc.EgitimSayisi, filtreliSonuc.EgitimHaberliSatirSayisi);
        Assert.Equal(1.0, filtreliSonuc.EgitimHaberKapsamaOrani, 3);
        Assert.Equal(1.0, filtreliSonuc.TestHaberKapsamaOrani, 3);
    }

    [Fact]
    public void PredictionPanelViewModel_RefreshMetrics_HaberKapsamasiniTurkceBicimlendirir()
    {
        Directory.CreateDirectory(_tempDir);
        var options = Options.Create(new AppOptions { UserDataDirectory = _tempDir });
        var modelStore = new ModelStore(new MLContext(seed: 42), options, NullLogger<ModelStore>.Instance);

        var mA = new ModelMetrics("A", DateTime.UtcNow, 0.55, 0.50, 0.56);
        var mB = new ModelMetrics("B", DateTime.UtcNow, 0.61, 0.58, 0.63);
        var rapor = new EgitimKarsilastirmaSonucu(
            mA,
            mB,
            0.06,
            0.08,
            0.07,
            0.52,
            0.49,
            100,
            20,
            30,
            new DateOnly(2026, 9, 1),
            new DateOnly(2026, 12, 17),
            EgitimHaberliSatirSayisi: 80,
            TestHaberliSatirSayisi: 30,
            EgitimHaberKapsamaOrani: 0.80,
            TestHaberKapsamaOrani: 1.00);
        modelStore.WriteComparisonReport(rapor);

        var origCulture = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("en-US");
            var vm = new PredictionPanelViewModel(
                new WeakReferenceMessenger(),
                Substitute.For<IDirectionPredictor>(),
                Substitute.For<IMarketDataRepository>(),
                modelStore,
                NullLogger<PredictionPanelViewModel>.Instance);

            Assert.Contains("Haber kapsama: Eğitim %80,0 / Test %100,0", vm.TestPeriodText, StringComparison.Ordinal);
            Assert.False(vm.IsSentimentGainAccNegative);
            Assert.False(vm.IsSentimentGainF1Negative);
            Assert.False(vm.IsSentimentGainAucNegative);

            var negRapor = new EgitimKarsilastirmaSonucu(
                new ModelMetrics("A", DateTime.UtcNow, 0.56, 0.52, 0.55),
                new ModelMetrics("B", DateTime.UtcNow, 0.50, 0.44, 0.49),
                -0.06, -0.08, -0.06, 0.54, 0.48, 100, 20, 30);
            modelStore.WriteComparisonReport(negRapor);
            vm.RefreshMetrics();

            Assert.True(vm.IsSentimentGainAccNegative);
            Assert.True(vm.IsSentimentGainF1Negative);
            Assert.True(vm.IsSentimentGainAucNegative);
        }
        finally
        {
            CultureInfo.CurrentCulture = origCulture;
        }
    }
}
