using System.Globalization;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using Microsoft.Extensions.Options;
using Microsoft.ML;

namespace BorsaTahmin.ML.Prediction;

/// <summary>
/// Aşama 2 Hibrit Yön Tahmin Motoru:
/// FastTree ile Model A (yalnızca fiyat) ve Model B (fiyat + duygu) modellerini
/// zaman sıralı %70/%15/%15 bölmeyle eğitir, karşılaştırır ve tahmin üretir.
/// </summary>
public sealed class DirectionPredictor : IDirectionPredictor
{
    private static readonly string[] ModelAOzellikleri =
    [
        "SembolEncoded",
        nameof(ModelGirdiSatiri.GunlukGetiri),
        nameof(ModelGirdiSatiri.GetiriGecikme1),
        nameof(ModelGirdiSatiri.GetiriGecikme2),
        nameof(ModelGirdiSatiri.GetiriGecikme3),
        nameof(ModelGirdiSatiri.GetiriGecikme4),
        nameof(ModelGirdiSatiri.Sma5Sma20Orani),
        nameof(ModelGirdiSatiri.Rsi14),
        nameof(ModelGirdiSatiri.Volatilite5),
        nameof(ModelGirdiSatiri.HacimOrani20),
        nameof(ModelGirdiSatiri.SsaTrend),
        nameof(ModelGirdiSatiri.Xu100Getiri)
    ];

    private static readonly string[] ModelBOzellikleri =
    [
        .. ModelAOzellikleri,
        nameof(ModelGirdiSatiri.GunlukDuyguSkoru)
    ];

    private readonly ModelStore _modelStore;
    private readonly IMarketDataRepository _repository;
    private readonly AppOptions _options;
    private readonly FeatureBuilder _featureBuilder;
    private readonly int _numberOfLeaves;
    private readonly int _numberOfTrees;
    private readonly int _minExampleCountPerLeaf;

    public DirectionPredictor(
        ModelStore modelStore,
        IMarketDataRepository repository,
        IOptions<AppOptions> options,
        FeatureBuilder? featureBuilder = null,
        int numberOfLeaves = 20,
        int numberOfTrees = 100,
        int minExampleCountPerLeaf = 5)
    {
        _modelStore = modelStore;
        _repository = repository;
        _options = options.Value;
        _featureBuilder = featureBuilder ?? new FeatureBuilder();
        _numberOfLeaves = numberOfLeaves;
        _numberOfTrees = numberOfTrees;
        _minExampleCountPerLeaf = minExampleCountPerLeaf;
    }

    /// <summary>
    /// Özellik matrisi CSV dosyasından Model A ve Model B'yi eğitir, kaydeder ve metriklerini döndürür.
    /// </summary>
    public IReadOnlyList<ModelMetrics> TrainAndSaveModel(string dataPath)
    {
        if (string.IsNullOrWhiteSpace(dataPath) || !File.Exists(dataPath))
            throw new FileNotFoundException("Eğitim veri dosyası bulunamadı.", dataPath);

        var satirlar = CsvdenSatirlariOku(dataPath);
        var sonuc = EgitKaydetVeKarsilastir(satirlar);
        return [sonuc.ModelAMetrik, sonuc.ModelBMetrik];
    }

    /// <summary>
    /// Hazırlanmış hibrit özellik satırlarından Model A ve Model B'yi eğitip ModelStore'a kaydeder.
    /// </summary>
    public EgitimKarsilastirmaSonucu EgitKaydetVeKarsilastir(IReadOnlyList<HibritOzellikSatiri> satirlar)
    {
        if (satirlar is null || satirlar.Count < 30)
            throw new ArgumentException("Eğitim için en az 30 hibrit özellik satırı gereklidir.", nameof(satirlar));

        var sirali = satirlar.OrderBy(x => x.Tarih).ToList();

        int egitimSayisi = (int)(sirali.Count * 0.70);
        int dogrulamaSayisi = (int)(sirali.Count * 0.15);
        int testSayisi = sirali.Count - egitimSayisi - dogrulamaSayisi;

        if (egitimSayisi < 10 || testSayisi < 5)
            throw new ArgumentException("Eğitim veya test diliminde yeterli örnek yok.", nameof(satirlar));

        var egitimSatirlari = sirali.Take(egitimSayisi).Select(Donustur).ToList();
        var testSatirlari = sirali.Skip(egitimSayisi + dogrulamaSayisi).Select(Donustur).ToList();

        var ml = _modelStore.Context;
        var egitimData = ml.Data.LoadFromEnumerable(egitimSatirlari);
        var testData = ml.Data.LoadFromEnumerable(testSatirlari);

        var modelA = ModelEgit(ml, egitimData, ModelAOzellikleri);
        var metrikA = Degerlendir(ml, ModelNames.A, modelA, testData, testSatirlari);

        var modelB = ModelEgit(ml, egitimData, ModelBOzellikleri);
        var metrikB = Degerlendir(ml, ModelNames.B, modelB, testData, testSatirlari);

        _modelStore.Save(modelA, egitimData.Schema, ModelStore.DirectionModelA);
        _modelStore.Save(modelB, egitimData.Schema, ModelStore.DirectionModelB);
        _modelStore.WriteMetrics(ModelStore.DirectionMetrics, [metrikA, metrikB]);

        double cogunlukBaseline = HesaplaCogunlukBaseline(egitimSatirlari, testSatirlari);
        double dunkuYonBaseline = HesaplaDunkuYonBaseline(testSatirlari);

        return new EgitimKarsilastirmaSonucu(
            ModelAMetrik: metrikA,
            ModelBMetrik: metrikB,
            DuyguKatkisiAccuracy: metrikB.Accuracy - metrikA.Accuracy,
            DuyguKatkisiF1: metrikB.F1 - metrikA.F1,
            DuyguKatkisiAuc: metrikB.Auc - metrikA.Auc,
            CogunlukSinifiBaselineAccuracy: cogunlukBaseline,
            DunkuYonBaselineAccuracy: dunkuYonBaseline,
            EgitimSayisi: egitimSayisi,
            DogrulamaSayisi: dogrulamaSayisi,
            TestSayisi: testSayisi);
    }

    public async Task<DirectionResult> PredictNextDayAsync(
        string symbol,
        DateOnly date,
        string modelName = ModelNames.B,
        CancellationToken ct = default)
    {
        var baslangic = date.AddDays(-120);
        var fiyatlar = await _repository.GetPricesAsync(symbol, baslangic, ct);
        var duygular = await _repository.GetDailySentimentsAsync(symbol, baslangic, ct);

        IReadOnlyList<PriceBar>? xu100Fiyatlar = null;
        var endeksSembol = _options.Stocks.FirstOrDefault(s => s.IsIndex)?.Symbol ?? "XU100";
        if (!string.Equals(symbol, endeksSembol, StringComparison.OrdinalIgnoreCase))
            xu100Fiyatlar = await _repository.GetPricesAsync(endeksSembol, baslangic, ct);

        var ozellikSatiri = _featureBuilder.TarihIcinTahminSatiriOlustur(
            symbol,
            fiyatlar,
            date,
            duygular,
            xu100Fiyatlar)
            ?? throw new InvalidOperationException($"{symbol} için {date:yyyy-MM-dd} tarihinde özellik üretmeye yetecek geçmiş fiyat yok (en az 40 işlem günü gerekir).");

        string dosyaAdi = string.Equals(modelName, ModelNames.A, StringComparison.OrdinalIgnoreCase)
            ? ModelStore.DirectionModelA
            : ModelStore.DirectionModelB;

        var girdi = Donustur(ozellikSatiri);
        var cikti = _modelStore.Predict<ModelGirdiSatiri, ModelTahminCiktisi>(dosyaAdi, girdi);

        Direction yon = cikti.PredictedLabel ? Direction.Yukselis : Direction.Dusus;
        float olasilik = cikti.PredictedLabel ? cikti.Probability : 1f - cikti.Probability;

        return new DirectionResult(symbol, date, modelName, yon, olasilik);
    }

    private ITransformer ModelEgit(MLContext ml, IDataView egitimData, string[] ozellikSutunlari)
    {
        var pipeline = ml.Transforms.Categorical
            .OneHotEncoding("SembolEncoded", nameof(ModelGirdiSatiri.Sembol))
            .Append(ml.Transforms.Concatenate("Features", ozellikSutunlari))
            .Append(ml.BinaryClassification.Trainers.FastTree(
                labelColumnName: nameof(ModelGirdiSatiri.Label),
                featureColumnName: "Features",
                numberOfLeaves: _numberOfLeaves,
                numberOfTrees: _numberOfTrees,
                minimumExampleCountPerLeaf: _minExampleCountPerLeaf));

        return pipeline.Fit(egitimData);
    }

    private static ModelMetrics Degerlendir(
        MLContext ml,
        string modelAdi,
        ITransformer model,
        IDataView testData,
        List<ModelGirdiSatiri> testSatirlari)
    {
        var tahminler = model.Transform(testData);
        bool ikiSinifVar = testSatirlari.Any(x => x.Label) && testSatirlari.Any(x => !x.Label);

        if (ikiSinifVar)
        {
            var m = ml.BinaryClassification.Evaluate(tahminler, labelColumnName: nameof(ModelGirdiSatiri.Label));
            return new ModelMetrics(
                modelAdi,
                DateTime.UtcNow,
                m.Accuracy,
                double.IsNaN(m.F1Score) ? 0.0 : m.F1Score,
                double.IsNaN(m.AreaUnderRocCurve) ? 0.5 : m.AreaUnderRocCurve);
        }

        var satirSonuclari = ml.Data.CreateEnumerable<ModelTahminCiktisi>(tahminler, reuseRowObject: false).ToList();
        int dogru = 0;
        for (int i = 0; i < testSatirlari.Count; i++)
        {
            if (satirSonuclari[i].PredictedLabel == testSatirlari[i].Label)
                dogru++;
        }

        return new ModelMetrics(modelAdi, DateTime.UtcNow, (double)dogru / testSatirlari.Count, 0.0, 0.5);
    }

    private static double HesaplaCogunlukBaseline(List<ModelGirdiSatiri> egitim, List<ModelGirdiSatiri> test)
    {
        int pozitifSayisi = egitim.Count(x => x.Label);
        bool cogunlukSinif = pozitifSayisi >= (egitim.Count - pozitifSayisi);
        int dogru = test.Count(x => x.Label == cogunlukSinif);
        return (double)dogru / test.Count;
    }

    private static double HesaplaDunkuYonBaseline(List<ModelGirdiSatiri> test)
    {
        int dogru = test.Count(x => (x.GunlukGetiri > 0f) == x.Label);
        return (double)dogru / test.Count;
    }

    internal static ModelGirdiSatiri Donustur(HibritOzellikSatiri s) => new()
    {
        Sembol = s.Sembol,
        GunlukGetiri = s.GunlukGetiri,
        GetiriGecikme1 = s.GetiriGecikme1,
        GetiriGecikme2 = s.GetiriGecikme2,
        GetiriGecikme3 = s.GetiriGecikme3,
        GetiriGecikme4 = s.GetiriGecikme4,
        Sma5Sma20Orani = s.Sma5Sma20Orani,
        Rsi14 = s.Rsi14,
        Volatilite5 = s.Volatilite5,
        HacimOrani20 = s.HacimOrani20,
        SsaTrend = s.SsaTrend,
        Xu100Getiri = s.Xu100Getiri,
        GunlukDuyguSkoru = s.GunlukDuyguSkoru,
        Label = s.ErtesiGunYukselis
    };

    private static List<HibritOzellikSatiri> CsvdenSatirlariOku(string csvPath)
    {
        var satirlar = new List<HibritOzellikSatiri>();
        var tumSatirlar = File.ReadAllLines(csvPath);
        if (tumSatirlar.Length <= 1)
            return satirlar;

        foreach (var line in tumSatirlar.Skip(1))
        {
            if (string.IsNullOrWhiteSpace(line))
                continue;

            var p = line.Split(',');
            if (p.Length < 15)
                continue;

            satirlar.Add(new HibritOzellikSatiri
            {
                Sembol = p[0].Trim(),
                Tarih = DateOnly.Parse(p[1].Trim(), CultureInfo.InvariantCulture),
                GunlukGetiri = float.Parse(p[2], CultureInfo.InvariantCulture),
                GetiriGecikme1 = float.Parse(p[3], CultureInfo.InvariantCulture),
                GetiriGecikme2 = float.Parse(p[4], CultureInfo.InvariantCulture),
                GetiriGecikme3 = float.Parse(p[5], CultureInfo.InvariantCulture),
                GetiriGecikme4 = float.Parse(p[6], CultureInfo.InvariantCulture),
                Sma5Sma20Orani = float.Parse(p[7], CultureInfo.InvariantCulture),
                Rsi14 = float.Parse(p[8], CultureInfo.InvariantCulture),
                Volatilite5 = float.Parse(p[9], CultureInfo.InvariantCulture),
                HacimOrani20 = float.Parse(p[10], CultureInfo.InvariantCulture),
                SsaTrend = float.Parse(p[11], CultureInfo.InvariantCulture),
                Xu100Getiri = float.Parse(p[12], CultureInfo.InvariantCulture),
                GunlukDuyguSkoru = float.Parse(p[13], CultureInfo.InvariantCulture),
                ErtesiGunYukselis = p[14].Trim() is "1" or "true" or "True"
            });
        }

        return satirlar;
    }
}
