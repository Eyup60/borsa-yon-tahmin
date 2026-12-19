using System.Globalization;
using System.Text.Json;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Services;
using BorsaTahmin.ML;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using BorsaTahmin.ML.Sentiment;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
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

if (komut is not ("train-direction" or "train-sentiment" or "sync" or "agreement" or "fetch-history" or "import-archive"))
{
    Console.Error.WriteLine($"Bilinmeyen komut: {komut}");
    KullanimYazdir();
    return 1;
}

if (komut == "agreement")
{
    string? csvA = ArgumanDegeriAl(args, "--a");
    string? csvB = ArgumanDegeriAl(args, "--b");
    if (string.IsNullOrWhiteSpace(csvA) || string.IsNullOrWhiteSpace(csvB))
    {
        Console.Error.WriteLine("Hata: agreement komutu için --a <csvA> ve --b <csvB> parametreleri zorunludur.");
        KullanimYazdir();
        return 1;
    }

    try
    {
        var rapor = LabelAgreementCalculator.HesaplaDosyalardan(csvA, csvB);
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        Console.WriteLine("=================================================================");
        Console.WriteLine(" BorsaTahmin.Trainer — Etiketleyici Çapraz Kontrol (agreement)");
        Console.WriteLine("=================================================================");
        Console.WriteLine($"Dosya A      : {csvA}");
        Console.WriteLine($"Dosya B      : {csvB}");
        Console.WriteLine($"Ortak Başlık : {rapor.OrtakBaslikSayisi}");
        Console.WriteLine(string.Create(tr, $"Uyum Oranı   : {rapor.UyumOrani:P2} ({rapor.EslesenSayisi}/{rapor.OrtakBaslikSayisi})"));
        Console.WriteLine(string.Create(tr, $"Cohen Kappa  : {rapor.CohenKappa:F4}"));
        if (rapor.Anlasmazliklar.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine($"Uyuşmayan Başlıklar ({rapor.Anlasmazliklar.Count}):");
            foreach (var d in rapor.Anlasmazliklar.Take(15))
            {
                Console.WriteLine($"  • [{d.EtiketA} vs {d.EtiketB}] {d.Baslik}");
            }
        }
        return 0;
    }
    catch (Exception ex) when (ex is FileNotFoundException or InvalidOperationException)
    {
        Console.Error.WriteLine($"Hata: {ex.Message}");
        return 1;
    }
}

string? csvYolu = ArgumanDegeriAl(args, "--data");
string? dbYoluArg = ArgumanDegeriAl(args, "--db");
string? ciktiKlasoru = ArgumanDegeriAl(args, "--out");
string? baslangicArg = ArgumanDegeriAl(args, "--from");
string? bitisArg = ArgumanDegeriAl(args, "--to");
string? sentimentDirArg = ArgumanDegeriAl(args, "--sentiment-dir");
bool demoModu = args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));
bool newsOnlyModu = args.Any(a => string.Equals(a, "--news-only", StringComparison.OrdinalIgnoreCase));
bool rescoreSentiment = args.Any(a => string.Equals(a, "--rescore-sentiment", StringComparison.OrdinalIgnoreCase));
bool noDbModu = args.Any(a => string.Equals(a, "--no-db", StringComparison.OrdinalIgnoreCase));
bool sentetikDahil = args.Any(a => string.Equals(a, "--include-synthetic", StringComparison.OrdinalIgnoreCase));

string? dbFullPath = !string.IsNullOrWhiteSpace(dbYoluArg) ? Path.GetFullPath(dbYoluArg) : null;
string? efektifKlasor = dbFullPath is not null ? Path.GetDirectoryName(dbFullPath) : null;
string? modelKlasoruArg = komut == "fetch-history" ? sentimentDirArg : ciktiKlasoru;

var yuklenenAyarlar = AyarlariYukle(efektifKlasor, dbFullPath is not null ? Path.GetFileName(dbFullPath) : null, modelKlasoruArg);
var appOptions = Options.Create(yuklenenAyarlar);

if (komut == "fetch-history")
{
    Console.WriteLine("=================================================================");
    Console.WriteLine(" BorsaTahmin.Trainer — Geçmiş Haber Arşivi Çekme (fetch-history)");
    Console.WriteLine("=================================================================");
    Console.WriteLine($"Veritabanı : {(noDbModu ? "(devre dışı: --no-db)" : appOptions.Value.ResolveDatabasePath())}");

    var services = new ServiceCollection();
    services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
    services.AddSingleton(appOptions);
    services.AddBorsaData();
    services.AddBorsaML();

    await using var sp = services.BuildServiceProvider();
    var backfill = sp.GetRequiredService<HistoricalNewsBackfillService>();
    var sqliteRepo = noDbModu ? null : sp.GetRequiredService<SqliteMarketDataRepository>();
    if (sqliteRepo is not null)
    {
        await sqliteRepo.EnsureInitializedAsync();
    }

    var bugun = DateOnly.FromDateTime(DateTime.Today);
    DateOnly bitisTarihi = !string.IsNullOrWhiteSpace(bitisArg) && DateOnly.TryParse(bitisArg, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedTo)
        ? parsedTo
        : bugun;
    DateOnly baslangicTarihi = !string.IsNullOrWhiteSpace(baslangicArg) && DateOnly.TryParse(baslangicArg, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedFrom)
        ? parsedFrom
        : bugun.AddYears(-2);

    if (string.IsNullOrWhiteSpace(baslangicArg) && sqliteRepo is not null)
    {
        var refSym = appOptions.Value.Stocks.FirstOrDefault(s => s.IsIndex)?.Symbol ?? "XU100";
        var mevcutFiyatlar = await sqliteRepo.GetPricesAsync(refSym, new DateOnly(2020, 1, 1));
        if (mevcutFiyatlar.Count > 0)
        {
            baslangicTarihi = mevcutFiyatlar[0].Date;
        }
    }

    Console.WriteLine($"Aralık     : {baslangicTarihi:yyyy-MM-dd} .. {bitisTarihi:yyyy-MM-dd}");
    string? sonAdim = null;
    var progress = new SyncStringIlerleme(msg =>
    {
        if (!string.Equals(msg, sonAdim, StringComparison.Ordinal))
        {
            sonAdim = msg;
            Console.WriteLine($"  • {msg}");
        }
    });

    var sonuc = await backfill.FetchAsync(baslangicTarihi, bitisTarihi, progress);
    Console.WriteLine();
    Console.WriteLine($"Toplanan   : {sonuc.Items.Count} benzersiz başlık (KAP: {sonuc.KapCount}, Google Haberler TR: {sonuc.GoogleNewsCount})");

    if (!string.IsNullOrWhiteSpace(ciktiKlasoru))
    {
        var csvOut = Path.GetFullPath(ciktiKlasoru);
        await HistoricalNewsBackfillService.WriteCsvArchiveAsync(csvOut, sonuc.Items);
        Console.WriteLine($"CSV Arşiv  : {csvOut}");
    }

    if (sqliteRepo is not null && sonuc.Items.Count > 0)
    {
        int eklenen = await sqliteRepo.InsertNewNewsAsync(sonuc.Items);
        Console.WriteLine($"Veritabanı : +{eklenen} yeni haber eklendi ({sonuc.Items.Count - eklenen} tekrar atlandı).");

        var sentimentService = SentimentServisiOlustur(yuklenenAyarlar, sentimentDirArg);
        var (puanlanan, guncelGun) = await sqliteRepo.RecalculateDailySentimentsAsync(sentimentService, forceRescore: false);
        Console.WriteLine($"Duygu Skoru: {puanlanan} haber puanlandı, {guncelGun} (hisse × gün) duygu kaydı güncellendi.");
    }

    if (sonuc.Warnings.Count > 0)
    {
        Console.WriteLine($"Uyarılar ({sonuc.Warnings.Count}):");
        foreach (var uyari in sonuc.Warnings.Take(10))
        {
            Console.WriteLine($"  ! {uyari}");
        }
    }

    return 0;
}

if (komut == "import-archive")
{
    Console.WriteLine("=================================================================");
    Console.WriteLine(" BorsaTahmin.Trainer — Haber Arşivi İçe Aktarma (import-archive)");
    Console.WriteLine("=================================================================");

    if (string.IsNullOrWhiteSpace(csvYolu) || !File.Exists(csvYolu))
    {
        Console.Error.WriteLine("Hata: import-archive komutu için geçerli --data <yol.csv|json> parametresi zorunludur.");
        return 1;
    }

    var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>()
        .UseSqlite($"Data Source={appOptions.Value.ResolveDatabasePath()}")
        .Options;
    var sqliteRepo = new SqliteMarketDataRepository(new BasitDbContextFactory(dbOptions), appOptions);
    var sentimentService = SentimentServisiOlustur(yuklenenAyarlar, sentimentDirArg);
    var importer = new NewsArchiveImporter(sqliteRepo, appOptions, sentimentService);
    var sonuc = await importer.ImportAsync(Path.GetFullPath(csvYolu));

    Console.WriteLine($"Veritabanı : {appOptions.Value.ResolveDatabasePath()}");
    Console.WriteLine($"Özet       : +{sonuc.InsertedCount} yeni haber, {sonuc.SkippedDuplicateCount} tekrar atlandı, {sonuc.ErrorCount} hatalı satır, {sonuc.UpdatedSentimentDays} gün duygu skoru güncellendi.");
    return 0;
}

if (komut == "sync")
{
    Console.WriteLine("=================================================================");
    Console.WriteLine(" BorsaTahmin.Trainer — Otomatik Veri Güncelleme Aracı (sync)");
    Console.WriteLine("=================================================================");
    Console.WriteLine($"Veritabanı : {appOptions.Value.ResolveDatabasePath()}");

    var services = new ServiceCollection();
    services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
    services.AddSingleton(appOptions);
    services.AddBorsaData();
    services.AddBorsaML();

    await using var sp = services.BuildServiceProvider();
    var syncService = sp.GetRequiredService<IDataSyncService>();
    var sonYuzde = -1;
    var progress = new SyncKonsolIlerleme(p =>
    {
        if (p.Percent != sonYuzde)
        {
            sonYuzde = p.Percent;
            Console.WriteLine($"[%{p.Percent,3}] {p.Step}");
        }
    });

    var rapor = await syncService.SyncAsync(progress);
    Console.WriteLine();
    Console.WriteLine($"Özet : +{rapor.NewPriceBars} yeni fiyat çubuğu, +{rapor.NewNewsItems} yeni haber, {rapor.UpdatedSentimentDays} gün duygu skoru güncellendi.");
    if (rapor.Warnings.Count > 0)
    {
        Console.WriteLine($"Uyarılar ({rapor.Warnings.Count}):");
        foreach (var uyari in rapor.Warnings)
        {
            Console.WriteLine($"  • {uyari}");
        }
    }

    return 0;
}

var ml = new MLContext(seed: 42);
var modelStore = new ModelStore(ml, appOptions, NullLogger<ModelStore>.Instance);

if (komut == "train-sentiment")
{
    Console.WriteLine("=================================================================");
    Console.WriteLine(" BorsaTahmin.Trainer — Aşama 1 Türkçe Duygu Analizi Model Eğitimi");
    Console.WriteLine("=================================================================");

    if (string.IsNullOrWhiteSpace(csvYolu))
    {
        Console.Error.WriteLine("Hata: train-sentiment komutu için --data <yol.csv | klasor> parametresi zorunludur.");
        KullanimYazdir();
        return 1;
    }

    string? geciciCsv = null;
    try
    {
        string egitimCsvYolu;
        IReadOnlyList<string> kaynakDosyaAdlari;
        if (Directory.Exists(csvYolu))
        {
            var tumCsvler = Directory.GetFiles(csvYolu, "*.csv").OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
            var dosyalar = SentimentService.EtiketDosyalariniSec(csvYolu, sentetikDahil);
            var atlananlar = tumCsvler.Except(dosyalar, StringComparer.OrdinalIgnoreCase)
                .Select(Path.GetFileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .ToList();

            if (atlananlar.Count > 0)
            {
                Console.WriteLine($"Atlanan  : {string.Join(", ", atlananlar)}");
            }

            if (dosyalar.Count == 0)
            {
                Console.Error.WriteLine($"Hata: Klasörde eğitim için uygun gerçek etiket .csv dosyası bulunamadı -> {csvYolu}");
                return 1;
            }

            kaynakDosyaAdlari = dosyalar.Select(f => Path.GetFileName(f) ?? f).ToList();
            geciciCsv = Path.Combine(Path.GetTempPath(), $"borsa-sentiment-{Guid.NewGuid():N}.csv");
            var birlesikSatirlar = new List<string> { "Baslik,Etiket" };
            foreach (var dosya in dosyalar)
            {
                birlesikSatirlar.AddRange(File.ReadLines(dosya).Skip(1).Where(l => !string.IsNullOrWhiteSpace(l)));
            }

            await File.WriteAllLinesAsync(geciciCsv, birlesikSatirlar);
            egitimCsvYolu = geciciCsv;
            Console.WriteLine($"Mod      : Klasördeki {dosyalar.Count} CSV dosyası ({string.Join(", ", kaynakDosyaAdlari)})");
        }
        else
        {
            if (!File.Exists(csvYolu))
            {
                Console.Error.WriteLine($"Hata: Belirtilen CSV dosyası bulunamadı -> {csvYolu}");
                return 1;
            }

            egitimCsvYolu = csvYolu;
            kaynakDosyaAdlari = [Path.GetFileName(csvYolu) ?? csvYolu];
            Console.WriteLine($"Mod      : Etiketli Haber CSV ({csvYolu})");
        }

        var sentimentService = new SentimentService(modelStore);
        var metrik = sentimentService.TrainAndSaveModel(egitimCsvYolu, kaynakDosyaAdlari);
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
    finally
    {
        if (geciciCsv is not null && File.Exists(geciciCsv))
        {
            File.Delete(geciciCsv);
        }
    }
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

    if (rescoreSentiment)
    {
        var sentimentService = SentimentServisiOlustur(yuklenenAyarlar, sentimentDirArg);
        if (sentimentService is null)
        {
            Console.Error.WriteLine("Uyarı: Duygu modeli (sentiment_model.zip) bulunamadı; yeniden puanlama atlandı.");
        }
        else
        {
            var (puanlanan, guncelGun) = await sqliteRepo.RecalculateDailySentimentsAsync(sentimentService, forceRescore: true);
            Console.WriteLine($"Duygu Yeniden Puanlama: {puanlanan} haber puanlandı, {guncelGun} günlük duygu kaydı güncellendi.");
        }
    }

    var predictor = new DirectionPredictor(modelStore, sqliteRepo, appOptions, featureBuilder);
    var baslangicTarihi = new DateOnly(2020, 1, 1);

    var endeksSembol = appOptions.Value.Stocks.FirstOrDefault(s => s.IsIndex)?.Symbol ?? "XU100";
    var xu100Fiyatlar = await sqliteRepo.GetPricesAsync(endeksSembol, baslangicTarihi);

    var tumSatirlar = new List<HibritOzellikSatiri>();
    var hisseSonTarihleri = new Dictionary<string, DateOnly>(StringComparer.OrdinalIgnoreCase);

    var hisseFiyatlari = new Dictionary<string, IReadOnlyList<PriceBar>>(StringComparer.OrdinalIgnoreCase);

    foreach (var hisse in appOptions.Value.Stocks.Where(s => !s.IsIndex))
    {
        var fiyatlar = await sqliteRepo.GetPricesAsync(hisse.Symbol, baslangicTarihi);
        var duygular = await sqliteRepo.GetDailySentimentsAsync(hisse.Symbol, baslangicTarihi);

        if (fiyatlar.Count > 0)
        {
            hisseSonTarihleri[hisse.Symbol] = fiyatlar[^1].Date;
            hisseFiyatlari[hisse.Symbol] = fiyatlar;
        }

        var hisseSatirlari = featureBuilder.EgitimSatirlariOlustur(hisse.Symbol, fiyatlar, duygular, xu100Fiyatlar);
        Console.WriteLine($"  • {hisse.Symbol,-6}: {fiyatlar.Count,4} fiyat çubuğu, {duygular.Count,4} günlük duygu -> {hisseSatirlari.Count,4} özellik satırı");
        tumSatirlar.AddRange(hisseSatirlari);
    }

    if (newsOnlyModu)
    {
        int onceki = tumSatirlar.Count;
        tumSatirlar = DirectionPredictor.HaberliDonemiFiltrele(tumSatirlar);
        if (tumSatirlar.Count > 0)
        {
            Console.WriteLine($"Filtre   : --news-only -> {tumSatirlar[0].Tarih:yyyy-MM-dd} .. {tumSatirlar[^1].Tarih:yyyy-MM-dd} ({tumSatirlar.Count}/{onceki} satır)");
        }
        else
        {
            Console.Error.WriteLine("Hata: --news-only filtresi sonrası hiç haberli eğitim satırı kalmadı.");
            return 1;
        }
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
    Console.WriteLine("Son 15 işlem günü + güncel ertesi gün tahminleri (Predictions tablosuna kaydediliyor):");
    foreach (var (sembol, sonTarih) in hisseSonTarihleri)
    {
        try
        {
            var fiyatlar = hisseFiyatlari[sembol];
            if (fiyatlar.Count >= 45)
            {
                foreach (var bar in fiyatlar.Skip(Math.Max(40, fiyatlar.Count - 16)).Take(15))
                {
                    if (bar.Date < sonTarih)
                    {
                        await predictor.PredictNextDayAsync(sembol, bar.Date, ModelNames.A);
                        await predictor.PredictNextDayAsync(sembol, bar.Date, ModelNames.B);
                    }
                }

                await sqliteRepo.UpdateActualDirectionsAsync(sembol, fiyatlar);
            }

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
    Console.WriteLine($"Haber Kapsama (Eğitim/Test)  : {sonuc.EgitimHaberliSatirSayisi}/{sonuc.EgitimSayisi} ({sonuc.EgitimHaberKapsamaOrani:P1}) | {sonuc.TestHaberliSatirSayisi}/{sonuc.TestSayisi} ({sonuc.TestHaberKapsamaOrani:P1})");
    if (sonuc.EgitimHaberKapsamaOrani < 0.05)
        Console.WriteLine("UYARI: Eğitim dönemindeki satırların <%5'inde haber var; Model B fark üretemeyebilir (fetch-history veya --news-only kullanın).");
    if (sonuc.SecilenAlgoritmaA is not null || sonuc.SecilenAlgoritmaB is not null)
        Console.WriteLine($"Algoritma (A / B)            : {sonuc.SecilenAlgoritmaA ?? "-"} / {sonuc.SecilenAlgoritmaB ?? "-"}");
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

    if (sonuc.YuksekGuven is { } yg)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        string metinA = yg.ModelAOrnekSayisi > 0
            ? string.Create(tr, $"{yg.ModelAAccuracy:P2} ({yg.ModelAOrnekSayisi} örnek)")
            : "0 örnek";
        string metinB = yg.ModelBOrnekSayisi > 0
            ? string.Create(tr, $"{yg.ModelBAccuracy:P2} ({yg.ModelBOrnekSayisi} örnek)")
            : "0 örnek";
        Console.WriteLine(string.Create(tr, $"Yüksek Güvenli (≥{yg.Esik:P0})       : Model A = {metinA} | Model B = {metinB}"));
    }

    if (sonuc.BesGunUfuk is { } bg)
    {
        var tr = CultureInfo.GetCultureInfo("tr-TR");
        Console.WriteLine(string.Create(tr,
            $"5 İşlem Günü (Haftalık) Ufuk : Test={bg.TestSayisi} | Baseline={bg.CogunlukBaselineAccuracy:P2} | A={bg.ModelAAccuracy:P2} | B={bg.ModelBAccuracy:P2} (AUC {bg.ModelBAuc:F4})"));
    }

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
    if (d.KaynakDosyalar is { Count: > 0 })
    {
        Console.WriteLine($"Kaynak   : {string.Join(", ", d.KaynakDosyalar)} (toplam {d.ToplamBaslikSayisi ?? d.EgitimSayisi + d.TestSayisi} başlık)");
    }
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
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- train-sentiment --data <yol.csv|klasor> [--include-synthetic] [--out <klasor>]");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- train-direction [--db <borsa.db> | --data <yol.csv> | --demo] [--news-only] [--rescore-sentiment] [--sentiment-dir <klasor>] [--out <klasor>]");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- agreement --a <etiketA.csv> --b <etiketB.csv>");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- fetch-history [--from yyyy-MM-dd] [--to yyyy-MM-dd] [--out <arsiv.csv>] [--db <borsa.db>] [--no-db]");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- import-archive --data <arsiv.csv|json> [--db <borsa.db>] [--sentiment-dir <klasor>]");
    Console.WriteLine("  dotnet run --project src/BorsaTahmin.Trainer -- sync [--db <borsa.db>]");
    Console.WriteLine();
    Console.WriteLine("Seçenekler:");
    Console.WriteLine("  --db <borsa.db>          SQLite veritabanı yolu (varsayılan: kullanıcı veri klasöründeki borsa.db).");
    Console.WriteLine("  --data <yol>             Etiketli CSV / haber arşivi dosyası veya klasörü.");
    Console.WriteLine("  --include-synthetic      Sentetik örnek CSV dosyalarını da eğitime dahil eder.");
    Console.WriteLine("  --a / --b <csv>          agreement komutu için karşılaştırılacak iki etiket dosyası.");
    Console.WriteLine("  --demo                   Sentetik çoklu hisse demo verisiyle eğitir.");
    Console.WriteLine("  --news-only              Yalnızca haber bulunan dönemdeki eğitim/test satırlarını kullanır.");
    Console.WriteLine("  --rescore-sentiment      Yön eğitimi öncesi haberleri ve günlük duygu skorlarını yeniden hesaplar.");
    Console.WriteLine("  --sentiment-dir <klasor> Duygu modelinin (sentiment_model.zip) okunacağı klasör.");
    Console.WriteLine("  --out <klasor|dosya>     Model çıktısı klasörü veya fetch-history için CSV arşiv dosyası.");
}

static SentimentService? SentimentServisiOlustur(AppOptions baseOptions, string? sentimentDirArg)
{
    var opt = new AppOptions
    {
        UserDataDirectory = baseOptions.UserDataDirectory,
        DatabaseFileName = baseOptions.DatabaseFileName,
        ModelsDirectory = !string.IsNullOrWhiteSpace(sentimentDirArg)
            ? Path.GetFullPath(sentimentDirArg)
            : baseOptions.ModelsDirectory,
        Stocks = baseOptions.Stocks,
        NewsCutoffTime = baseOptions.NewsCutoffTime
    };

    var store = new ModelStore(new MLContext(seed: 42), Options.Create(opt), NullLogger<ModelStore>.Instance);
    return store.HasModel(ModelStore.SentimentModel) ? new SentimentService(store) : null;
}

static AppOptions AyarlariYukle(string? userDataDir, string? dbFileName, string? modelsDir)
{
    AppOptions? options = null;
    foreach (var aday in new[]
    {
        Path.Combine(Directory.GetCurrentDirectory(), "src", "BorsaTahmin.App", "appsettings.json"),
        Path.Combine(AppContext.BaseDirectory, "appsettings.json")
    })
    {
        if (!File.Exists(aday))
        {
            continue;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(aday));
            if (doc.RootElement.TryGetProperty(AppOptions.SectionName, out var borsaEl))
            {
                options = JsonSerializer.Deserialize<AppOptions>(borsaEl.GetRawText(), new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true
                });
                if (options is not null)
                {
                    break;
                }
            }
        }
        catch
        {
            // Ayar dosyası okunamazsa varsayılan BIST listesi kullanılır.
        }
    }

    options ??= new AppOptions();
    if (options.Stocks.Count == 0)
    {
        options.Stocks =
        [
            new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", IsIndex = false, Aliases = ["THY", "Türk Hava Yolları", "Türk Hava"] },
            new StockOption { Symbol = "ASELS", Name = "Aselsan", IsIndex = false, Aliases = ["Aselsan"] },
            new StockOption { Symbol = "GARAN", Name = "Garanti BBVA", IsIndex = false, Aliases = ["Garanti"] },
            new StockOption { Symbol = "AKBNK", Name = "Akbank", IsIndex = false, Aliases = ["Akbank"] },
            new StockOption { Symbol = "BIMAS", Name = "BİM Birleşik Mağazalar", IsIndex = false, Aliases = ["BİM"] },
            new StockOption { Symbol = "TUPRS", Name = "Tüpraş", IsIndex = false, Aliases = ["Tüpraş", "Türkiye Petrol Rafinerileri"] },
            new StockOption { Symbol = "KCHOL", Name = "Koç Holding", IsIndex = false, Aliases = ["Koç Holding"] },
            new StockOption { Symbol = "EREGL", Name = "Ereğli Demir Çelik", IsIndex = false, Aliases = ["Erdemir", "Ereğli Demir Çelik", "Ereğli"] },
            new StockOption { Symbol = "SAHOL", Name = "Sabancı Holding", IsIndex = false, Aliases = ["Sabancı Holding", "Sabancı"] },
            new StockOption { Symbol = "SISE", Name = "Şişecam", IsIndex = false, Aliases = ["Şişecam", "Türkiye Şişe"] },
            new StockOption { Symbol = "FROTO", Name = "Ford Otosan", IsIndex = false, Aliases = ["Ford Otosan", "Ford"] },
            new StockOption { Symbol = "TCELL", Name = "Turkcell", IsIndex = false, Aliases = ["Turkcell"] },
            new StockOption { Symbol = "YKBNK", Name = "Yapı Kredi", IsIndex = false, Aliases = ["Yapı Kredi", "Yapı ve Kredi Bankası"] },
            new StockOption { Symbol = "ISCTR", Name = "İş Bankası C", IsIndex = false, Aliases = ["İş Bankası", "Türkiye İş Bankası"] },
            new StockOption { Symbol = "PGSUS", Name = "Pegasus", IsIndex = false, Aliases = ["Pegasus", "Pegasus Hava"] },
            new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true, Aliases = ["BIST", "Borsa İstanbul", "endeks"] }
        ];
    }

    if (!string.IsNullOrWhiteSpace(userDataDir))
    {
        options.UserDataDirectory = userDataDir;
    }

    if (!string.IsNullOrWhiteSpace(dbFileName))
    {
        options.DatabaseFileName = dbFileName;
    }

    if (!string.IsNullOrWhiteSpace(modelsDir))
    {
        options.ModelsDirectory = Path.GetFullPath(modelsDir);
    }

    return options;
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
    var hisseler = new[]
    {
        "THYAO", "ASELS", "GARAN", "AKBNK", "BIMAS",
        "TUPRS", "KCHOL", "EREGL", "SAHOL", "SISE",
        "FROTO", "TCELL", "YKBNK", "ISCTR", "PGSUS"
    };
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
            "BIMAS" => 480m,
            "TUPRS" => 155m,
            "KCHOL" => 195m,
            "EREGL" => 48m,
            "SAHOL" => 96m,
            "SISE" => 42m,
            "FROTO" => 980m,
            "TCELL" => 94m,
            "YKBNK" => 31m,
            "ISCTR" => 14m,
            "PGSUS" => 240m,
            _ => 100m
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

file sealed class SyncKonsolIlerleme(Action<SyncProgress> onReport) : IProgress<SyncProgress>
{
    public void Report(SyncProgress value) => onReport(value);
}

file sealed class SyncStringIlerleme(Action<string> onReport) : IProgress<string>
{
    public void Report(string value) => onReport(value);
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
