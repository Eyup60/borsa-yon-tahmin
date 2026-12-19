using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using Xunit;

namespace BorsaTahmin.Tests.ML;

public sealed class DirectionPredictorTests : IDisposable
{
    private readonly string _geciciKlasor;
    private readonly ModelStore _modelStore;
    private readonly SahteMarketRepository _repository;
    private readonly IOptions<AppOptions> _options;

    public DirectionPredictorTests()
    {
        _geciciKlasor = Path.Combine(Path.GetTempPath(), $"BorsaTahminTest_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_geciciKlasor);

        _options = Options.Create(new AppOptions
        {
            UserDataDirectory = _geciciKlasor,
            Stocks =
            [
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", IsIndex = false },
                new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true }
            ]
        });

        _modelStore = new ModelStore(new MLContext(seed: 42), _options, NullLogger<ModelStore>.Instance);
        _repository = new SahteMarketRepository();
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_geciciKlasor))
                Directory.Delete(_geciciKlasor, recursive: true);
        }
        catch
        {
        }
    }

    [Fact]
    public void YetersizVeri_ArgumentExceptionFirlatmali()
    {
        var predictor = new DirectionPredictor(_modelStore, _repository, _options);
        var azVeri = SentetikOzellikUret(20);

        Assert.Throws<ArgumentException>(() => predictor.EgitKaydetVeKarsilastir(azVeri));
    }

    [Fact]
    public void ZamanSiraliBolme_YetmisOnbesOnbesOlmali()
    {
        var predictor = new DirectionPredictor(_modelStore, _repository, _options);
        var veri = SentetikOzellikUret(100);

        var sonuc = predictor.EgitKaydetVeKarsilastir(veri);

        Assert.Equal(70, sonuc.EgitimSayisi);
        Assert.Equal(15, sonuc.DogrulamaSayisi);
        Assert.Equal(15, sonuc.TestSayisi);
        Assert.NotNull(sonuc.TestBaslangicTarihi);
        Assert.NotNull(sonuc.TestBitisTarihi);
        Assert.NotNull(sonuc.HisseBazliSonuclar);
        Assert.NotEmpty(sonuc.HisseBazliSonuclar!);
        Assert.NotNull(sonuc.WalkForward);
        Assert.Equal(4, sonuc.WalkForward!.Katlar.Count);
    }

    [Fact]
    public void DuyguSinyaliGucluVeride_ModelB_ModelAyiGecmeli()
    {
        var predictor = new DirectionPredictor(_modelStore, _repository, _options);
        var veri = SentetikOzellikUret(120);

        var sonuc = predictor.EgitKaydetVeKarsilastir(veri);

        Assert.True(sonuc.ModelBMetrik.Accuracy > sonuc.ModelAMetrik.Accuracy);
        Assert.True(sonuc.ModelBMetrik.Accuracy >= 0.90);
        Assert.True(sonuc.DuyguKatkisiAccuracy > 0.0);
    }

    [Fact]
    public async Task EgitimVePredictNextDayAsync_UcUcaTutarliTahminUretmeliVeKaydetmeli()
    {
        var predictor = new DirectionPredictor(_modelStore, _repository, _options);
        var egitimVerisi = SentetikOzellikUret(120);
        predictor.EgitKaydetVeKarsilastir(egitimVerisi);

        Assert.True(_modelStore.HasModel(ModelStore.DirectionModelA));
        Assert.True(_modelStore.HasModel(ModelStore.DirectionModelB));
        Assert.Equal(2, _modelStore.ReadMetrics(ModelStore.DirectionMetrics).Count);

        // 2025-01-01 + 44 gün = 2025-02-14 (Cuma) -> Ertesi işlem günü 2025-02-17 (Pazartesi) olmalı
        var baslangic = new DateOnly(2025, 1, 1);
        var fiyatlar = Enumerable.Range(0, 45)
            .Select(i => new PriceBar
            {
                Symbol = "THYAO",
                Date = baslangic.AddDays(i),
                Open = 250m + i,
                High = 250m + i,
                Low = 250m + i,
                Close = 250m + i,
                AdjClose = 250m + i,
                Volume = 10000
            })
            .ToList();

        var cumaTarihi = fiyatlar[^1].Date;
        var beklenenPazartesi = new DateOnly(2025, 2, 17);

        _repository.Fiyatlar["THYAO"] = fiyatlar;
        _repository.Duygular["THYAO"] =
        [
            new DailySentiment { Symbol = "THYAO", TradingDay = cumaTarihi, Score = 0.95, NewsCount = 5 }
        ];

        var tahmin = await predictor.PredictNextDayAsync("THYAO", cumaTarihi, ModelNames.B, TestContext.Current.CancellationToken);

        Assert.Equal("THYAO", tahmin.Symbol);
        Assert.Equal(beklenenPazartesi, tahmin.ForDate);
        Assert.Equal(ModelNames.B, tahmin.ModelName);
        Assert.Equal(Direction.Yukselis, tahmin.Direction);
        Assert.InRange(tahmin.Probability, 0.5f, 1.0f);

        // Predictions tablosuna kaydedildiğini doğrula (ZS-06)
        Assert.Single(_repository.KaydedilenTahminler);
        Assert.Equal(beklenenPazartesi, _repository.KaydedilenTahminler[0].ForDate);
        Assert.Equal(ModelNames.B, _repository.KaydedilenTahminler[0].ModelName);
    }

    [Fact]
    public void GenisVeride_AlgoritmaYuksekGuvenVeBesGunUfuk_Uretilmeli()
    {
        var predictor = new DirectionPredictor(_modelStore, _repository, _options);
        var veri = SentetikOzellikUret(240, besGunEtiketiEkle: true);

        var sonuc = predictor.EgitKaydetVeKarsilastir(veri);

        Assert.False(string.IsNullOrWhiteSpace(sonuc.SecilenAlgoritmaA));
        Assert.False(string.IsNullOrWhiteSpace(sonuc.SecilenAlgoritmaB));

        Assert.NotNull(sonuc.YuksekGuven);
        Assert.Equal(0.60, sonuc.YuksekGuven!.Esik, precision: 4);
        Assert.InRange(sonuc.YuksekGuven.ModelAAccuracy, 0.0, 1.0);
        Assert.InRange(sonuc.YuksekGuven.ModelBAccuracy, 0.0, 1.0);

        Assert.NotNull(sonuc.BesGunUfuk);
        Assert.True(sonuc.BesGunUfuk!.TestSayisi > 0);
        Assert.InRange(sonuc.BesGunUfuk.ModelAAccuracy, 0.0, 1.0);
        Assert.InRange(sonuc.BesGunUfuk.ModelBAccuracy, 0.0, 1.0);
        Assert.True(double.IsFinite(sonuc.BesGunUfuk.ModelBAuc));
        Assert.InRange(sonuc.BesGunUfuk.ModelBAuc, 0.0, 1.0);
    }

    private static List<HibritOzellikSatiri> SentetikOzellikUret(int gunSayisi, bool besGunEtiketiEkle = false)
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var rng = new Random(42);
        var liste = new List<HibritOzellikSatiri>(gunSayisi);

        for (int i = 0; i < gunSayisi; i++)
        {
            bool yukselis = i % 2 == 0;
            float duygu = yukselis
                ? (float)(0.55 + rng.NextDouble() * 0.40)
                : (float)(-0.95 + rng.NextDouble() * 0.40);

            liste.Add(new HibritOzellikSatiri
            {
                Sembol = i % 3 == 0 ? "THYAO" : "ASELS",
                Tarih = baslangic.AddDays(i),
                GunlukGetiri = (float)(rng.NextDouble() * 0.04 - 0.02),
                GetiriGecikme1 = (float)(rng.NextDouble() * 0.04 - 0.02),
                GetiriGecikme2 = (float)(rng.NextDouble() * 0.04 - 0.02),
                GetiriGecikme3 = (float)(rng.NextDouble() * 0.04 - 0.02),
                GetiriGecikme4 = (float)(rng.NextDouble() * 0.04 - 0.02),
                Sma5Sma20Orani = (float)(0.98 + rng.NextDouble() * 0.04),
                Rsi14 = (float)(30 + rng.NextDouble() * 40),
                Volatilite5 = (float)(0.005 + rng.NextDouble() * 0.02),
                HacimOrani20 = (float)(0.7 + rng.NextDouble() * 0.8),
                SsaTrend = (float)(rng.NextDouble() * 0.02 - 0.01),
                Xu100Getiri = (float)(rng.NextDouble() * 0.03 - 0.015),
                GunlukDuyguSkoru = duygu,
                HaberSayisi = yukselis ? 5f : 2f,
                ErtesiGunYukselis = yukselis,
                BesGunEtiketiVar = besGunEtiketiEkle && i + 5 < gunSayisi,
                BesGunSonraYukselis = besGunEtiketiEkle && i + 5 < gunSayisi && yukselis
            });
        }

        return liste;
    }

    private sealed class SahteMarketRepository : IMarketDataRepository
    {
        public Dictionary<string, IReadOnlyList<PriceBar>> Fiyatlar { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, IReadOnlyList<DailySentiment>> Duygular { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<BorsaTahmin.Core.Entities.Prediction> KaydedilenTahminler { get; } = [];

        public Task<IReadOnlyList<PriceBar>> GetPricesAsync(string symbol, DateOnly from, CancellationToken ct = default)
        {
            if (!Fiyatlar.TryGetValue(symbol, out var liste))
                return Task.FromResult<IReadOnlyList<PriceBar>>([]);

            return Task.FromResult<IReadOnlyList<PriceBar>>(liste.Where(x => x.Date >= from).ToList());
        }

        public Task<IReadOnlyList<DailySentiment>> GetDailySentimentsAsync(string symbol, DateOnly from, CancellationToken ct = default)
        {
            if (!Duygular.TryGetValue(symbol, out var liste))
                return Task.FromResult<IReadOnlyList<DailySentiment>>([]);

            return Task.FromResult<IReadOnlyList<DailySentiment>>(liste.Where(x => x.TradingDay >= from).ToList());
        }

        public Task SavePredictionAsync(BorsaTahmin.Core.Entities.Prediction prediction, CancellationToken ct = default)
        {
            KaydedilenTahminler.Add(prediction);
            return Task.CompletedTask;
        }
    }
}
