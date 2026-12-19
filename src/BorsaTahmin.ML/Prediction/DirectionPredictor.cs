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
/// Strategy deseni (IDirectionModelStrategy) üzerinden Model A ve Model B'yi
/// zaman sıralı %70/%15/%15 bölmeyle eğitir, %15 doğrulama diliminde hiperparametre
/// seçimi yapar, Walk-Forward doğrulama çalıştırır ve tahminleri Predictions tablosuna kaydeder.
/// </summary>
public sealed class DirectionPredictor : IDirectionPredictor
{
    private readonly ModelStore _modelStore;
    private readonly IMarketDataRepository _repository;
    private readonly AppOptions _options;
    private readonly IFeatureBuilder _featureBuilder;
    private readonly Dictionary<string, IDirectionModelStrategy> _strategies;
    private readonly int _numberOfLeaves;
    private readonly int _numberOfTrees;
    private readonly int _minExampleCountPerLeaf;

    public DirectionPredictor(
        ModelStore modelStore,
        IMarketDataRepository repository,
        IOptions<AppOptions> options,
        IFeatureBuilder? featureBuilder = null,
        IEnumerable<IDirectionModelStrategy>? strategies = null,
        int numberOfLeaves = 20,
        int numberOfTrees = 100,
        int minExampleCountPerLeaf = 5)
    {
        _modelStore = modelStore;
        _repository = repository;
        _options = options.Value;
        _featureBuilder = featureBuilder ?? new FeatureBuilder();

        var stratejiListesi = (strategies ?? [new PriceOnlyDirectionStrategy(), new HybridDirectionStrategy()]).ToList();
        _strategies = stratejiListesi.ToDictionary(s => s.ModelName, StringComparer.OrdinalIgnoreCase);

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
    /// Hazırlanmış hibrit özellik satırlarından stratejileri eğitip ModelStore'a kaydeder.
    /// %70 eğitim diliminde eğitir, %15 doğrulama diliminde en iyi hiperparametreyi seçer
    /// ve %15 test diliminde nihai metrikleri hesaplar (ZS-05, ZS-07, ZS-08).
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

        var egitimHam = sirali.Take(egitimSayisi).ToList();
        var dogrulamaHam = sirali.Skip(egitimSayisi).Take(dogrulamaSayisi).ToList();
        var testHam = sirali.Skip(egitimSayisi + dogrulamaSayisi).ToList();

        var egitimSatirlari = egitimHam.Select(Donustur).ToList();
        var dogrulamaSatirlari = dogrulamaHam.Select(Donustur).ToList();
        var testSatirlari = testHam.Select(Donustur).ToList();

        var ml = _modelStore.Context;
        var egitimData = ml.Data.LoadFromEnumerable(egitimSatirlari);
        var dogrulamaData = dogrulamaSatirlari.Count > 0 ? ml.Data.LoadFromEnumerable(dogrulamaSatirlari) : null;
        var testData = ml.Data.LoadFromEnumerable(testSatirlari);

        var stratejiA = StratejiGetir(ModelNames.A);
        var stratejiB = StratejiGetir(ModelNames.B);

        var (modelA, dogrulamaAccA, adayA) =
            DogrulamaIleEnIyiModeliSec(ml, stratejiA, egitimData, egitimSatirlari, dogrulamaData, dogrulamaSatirlari);
        var metrikA = Degerlendir(ml, stratejiA.ModelName, modelA, testData, testSatirlari);

        var (modelB, dogrulamaAccB, adayB) =
            DogrulamaIleEnIyiModeliSec(ml, stratejiB, egitimData, egitimSatirlari, dogrulamaData, dogrulamaSatirlari);
        var metrikB = Degerlendir(ml, stratejiB.ModelName, modelB, testData, testSatirlari);

        _modelStore.Save(modelA, egitimData.Schema, stratejiA.ModelFileName);
        _modelStore.Save(modelB, egitimData.Schema, stratejiB.ModelFileName);
        _modelStore.WriteMetrics(ModelStore.DirectionMetrics, [metrikA, metrikB]);

        double cogunlukBaseline = HesaplaCogunlukBaseline(egitimSatirlari, testSatirlari);
        double dunkuYonBaseline = HesaplaDunkuYonBaseline(testSatirlari);
        var hisseBazli = HesaplaHisseBazliSonuclar(ml, modelA, modelB, testHam, testSatirlari);
        var walkForward = sirali.Count >= 50
            ? WalkForwardDogrula(sirali, katSayisi: 4, adayA, adayB)
            : null;
        var yuksekGuven = HesaplaYuksekGuven(ml, modelA, modelB, testData, testSatirlari, esik: 0.60);
        var besGunUfuk = HesaplaBesGunUfuk(ml, stratejiA, stratejiB, sirali);
        int egitimHaberli = egitimHam.Count(x => x.HaberSayisi > 0);
        int testHaberli = testHam.Count(x => x.HaberSayisi > 0);
        double egitimHaberOrani = egitimSayisi > 0 ? (double)egitimHaberli / egitimSayisi : 0.0;
        double testHaberOrani = testSayisi > 0 ? (double)testHaberli / testSayisi : 0.0;
        string donemNotu = $"{sirali[0].Tarih:yyyy-MM-dd} .. {sirali[^1].Tarih:yyyy-MM-dd}";

        var rapor = new EgitimKarsilastirmaSonucu(
            ModelAMetrik: metrikA,
            ModelBMetrik: metrikB,
            DuyguKatkisiAccuracy: metrikB.Accuracy - metrikA.Accuracy,
            DuyguKatkisiF1: metrikB.F1 - metrikA.F1,
            DuyguKatkisiAuc: metrikB.Auc - metrikA.Auc,
            CogunlukSinifiBaselineAccuracy: cogunlukBaseline,
            DunkuYonBaselineAccuracy: dunkuYonBaseline,
            EgitimSayisi: egitimSayisi,
            DogrulamaSayisi: dogrulamaSayisi,
            TestSayisi: testSayisi,
            TestBaslangicTarihi: testHam[0].Tarih,
            TestBitisTarihi: testHam[^1].Tarih,
            DogrulamaAccuracyA: dogrulamaAccA,
            DogrulamaAccuracyB: dogrulamaAccB,
            HisseBazliSonuclar: hisseBazli,
            WalkForward: walkForward,
            EgitimHaberliSatirSayisi: egitimHaberli,
            TestHaberliSatirSayisi: testHaberli,
            EgitimHaberKapsamaOrani: egitimHaberOrani,
            TestHaberKapsamaOrani: testHaberOrani,
            EgitimDonemNotu: donemNotu,
            SecilenAlgoritmaA: adayA.Ad,
            SecilenAlgoritmaB: adayB.Ad,
            YuksekGuven: yuksekGuven,
            BesGunUfuk: besGunUfuk);

        _modelStore.WriteComparisonReport(rapor);
        return rapor;
    }

    /// <summary>
    /// Yalnızca haber verisinin mevcut olduğu ilk işlem gününden itibaren olan satırları döndürür.
    /// Uzun sıfır-duygu geçmişinin Model B eğitimini bastırmasını önlemek için kullanılır.
    /// </summary>
    public static List<HibritOzellikSatiri> HaberliDonemiFiltrele(IReadOnlyList<HibritOzellikSatiri> satirlar)
    {
        if (satirlar is null || satirlar.Count == 0)
        {
            return [];
        }

        var haberliTarihler = satirlar.Where(x => x.HaberSayisi > 0).Select(x => x.Tarih).ToList();
        if (haberliTarihler.Count == 0)
        {
            return [];
        }

        var ilkHaberTarihi = haberliTarihler.Min();
        return satirlar
            .Where(x => x.Tarih >= ilkHaberTarihi)
            .OrderBy(x => x.Tarih)
            .ThenBy(x => x.Sembol, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Genişleyen pencere (Walk-Forward) doğrulama çalıştırır (ZS-08).</summary>
    public WalkForwardSonucu WalkForwardDogrula(IReadOnlyList<HibritOzellikSatiri> satirlar, int katSayisi = 4)
    {
        var varsayilan = ModelAdayi.FastTree(_numberOfLeaves, _numberOfTrees, _minExampleCountPerLeaf);
        return WalkForwardDogrula(satirlar, katSayisi, varsayilan, varsayilan);
    }

    private WalkForwardSonucu WalkForwardDogrula(
        IReadOnlyList<HibritOzellikSatiri> satirlar,
        int katSayisi,
        ModelAdayi adayA,
        ModelAdayi adayB)
    {
        if (satirlar is null || satirlar.Count < 40)
            throw new ArgumentException("Walk-Forward doğrulama için en az 40 satır gereklidir.", nameof(satirlar));

        var sirali = satirlar.OrderBy(x => x.Tarih).ToList();
        int parcaBoyutu = sirali.Count / (katSayisi + 1);
        if (parcaBoyutu < 5)
            throw new ArgumentException("Kat boyutu çok küçük.", nameof(katSayisi));

        var ml = _modelStore.Context;
        var stratejiA = StratejiGetir(ModelNames.A);
        var stratejiB = StratejiGetir(ModelNames.B);
        var katSonuclari = new List<WalkForwardKatSonucu>(katSayisi);

        for (int kat = 1; kat <= katSayisi; kat++)
        {
            int egitimBitisi = kat * parcaBoyutu;
            int testBitisi = kat == katSayisi ? sirali.Count : (kat + 1) * parcaBoyutu;

            var egitimGirdi = sirali.Take(egitimBitisi).Select(Donustur).ToList();
            var testDilimi = sirali.Skip(egitimBitisi).Take(testBitisi - egitimBitisi).ToList();
            var testGirdi = testDilimi.Select(Donustur).ToList();

            var egitimView = ml.Data.LoadFromEnumerable(egitimGirdi);
            var testView = ml.Data.LoadFromEnumerable(testGirdi);

            var mA = AdayEgit(ml, stratejiA, egitimView, adayA);
            var mB = AdayEgit(ml, stratejiB, egitimView, adayB);

            var metrikA = Degerlendir(ml, stratejiA.ModelName, mA, testView, testGirdi);
            var metrikB = Degerlendir(ml, stratejiB.ModelName, mB, testView, testGirdi);

            katSonuclari.Add(new WalkForwardKatSonucu(
                KatNo: kat,
                BaslangicTarihi: testDilimi[0].Tarih,
                BitisTarihi: testDilimi[^1].Tarih,
                TestOrnekSayisi: testDilimi.Count,
                ModelAAccuracy: metrikA.Accuracy,
                ModelBAccuracy: metrikB.Accuracy));
        }

        return new WalkForwardSonucu(
            Katlar: katSonuclari,
            OrtalamaModelAAccuracy: katSonuclari.Average(x => x.ModelAAccuracy),
            OrtalamaModelBAccuracy: katSonuclari.Average(x => x.ModelBAccuracy));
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

        await _repository.UpdateActualDirectionsAsync(symbol, fiyatlar, ct);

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

        var strateji = StratejiGetir(modelName);
        var girdi = Donustur(ozellikSatiri);
        var cikti = _modelStore.Predict<ModelGirdiSatiri, ModelTahminCiktisi>(strateji.ModelFileName, girdi);

        Direction yon = cikti.PredictedLabel ? Direction.Yukselis : Direction.Dusus;
        float olasilik = cikti.PredictedLabel ? cikti.Probability : 1f - cikti.Probability;

        // ZS-06 & UC-3: Hedef tarih girilen gün değil, BIST takvimine göre ertesi işlem günüdür (Cuma -> Pazartesi).
        var xu100TakvimGunleri = (xu100Fiyatlar is { Count: > 0 } ? xu100Fiyatlar : fiyatlar)
            .Select(p => p.Date)
            .ToHashSet();
        var hedefIslemGunu = BistIslemTakvimi.ErtesiIslemGunu(date, xu100TakvimGunleri);

        await _repository.SavePredictionAsync(new BorsaTahmin.Core.Entities.Prediction
        {
            Symbol = symbol,
            ForDate = hedefIslemGunu,
            ModelName = strateji.ModelName,
            Direction = yon,
            Probability = olasilik,
            CreatedAt = DateTime.UtcNow
        }, ct);

        return new DirectionResult(symbol, hedefIslemGunu, strateji.ModelName, yon, olasilik);
    }

    private IDirectionModelStrategy StratejiGetir(string modelName)
    {
        if (_strategies.TryGetValue(modelName, out var strateji))
            return strateji;

        return string.Equals(modelName, ModelNames.A, StringComparison.OrdinalIgnoreCase)
            ? new PriceOnlyDirectionStrategy()
            : new HybridDirectionStrategy();
    }

    private enum AdayTipi
    {
        FastTree,
        LbfgsLogistic
    }

    private sealed record ModelAdayi(
        AdayTipi Tip,
        int Leaves,
        int Trees,
        int MinLeaf,
        float L2)
    {
        public string Ad => Tip switch
        {
            AdayTipi.FastTree => $"FastTree({Leaves}L,{Trees}T)",
            AdayTipi.LbfgsLogistic => string.Create(CultureInfo.InvariantCulture, $"LbfgsLogistic(L2={L2:0.##})"),
            _ => Tip.ToString()
        };

        public static ModelAdayi FastTree(int leaves, int trees, int minLeaf) =>
            new(AdayTipi.FastTree, leaves, trees, minLeaf, 0f);

        public static ModelAdayi LbfgsLogistic(float l2) =>
            new(AdayTipi.LbfgsLogistic, 0, 0, 0, l2);
    }

    private static ITransformer AdayEgit(
        MLContext ml,
        IDirectionModelStrategy strateji,
        IDataView egitimData,
        ModelAdayi aday)
    {
        if (aday.Tip == AdayTipi.LbfgsLogistic)
        {
            var pipeline = ml.Transforms.Categorical
                .OneHotEncoding("SembolEncoded", nameof(ModelGirdiSatiri.Sembol))
                .Append(ml.Transforms.Concatenate("Features", [.. strateji.FeatureColumns]))
                .Append(ml.Transforms.NormalizeMeanVariance("Features"))
                .Append(ml.BinaryClassification.Trainers.LbfgsLogisticRegression(
                    labelColumnName: nameof(ModelGirdiSatiri.Label),
                    featureColumnName: "Features",
                    l2Regularization: aday.L2));
            return pipeline.Fit(egitimData);
        }

        return strateji.Train(ml, egitimData, aday.Leaves, aday.Trees, aday.MinLeaf);
    }

    private (ITransformer EnIyiModel, double DogrulamaAccuracy, ModelAdayi SecilenAday) DogrulamaIleEnIyiModeliSec(
        MLContext ml,
        IDirectionModelStrategy strateji,
        IDataView egitimData,
        List<ModelGirdiSatiri> egitimSatirlari,
        IDataView? dogrulamaData,
        List<ModelGirdiSatiri> dogrulamaSatirlari)
    {
        int egitimSayisi = egitimSatirlari.Count;
        int maxMinLeaf = Math.Max(_minExampleCountPerLeaf, Math.Min(80, Math.Max(5, egitimSayisi / 12)));
        var adaylar = new List<ModelAdayi>
        {
            ModelAdayi.FastTree(_numberOfLeaves, _numberOfTrees, _minExampleCountPerLeaf),
            ModelAdayi.FastTree(Math.Max(8, _numberOfLeaves / 2), Math.Max(50, _numberOfTrees - 30), _minExampleCountPerLeaf),
            ModelAdayi.FastTree(4, 35, Math.Min(60, maxMinLeaf)),
            ModelAdayi.FastTree(6, 50, Math.Min(40, maxMinLeaf)),
            ModelAdayi.FastTree(8, 60, Math.Min(25, maxMinLeaf)),
            ModelAdayi.FastTree(12, 40, Math.Min(50, maxMinLeaf))
        };

        bool ikiSinifEgitimde = egitimSatirlari.Any(x => x.Label) && egitimSatirlari.Any(x => !x.Label);
        if (egitimSayisi >= 150 && ikiSinifEgitimde)
        {
            adaylar.Add(ModelAdayi.LbfgsLogistic(0.25f));
            adaylar.Add(ModelAdayi.LbfgsLogistic(1.0f));
            adaylar.Add(ModelAdayi.LbfgsLogistic(5.0f));
            adaylar.Add(ModelAdayi.LbfgsLogistic(15.0f));
        }

        if (dogrulamaData is null || dogrulamaSatirlari.Count < 4)
        {
            var varsayilanAday = adaylar[0];
            var varsayilan = AdayEgit(ml, strateji, egitimData, varsayilanAday);
            return (varsayilan, 0.0, varsayilanAday);
        }

        ITransformer? enIyiModel = null;
        double enIyiSkor = double.NegativeInfinity;
        double enIyiAccuracy = 0.0;
        var enIyiAday = adaylar[0];

        foreach (var aday in adaylar.Distinct())
        {
            var adayModel = AdayEgit(ml, strateji, egitimData, aday);
            var valMetrik = Degerlendir(ml, strateji.ModelName, adayModel, dogrulamaData, dogrulamaSatirlari);
            double bilesikSkor = valMetrik.Accuracy + (0.25 * valMetrik.F1) + (0.25 * (valMetrik.Auc - 0.5));

            if (bilesikSkor > enIyiSkor)
            {
                enIyiSkor = bilesikSkor;
                enIyiModel = adayModel;
                enIyiAccuracy = valMetrik.Accuracy;
                enIyiAday = aday;
            }
        }

        return (enIyiModel!, enIyiAccuracy, enIyiAday);
    }

    private static YuksekGuvenSonucu HesaplaYuksekGuven(
        MLContext ml,
        ITransformer modelA,
        ITransformer modelB,
        IDataView testData,
        List<ModelGirdiSatiri> testSatirlari,
        double esik)
    {
        var (adetA, accA) = YuksekGuvenHesaplaTek(ml, modelA, testData, testSatirlari, (float)esik);
        var (adetB, accB) = YuksekGuvenHesaplaTek(ml, modelB, testData, testSatirlari, (float)esik);
        return new YuksekGuvenSonucu(esik, adetA, accA, adetB, accB);
    }

    private static (int Adet, double Accuracy) YuksekGuvenHesaplaTek(
        MLContext ml,
        ITransformer model,
        IDataView testData,
        List<ModelGirdiSatiri> testSatirlari,
        float esik)
    {
        var tahminler = ml.Data
            .CreateEnumerable<ModelTahminCiktisi>(model.Transform(testData), reuseRowObject: false)
            .ToList();

        int toplam = 0;
        int dogru = 0;
        for (int i = 0; i < testSatirlari.Count; i++)
        {
            float olasilik = float.IsFinite(tahminler[i].Probability)
                ? Math.Clamp(tahminler[i].Probability, 0f, 1f)
                : 0.5f;
            float guven = MathF.Max(olasilik, 1f - olasilik);
            if (guven >= esik)
            {
                toplam++;
                if (tahminler[i].PredictedLabel == testSatirlari[i].Label)
                    dogru++;
            }
        }

        return (toplam, toplam > 0 ? (double)dogru / toplam : 0.0);
    }

    private BesGunUfukSonucu? HesaplaBesGunUfuk(
        MLContext ml,
        IDirectionModelStrategy stratejiA,
        IDirectionModelStrategy stratejiB,
        List<HibritOzellikSatiri> sirali)
    {
        var etiketli = sirali.Where(x => x.BesGunEtiketiVar).ToList();
        if (etiketli.Count < 60)
            return null;

        int egitimSayisi = (int)(etiketli.Count * 0.70);
        int dogrulamaSayisi = (int)(etiketli.Count * 0.15);
        int testSayisi = etiketli.Count - egitimSayisi - dogrulamaSayisi;
        if (egitimSayisi < 20 || testSayisi < 10)
            return null;

        var egitimSatirlari = etiketli.Take(egitimSayisi).Select(BesGunDonustur).ToList();
        var dogrulamaSatirlari = etiketli.Skip(egitimSayisi).Take(dogrulamaSayisi).Select(BesGunDonustur).ToList();
        var testSatirlari = etiketli.Skip(egitimSayisi + dogrulamaSayisi).Select(BesGunDonustur).ToList();

        var egitimView = ml.Data.LoadFromEnumerable(egitimSatirlari);
        var dogrulamaView = dogrulamaSatirlari.Count > 0 ? ml.Data.LoadFromEnumerable(dogrulamaSatirlari) : null;
        var testView = ml.Data.LoadFromEnumerable(testSatirlari);

        var (modelA, _, _) = DogrulamaIleEnIyiModeliSec(ml, stratejiA, egitimView, egitimSatirlari, dogrulamaView, dogrulamaSatirlari);
        var (modelB, _, _) = DogrulamaIleEnIyiModeliSec(ml, stratejiB, egitimView, egitimSatirlari, dogrulamaView, dogrulamaSatirlari);

        var metrikA = Degerlendir(ml, stratejiA.ModelName, modelA, testView, testSatirlari);
        var metrikB = Degerlendir(ml, stratejiB.ModelName, modelB, testView, testSatirlari);
        double baseline = HesaplaCogunlukBaseline(egitimSatirlari, testSatirlari);

        return new BesGunUfukSonucu(
            TestSayisi: testSayisi,
            CogunlukBaselineAccuracy: baseline,
            ModelAAccuracy: metrikA.Accuracy,
            ModelBAccuracy: metrikB.Accuracy,
            ModelBAuc: metrikB.Auc);
    }

    private static ModelGirdiSatiri BesGunDonustur(HibritOzellikSatiri s)
    {
        var girdi = Donustur(s);
        girdi.Label = s.BesGunSonraYukselis;
        return girdi;
    }

    private static List<HisseKarsilastirmaSatiri> HesaplaHisseBazliSonuclar(
        MLContext ml,
        ITransformer modelA,
        ITransformer modelB,
        List<HibritOzellikSatiri> testHam,
        List<ModelGirdiSatiri> testGirdiler)
    {
        var testView = ml.Data.LoadFromEnumerable(testGirdiler);
        var tahminlerA = ml.Data.CreateEnumerable<ModelTahminCiktisi>(modelA.Transform(testView), reuseRowObject: false).ToList();
        var tahminlerB = ml.Data.CreateEnumerable<ModelTahminCiktisi>(modelB.Transform(testView), reuseRowObject: false).ToList();

        return testHam
            .Select((satir, idx) => (satir.Sembol, Gercek: satir.ErtesiGunYukselis, TahminA: tahminlerA[idx].PredictedLabel, TahminB: tahminlerB[idx].PredictedLabel))
            .GroupBy(x => x.Sembol, StringComparer.OrdinalIgnoreCase)
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                int toplam = g.Count();
                int dogruA = g.Count(x => x.TahminA == x.Gercek);
                int dogruB = g.Count(x => x.TahminB == x.Gercek);

                int tp = g.Count(x => x.TahminB && x.Gercek);
                int fp = g.Count(x => x.TahminB && !x.Gercek);
                int fn = g.Count(x => !x.TahminB && x.Gercek);
                double f1B = (2 * tp + fp + fn) > 0 ? (2.0 * tp) / (2 * tp + fp + fn) : 0.0;

                return new HisseKarsilastirmaSatiri(
                    Sembol: g.Key,
                    TestOrnekSayisi: toplam,
                    ModelAAccuracy: (double)dogruA / toplam,
                    ModelBAccuracy: (double)dogruB / toplam,
                    ModelBF1: f1B);
            })
            .ToList();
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
        HaberSayisi = MathF.Log(1f + MathF.Max(0f, s.HaberSayisi)),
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

            bool haberSayisiVar = p.Length >= 16;
            float haberSayisi = haberSayisiVar ? float.Parse(p[14], CultureInfo.InvariantCulture) : 0f;
            string etiketStr = haberSayisiVar ? p[15].Trim() : p[14].Trim();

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
                HaberSayisi = haberSayisi,
                ErtesiGunYukselis = etiketStr is "1" or "true" or "True"
            });
        }

        return satirlar;
    }
}
