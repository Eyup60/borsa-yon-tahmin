using System.Globalization;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.App.Views;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.ML.Assistant;
using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

/// <summary>Asistanın komutları ana penceredeki panellere uygulaması ve cevapları (örnek verilerle).</summary>
public sealed class AssistantViewModelTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task HisseIstenince_SeciliHisseDegisir()
    {
        var main = await CreateAsync();

        var reply = await AskAsync(main, "Aselsan'ı göster");

        Assert.Equal("ASELS", main.StockList.SelectedStock?.Symbol);
        Assert.Equal("ASELS (Aselsan) grafiği açıldı.", reply);
    }

    [Fact]
    public async Task AralikIstenince_GrafikAraligiDegisir()
    {
        var main = await CreateAsync();

        var reply = await AskAsync(main, "grafiği 1 yıla al");

        Assert.Equal("1Y", main.Chart.SelectedRange);
        Assert.Equal("THYAO grafiği son 1 yıl gösteriyor.", reply);
    }

    [Fact]
    public async Task SayfaIstenince_SayfaAcilir()
    {
        var main = await CreateAsync();

        var reply = await AskAsync(main, "model karşılaştırma sayfasını aç");

        Assert.Equal(1, main.SelectedPageIndex);
        Assert.Equal("Model Karşılaştırma sayfası açıldı.", reply);

        await AskAsync(main, "ASELS'i göster");
        Assert.Equal(0, main.SelectedPageIndex);
    }

    [Fact]
    public async Task FiyatSorulunca_KayitliSonKapanisSoylenir()
    {
        var main = await CreateAsync();
        var garan = main.StockList.Stocks.Single(s => s.Symbol == "GARAN");

        var reply = await AskAsync(main, "Garanti'nin son kapanışı ne?");

        Assert.StartsWith($"GARAN son kapanış: {garan.LastCloseText} TL (", reply);
    }

    [Fact]
    public async Task ListedeOlmayanHisse_BaskaHisseyleCevaplanmaz()
    {
        // Testteki listede AKBNK yok; asistan seçili THYAO'nun fiyatını söylememeli.
        var main = await CreateAsync();

        var reply = await AskAsync(main, "Akbank kaç lira?");

        Assert.Equal("AKBNK takip edilen hisseler arasında değil. Takip edilenler: THYAO, ASELS, GARAN, XU100.", reply);
    }

    [Fact]
    public async Task TavsiyeIstenince_Reddedilir()
    {
        var main = await CreateAsync();

        var reply = await AskAsync(main, "THYAO alayım mı?");

        Assert.StartsWith("Yatırım tavsiyesi veremem.", reply);
        Assert.Equal("THYAO", main.StockList.SelectedStock?.Symbol);
    }

    [Fact]
    public async Task TahminSorulunca_ModelSonucuVeUyariVerilir()
    {
        var main = await CreateAsync();

        var reply = await AskAsync(main, "yarın ASELS yükselir mi?");

        Assert.Contains("Model B (sahte): ASELS için", reply);
        Assert.EndsWith("Bu bir yatırım tavsiyesi değildir.", reply);
    }

    [Fact]
    public async Task TahminIcinVeriYetmezse_AnlasilirCevapVerilir()
    {
        var predictor = Substitute.For<IDirectionPredictor>();
        predictor.PredictNextDayAsync(Arg.Any<string>(), Arg.Any<DateOnly>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<DirectionResult>(_ => throw new InvalidOperationException("en az 40 işlem günü gerekir"));
        var main = await CreateAsync();
        var assistant = new AssistantViewModel(
            TestServices.Parser, main.StockList, main.Chart, predictor, TestServices.CreateRepository(),
            new ModelStore(new MLContext(seed: 42), Options.Create(TestServices.CreateOptions()), NullLogger<ModelStore>.Instance),
            NullLogger<AssistantViewModel>.Instance);

        await assistant.AskAsync("yarın ASELS yükselir mi?", Ct);

        Assert.Equal(
            "ASELS için tahmin yapacak kadar fiyat verisi yok (en az 40 işlem günü gerekir). Önce verileri güncellemek gerekiyor.",
            assistant.Messages[^1].Text);
    }

    [Fact]
    public async Task AnlasilmayanMesaj_OrnekKomutOnerir()
    {
        var main = await CreateAsync();

        var reply = await AskAsync(main, "qwzx plmk");

        Assert.StartsWith("Tam anlayamadım.", reply);
    }

    [Fact]
    public async Task GonderKomutu_YaziKutusunuBosaltirVeMesajlariEkler()
    {
        var main = await CreateAsync();
        var assistant = main.Assistant;
        Assert.False(assistant.SendCommand.CanExecute(null));

        assistant.Input = "merhaba";
        await assistant.SendCommand.ExecuteAsync(null);

        Assert.Equal("", assistant.Input);
        Assert.Equal(3, assistant.Messages.Count); // karşılama + kullanıcı + cevap
        Assert.True(assistant.Messages[1].FromUser);
        Assert.False(assistant.IsBusy);
    }

    [Fact]
    public async Task DonemDegisimiVeriden_Hesaplanir()
    {
        var main = await CreateAsync();
        var bars = await TestServices.CreateRepository().GetPricesAsync("ASELS", ChartViewModel.RangeStart("3A", DateTime.Today), Ct);
        var change = (bars[^1].Close - bars[0].Close) / bars[0].Close * 100;
        var expected = string.Format(
            Turkish, "ASELS son 3 ayda %{0:0.0} {1} ({2:N2} → {3:N2} TL).",
            Math.Abs(change), change >= 0 ? "yükseldi" : "düştü", bars[0].Close, bars[^1].Close);

        var reply = await AskAsync(main, "ASELS son 3 ayda ne kadar değişti?");

        Assert.StartsWith(expected, reply);
        Assert.Contains(string.Format(Turkish, "en yüksek {0:N2}", bars.Max(b => b.High)), reply);
    }

    [Fact]
    public async Task EnYuksekVeEnDusukVeriden_Bulunur()
    {
        var main = await CreateAsync();
        var bars = await TestServices.CreateRepository().GetPricesAsync("THYAO", ChartViewModel.RangeStart("1Y", DateTime.Today), Ct);

        var reply = await AskAsync(main, "THYAO'nun en yüksek fiyatı ne?");

        Assert.StartsWith(string.Format(Turkish, "THYAO son 1 yılda en yüksek {0:N2} TL (", bars.Max(b => b.High)), reply);
        Assert.Contains(string.Format(Turkish, "en düşük {0:N2} TL", bars.Min(b => b.Low)), reply);
    }

    [Fact]
    public async Task GununEnCokYukselenVeDusenleri_Siralanir()
    {
        var main = await CreateAsync();
        var stocks = main.StockList.Stocks.ToDictionary(s => s.Symbol);
        stocks["THYAO"].ChangePercent = -2.5;
        stocks["ASELS"].ChangePercent = 1.2;
        stocks["GARAN"].ChangePercent = -0.4;
        stocks["XU100"].ChangePercent = 3.0; // endeks sıralamaya girmez

        Assert.Equal("Son işlem gününde en çok yükselenler: ASELS ▲ %1,2.", await AskAsync(main, "bugün en çok yükselen hangisi?"));
        Assert.Equal("Son işlem gününde en çok düşenler: THYAO ▼ %2,5, GARAN ▼ %0,4.", await AskAsync(main, "bugün en çok düşen hangisi?"));
    }

    [Fact]
    public async Task HacimSorulunca_OrtalamaylaKarsilastirilir()
    {
        var main = await CreateAsync();

        var reply = await AskAsync(main, "THYAO hacmi ne?");

        Assert.StartsWith("THYAO son işlem gününde (", reply);
        Assert.Contains("adet işlem gördü; bu, önceki 20 günün ortalamasının %", reply);
    }

    [Fact]
    public async Task ModelBasarisi_MetrikVarsaSoylenir_YoksaAciklanir()
    {
        var options = TestServices.CreateOptions();
        var withoutModel = await CreateAsync(options);
        Assert.StartsWith("Yön modelleri henüz eğitilmedi", await AskAsync(withoutModel, "tahminler ne kadar doğru?"));

        new ModelStore(new MLContext(seed: 42), Options.Create(options), NullLogger<ModelStore>.Instance).WriteMetrics(
            ModelStore.DirectionMetrics,
            [new ModelMetrics("A", new DateTime(2026, 11, 20), 0.52, 0.51, 0.55), new ModelMetrics("B", new DateTime(2026, 11, 20), 0.57, 0.56, 0.6)]);
        var withModel = await CreateAsync(options);

        var reply = await AskAsync(withModel, "tahminler ne kadar doğru?");

        Assert.Equal(
            "Son eğitim (20.11.2026) test dönemi sonuçları: Model A: doğruluk %52,0, F1 0,51, AUC 0,55; " +
            "Model B: doğruluk %57,0, F1 0,56, AUC 0,60. Geçmiş başarı gelecekteki sonuçların garantisi değildir.", reply);
    }

    [Theory]
    [InlineData("THYAO nedir?", "THYAO, Türk Hava Yolları şirketinin Borsa İstanbul'daki hisse kodudur.")]
    [InlineData("BIST 100 nedir?", "XU100 (BIST 100), Borsa İstanbul'da işlem gören en büyük 100 şirketin")]
    [InlineData("hisse senedi nedir?", "Hisse senedi (pay), bir şirketin sermayesindeki ortaklık payıdır.")]
    [InlineData("RSI nedir?", "Hareketli ortalama (SMA), son N günün")]
    [InlineData("KAP nedir?", "KAP (Kamuyu Aydınlatma Platformu)")]
    [InlineData("duygu skoru nasıl hesaplanıyor?", "Günlük duygu skoru, bir hissenin o güne ait")]
    [InlineData("borsa saat kaçta açılıyor?", "Borsa İstanbul pay piyasasında sürekli işlemler")]
    [InlineData("mesajlarım kaydediliyor mu?", "Uygulama kişisel veri toplamaz")]
    [InlineData("sen kimsin?", "Ben bu uygulamanın yardım asistanıyım.")]
    [InlineData("bugün maç var mı?", "Bu konuda yardımcı olamıyorum")]
    public async Task KavramVeUygulamaSorulari_Cevaplanir(string question, string answerStart)
    {
        var main = await CreateAsync();

        Assert.StartsWith(answerStart, await AskAsync(main, question));
    }

    /// <summary>intents.json'daki her bilgi konusunun bir cevabı olmalı; cevabı kodda hesaplanan konular hariç.</summary>
    [Fact]
    public void HerBilgiKonusununCevabiVar()
    {
        string[] computed =
        [
            Intents.HisseGoster, Intents.AralikDegistir, Intents.FiyatSor, Intents.SayfaAc, Intents.VeriGuncelle, Intents.TahminSor,
            Intents.BasariOrani, Intents.DonemDegisim, Intents.EnYuksekDusuk, Intents.EnCokYukselen, Intents.EnCokDusen,
            Intents.HacimSor, Intents.Bilinmiyor,
        ];
        var topics = typeof(Intents).GetFields().Select(f => (string)f.GetRawConstantValue()!).Except(computed).ToList();

        Assert.True(topics.Count >= 19);
        Assert.All(topics, topic => Assert.False(string.IsNullOrWhiteSpace(TestServices.Parser.Answer(topic)), topic));
    }

    private static readonly System.Globalization.CultureInfo Turkish = System.Globalization.CultureInfo.GetCultureInfo("tr-TR");

    [Fact]
    public async Task PotansiyelinNe_TumUygulamaYetenekleriniListeler()
    {
        var main = await CreateAsync();

        var reply = await AskAsync(main, "potansiyelin ne?");

        Assert.Contains("Portföy", reply);
        Assert.Contains("altın", reply, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("mevduat hesapla", reply, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("api", reply, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task Asistan_TumUygulamaIslemleriniVeAlimSatimiUctanUcaYapar()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "borsa-asst-e2e-" + Guid.NewGuid().ToString("N"));
        try
        {
            await using var conn = new SqliteConnection("Data Source=:memory:");
            await conn.OpenAsync(Ct);
            var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
            await using (var db = new BorsaDbContext(dbOptions))
            {
                await db.Database.MigrateAsync(Ct);
            }

            var opt = TestServices.CreateOptions();
            opt.UserDataDirectory = tempDir;
            var wrapped = Options.Create(opt);

            var wealthRepo = new SqliteWealthRepository(new SimpleFactory(dbOptions), wrapped);
            var apiStore = new SecureApiConnectionStore(new SimpleFactory(dbOptions), wrapped);
            var quoteService = Substitute.For<IMultiAssetQuoteService>();
            await wealthRepo.EnsureSeedCatalogAsync(Ct);
            await wealthRepo.UpsertFxRatesAsync([
                new FxRate { BaseCurrency = "USD", TargetCurrency = "TRY", Rate = 51.30m, RateDate = DateOnly.FromDateTime(DateTime.Today), Source = "TCMB XML" },
            ], Ct);
            await wealthRepo.UpsertAssetQuotesAsync([
                new AssetQuote { Symbol = "XAU_GR", AssetClass = AssetClass.Gold, Currency = "TRY", Price = 6_055.00m, PriceTry = 6_055.00m, ChangePercent = 0.5, Source = "Yahoo" },
                new AssetQuote { Symbol = "BTC", AssetClass = AssetClass.Crypto, Currency = "TRY", Price = 2_287_344.00m, PriceTry = 2_287_344.00m, ChangePercent = -0.3, Source = "BtcTurk" },
            ], Ct);

            var repo = TestServices.CreateRepository();
            var messenger = new WeakReferenceMessenger();
            var settings = TestServices.CreateSettings();
            var auth = new AuthViewModel(new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance), settings, NullLogger<AuthViewModel>.Instance)
            {
                IsAuthenticated = true,
                CurrentUserEmail = "test@borsa.local",
            };
            var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);
            await portfolioService.SaveCardAsync("test@borsa.local", new PaymentCardInput("Eyüp Sansar", "4532 1111 2222 4444", "09/29", "123", "Maaş Kartım"), Ct);

            var stockList = new StockListViewModel(messenger, repo, settings, wrapped, NullLogger<StockListViewModel>.Instance);
            var portfolio = new PortfolioViewModel(messenger, auth, portfolioService, stockList, wrapped, NullLogger<PortfolioViewModel>.Instance, wealthRepo);
            var wealth = new WealthViewModel(messenger, auth, portfolioService, wealthRepo, quoteService, apiStore, NullLogger<WealthViewModel>.Instance);
            var chart = new ChartViewModel(messenger, repo, NullLogger<ChartViewModel>.Instance);
            var models = new ModelStore(new MLContext(seed: 42), wrapped, NullLogger<ModelStore>.Instance);
            var errors = new ErrorHandler(TestServices.CreateNetwork(), NullLogger<ErrorHandler>.Instance);
            var dataSources = new DataSourcesViewModel(messenger, null, null, null, errors, wrapped, NullLogger<DataSourcesViewModel>.Instance);
            var predictor = new FakeDirectionPredictor();
            var assistant = new AssistantViewModel(
                TestServices.Parser, stockList, chart, predictor, repo, models, NullLogger<AssistantViewModel>.Instance,
                portfolio, wealth, dataSources, auth, wealthRepo);

            var main = new MainWindowViewModel(
                auth, new ProfileViewModel(auth, new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance), settings, wrapped, NullLogger<ProfileViewModel>.Instance, portfolioService),
                portfolio, wealth, stockList, chart,
                new PredictionPanelViewModel(messenger, predictor, repo, models, NullLogger<PredictionPanelViewModel>.Instance),
                new NewsSentimentViewModel(repo, new FakeSentimentService(), messenger, NullLogger<NewsSentimentViewModel>.Instance),
                dataSources, assistant, new AlertMonitor(wrapped, predictor, NullLogger<AlertMonitor>.Instance),
                models, errors, repo, messenger, wrapped, NullLogger<MainWindowViewModel>.Instance);

            var window = new MainWindow { DataContext = main };
            window.Show();
            await main.InitializeAsync();
            await wealth.RefreshAsync(Ct);
            await portfolio.RefreshAsync(Ct);

            // 1. Hisse & Altın alımı asistan üzerinden
            var buyThyao = await AskAsync(main, "10 adet THYAO al");
            Assert.Contains("THYAO için 10 adet alım", buyThyao);
            Assert.Contains(portfolio.Positions, p => p.Symbol == "THYAO" && p.Quantity == 10m);

            var buyGold = await AskAsync(main, "5 gr altın al");
            Assert.Contains("XAU_GR için 5 alım", buyGold);
            Assert.Contains(portfolio.Positions, p => p.Symbol == "XAU_GR" && p.Quantity == 5m);
            Assert.Contains(wealth.Holdings, h => h.Symbol == "XAU_GR" && h.QuantityText == "5");

            // 2. Portföy özeti ve canlı fiyatlar
            var summary = await AskAsync(main, "portföy özetim");
            Assert.Contains("Toplam Portföy:", summary);
            Assert.Contains("THYAO", summary);
            Assert.Contains("XAU_GR", summary);

            var goldPrice = await AskAsync(main, "gram altın kaç TL?");
            Assert.Contains("6.055,00 TL", goldPrice);

            // 3. Altın satışı asistan üzerinden -> nakit korunmalı
            var sellGold = await AskAsync(main, "2 gr altın sat");
            Assert.Contains("XAU_GR için 2 satım yapıldı", sellGold);
            Assert.Equal(3m, portfolio.Positions.First(p => p.Symbol == "XAU_GR").Quantity);
            Assert.Equal("12.110,00 TL", portfolio.CashBalanceText);

            // 4. Mevduat & BES hesaplayıcılar
            var depReply = await AskAsync(main, "100000 TL %45 32 gün mevduat hesapla");
            Assert.Contains("Net Faiz:", depReply);
            var besReply = await AskAsync(main, "50000 TL BES hesapla");
            Assert.Contains("15.000,00 TL", besReply);

            // 5. Gezinme, kategori açma, duygu ekseni ve para birimi
            await AskAsync(main, "duygu eksenini kapat");
            Assert.False(chart.ShowSentimentAxis);
            await AskAsync(main, "duygu eksenini aç");
            Assert.True(chart.ShowSentimentAxis);

            await AskAsync(main, "altınları aç");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(5, main.SelectedPageIndex);
            Assert.Equal(AssetClass.Gold, wealth.SelectedFilterAssetClass);

            var usdReply = await AskAsync(main, "para birimini USD yap");
            Assert.Equal("USD", wealth.SelectedBaseCurrency);
            Assert.Contains("USD", usdReply);

            // 6. Haber özeti & API rehberi & SPK yatırım tavsiyesi reddi
            var newsReply = await AskAsync(main, "THYAO haberleri");
            Assert.Contains("THYAO son haberleri", newsReply);

            var apiReply = await AskAsync(main, "api keylerin görevi ne?");
            Assert.Contains("TCMB XML", apiReply);
            Assert.Contains("AES-256-GCM", apiReply);

            var adviceReply = await AskAsync(main, "altın alayım mı?");
            Assert.StartsWith("Yatırım tavsiyesi veremem.", adviceReply);

            // 7. İki adımlı güvenli sıfırlama
            var resetPrompt = await AskAsync(main, "portföyü sıfırla");
            Assert.Contains("sıfırlamayı onayla", resetPrompt);
            var resetDone = await AskAsync(main, "sıfırlamayı onayla");
            Assert.Contains("0,00 TL'ye sıfırlandı", resetDone);
            Assert.Empty(portfolio.Positions);

            // Görsel doğrulama için asistan panelini açıp ekran görüntüsü al
            await AskAsync(main, "potansiyelin ne?");
            assistant.IsOpen = true;
            Dispatcher.UIThread.RunJobs();
            var frame = window.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var path = Path.Combine(AppContext.BaseDirectory, "assistant-expanded.png");
            frame.Save(path, new PngBitmapEncoderOptions());
            Assert.True(File.Exists(path));

            // 8. Endeks doğrudan alım komutu reddedilmeli ve listeye eklenmemeli
            var indexBuyReply = await AskAsync(main, "10 XU100 al");
            Assert.Contains("endeksidir", indexBuyReply, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("XU100", portfolio.TradableSymbols);

            // 9. Fiyatı bilinmeyen varlık alımında bir önceki seçili hissenin fiyatı sızmamalı
            portfolio.SelectedSymbol = "THYAO";
            var unknownPriceReply = await AskAsync(main, "5 XAU_TAM al");
            Assert.Contains("güncel fiyat bulunamadı", unknownPriceReply, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(portfolio.Positions, p => p.Symbol == "XAU_TAM");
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
    public async Task EnUsKulturunde_FiyatCevabiTurkceBicimdeDonmeli()
    {
        var prevCulture = CultureInfo.CurrentCulture;
        var prevUiCulture = CultureInfo.CurrentUICulture;
        var tempDir = Path.Combine(Path.GetTempPath(), "borsa-asst-enus-" + Guid.NewGuid().ToString("N"));
        try
        {
            var enUs = CultureInfo.GetCultureInfo("en-US");
            CultureInfo.CurrentCulture = enUs;
            CultureInfo.CurrentUICulture = enUs;

            await using var conn = new SqliteConnection("Data Source=:memory:");
            await conn.OpenAsync(Ct);
            var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
            await using (var db = new BorsaDbContext(dbOptions))
            {
                await db.Database.MigrateAsync(Ct);
            }

            var opt = TestServices.CreateOptions();
            opt.UserDataDirectory = tempDir;
            var wrapped = Options.Create(opt);

            var wealthRepo = new SqliteWealthRepository(new SimpleFactory(dbOptions), wrapped);
            await wealthRepo.EnsureSeedCatalogAsync(Ct);
            await wealthRepo.UpsertFxRatesAsync([
                new FxRate { BaseCurrency = "USD", TargetCurrency = "TRY", Rate = 51.30m, RateDate = DateOnly.FromDateTime(DateTime.Today), Source = "TCMB XML" },
            ], Ct);
            await wealthRepo.UpsertAssetQuotesAsync([
                new AssetQuote { Symbol = "XAU_GR", AssetClass = AssetClass.Gold, Currency = "TRY", Price = 6_055.00m, PriceTry = 6_055.00m, ChangePercent = 0.5, Source = "Yahoo" },
            ], Ct);

            var repo = TestServices.CreateRepository();
            var messenger = new WeakReferenceMessenger();
            var settings = TestServices.CreateSettings();
            var stockList = new StockListViewModel(messenger, repo, settings, wrapped, NullLogger<StockListViewModel>.Instance);
            var chart = new ChartViewModel(messenger, repo, NullLogger<ChartViewModel>.Instance);
            var models = new ModelStore(new MLContext(seed: 42), wrapped, NullLogger<ModelStore>.Instance);
            var errors = new ErrorHandler(TestServices.CreateNetwork(), NullLogger<ErrorHandler>.Instance);
            var dataSources = new DataSourcesViewModel(messenger, null, null, null, errors, wrapped, NullLogger<DataSourcesViewModel>.Instance);
            var auth = new AuthViewModel(new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance), settings, NullLogger<AuthViewModel>.Instance)
            {
                IsAuthenticated = true,
                CurrentUserEmail = "test@borsa.local",
            };
            var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);
            var portfolio = new PortfolioViewModel(messenger, auth, portfolioService, stockList, wrapped, NullLogger<PortfolioViewModel>.Instance, wealthRepo);
            var predictor = new FakeDirectionPredictor();
            var assistant = new AssistantViewModel(
                TestServices.Parser, stockList, chart, predictor, repo, models, NullLogger<AssistantViewModel>.Instance,
                portfolio, null, dataSources, auth, wealthRepo);

            await assistant.AskAsync("gram altın kaç TL?", Ct);
            var reply = assistant.Messages[^1].Text;
            Assert.Contains("6.055,00 TL", reply);
            Assert.DoesNotContain("6,055.00 TL", reply);

            await assistant.AskAsync("USD kuru ne?", Ct);
            Assert.Contains("51,3000 TL", assistant.Messages[^1].Text);
        }
        finally
        {
            CultureInfo.CurrentCulture = prevCulture;
            CultureInfo.CurrentUICulture = prevUiCulture;
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private sealed class SimpleFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }

    private static async Task<MainWindowViewModel> CreateAsync(AppOptions? options = null)
    {
        var main = TestServices.CreateMainWindowViewModel(TestServices.CreateRepository(), options ?? TestServices.CreateOptions());
        await main.InitializeAsync();
        return main;
    }

    private static async Task<string> AskAsync(MainWindowViewModel main, string text)
    {
        await main.Assistant.AskAsync(text, Ct);
        return main.Assistant.Messages[^1].Text;
    }
}
