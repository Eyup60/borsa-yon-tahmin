using System.Globalization;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using BorsaTahmin.ML.Sentiment;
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
string? ciktiKlasoru = ArgumanDegeriAl(args, "--out");

var appOptions = Options.Create(new AppOptions
{
    UserDataDirectory = ciktiKlasoru,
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
    Console.WriteLine($"Sonuçlar : MacroAccuracy={metrik.Accuracy:P2} | MicroAccuracy={metrik.F1:P2}");
    Console.WriteLine();
    Console.WriteLine($"Kaydedilen Model ve Metrikler -> {modelStore.ModelsDirectory}");
    Console.WriteLine($"  • {ModelStore.SentimentModel}");
    Console.WriteLine($"  • {ModelStore.SentimentMetrics}");
    return 0;
}

var bellekRepo = new BellekMarketRepository();
var featureBuilder = new FeatureBuilder();
var predictor = new DirectionPredictor(modelStore, bellekRepo, appOptions, featureBuilder);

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

    Console.WriteLine($"Mod      : CSV Özellik Matrisi ({csvYolu})");
    var metrikler = predictor.TrainAndSaveModel(csvYolu);
    foreach (var m in metrikler)
    {
        Console.WriteLine($"Model {m.ModelName} -> Accuracy: {m.Accuracy:P2} | F1: {m.F1:F4} | AUC: {m.Auc:F4}");
    }
}
else
{
    Console.WriteLine("Mod      : Sentetik BIST Çoklu Hisse Veri Seti (--demo)");
    var satirlar = DemoVerisiUret(bellekRepo, featureBuilder);
    Console.WriteLine($"Üretilen Hibrit Özellik Satırı: {satirlar.Count}");

    var sonuc = predictor.EgitKaydetVeKarsilastir(satirlar);

    Console.WriteLine($"Veri Bölmesi (Zaman Sıralı)  : Eğitim={sonuc.EgitimSayisi} (%70) | Doğrulama={sonuc.DogrulamaSayisi} (%15) | Test={sonuc.TestSayisi} (%15)");
    Console.WriteLine();
    Console.WriteLine($"{"Model",-28} {"Accuracy",10} {"F1",10} {"AUC",10}");
    Console.WriteLine(new string('-', 62));
    Console.WriteLine($"{"Çoğunluk Sınıfı Baseline",-28} {sonuc.CogunlukSinifiBaselineAccuracy,10:P2} {"-",10} {"-",10}");
    Console.WriteLine($"{"Dünkü Yön (Momentum) Base.",-28} {sonuc.DunkuYonBaselineAccuracy,10:P2} {"-",10} {"-",10}");
    Console.WriteLine($"{"Model A (Yalnızca Fiyat)",-28} {sonuc.ModelAMetrik.Accuracy,10:P2} {sonuc.ModelAMetrik.F1,10:F4} {sonuc.ModelAMetrik.Auc,10:F4}");
    Console.WriteLine($"{"Model B (Fiyat + Duygu)",-28} {sonuc.ModelBMetrik.Accuracy,10:P2} {sonuc.ModelBMetrik.F1,10:F4} {sonuc.ModelBMetrik.Auc,10:F4}");
    Console.WriteLine(new string('-', 62));
    Console.WriteLine($"Duygu Katkısı (B - A)        : Accuracy {sonuc.DuyguKatkisiAccuracy:+0.00%;-0.00%;0.00%} | F1 {sonuc.DuyguKatkisiF1:+0.0000;-0.0000;0.0000} | AUC {sonuc.DuyguKatkisiAuc:+0.0000;-0.0000;0.0000}");

    var sonTarih = bellekRepo.Fiyatlar["THYAO"][^1].Date;
    var ornekTahminA = await predictor.PredictNextDayAsync("THYAO", sonTarih, ModelNames.A);
    var ornekTahminB = await predictor.PredictNextDayAsync("THYAO", sonTarih, ModelNames.B);
    Console.WriteLine();
    Console.WriteLine($"Örnek Tahmin (THYAO, {sonTarih:yyyy-MM-dd}):");
    Console.WriteLine($"  Model A -> {ornekTahminA.Direction} (Olasılık: {ornekTahminA.Probability:P1})");
    Console.WriteLine($"  Model B -> {ornekTahminB.Direction} (Olasılık: {ornekTahminB.Probability:P1})");
}

Console.WriteLine();
Console.WriteLine($"Kaydedilen Modeller ve Metrikler -> {modelStore.ModelsDirectory}");
Console.WriteLine($"  • {ModelStore.DirectionModelA}");
Console.WriteLine($"  • {ModelStore.DirectionModelB}");
Console.WriteLine($"  • {ModelStore.DirectionMetrics}");
return 0;

static void KullanimYazdir()
{
    Console.WriteLine("Kullanım:");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data <yol.csv> [--out <klasor>]");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- train-direction [--data <yol.csv>] [--out <klasor>]");
    Console.WriteLine();
    Console.WriteLine("Seçenekler:");
    Console.WriteLine("  --data <yol.csv>   Etiketli CSV dosyasından eğitir (train-sentiment için zorunludur).");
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
