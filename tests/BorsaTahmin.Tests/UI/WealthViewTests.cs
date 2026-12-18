using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.App.Views;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Persistence;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

public sealed class WealthViewTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "borsa-wealth-ui-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [AvaloniaFact]
    public async Task VarliklarimSayfasi_CokluVarlikVeBorcIleTemizCizilir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var (window, customMain, wealthVm, _) = await CreatePopulatedWindowAsync(conn, ct);
        customMain.SelectedPageIndex = 5;
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Varlıklarım", customMain.PageTitle);
        Assert.Equal(6, wealthVm.Holdings.Count);
        Assert.Single(wealthVm.Liabilities);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "wealth-page.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task VarliklarMenusu_HisseVeKategorilerArasiGecisVeFiltreCalisir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var (window, main, wealthVm, _) = await CreatePopulatedWindowAsync(conn, ct);

        Assert.True(main.IsStocksMenuExpanded);
        Assert.True(main.StockList.Stocks.Count > 0);

        await main.OpenWealthCategoryCommand.ExecuteAsync("Gold");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(5, main.SelectedPageIndex);
        Assert.True(main.IsCommoditiesMenuExpanded);
        Assert.Equal(AssetClass.Gold, wealthVm.SelectedFilterAssetClass);
        Assert.Equal(AssetClass.Gold, wealthVm.SelectedAssetClassOption.AssetClass);
        Assert.Single(wealthVm.Holdings);
        Assert.Equal("XAU_GR", wealthVm.Holdings[0].Symbol);
        Assert.True(main.CommoditiesMenuItems.First(i => i.Key == "Gold").IsActive);

        await main.OpenWealthCategoryCommand.ExecuteAsync("EquityTr");
        Dispatcher.UIThread.RunJobs();

        Assert.True(wealthVm.IsBistFilterActive);
        Assert.Single(wealthVm.Holdings);
        Assert.Equal("THYAO", wealthVm.Holdings[0].Symbol);
        Assert.True(main.IsBistWealthMenuActive);

        wealthVm.OpenBistOverviewCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, main.SelectedPageIndex);
        Assert.False(main.IsBistWealthMenuActive);

        await main.OpenWealthCategoryCommand.ExecuteAsync("Liabilities");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(2, wealthVm.ActiveTabIndex);

        await main.OpenWealthCategoryCommand.ExecuteAsync("Gold");
        main.IsStocksMenuExpanded = true;
        main.IsCommoditiesMenuExpanded = true;
        Dispatcher.UIThread.RunJobs();

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "wealth-menu.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task Varliklarim_DigerVarliklarKartIleAlinabilirVeKayitliKartPortfoyIlePaylasilir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var (window, main, wealthVm, portfolioService) = await CreatePopulatedWindowAsync(conn, ct);

        await main.OpenWealthCategoryCommand.ExecuteAsync("Gold");
        Dispatcher.UIThread.RunJobs();

        wealthVm.SelectedAsset = wealthVm.FilteredAssets.First(a => a.Symbol == "XAU_GR");
        Assert.True(wealthVm.RequiresCardPayment);
        Assert.Equal("Kart ile Varlık Al", wealthVm.SubmitTransactionButtonText);

        // Geçersiz kart ile alım reddedilir
        wealthVm.CardHolderName = "Eyup Test";
        wealthVm.CardNumber = "1234";
        wealthVm.CardExpiry = "08/29";
        wealthVm.CardCvv = "123";
        wealthVm.TxQuantityText = "5";
        await wealthVm.AddTransactionCommand.ExecuteAsync(null);
        Assert.True(wealthVm.IsError);
        Assert.Equal("20", wealthVm.Holdings.First(h => h.Symbol == "XAU_GR").QuantityText);

        // Geçerli yeni kart ile altın alımı ve kartın Portföy ile ortak kaydedilmesi
        wealthVm.CardNumber = "4532 1111 2222 3333";
        wealthVm.CardNickname = "Ana Banka";
        wealthVm.SaveCard = true;
        await wealthVm.AddTransactionCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(wealthVm.IsError);
        Assert.Equal("25", wealthVm.Holdings.First(h => h.Symbol == "XAU_GR").QuantityText);
        Assert.Single(wealthVm.SavedCards);
        Assert.Single(portfolioService.GetPortfolio("test@borsa.local").Cards);
        Assert.Contains("Visa •••• 3333", wealthVm.Transactions[0].Notes);

        // Kripto alımında kayıtlı kartın seçilip kullanılması
        await main.OpenWealthCategoryCommand.ExecuteAsync("Crypto");
        Dispatcher.UIThread.RunJobs();
        wealthVm.SelectedAsset = wealthVm.FilteredAssets.First(a => a.Symbol == "BTC");
        wealthVm.SelectUseSavedCardCommand.Execute(null);
        wealthVm.TxQuantityText = "0,02";
        await wealthVm.AddTransactionCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(wealthVm.IsError);
        Assert.Equal("0,07", wealthVm.Holdings.First(h => h.Symbol == "BTC").QuantityText);
        Assert.Contains("Visa •••• 3333", wealthVm.Transactions[0].Notes);

        // Satım türünde kart alanı kapanır ve kart girilmeden satım yapılır
        wealthVm.SelectedTxTypeOption = wealthVm.TransactionTypeOptions.First(t => t.TxType == WealthTransactionType.Sell);
        Assert.False(wealthVm.RequiresCardPayment);
        wealthVm.TxQuantityText = "0,01";
        await wealthVm.AddTransactionCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(wealthVm.IsError);
        Assert.Equal("0,06", wealthVm.Holdings.First(h => h.Symbol == "BTC").QuantityText);

        // Altın alım formu ve kart bölümüyle görsel kontrol
        wealthVm.SelectedTxTypeOption = wealthVm.TransactionTypeOptions.First(t => t.TxType == WealthTransactionType.Buy);
        await main.OpenWealthCategoryCommand.ExecuteAsync("Gold");
        Dispatcher.UIThread.RunJobs();

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "wealth-card-buy.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task PortfoyVeVarliklarim_TumVarliklariBirlesikGosterirVeSatisCalisir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var (window, main, wealthVm, _) = await CreatePopulatedWindowAsync(conn, ct);
        await main.Portfolio.RefreshAsync(ct);
        Dispatcher.UIThread.RunJobs();

        // Portföy ekranında yalnızca BIST değil Altın (XAU_GR), Kripto (BTC), ABD Hisse (AAPL), Mevduat ve BES de görünmeli
        Assert.Contains(main.Portfolio.Positions, p => p.Symbol == "XAU_GR");
        Assert.Contains(main.Portfolio.Positions, p => p.Symbol == "BTC");
        Assert.Contains(main.Portfolio.Positions, p => p.Symbol == "AAPL");
        Assert.Contains(main.Portfolio.Positions, p => p.Symbol == "THYAO");
        Assert.Equal(6, main.Portfolio.Positions.Count);

        // Portföy'den yeni kart ile ASELS hissesi alınca Varlıklarım ekranında da görünmeli
        main.Portfolio.OrderCardHolderName = "Eyüp Test";
        main.Portfolio.OrderCardNumber = "4532 1111 2222 4444";
        main.Portfolio.OrderCardExpiry = "09/29";
        main.Portfolio.OrderCardCvv = "123";
        main.Portfolio.SaveOrderCard = true;
        main.Portfolio.SelectedSymbol = "ASELS";
        main.Portfolio.QuantityText = "10";
        main.Portfolio.UnitPriceText = "140,00";
        await main.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);
        await wealthVm.RefreshAsync(ct);
        Dispatcher.UIThread.RunJobs();

        Assert.False(main.Portfolio.IsError);
        Assert.Contains(main.Portfolio.Positions, p => p.Symbol == "ASELS" && p.Quantity == 10m);
        Assert.Contains(wealthVm.Holdings, h => h.Symbol == "ASELS" && h.QuantityText == "10");

        // Portföy ekranında Altın (XAU_GR) pozisyonundan doğrudan "Sat" ile 5 gr satılabilmeli ve her iki ekranda güncellenmeli
        var goldPos = main.Portfolio.Positions.First(p => p.Symbol == "XAU_GR");
        main.Portfolio.PrepareSellPositionCommand.Execute(goldPos);
        main.Portfolio.QuantityText = "5";
        await main.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);
        await wealthVm.RefreshAsync(ct);
        Dispatcher.UIThread.RunJobs();

        Assert.False(main.Portfolio.IsError);
        Assert.Equal(15m, main.Portfolio.Positions.First(p => p.Symbol == "XAU_GR").Quantity);
        Assert.Equal("15", wealthVm.Holdings.First(h => h.Symbol == "XAU_GR").QuantityText);

        // Portföy ekranında kayıtlı kart ile 3 gr daha Altın alınabilmeli
        main.Portfolio.SelectBuyModeCommand.Execute(null);
        main.Portfolio.SelectUseSavedCardForOrderCommand.Execute(null);
        main.Portfolio.SelectedSymbol = "XAU_GR";
        main.Portfolio.QuantityText = "3";
        await main.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);
        await wealthVm.RefreshAsync(ct);
        Dispatcher.UIThread.RunJobs();

        Assert.False(main.Portfolio.IsError);
        Assert.Equal(18m, main.Portfolio.Positions.First(p => p.Symbol == "XAU_GR").Quantity);
        Assert.Equal("18", wealthVm.Holdings.First(h => h.Symbol == "XAU_GR").QuantityText);

        main.SelectedPageIndex = 4;
        Dispatcher.UIThread.RunJobs();

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "portfolio-unified.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task PortfoySatimModu_EldekiVarligiOtomatikSecerVeAltinS1Satilabilir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var db = new BorsaDbContext(dbOptions))
        {
            await db.Database.MigrateAsync(ct);
        }

        var opt = TestServices.CreateOptions();
        opt.UserDataDirectory = _tempDir;
        var wrapped = Options.Create(opt);

        var wealthRepo = new SqliteWealthRepository(new SimpleFactory(dbOptions), wrapped);
        var apiStore = new SecureApiConnectionStore(new SimpleFactory(dbOptions), wrapped);
        var quoteService = Substitute.For<IMultiAssetQuoteService>();

        await wealthRepo.EnsureSeedCatalogAsync(ct);
        var defaultPortfolio = await wealthRepo.EnsureDefaultPortfolioAsync("test@borsa.local", ct);
        var assets = (await wealthRepo.GetAssetsAsync(ct)).ToDictionary(a => a.Symbol, StringComparer.OrdinalIgnoreCase);

        await wealthRepo.UpsertAssetQuotesAsync([
            new AssetQuote { Symbol = "ALTIN.S1", AssetClass = AssetClass.Gold, Currency = "TRY", Price = 60.56m, PriceTry = 60.56m, ChangePercent = 0.0, Source = "Türetilen" },
            new AssetQuote { Symbol = "XAU_GR", AssetClass = AssetClass.Gold, Currency = "TRY", Price = 6_056.15m, PriceTry = 6_056.15m, ChangePercent = 0.0, Source = "Yahoo (GC=F)+TCMB" },
        ], ct);

        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = defaultPortfolio.Id,
            AssetId = assets["ALTIN.S1"].Id,
            TransactionType = WealthTransactionType.Buy,
            Quantity = 1m,
            UnitPrice = 60.56m,
            TransactionCurrency = "TRY",
            FxRateToTry = 1m,
            ExecutedAtUtc = DateTime.UtcNow,
            Notes = "Kart: Banka Kartı •••• 4567",
        }, ct);

        var baseMain = TestServices.CreateMainWindowViewModel(TestServices.CreateRepository(), opt, isAuthenticated: true);
        baseMain.Auth.CurrentUserEmail = "test@borsa.local";
        var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);
        var messenger = new WeakReferenceMessenger();
        var portfolioVm = new PortfolioViewModel(messenger, baseMain.Auth, portfolioService, baseMain.StockList, wrapped, NullLogger<PortfolioViewModel>.Instance, wealthRepo);
        var wealthVm = new WealthViewModel(messenger, baseMain.Auth, portfolioService, wealthRepo, quoteService, apiStore, NullLogger<WealthViewModel>.Instance);

        await wealthVm.RefreshAsync(ct);
        await portfolioVm.RefreshAsync(ct);

        // 1. Varlıklarım Gold sınıfında önce Gram Altın (XAU_GR) gelmeli
        wealthVm.SelectedAssetClassOption = wealthVm.AssetClassOptions.First(c => c.AssetClass == AssetClass.Gold);
        Assert.Equal("XAU_GR", wealthVm.FilteredAssets[0].Symbol);

        // 2. Portföy'de TradableAssets başında elde tutulan ALTIN.S1 "(Eldeki: 1)" ile listelenmeli
        Assert.Equal("ALTIN.S1", portfolioVm.TradableAssets[0].Symbol);
        Assert.Contains("(Eldeki: 1)", portfolioVm.TradableAssets[0].DisplayLabel);

        // 3. Elde olmayan THYAO seçiliyken Satım moduna geçince eldeki ALTIN.S1 otomatik seçilmeli
        portfolioVm.SelectedSymbol = "THYAO";
        portfolioVm.SelectSellModeCommand.Execute(null);
        Assert.Equal("ALTIN.S1", portfolioVm.SelectedSymbol);
        Assert.Equal("ALTIN.S1", portfolioVm.SelectedTradableAsset?.Symbol);
        Assert.Equal("1", portfolioVm.QuantityText);
        Assert.Equal("60,56", portfolioVm.UnitPriceText);

        // 4. Kullanıcı bilerek elde olmayan XAU_GR satmaya çalışırsa eldeki varlığı hatırlatan mesaj görmeli
        portfolioVm.SelectedSymbol = "XAU_GR";
        portfolioVm.QuantityText = "1";
        await portfolioVm.ExecuteTradeCommand.ExecuteAsync(null);
        Assert.True(portfolioVm.IsError);
        Assert.Contains("ALTIN.S1 (1)", portfolioVm.FeedbackMessage);

        // 5. ALTIN.S1 pozisyonundan Sat diyerek sorunsuz satılabilmeli ve satış geliri nakde geçmeli
        portfolioVm.PrepareSellPositionCommand.Execute(portfolioVm.Positions.First(p => p.Symbol == "ALTIN.S1"));
        await portfolioVm.ExecuteTradeCommand.ExecuteAsync(null);
        Assert.False(portfolioVm.IsError);
        Assert.Empty(portfolioVm.Positions);
        Assert.Equal("60,56 TL", portfolioVm.CashBalanceText);
        Assert.Equal("60,56 TL", portfolioVm.TotalValueText);
        Assert.Equal("0,00 TL", portfolioVm.HoldingsValueText);
    }

    [AvaloniaFact]
    public async Task PortfoyAlimSatim_SatisGeliriVeGerceklesenKarZararDogruHesaplanirVeSifirlaTemizler()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var db = new BorsaDbContext(dbOptions))
        {
            await db.Database.MigrateAsync(ct);
        }

        var opt = TestServices.CreateOptions();
        opt.UserDataDirectory = _tempDir;
        var wrapped = Options.Create(opt);

        var wealthRepo = new SqliteWealthRepository(new SimpleFactory(dbOptions), wrapped);
        var apiStore = new SecureApiConnectionStore(new SimpleFactory(dbOptions), wrapped);
        var quoteService = Substitute.For<IMultiAssetQuoteService>();

        await wealthRepo.EnsureSeedCatalogAsync(ct);
        await wealthRepo.UpsertFxRatesAsync([
            new FxRate { BaseCurrency = "USD", TargetCurrency = "TRY", Rate = 51.3053m, RateDate = DateOnly.FromDateTime(DateTime.Today), Source = "TCMB XML" },
        ], ct);
        await wealthRepo.UpsertAssetQuotesAsync([
            new AssetQuote { Symbol = "AAPL", AssetClass = AssetClass.EquityUs, Currency = "USD", Price = 328.73m, PriceTry = 16_865.59m, ChangePercent = 0.0, Source = "Yahoo Finance" },
            new AssetQuote { Symbol = "XAU_GR", AssetClass = AssetClass.Gold, Currency = "TRY", Price = 6_055.00m, PriceTry = 6_055.00m, ChangePercent = 0.0, Source = "Yahoo (GC=F)+TCMB" },
        ], ct);

        var baseMain = TestServices.CreateMainWindowViewModel(TestServices.CreateRepository(), opt, isAuthenticated: true);
        baseMain.Auth.CurrentUserEmail = "test@borsa.local";
        var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);
        var messenger = new WeakReferenceMessenger();
        var portfolioVm = new PortfolioViewModel(messenger, baseMain.Auth, portfolioService, baseMain.StockList, wrapped, NullLogger<PortfolioViewModel>.Instance, wealthRepo);
        var wealthVm = new WealthViewModel(messenger, baseMain.Auth, portfolioService, wealthRepo, quoteService, apiStore, NullLogger<WealthViewModel>.Instance);

        await wealthVm.RefreshAsync(ct);
        await portfolioVm.RefreshAsync(ct);

        // 1. Kart ile 10 AAPL al (gösterilen kur*fiyat üzerinden: 328,73 USD * 51,3053 = 16.865,59 TL/adet)
        portfolioVm.OrderCardHolderName = "Eyüp Sansar";
        portfolioVm.OrderCardNumber = "4532 1111 2222 4444";
        portfolioVm.OrderCardExpiry = "09/29";
        portfolioVm.OrderCardCvv = "123";
        portfolioVm.SaveOrderCard = true;
        portfolioVm.SelectedSymbol = "AAPL";
        portfolioVm.QuantityText = "10";
        await portfolioVm.ExecuteTradeCommand.ExecuteAsync(null);
        await wealthVm.RefreshAsync(ct);

        Assert.False(portfolioVm.IsError);
        Assert.Equal("0,00 TL", portfolioVm.CashBalanceText);
        Assert.Equal(portfolioVm.HoldingsValueText, portfolioVm.TotalValueText);
        Assert.Equal(portfolioVm.TotalValueText, wealthVm.TotalAssetsText);

        // 2. Tüm 10 AAPL pozisyonunu aynı TRY fiyatından sat -> nakit korunmalı, 1 kuruş yuvarlama farkı olmamalı
        portfolioVm.PrepareSellPositionCommand.Execute(portfolioVm.Positions.First(p => p.Symbol == "AAPL"));
        await portfolioVm.ExecuteTradeCommand.ExecuteAsync(null);
        await wealthVm.RefreshAsync(ct);

        Assert.False(portfolioVm.IsError);
        Assert.Empty(portfolioVm.Positions);
        Assert.Equal("0,00 TL", portfolioVm.HoldingsValueText);
        Assert.Equal("168.655,91 TL", portfolioVm.CashBalanceText);
        Assert.Equal("168.655,91 TL", portfolioVm.TotalValueText);
        Assert.Equal("0,00 TL (%0,00)", portfolioVm.TotalPnlText);
        Assert.Equal(portfolioVm.TotalValueText, wealthVm.TotalAssetsText);
        Assert.Equal("0,00 TL (%0,00)", wealthVm.TotalPnlText);

        // Önce sıfırla ki altın kâr/zarar testi temiz rakamlarla yapılsın
        await portfolioVm.ConfirmResetCommand.ExecuteAsync(null);
        await wealthVm.RefreshAsync(ct);
        Assert.Equal("0,00 TL", portfolioVm.TotalValueText);
        Assert.Equal("0,00 TL", portfolioVm.CashBalanceText);
        Assert.Equal("0,00 TL", portfolioVm.HoldingsValueText);
        Assert.Empty(portfolioVm.Positions);
        Assert.Empty(portfolioVm.Transactions);
        Assert.Single(portfolioVm.SavedCards);

        // 3. 20 gr Altın @ 5.500 TL al (110.000 TL), sonra 5 gr @ 6.055 TL sat (+2.775 TL gerçekleşen kâr)
        portfolioVm.SelectBuyModeCommand.Execute(null);
        portfolioVm.SelectUseSavedCardForOrderCommand.Execute(null);
        portfolioVm.SelectedSymbol = "XAU_GR";
        portfolioVm.QuantityText = "20";
        portfolioVm.UnitPriceText = "5500,00";
        await portfolioVm.ExecuteTradeCommand.ExecuteAsync(null);

        portfolioVm.PrepareSellPositionCommand.Execute(portfolioVm.Positions.First(p => p.Symbol == "XAU_GR"));
        portfolioVm.QuantityText = "5";
        await portfolioVm.ExecuteTradeCommand.ExecuteAsync(null);
        await wealthVm.RefreshAsync(ct);

        Assert.False(portfolioVm.IsError);
        // Kalan 15 gr @ 6.055 = 90.825 TL varlık + 30.275 TL satış nakdi = 121.100 TL portföy
        Assert.Equal("30.275,00 TL", portfolioVm.CashBalanceText);
        Assert.Equal("90.825,00 TL", portfolioVm.HoldingsValueText);
        Assert.Equal("121.100,00 TL", portfolioVm.TotalValueText);
        Assert.Equal(portfolioVm.TotalValueText, wealthVm.TotalAssetsText);
        Assert.Contains("+2.775,00 TL", portfolioVm.RealizedPnlText);
        Assert.Contains("+11.100,00 TL (+%10,09)", portfolioVm.TotalPnlText);
        Assert.Equal("+11.100,00 TL (+%10,09)", wealthVm.TotalPnlText);
        Assert.Equal("+2.775,00 TL", portfolioVm.Transactions[0].RealizedPnlText);
    }

    private async Task<(MainWindow Window, MainWindowViewModel Main, WealthViewModel Wealth, LocalPortfolioService PortfolioService)> CreatePopulatedWindowAsync(
        SqliteConnection conn,
        CancellationToken ct)
    {
        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var db = new BorsaDbContext(dbOptions))
        {
            await db.Database.MigrateAsync(ct);
        }

        var opt = TestServices.CreateOptions();
        opt.UserDataDirectory = _tempDir;
        var wrapped = Options.Create(opt);

        var wealthRepo = new SqliteWealthRepository(new SimpleFactory(dbOptions), wrapped);
        var apiStore = new SecureApiConnectionStore(new SimpleFactory(dbOptions), wrapped);
        var quoteService = Substitute.For<IMultiAssetQuoteService>();

        await wealthRepo.EnsureSeedCatalogAsync(ct);
        var portfolio = await wealthRepo.EnsureDefaultPortfolioAsync("test@borsa.local", ct);
        var assets = (await wealthRepo.GetAssetsAsync(ct)).ToDictionary(a => a.Symbol, StringComparer.OrdinalIgnoreCase);

        await wealthRepo.UpsertFxRatesAsync([
            new FxRate { BaseCurrency = "USD", TargetCurrency = "TRY", Rate = 51.30m, RateDate = DateOnly.FromDateTime(DateTime.Today), Source = "TCMB XML" },
            new FxRate { BaseCurrency = "EUR", TargetCurrency = "TRY", Rate = 54.20m, RateDate = DateOnly.FromDateTime(DateTime.Today), Source = "TCMB XML" },
            new FxRate { BaseCurrency = "GBP", TargetCurrency = "TRY", Rate = 65.10m, RateDate = DateOnly.FromDateTime(DateTime.Today), Source = "TCMB XML" },
        ], ct);

        await wealthRepo.UpsertAssetQuotesAsync([
            new AssetQuote { Symbol = "THYAO", AssetClass = AssetClass.EquityTr, Currency = "TRY", Price = 332.00m, PriceTry = 332.00m, ChangePercent = 1.2, Source = "BIST / Yahoo" },
            new AssetQuote { Symbol = "AAPL", AssetClass = AssetClass.EquityUs, Currency = "USD", Price = 328.73m, PriceTry = 328.73m * 51.30m, ChangePercent = 0.8, Source = "Yahoo Finance" },
            new AssetQuote { Symbol = "XAU_GR", AssetClass = AssetClass.Gold, Currency = "TRY", Price = 6_055.00m, PriceTry = 6_055.00m, ChangePercent = 0.5, Source = "Yahoo (GC=F)+TCMB" },
            new AssetQuote { Symbol = "BTC", AssetClass = AssetClass.Crypto, Currency = "TRY", Price = 2_287_344.00m, PriceTry = 2_287_344.00m, ChangePercent = -0.3, Source = "BtcTurk" },
        ], ct);

        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = portfolio.Id, AssetId = assets["THYAO"].Id, TransactionType = WealthTransactionType.Buy,
            Quantity = 100m, UnitPrice = 290m, TransactionCurrency = "TRY", FxRateToTry = 1m, ExecutedAtUtc = DateTime.UtcNow.AddDays(-10)
        }, ct);
        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = portfolio.Id, AssetId = assets["AAPL"].Id, TransactionType = WealthTransactionType.Buy,
            Quantity = 5m, UnitPrice = 280m, TransactionCurrency = "USD", FxRateToTry = 45m, ExecutedAtUtc = DateTime.UtcNow.AddDays(-20)
        }, ct);
        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = portfolio.Id, AssetId = assets["XAU_GR"].Id, TransactionType = WealthTransactionType.Buy,
            Quantity = 20m, UnitPrice = 5_500m, TransactionCurrency = "TRY", FxRateToTry = 1m, ExecutedAtUtc = DateTime.UtcNow.AddDays(-15)
        }, ct);
        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = portfolio.Id, AssetId = assets["BTC"].Id, TransactionType = WealthTransactionType.Buy,
            Quantity = 0.05m, UnitPrice = 2_100_000m, TransactionCurrency = "TRY", FxRateToTry = 1m, ExecutedAtUtc = DateTime.UtcNow.AddDays(-5)
        }, ct);
        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = portfolio.Id, AssetId = assets["MEVDUAT_TL"].Id, TransactionType = WealthTransactionType.Deposit,
            Quantity = 1m, UnitPrice = 100_000m, TransactionCurrency = "TRY", FxRateToTry = 1m,
            AnnualInterestRate = 45m, MaturityDays = 32, WithholdingTaxRate = 10m, ExecutedAtUtc = DateTime.UtcNow.AddDays(-2)
        }, ct);
        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = portfolio.Id, AssetId = assets["BES_STANDART"].Id, TransactionType = WealthTransactionType.Deposit,
            Quantity = 1m, UnitPrice = 40_000m, TransactionCurrency = "TRY", FxRateToTry = 1m,
            StateContributionRate = 30m, ExecutedAtUtc = DateTime.UtcNow.AddDays(-3)
        }, ct);

        await wealthRepo.AddLiabilityAsync(new WealthLiability
        {
            UserEmail = "test@borsa.local", PortfolioId = portfolio.Id, Title = "Konut Kredisi",
            Currency = "TRY", PrincipalAmount = 150_000m, InterestRate = 3.19m, RemainingInstallments = 24,
            MonthlyPayment = 8_500m, NextPaymentDate = DateOnly.FromDateTime(DateTime.Today.AddMonths(1))
        }, ct);

        var baseMain = TestServices.CreateMainWindowViewModel(TestServices.CreateRepository(), opt, isAuthenticated: true);
        baseMain.Auth.CurrentUserEmail = "test@borsa.local";
        var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);
        var messenger = new WeakReferenceMessenger();
        var portfolioVm = new PortfolioViewModel(messenger, baseMain.Auth, portfolioService, baseMain.StockList, wrapped, NullLogger<PortfolioViewModel>.Instance, wealthRepo);
        var wealthVm = new WealthViewModel(messenger, baseMain.Auth, portfolioService, wealthRepo, quoteService, apiStore, NullLogger<WealthViewModel>.Instance);

        var customMain = new MainWindowViewModel(
            baseMain.Auth, baseMain.Profile, portfolioVm, wealthVm,
            baseMain.StockList, baseMain.Chart, baseMain.Prediction, baseMain.News, baseMain.DataSources,
            baseMain.Assistant, baseMain.Alerts,
            new BorsaTahmin.ML.Infrastructure.ModelStore(new Microsoft.ML.MLContext(42), wrapped, NullLogger<BorsaTahmin.ML.Infrastructure.ModelStore>.Instance),
            baseMain.Errors, TestServices.CreateRepository(), messenger, wrapped, NullLogger<MainWindowViewModel>.Instance);

        var window = new MainWindow { DataContext = customMain };
        window.Show();
        await customMain.InitializeAsync();
        await wealthVm.RefreshAsync(ct);
        await portfolioVm.RefreshAsync(ct);
        return (window, customMain, wealthVm, portfolioService);
    }

    [AvaloniaFact]
    public async Task Varliklarim_YetersizSatisEngellenir_FiyatsizVarlikTemizlenir_VeHesapSilmeTemizler()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var (window, customMain, wealthVm, _) = await CreatePopulatedWindowAsync(conn, ct);

        // 1. Fiyatı bilinen varlıktan fiyatı olmayan özel varlığa geçince TxUnitPriceText sıfırlanmalı
        await customMain.OpenWealthCategoryCommand.ExecuteAsync("Gold");
        wealthVm.SelectedAsset = wealthVm.FilteredAssets.First(a => a.Symbol == "XAU_GR");
        Assert.False(string.IsNullOrWhiteSpace(wealthVm.TxUnitPriceText));

        wealthVm.CustomAssetSymbol = "CUSTOM_STARTUP";
        wealthVm.CustomAssetName = "Girişim Test";
        wealthVm.CustomAssetCurrency = "TRY";
        await customMain.OpenWealthCategoryCommand.ExecuteAsync("Crowdfunding");
        await wealthVm.AddCustomAssetCommand.ExecuteAsync(null);
        Assert.Equal(string.Empty, wealthVm.TxUnitPriceText);

        // 2. Elde olmayan miktardan fazla satım reddedilmeli
        wealthVm.SelectedTxTypeOption = wealthVm.TransactionTypeOptions.First(t => t.TxType == WealthTransactionType.Sell);
        wealthVm.TxQuantityText = "5";
        wealthVm.TxUnitPriceText = "100";
        await wealthVm.AddTransactionCommand.ExecuteAsync(null);
        Assert.True(wealthVm.IsError);
        Assert.Contains("yeterli", wealthVm.FeedbackMessage, StringComparison.OrdinalIgnoreCase);

        // 3. Hesap silinince kullanıcının Wealth kayıtları ve Read-Only borsa API anahtarı silinmeli, SystemProvider anahtarı kalmalı
        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var opt = TestServices.CreateOptions();
        opt.UserDataDirectory = _tempDir;
        var wrapped = Options.Create(opt);
        var authService = new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance);
        var settings = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);
        var authVm = new AuthViewModel(authService, settings, NullLogger<AuthViewModel>.Instance);
        await authService.RegisterAsync("test@borsa.local", "Sifre123!", ct);
        authVm.CurrentUserEmail = "test@borsa.local";
        authVm.IsAuthenticated = true;

        var wealthRepo = new SqliteWealthRepository(new SimpleFactory(dbOptions), wrapped);
        var apiStore = new SecureApiConnectionStore(new SimpleFactory(dbOptions), wrapped);
        var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);

        await apiStore.SaveConnectionAsync("test@borsa.local", "Binance", ApiConnectionScope.UserExchangeReadOnly, "USER_KEY_1234", "USER_SEC", true, ct);
        await apiStore.SaveConnectionAsync("test@borsa.local", "TCMB_EVDS_API_KEY", ApiConnectionScope.SystemProvider, "SYS_KEY_9999", null, true, ct);

        var profile = new ProfileViewModel(authVm, authService, settings, wrapped, NullLogger<ProfileViewModel>.Instance, portfolioService, wealthRepo, apiStore);
        profile.RequestDeleteAccountCommand.Execute(null);
        await profile.ConfirmDeleteAccountCommand.ExecuteAsync(ct);

        Assert.False(authService.UserExists("test@borsa.local"));
        Assert.Empty(await wealthRepo.GetPortfoliosAsync("test@borsa.local", ct));
        Assert.Empty(await wealthRepo.GetTransactionsAsync("test@borsa.local", ct: ct));
        Assert.Empty(await wealthRepo.GetLiabilitiesAsync("test@borsa.local", ct));
        var remainingConnections = await apiStore.GetConnectionsAsync("test@borsa.local", ct);
        var sysOnly = Assert.Single(remainingConnections);
        Assert.Equal(ApiConnectionScope.SystemProvider, sysOnly.Scope);

        window.Close();
    }

    [AvaloniaFact]
    public async Task CevrimdisiVeApiAnahtarsiz_BosDurumCokmedenGosterilir_VeFeaturesWealthKapatilabilir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var db = new BorsaDbContext(dbOptions))
        {
            await db.Database.MigrateAsync(ct);
        }

        // 1. İnternet yok + hiç API anahtarı yok -> çökmeden boş durum ve sıfır bağlantı göstermeli
        var optEnabled = TestServices.CreateOptions();
        optEnabled.UserDataDirectory = _tempDir;
        var wrappedEnabled = Options.Create(optEnabled);
        var repo = TestServices.CreateRepository();
        var messenger = new WeakReferenceMessenger();
        var settings = TestServices.CreateSettings();
        var authService = new LocalAuthService(wrappedEnabled, NullLogger<LocalAuthService>.Instance);
        await authService.RegisterAsync("demo@borsa.local", "Sifre123!", ct);
        var auth = new AuthViewModel(authService, settings, NullLogger<AuthViewModel>.Instance)
        {
            CurrentUserEmail = "demo@borsa.local",
            IsAuthenticated = true,
        };
        var portfolioService = new LocalPortfolioService(wrappedEnabled, NullLogger<LocalPortfolioService>.Instance);
        var wealthRepo = new SqliteWealthRepository(new SimpleFactory(dbOptions), wrappedEnabled);
        var apiStore = new SecureApiConnectionStore(new SimpleFactory(dbOptions), wrappedEnabled);
        var quoteService = Substitute.For<IMultiAssetQuoteService>();
        quoteService.SyncQuotesAndFxAsync(Arg.Any<CancellationToken>())
            .Returns(Task.FromException<MultiAssetSyncReport>(new HttpRequestException("Çevrimdışı")));

        var wealthVm = new WealthViewModel(messenger, auth, portfolioService, wealthRepo, quoteService, apiStore, NullLogger<WealthViewModel>.Instance);
        await wealthVm.RefreshAsync(ct);
        Assert.Empty(wealthVm.Holdings);
        Assert.Empty(wealthVm.ApiConnections);
        Assert.Empty(wealthVm.LiveTickers);

        await wealthVm.SyncLiveQuotesCommand.ExecuteAsync(null);
        Assert.True(wealthVm.IsError);
        Assert.False(string.IsNullOrWhiteSpace(wealthVm.FeedbackMessage));

        var wealthWindow = new Avalonia.Controls.Window
        {
            Width = 1280,
            Height = 820,
            Content = new WealthView { DataContext = wealthVm },
        };
        wealthWindow.Show();
        for (var tabIndex = 0; tabIndex <= 3; tabIndex++)
        {
            wealthVm.ActiveTabIndex = tabIndex;
            Dispatcher.UIThread.RunJobs();
        }
        wealthWindow.Close();

        // 2. Features:Wealth = false iken Varlıklarım menüsü gizlenmeli ve sayfa açılmamalı
        var optDisabled = TestServices.CreateOptions();
        optDisabled.UserDataDirectory = _tempDir;
        optDisabled.Features.Wealth = false;
        var disabledMain = TestServices.CreateMainWindowViewModel(repo, optDisabled);
        var window = new MainWindow { DataContext = disabledMain };
        window.Show();
        await disabledMain.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.False(disabledMain.IsWealthEnabled);
        disabledMain.OpenWealthCommand.Execute(null);
        await disabledMain.OpenWealthCategoryCommand.ExecuteAsync("Crypto");
        Assert.Equal(0, disabledMain.SelectedPageIndex);

        disabledMain.SelectedPageIndex = 5;
        Assert.Equal(0, disabledMain.SelectedPageIndex);

        await disabledMain.Assistant.AskAsync("varlıklarımı aç", ct);
        Assert.Contains("kapalı", disabledMain.Assistant.Messages[^1].Text, StringComparison.OrdinalIgnoreCase);

        window.Close();
    }

    private sealed class SimpleFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }
}
