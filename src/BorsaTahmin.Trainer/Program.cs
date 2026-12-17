using System.Globalization;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using BorsaTahmin.ML.Sentiment;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;

Console.OutputEncoding = System.Text.Encoding.UTF8;

var komut = args.Length > 0 ? args[0].ToLowerInvariant() : "train-direction";
if (komut is "--help" or "-h")
{
    KullanimYazdir();
    return 0;
}

if (komut is not ("train-direction" or "train-sentiment"))
{
    Console.Error.WriteLine($"Bilinmeyen komut: {komut}");
    KullanimYazdir();
    return 1;
}

string? csvYolu = ArgumanDegeriAl(args, "--data");
string? dbYoluArg = ArgumanDegeriAl(args, "--db");
string? ciktiKlasoru = ArgumanDegeriAl(args, "--out");
bool demoModu = args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));

string? efektifKlasor = ciktiKlasoru
    ?? (!string.IsNullOrWhiteSpace(dbYoluArg) ? Path.GetDirectoryName(Path.GetFullPath(dbYoluArg)) : null);

var appOptions = Options.Create(new AppOptions
{
    UserDataDirectory = efektifKlasor,
    Stocks =
    [
        new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", IsIndex = false },
        new StockOption { Symbol = "ASELS", Name = "Aselsan", IsIndex = false },
        new StockOption { Symbol = "GARAN", Name = "Garanti BBVA", IsIndex = false },
        new StockOption { Symbol = "AKBNK", Name = "Akbank", IsIndex = false },
        new StockOption { Symbol = "BIMAS", Name = "BİM Mağazalar", IsIndex = false },
        new StockOption { Symbol = "XU100", Name = "BIST 100 Endeksi", IsIndex = true }
    ]
});

var ml = new MLContext(seed: 42);
var modelStore = new ModelStore(ml, appOptions, NullLogger<ModelStore>.Instance);

if (komut == "train-sentiment")
{
    Console.WriteLine("=================================================================");
    Console.WriteLine(" BorsaTahmin.Trainer — Aşama 1 Türkçe Duygu Analizi Model Eğitimi");
    Console.WriteLine("=================================================================");

    if (string.IsNullOrWhiteSpace(csvYolu))
    {
        Console.Error.WriteLine("Hata: train-sentiment komutu için --data <yol.csv> parametresi zorunludur.");
        KullanimYazdir();
        return 1;
    }

    if (!File.Exists(csvYolu))
    {
        Console.Error.WriteLine($"Hata: Belirtilen CSV dosyası bulunamadı -> {csvYolu}");
        return 1;
    }

    var sentimentService = new SentimentService(modelStore);
    Console.WriteLine($"Mod      : Etiketli Haber CSV ({csvYolu})");

    var metrik = sentimentService.TrainAndSaveModel(csvYolu);
    Console.WriteLine($"Model    : {metrik.ModelName}");
    if (sentimentService.SonDegerlendirme is { } d)
    {
        DuyguDegerlendirmesiYazdir(d);
    }

    Console.WriteLine();
    Console.WriteLine($"Kaydedilen Model ve Metrikler -> {modelStore.ModelsDirectory}");
    Console.WriteLine($"  • {ModelStore.SentimentModel}");
    Console.WriteLine($"  • {ModelStore.SentimentMetrics}");
    Console.WriteLine($"  • {ModelStore.SentimentEvaluation}");
    return 0;
}

var featureBuilder = new FeatureBuilder();

Console.WriteLine("=================================================================");
Console.WriteLine(" BorsaTahmin.Trainer — Aşama 2 Hibrit Yön Tahmin Modeli Eğitimi");
Console.WriteLine("=================================================================");

if (!string.IsNullOrWhiteSpace(csvYolu))
{
    if (!File.Exists(csvYolu))
    {
        Console.Error.WriteLine($"Hata: Belirtilen CSV dosyası bulunamadı -> {csvYolu}");
        return 1;
    }

    var bellekRepo = new BellekMarketRepository();
    var predictor = new DirectionPredictor(modelStore, bellekRepo, appOptions, featureBuilder);

    Console.WriteLine($"Mod      : CSV Özellik Matrisi ({csvYolu})");
    var metrikler = predictor.TrainAndSaveModel(csvYolu);
    foreach (var m in metrikler)
    {
        Console.WriteLine($"Model {m.ModelName} -> Accuracy: {m.Accuracy:P2} | F1: {m.F1:F4} | AUC: {m.Auc:F4}");
    }
}
else if (demoModu)
{
    var bellekRepo = new BellekMarketRepository();
    var predictor = new DirectionPredictor(modelStore, bellekRepo, appOptions, featureBuilder);

    Console.WriteLine("Mod      : Sentetik BIST Çoklu Hisse Veri Seti (--demo)");
    var satirlar = DemoVerisiUret(bellekRepo, featureBuilder);
    Console.WriteLine($"Üretilen Hibrit Özellik Satırı: {satirlar.Count}");

    var sonuc = predictor.EgitKaydetVeKarsilastir(satirlar);
    KarsilastirmaTablosuYazdir(sonuc);

    var sonTarih = bellekRepo.Fiyatlar["THYAO"][^1].Date;
    var ornekTahminA = await predictor.PredictNextDayAsync("THYAO", sonTarih, ModelNames.A);
    var ornekTahminB = await predictor.PredictNextDayAsync("THYAO", sonTarih, ModelNames.B);
    Console.WriteLine();
    Console.WriteLine($"Örnek Tahmin (THYAO, {sonTarih:yyyy-MM-dd} -> Hedef İşlem Günü: {ornekTahminB.ForDate:yyyy-MM-dd}):");
    Console.WriteLine($"  Model A -> {ornekTahminA.Direction} (Olasılık: {ornekTahminA.Probability:P1})");
    Console.WriteLine($"  Model B -> {ornekTahminB.Direction} (Olasılık: {ornekTahminB.Probability:P1})");
}
else
{
    string dbYolu = !string.IsNullOrWhiteSpace(dbYoluArg)
        ? Path.GetFullPath(dbYoluArg)
        : appOptions.Value.ResolveDatabasePath();

    Console.WriteLine($"Mod      : SQLite Veritabanı ({dbYolu})");

    if (!File.Exists(dbYolu))
    {
        Console.Error.WriteLine($"Hata: Veritabanı dosyası bulunamadı -> {dbYolu}");
        Console.Error.WriteLine("Önce uygulamada 'Verileri Güncelle' ile fiyatları çekin veya '--demo' parametresiyle sentetik veri kullanın.");
        return 1;
    }

    var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>()
        .UseSqlite($"Data Source={dbYolu}")
        .Options;

    var sqliteRepo = new SqliteMarketDataRepository(new BasitDbContextFactory(dbOptions), appOptions);
    await sqliteRepo.EnsureInitializedAsync();

    var predictor = new DirectionPredictor(modelStore, sqliteRepo, appOptions, featureBuilder);
    var baslangicTarihi = new DateOnly(2020, 1, 1);

    var endeksSembol = appOptions.Value.Stocks.FirstOrDefault(s => s.IsIndex)?.Symbol ?? "XU100";
    var xu100Fiyatlar = await sqliteRepo.GetPricesAsync(endeksSembol, baslangicTarihi);

    var tumSatirlar = new List<HibritOzellikSatiri>();
    var hisseSonTarihleri = new Dictionary<string, DateOnly>(StringComparer.OrdinalIgnoreCase);

    foreach (var hisse in appOptions.Value.Stocks.Where(s => !s.IsIndex))
    {
        var fiyatlar = await sqliteRepo.GetPricesAsync(hisse.Symbol, baslangicTarihi);
        var duygular = await sqliteRepo.GetDailySentimentsAsync(hisse.Symbol, baslangicTarihi);

        if (fiyatlar.Count > 0)
            hisseSonTarihleri[hisse.Symbol] = fiyatlar[^1].Date;

        var hisseSatirlari = featureBuilder.EgitimSatirlariOlustur(hisse.Symbol, fiyatlar, duygular, xu100Fiyatlar);
        Console.WriteLine($"  • {hisse.Symbol,-6}: {fiyatlar.Count,4} fiyat çubuğu, {duygular.Count,4} günlük duygu -> {hisseSatirlari.Count,4} özellik satırı");
        tumSatirlar.AddRange(hisseSatirlari);
    }

    if (tumSatirlar.Count < 30)
    {
        Console.Error.WriteLine($"Hata: Veritabanında yeterli eğitim satırı yok (mevcut: {tumSatirlar.Count}, en az 30 gerekli).");
        Console.Error.WriteLine("Önce uygulamada 'Verileri Güncelle' çalıştırın veya test amaçlı '--demo' bayrağını kullanın.");
        return 1;
    }

    var sonuc = predictor.EgitKaydetVeKarsilastir(tumSatirlar);
    KarsilastirmaTablosuYazdir(sonuc);

    Console.WriteLine();
    Console.WriteLine("Güncel Ertesi İşlem Günü Tahminleri (Predictions tablosuna kaydediliyor):");
    foreach (var (sembol, sonTarih) in hisseSonTarihleri)
    {
        try
        {
            await predictor.PredictNextDayAsync(sembol, sonTarih, ModelNames.A);
            var tahminB = await predictor.PredictNextDayAsync(sembol, sonTarih, ModelNames.B);
            Console.WriteLine($"  • {sembol,-6} ({sonTarih:yyyy-MM-dd} -> {tahminB.ForDate:yyyy-MM-dd}): Model B = {tahminB.Direction} ({tahminB.Probability:P1})");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"  • {sembol,-6}: Tahmin atlandı ({ex.Message})");
        }
    }
}

Console.WriteLine();
Console.WriteLine($"Kaydedilen Modeller ve Metrikler -> {modelStore.ModelsDirectory}");
Console.WriteLine($"  • {ModelStore.DirectionModelA}");
Console.WriteLine($"  • {ModelStore.DirectionModelB}");
Console.WriteLine($"  • {ModelStore.DirectionMetrics}");
Console.WriteLine($"  • {ModelStore.DirectionComparison}");
return 0;

static void KarsilastirmaTablosuYazdir(EgitimKarsilastirmaSonucu sonuc)
{
    Console.WriteLine($"Veri Bölmesi (Zaman Sıralı)  : Eğitim={sonuc.EgitimSayisi} (%70) | Doğrulama={sonuc.DogrulamaSayisi} (%15) | Test={sonuc.TestSayisi} (%15)");
    if (sonuc.TestBaslangicTarihi.HasValue && sonuc.TestBitisTarihi.HasValue)
        Console.WriteLine($"Test Dönemi                  : {sonuc.TestBaslangicTarihi:yyyy-MM-dd} .. {sonuc.TestBitisTarihi:yyyy-MM-dd}");
    Console.WriteLine($"Doğrulama Accuracy (A / B)   : {sonuc.DogrulamaAccuracyA:P2} / {sonuc.DogrulamaAccuracyB:P2}");
    Console.WriteLine();
    Console.WriteLine($"{"Model",-28} {"Accuracy",10} {"F1",10} {"AUC",10}");
    Console.WriteLine(new string('-', 62));
    Console.WriteLine($"{"Çoğunluk Sınıfı Baseline",-28} {sonuc.CogunlukSinifiBaselineAccuracy,10:P2} {"-",10} {"-",10}");
    Console.WriteLine($"{"Dünkü Yön (Momentum) Base.",-28} {sonuc.DunkuYonBaselineAccuracy,10:P2} {"-",10} {"-",10}");
    Console.WriteLine($"{"Model A (Yalnızca Fiyat)",-28} {sonuc.ModelAMetrik.Accuracy,10:P2} {sonuc.ModelAMetrik.F1,10:F4} {sonuc.ModelAMetrik.Auc,10:F4}");
    Console.WriteLine($"{"Model B (Fiyat + Duygu)",-28} {sonuc.ModelBMetrik.Accuracy,10:P2} {sonuc.ModelBMetrik.F1,10:F4} {sonuc.ModelBMetrik.Auc,10:F4}");
    Console.WriteLine(new string('-', 62));
    Console.WriteLine($"Duygu Katkısı (B - A)        : Accuracy {sonuc.DuyguKatkisiAccuracy:+0.00%;-0.00%;0.00%} | F1 {sonuc.DuyguKatkisiF1:+0.0000;-0.0000;0.0000} | AUC {sonuc.DuyguKatkisiAuc:+0.0000;-0.0000;0.0000}");

    if (sonuc.HisseBazliSonuclar is { Count: > 0 })
    {
        Console.WriteLine();
        Console.WriteLine("Hisse Bazında Test Performansı:");
        Console.WriteLine($"{"Hisse",-10} {"Örnek",8} {"Model A",12} {"Model B",12} {"Fark (B-A)",12}");
        Console.WriteLine(new string('-', 58));
        foreach (var h in sonuc.HisseBazliSonuclar)
        {
            Console.WriteLine($"{h.Sembol,-10} {h.TestOrnekSayisi,8} {h.ModelAAccuracy,12:P2} {h.ModelBAccuracy,12:P2} {h.DuyguKatkisi,+12:0.00%}");
        }
    }

    if (sonuc.WalkForward is not null)
    {
        Console.WriteLine();
        Console.WriteLine($"Walk-Forward ({sonuc.WalkForward.Katlar.Count} Kat Genişleyen Pencere) Ortalama Accuracy: Model A = {sonuc.WalkForward.OrtalamaModelAAccuracy:P2} | Model B = {sonuc.WalkForward.OrtalamaModelBAccuracy:P2}");
    }
}

// NLP-06: duygu modelinin test sonuçları — genel ölçütler, sınıf bazında P/R/F1 ve karışıklık matrisi.
static void DuyguDegerlendirmesiYazdir(DuyguDegerlendirmesi d)
{
    var tr = CultureInfo.GetCultureInfo("tr-TR");
    Console.WriteLine($"Veri     : {d.EgitimSayisi} eğitim / {d.TestSayisi} test başlığı (%80 / %20)");
    Console.WriteLine(string.Create(tr,
        $"Sonuçlar : Doğruluk={d.Dogruluk:P2} | Makro doğruluk={d.MakroDogruluk:P2} | Makro-F1={d.MakroF1:F4} | Makro AUC (bire karşı hepsi)={d.MakroAuc:F4} | LogLoss={d.LogLoss:F4}"));
    Console.WriteLine();
    Console.WriteLine($"{"Sınıf",-10} {"Destek",7} {"Precision",10} {"Recall",8} {"F1",8}");
    foreach (var s in d.SinifSonuclari)
    {
        Console.WriteLine(string.Create(tr, $"{s.Sinif,-10} {s.Destek,7} {s.Precision,10:F4} {s.Recall,8:F4} {s.F1,8:F4}"));
    }

    Console.WriteLine();
    Console.WriteLine("Karışıklık matrisi (satır: gerçek, sütun: tahmin)");
    Console.WriteLine($"{"",-10} " + string.Join(" ", d.Siniflar.Select(c => $"{c,8}")));
    for (int i = 0; i < d.KarisiklikMatrisi.Count; i++)
    {
        var ad = i < d.Siniflar.Count ? d.Siniflar[i] : i.ToString(CultureInfo.InvariantCulture);
        Console.WriteLine($"{ad,-10} " + string.Join(" ", d.KarisiklikMatrisi[i].Select(n => $"{n,8}")));
    }
}

static void KullanimYazdir()
{
    Console.WriteLine("Kullanım:");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data <yol.csv> [--out <klasor>]");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- train-direction [--db <borsa.db> | --data <yol.csv> | --demo] [--out <klasor>]");
    Console.WriteLine();
    Console.WriteLine("Seçenekler:");
    Console.WriteLine("  --db <borsa.db>    SQLite veritabanından gerçek fiyat ve duygu verileriyle eğitir (varsayılan).");
    Console.WriteLine("  --data <yol.csv>   Etiketli CSV dosyasından eğitir (train-sentiment için zorunludur).");
    Console.WriteLine("  --demo             Sentetik çoklu hisse demo verisiyle eğitir.");
    Console.WriteLine("  --out <klasor>     Model .zip ve metrik .json dosyalarının yazılacağı klasörü belirler.");
}

static string? ArgumanDegeriAl(string[] args, string anahtar)
{
    for (int i = 0; i < args.Length - 1; i++)
    {
        if (string.Equals(args[i], anahtar, StringComparison.OrdinalIgnoreCase))
            return args[i + 1];
    }
    return null;
}

static List<HibritOzellikSatiri> DemoVerisiUret(BellekMarketRepository repo, FeatureBuilder builder)
{
    var hisseler = new[] { "THYAO", "ASELS", "GARAN", "AKBNK", "BIMAS" };
    var baslangic = new DateOnly(2025, 1, 2);
    const int gunSayisi = 160;
    var rng = new Random(42);

    var isGunleri = new List<DateOnly>(gunSayisi);
    var tarih = baslangic;
    while (isGunleri.Count < gunSayisi)
    {
        if (tarih.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))
            isGunleri.Add(tarih);
        tarih = tarih.AddDays(1);
    }

    var xu100Barlar = new List<PriceBar>(gunSayisi);
    decimal endeksFiyat = 9800m;
    foreach (var gun in isGunleri)
    {
        decimal degisim = (decimal)(rng.NextDouble() * 0.024 - 0.011);
        endeksFiyat = Math.Max(5000m, Math.Round(endeksFiyat * (1m + degisim), 2));
        xu100Barlar.Add(new PriceBar
        {
            Symbol = "XU100",
            Date = gun,
            Open = endeksFiyat,
            High = endeksFiyat * 1.01m,
            Low = endeksFiyat * 0.99m,
            Close = endeksFiyat,
            AdjClose = endeksFiyat,
            Volume = 1_500_000_000
        });
    }
    repo.Fiyatlar["XU100"] = xu100Barlar;

    var tumSatirlar = new List<HibritOzellikSatiri>();

    foreach (var sembol in hisseler)
    {
        var barlar = new List<PriceBar>(gunSayisi);
        var duygular = new List<DailySentiment>(gunSayisi);
        decimal fiyat = sembol switch
        {
            "THYAO" => 295m,
            "ASELS" => 78m,
            "GARAN" => 124m,
            "AKBNK" => 62m,
            _ => 480m
        };

        var duyguGecmisi = new double[gunSayisi];
        for (int i = 0; i < gunSayisi; i++)
        {
            double duygu = Math.Round(rng.NextDouble() * 1.8 - 0.9, 3);
            duyguGecmisi[i] = duygu;

            duygular.Add(new DailySentiment
            {
                Symbol = sembol,
                TradingDay = isGunleri[i],
                Score = duygu,
                NewsCount = rng.Next(1, 8)
            });

            double oncekiDuyguEtkisi = i > 0 ? duyguGecmisi[i - 1] * 0.015 : 0.0;
            double gurultu = rng.NextDouble() * 0.022 - 0.011;
            decimal getiri = (decimal)(oncekiDuyguEtkisi + gurultu);
            fiyat = Math.Max(10m, Math.Round(fiyat * (1m + getiri), 2));

            barlar.Add(new PriceBar
            {
                Symbol = sembol,
                Date = isGunleri[i],
                Open = fiyat,
                High = Math.Round(fiyat * 1.015m, 2),
                Low = Math.Round(fiyat * 0.985m, 2),
                Close = fiyat,
                AdjClose = fiyat,
                Volume = rng.Next(2_000_000, 25_000_000)
            });
        }

        repo.Fiyatlar[sembol] = barlar;
        repo.Duygular[sembol] = duygular;
        tumSatirlar.AddRange(builder.EgitimSatirlariOlustur(sembol, barlar, duygular, xu100Barlar));
    }

    return tumSatirlar;
}

file sealed class BasitDbContextFactory(DbContextOptions<BorsaDbContext> dbOptions) : IDbContextFactory<BorsaDbContext>
{
    public BorsaDbContext CreateDbContext() => new(dbOptions);
}

file sealed class BellekMarketRepository : IMarketDataRepository
{
    public Dictionary<string, IReadOnlyList<PriceBar>> Fiyatlar { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, IReadOnlyList<DailySentiment>> Duygular { get; } = new(StringComparer.OrdinalIgnoreCase);

    public Task<IReadOnlyList<PriceBar>> GetPricesAsync(string symbol, DateOnly from, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<PriceBar>>(
            Fiyatlar.TryGetValue(symbol, out var liste) ? liste.Where(x => x.Date >= from).ToList() : []);

    public Task<IReadOnlyList<DailySentiment>> GetDailySentimentsAsync(string symbol, DateOnly from, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DailySentiment>>(
            Duygular.TryGetValue(symbol, out var liste) ? liste.Where(x => x.TradingDay >= from).ToList() : []);
}
