using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using Xunit;

namespace BorsaTahmin.Tests.ML;

/// <summary>
/// Gereksinim belgesindeki (ZS-01, ZS-03, ZS-06, UC-3, Bölüm 9, Testler 10.1)
/// zorunlu doğrulama testleri.
/// </summary>
public sealed class RequirementVerificationTests : IDisposable
{
    private readonly string _geciciKlasor;

    public RequirementVerificationTests()
    {
        _geciciKlasor = Path.Combine(Path.GetTempPath(), $"BorsaReqTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_geciciKlasor);
    }

    public void Dispose()
    {
        try
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(_geciciKlasor))
                Directory.Delete(_geciciKlasor, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void SmaExtension_ElleHesaplananBilinenSeriyle_TamEslesmeli()
    {
        var barlar = BarSerisiOlustur([10m, 20m, 30m, 40m, 50m, 60m]);

        double[] sma5 = barlar.Sma(5);

        Assert.Equal(6, sma5.Length);
        Assert.True(double.IsNaN(sma5[0]));
        Assert.True(double.IsNaN(sma5[3]));
        Assert.Equal(30.0, sma5[4], precision: 6);
        Assert.Equal(40.0, sma5[5], precision: 6);
    }

    [Fact]
    public void RsiExtension_ElleHesaplananBilinenSeriyle_TamEslesmeli()
    {
        var fiyatlar = new List<decimal> { 100m };
        for (int i = 0; i < 7; i++)
            fiyatlar.Add(fiyatlar[^1] + 2m);
        for (int i = 0; i < 7; i++)
            fiyatlar.Add(fiyatlar[^1] - 1m);

        var barlar = BarSerisiOlustur(fiyatlar);
        double[] rsi14 = barlar.Rsi(14);

        Assert.Equal(15, rsi14.Length);
        Assert.True(double.IsNaN(rsi14[13]));
        Assert.Equal(66.666667, rsi14[14], precision: 4);
    }

    [Fact]
    public void TeknikVeHibritOzellikler_GelecekVeriDegistiginde_SizintiOlmamali()
    {
        var baslangic = new DateOnly(2025, 1, 2);
        var orijinalBarlar = Enumerable.Range(0, 60)
            .Select(i => new PriceBar
            {
                Symbol = "THYAO",
                Date = baslangic.AddDays(i),
                Open = 100m + i,
                High = 102m + i,
                Low = 99m + i,
                Close = 100m + i,
                AdjClose = 100m + i,
                Volume = 500_000 + i * 1000
            })
            .ToList();

        var gelecekDegismisBarlar = orijinalBarlar
            .Select((b, idx) => idx <= 45
                ? b
                : new PriceBar
                {
                    Symbol = b.Symbol,
                    Date = b.Date,
                    Open = b.Open * 5m,
                    High = b.High * 5m,
                    Low = b.Low * 5m,
                    Close = b.Close * 5m,
                    AdjClose = b.AdjClose * 5m,
                    Volume = b.Volume * 20
                })
            .ToList();

        var kesimTarihi = orijinalBarlar[45].Date;
        IFeatureBuilder builder = new FeatureBuilder();

        var satirlar1 = builder.EgitimSatirlariOlustur("THYAO", orijinalBarlar)
            .Where(x => x.Tarih <= kesimTarihi)
            .ToList();

        var satirlar2 = builder.EgitimSatirlariOlustur("THYAO", gelecekDegismisBarlar)
            .Where(x => x.Tarih <= kesimTarihi)
            .ToList();

        Assert.Equal(satirlar1.Count, satirlar2.Count);
        for (int i = 0; i < satirlar1.Count; i++)
        {
            Assert.Equal(satirlar1[i].Tarih, satirlar2[i].Tarih);
            Assert.Equal(satirlar1[i].Sma5Sma20Orani, satirlar2[i].Sma5Sma20Orani);
            Assert.Equal(satirlar1[i].Rsi14, satirlar2[i].Rsi14);
            Assert.Equal(satirlar1[i].Volatilite5, satirlar2[i].Volatilite5);
            Assert.Equal(satirlar1[i].HacimOrani20, satirlar2[i].HacimOrani20);
            Assert.Equal(satirlar1[i].SsaTrend, satirlar2[i].SsaTrend);
        }
    }

    [Fact]
    public void ErtesiIslemGunu_CumaVeTatilSonrasi_DogruIslemGununuDonmeli()
    {
        var cuma = new DateOnly(2026, 12, 18);
        Assert.Equal(new DateOnly(2026, 12, 21), BistIslemTakvimi.ErtesiIslemGunu(cuma));

        var tatilOncesi = new DateOnly(2026, 4, 22);
        Assert.Equal(new DateOnly(2026, 4, 24), BistIslemTakvimi.ErtesiIslemGunu(tatilOncesi));
    }

    [Fact]
    public void IFeatureBuilder_HaberSayisiNd_OzellikSatirinaEklenmeli()
    {
        var baslangic = new DateOnly(2025, 1, 2);
        var barlar = Enumerable.Range(0, 50)
            .Select(i => new PriceBar
            {
                Symbol = "ASELS",
                Date = baslangic.AddDays(i),
                Open = 80m + i * 0.5m,
                High = 81m + i * 0.5m,
                Low = 79m + i * 0.5m,
                Close = 80m + i * 0.5m,
                AdjClose = 80m + i * 0.5m,
                Volume = 1_000_000
            })
            .ToList();

        var hedefGun = barlar[42].Date;
        var duygular = new List<DailySentiment>
        {
            new() { Symbol = "ASELS", TradingDay = hedefGun, Score = 0.72, NewsCount = 6 }
        };

        IFeatureBuilder builder = new FeatureBuilder();
        var satirlar = builder.EgitimSatirlariOlustur("ASELS", barlar, duygular);
        var hedefSatir = satirlar.Single(x => x.Tarih == hedefGun);

        Assert.Equal(0.72f, hedefSatir.GunlukDuyguSkoru, precision: 4);
        Assert.Equal(6f, hedefSatir.HaberSayisi);
    }

    [Fact]
    public void StrategyDeseni_ModelAVeModelB_FarkliStratejiUygulamalariOlmali()
    {
        IDirectionModelStrategy stratejiA = new PriceOnlyDirectionStrategy();
        IDirectionModelStrategy stratejiB = new HybridDirectionStrategy();

        Assert.Equal(ModelNames.A, stratejiA.ModelName);
        Assert.Equal(ModelNames.B, stratejiB.ModelName);
        Assert.DoesNotContain(nameof(ModelGirdiSatiri.GunlukDuyguSkoru), stratejiA.FeatureColumns);
        Assert.Contains(nameof(ModelGirdiSatiri.GunlukDuyguSkoru), stratejiB.FeatureColumns);
        Assert.Contains(nameof(ModelGirdiSatiri.HaberSayisi), stratejiB.FeatureColumns);
    }

    [Fact]
    public async Task SqlitePredictionsTablosu_TahminKaydetmeliVeGerceklesenYonuGuncellemeli()
    {
        var ct = TestContext.Current.CancellationToken;
        var options = Options.Create(new AppOptions
        {
            UserDataDirectory = _geciciKlasor,
            Stocks =
            [
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", IsIndex = false },
                new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true }
            ]
        });

        string dbPath = options.Value.ResolveDatabasePath();
        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

        var sqliteRepo = new SqliteMarketDataRepository(new TestDbFactory(dbOptions), options);
        await sqliteRepo.EnsureInitializedAsync(ct);

        var ml = new MLContext(seed: 42);
        var store = new ModelStore(ml, options, NullLogger<ModelStore>.Instance);
        var predictor = new DirectionPredictor(store, sqliteRepo, options);

        var isGunleri = new List<DateOnly>();
        var gun = new DateOnly(2025, 1, 2);
        while (isGunleri.Count < 95)
        {
            if (BistIslemTakvimi.IsTradingDay(gun))
                isGunleri.Add(gun);
            gun = gun.AddDays(1);
        }

        var barlar = isGunleri.Select((d, idx) => new PriceBar
        {
            Symbol = "THYAO",
            Date = d,
            Open = 280m + idx,
            High = 282m + idx,
            Low = 279m + idx,
            Close = 280m + idx,
            AdjClose = 280m + idx,
            Volume = 2_000_000
        }).ToList();

        var duygular = isGunleri.Select((d, idx) => new DailySentiment
        {
            Symbol = "THYAO",
            TradingDay = d,
            Score = idx % 2 == 0 ? 0.6 : -0.4,
            NewsCount = 3
        }).ToList();

        await sqliteRepo.UpsertPricesAsync(barlar, ct);
        foreach (var d in duygular)
            await sqliteRepo.UpsertDailySentimentAsync(d, ct);

        var ozellikler = new FeatureBuilder().EgitimSatirlariOlustur("THYAO", barlar, duygular);
        predictor.EgitKaydetVeKarsilastir(ozellikler);

        var sonIslemGunu = isGunleri[^1];
        var tahmin = await predictor.PredictNextDayAsync("THYAO", sonIslemGunu, ModelNames.B, ct);

        var kayitlar = await sqliteRepo.GetPredictionsAsync("THYAO", ct: ct);
        Assert.Single(kayitlar);
        Assert.Equal(tahmin.ForDate, kayitlar[0].ForDate);
        Assert.Null(kayitlar[0].ActualDirection);

        var ertesiGunBar = new PriceBar
        {
            Symbol = "THYAO",
            Date = tahmin.ForDate,
            Open = 390m,
            High = 395m,
            Low = 389m,
            Close = 394m,
            AdjClose = 394m,
            Volume = 3_000_000
        };
        await sqliteRepo.UpsertPricesAsync([ertesiGunBar], ct);

        var guncelFiyatlar = await sqliteRepo.GetPricesAsync("THYAO", isGunleri[0], ct);
        await sqliteRepo.UpdateActualDirectionsAsync("THYAO", guncelFiyatlar, ct);

        var guncelKayitlar = await sqliteRepo.GetPredictionsAsync("THYAO", ct: ct);
        Assert.Equal(Direction.Yukselis, guncelKayitlar[0].ActualDirection);
    }

    private static List<PriceBar> BarSerisiOlustur(IReadOnlyList<decimal> kapanislar)
    {
        var baslangic = new DateOnly(2025, 1, 2);
        return kapanislar
            .Select((fiyat, i) => new PriceBar
            {
                Symbol = "TEST",
                Date = baslangic.AddDays(i),
                Open = fiyat,
                High = fiyat,
                Low = fiyat,
                Close = fiyat,
                AdjClose = fiyat,
                Volume = 1000
            })
            .ToList();
    }

    private sealed class TestDbFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }
}
