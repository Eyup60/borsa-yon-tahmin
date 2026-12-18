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

namespace BorsaTahmin.Tests.UI;

public sealed class PortfolioTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "borsa-portfolio-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private AppOptions CreateTempOptions()
    {
        var opt = TestServices.CreateOptions();
        opt.UserDataDirectory = _tempDir;
        return opt;
    }

    [Fact]
    public async Task LocalPortfolioService_SifirNakitIleBaslar_KartlaYuklemeVeAlimSatimCalisir()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalPortfolioService(Options.Create(CreateTempOptions()), NullLogger<LocalPortfolioService>.Instance);
        const string email = "yatirimci@borsa.com";

        var initial = service.GetPortfolio(email);
        Assert.Equal(0m, initial.InitialCash);
        Assert.Equal(0m, initial.CashBalance);
        Assert.Empty(initial.Positions);
        Assert.Empty(initial.Cards);

        // Nakit 0 iken nakit ile alım reddedilmeli
        var buyWithoutCash = await service.BuyAsync(email, "THYAO", 10, 200m, ct);
        Assert.False(buyWithoutCash.Success);
        Assert.Contains("Yetersiz", buyWithoutCash.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Kart bilgisi girerek 100.000 TL bakiye yükle ve kartı kaydet
        var card = new PaymentCardInput("Eyüp Sansar", "4543 6012 3456 7890", "08/30", "123", "Maaş Kartım");
        var deposit = await service.DepositWithNewCardAsync(email, card, 100_000m, saveCard: true, ct);
        Assert.True(deposit.Success);
        Assert.Equal(100_000m, deposit.Snapshot!.CashBalance);
        Assert.Equal(100_000m, deposit.Snapshot.InitialCash);
        var savedCard = Assert.Single(deposit.Snapshot.Cards);
        Assert.Equal("Visa", savedCard.Brand);
        Assert.Equal("7890", savedCard.Last4);
        Assert.Equal("Maaş Kartım", savedCard.Nickname);

        // Diskteki JSON'da ham kart numarası veya CVV saklanmamalı
        var json = File.ReadAllText(Path.Combine(_tempDir, "portfolios.json"));
        Assert.DoesNotContain("4543601234567890", json);
        Assert.DoesNotContain("3456 7890", json);

        // İlk alım: 100 adet @ 200 TL = 20.000 TL
        var buy1 = await service.BuyAsync(email, "thyao", 100, 200m, ct);
        Assert.True(buy1.Success);
        Assert.Equal(80_000m, buy1.Snapshot!.CashBalance);

        // İkinci alım: 100 adet @ 300 TL = 30.000 TL -> ort. maliyet = 250 TL
        var buy2 = await service.BuyAsync(email, "THYAO", 100, 300m, ct);
        Assert.True(buy2.Success);
        Assert.Equal(50_000m, buy2.Snapshot!.CashBalance);
        var pos = Assert.Single(buy2.Snapshot.Positions);
        Assert.Equal(200, pos.Quantity);
        Assert.Equal(250m, pos.AverageCost);

        // Kısmi satım: 50 adet @ 280 TL = 14.000 TL -> gerçekleşen kâr = (280 - 250) * 50 = +1.500 TL
        var sell1 = await service.SellAsync(email, "THYAO", 50, 280m, ct);
        Assert.True(sell1.Success);
        Assert.Equal(64_000m, sell1.Snapshot!.CashBalance);
        Assert.Equal(150, Assert.Single(sell1.Snapshot.Positions).Quantity);
        Assert.Equal(1_500m, sell1.Snapshot.Transactions.First().RealizedPnl);

        // Kalanın tamamını sat: 150 adet -> pozisyon listeden çıkar
        var sellAll = await service.SellAsync(email, "THYAO", 150, 260m, ct);
        Assert.True(sellAll.Success);
        Assert.Empty(sellAll.Snapshot!.Positions);
    }

    [Fact]
    public async Task LocalPortfolioService_KartDogrulamaVeKayitliKartlaDogrudanAlimCalisir()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalPortfolioService(Options.Create(CreateTempOptions()), NullLogger<LocalPortfolioService>.Instance);
        const string email = "kart@borsa.com";

        // Geçersiz kart numarası reddedilmeli
        var badNum = await service.SaveCardAsync(email, new PaymentCardInput("Ali Veli", "1234", "08/30", "123"), ct);
        Assert.False(badNum.Success);

        // Süresi dolmuş kart reddedilmeli
        var expired = await service.SaveCardAsync(email, new PaymentCardInput("Ali Veli", "5213001122334455", "01/22", "123"), ct);
        Assert.False(expired.Success);

        // Geçersiz CVV reddedilmeli
        var badCvv = await service.SaveCardAsync(email, new PaymentCardInput("Ali Veli", "5213001122334455", "08/30", "ab"), ct);
        Assert.False(badCvv.Success);

        // Doğrudan yeni kart ile alım (bakiye 0 iken, kart kaydedilerek)
        var directBuy = await service.BuyWithNewCardAsync(
            email,
            new PaymentCardInput("Ali Veli", "5213 0011 2233 4455", "09/31", "456", "Akbank MC"),
            saveCard: true,
            "ASELS",
            10,
            100m,
            ct);
        Assert.True(directBuy.Success);
        Assert.Equal(0m, directBuy.Snapshot!.CashBalance);
        Assert.Equal(1_000m, directBuy.Snapshot.InitialCash);
        Assert.Equal("Mastercard •••• 4455", directBuy.Snapshot.Transactions[0].PaymentMethod);
        var saved = Assert.Single(directBuy.Snapshot.Cards);

        // Kayıtlı kart ile bakiye yükleme ve ikinci doğrudan alım
        var dep = await service.DepositWithSavedCardAsync(email, saved.Id, 2_500m, ct);
        Assert.True(dep.Success);
        Assert.Equal(2_500m, dep.Snapshot!.CashBalance);
        Assert.Equal(3_500m, dep.Snapshot.InitialCash);

        var buySaved = await service.BuyWithSavedCardAsync(email, saved.Id, "THYAO", 5, 300m, ct);
        Assert.True(buySaved.Success);
        Assert.Equal(2_500m, buySaved.Snapshot!.CashBalance);
        Assert.Equal(5_000m, buySaved.Snapshot.InitialCash);
        Assert.Equal(2, buySaved.Snapshot.Positions.Count);

        // Portföy sıfırlanınca nakit 0 TL olur ama kayıtlı kart korunur
        var reset = await service.ResetAsync(email, ct);
        Assert.True(reset.Success);
        Assert.Equal(0m, reset.Snapshot!.CashBalance);
        Assert.Equal(0m, reset.Snapshot.InitialCash);
        Assert.Empty(reset.Snapshot.Positions);
        Assert.Empty(reset.Snapshot.Transactions);
        Assert.Single(reset.Snapshot.Cards);

        // Kart silme çalışmalı
        var deleted = await service.DeleteCardAsync(email, saved.Id, ct);
        Assert.True(deleted.Success);
        Assert.Empty(deleted.Snapshot!.Cards);
    }

    [Fact]
    public async Task PortfolioViewModel_KartKaydetmeKartlaAlimVeHizliSat_Calisir()
    {
        var ct = TestContext.Current.CancellationToken;
        var wrapped = Options.Create(CreateTempOptions());
        var messenger = new WeakReferenceMessenger();
        var authService = new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance);
        var settings = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);
        var auth = new AuthViewModel(authService, settings, NullLogger<AuthViewModel>.Instance);
        var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);
        var stockList = new StockListViewModel(messenger, TestServices.CreateRepository(), settings, wrapped, NullLogger<StockListViewModel>.Instance);
        var portfolio = new PortfolioViewModel(messenger, auth, portfolioService, stockList, wrapped, NullLogger<PortfolioViewModel>.Instance);

        await stockList.LoadAsync(ct);

        auth.SelectRegisterModeCommand.Execute(null);
        auth.Email = "trader@borsa.com";
        auth.Password = "sifre123";
        auth.ConfirmPassword = "sifre123";
        await auth.SubmitCommand.ExecuteAsync(null);
        await TestServices.CompleteMandatoryQrSetupAsync(auth);

        // Başlangıçta nakit 0 TL
        Assert.Equal("0,00 TL", portfolio.CashBalanceText);
        Assert.False(portfolio.HasSavedCards);

        // Sağ panelden kart bilgisi girip kartı sisteme kaydet
        portfolio.CardHolderName = "Eyüp Sansar";
        portfolio.CardNumber = "4543 6012 3456 7890";
        portfolio.CardExpiry = "08/30";
        portfolio.CardCvv = "123";
        portfolio.CardNickname = "İş Bankası";
        await portfolio.SaveNewCardCommand.ExecuteAsync(null);

        Assert.False(portfolio.IsCardError);
        Assert.True(portfolio.HasSavedCards);
        Assert.Equal("0,00 TL", portfolio.CashBalanceText);

        // Kayıtlı kart ile THYAO al: 20 adet @ 250 TL = 5.000 TL (nakit hâlâ 0 TL)
        portfolio.SelectedSymbol = "THYAO";
        portfolio.QuantityText = "20";
        portfolio.UnitPriceText = "250,00";
        await portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        Assert.False(portfolio.IsError);
        Assert.True(portfolio.HasPositions);
        Assert.Equal("0,00 TL", portfolio.CashBalanceText);

        // Yeni kart bilgisiyle ASELS al ve bunu da kaydet: 10 adet @ 100 TL
        portfolio.SelectUseNewCardForOrderCommand.Execute(null);
        portfolio.OrderCardHolderName = "Eyüp Sansar";
        portfolio.OrderCardNumber = "5213 0011 2233 4455";
        portfolio.OrderCardExpiry = "09/31";
        portfolio.OrderCardCvv = "456";
        portfolio.OrderCardNickname = "Akbank MC";
        portfolio.SaveOrderCard = true;
        portfolio.SelectedSymbol = "ASELS";
        portfolio.QuantityText = "10";
        portfolio.UnitPriceText = "100,00";
        await portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        Assert.False(portfolio.IsError);
        Assert.Equal(2, portfolio.SavedCards.Count);
        Assert.Equal(2, portfolio.Positions.Count);

        // Açık pozisyondan "Sat" düğmesi satım modunu ve adedini otomatik doldurmalı
        var posItem = portfolio.Positions.First(p => p.Symbol == "THYAO");
        portfolio.PrepareSellPositionCommand.Execute(posItem);
        Assert.True(portfolio.IsSellMode);
        Assert.Equal("THYAO", portfolio.SelectedSymbol);
        Assert.Equal("20", portfolio.QuantityText);

        portfolio.QuantityText = "10";
        portfolio.UnitPriceText = "270,00";
        await portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        Assert.False(portfolio.IsError);
        Assert.Equal("2.700,00 TL", portfolio.CashBalanceText);
        Assert.Contains("+200,00 TL", portfolio.RealizedPnlText);
    }

    [AvaloniaFact]
    public async Task PortfoyEkrani_AlimSatimSonrasiCizilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), CreateTempOptions(), isAuthenticated: false);
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        viewModel.Auth.SelectRegisterModeCommand.Execute(null);
        viewModel.Auth.Email = "eyup.sansar@borsa.com";
        viewModel.Auth.Password = "sifre123";
        viewModel.Auth.ConfirmPassword = "sifre123";
        await viewModel.Auth.SubmitCommand.ExecuteAsync(null);
        await TestServices.CompleteMandatoryQrSetupAsync(viewModel.Auth);

        // Kart kaydet
        viewModel.Portfolio.CardHolderName = "Eyüp Sansar";
        viewModel.Portfolio.CardNumber = "4543 6012 3456 7890";
        viewModel.Portfolio.CardExpiry = "08/30";
        viewModel.Portfolio.CardCvv = "123";
        viewModel.Portfolio.CardNickname = "Maaş Kartım";
        await viewModel.Portfolio.SaveNewCardCommand.ExecuteAsync(null);

        // Kayıtlı kart ile THYAO al
        viewModel.Portfolio.SelectedSymbol = "THYAO";
        viewModel.Portfolio.QuantityText = "50";
        viewModel.Portfolio.UnitPriceText = "280,00";
        await viewModel.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        // Kayıtlı kart ile ASELS al
        viewModel.Portfolio.SelectedSymbol = "ASELS";
        viewModel.Portfolio.QuantityText = "80";
        viewModel.Portfolio.UnitPriceText = "135,00";
        await viewModel.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        // THYAO kısmi sat
        viewModel.Portfolio.SelectSellModeCommand.Execute(null);
        viewModel.Portfolio.SelectedSymbol = "THYAO";
        viewModel.Portfolio.QuantityText = "15";
        viewModel.Portfolio.UnitPriceText = "295,00";
        await viewModel.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        viewModel.OpenPortfolioCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(4, viewModel.SelectedPageIndex);
        Assert.Equal("Portföy", viewModel.PageTitle);
        Assert.True(viewModel.Portfolio.HasSavedCards);
        Assert.Equal(2, viewModel.Portfolio.Positions.Count);
        Assert.Equal(3, viewModel.Portfolio.Transactions.Count);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "portfolio-page.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }

    [Fact]
    public async Task PortfolioViewModel_FiyatsizVarliktaFiyatiSifirlarKesirliEklemeVeCokluCuzdanSatisiCalisir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var db = new BorsaDbContext(dbOptions))
        {
            await db.Database.MigrateAsync(ct);
        }

        var wrapped = Options.Create(CreateTempOptions());
        var messenger = new WeakReferenceMessenger();
        var authService = new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance);
        var settings = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);
        var auth = new AuthViewModel(authService, settings, NullLogger<AuthViewModel>.Instance);
        var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);
        var stockList = new StockListViewModel(messenger, TestServices.CreateRepository(), settings, wrapped, NullLogger<StockListViewModel>.Instance);
        await stockList.LoadAsync(ct);

        var wealthRepo = new SqliteWealthRepository(new SimpleFactory(dbOptions), wrapped);
        await wealthRepo.EnsureSeedCatalogAsync(ct);

        const string email = "coklu@borsa.com";
        auth.CurrentUserEmail = email;
        auth.IsAuthenticated = true;

        var p1 = await wealthRepo.CreatePortfolioAsync(email, "Cüzdan 1", WealthPortfolioType.Investment, ct: ct);
        var p2 = await wealthRepo.CreatePortfolioAsync(email, "Cüzdan 2", WealthPortfolioType.Investment, ct: ct);
        var goldAsset = (await wealthRepo.GetAssetsAsync(ct)).First(a => a.Symbol == "XAU_GR");

        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = p1.Id,
            AssetId = goldAsset.Id,
            TransactionType = WealthTransactionType.Buy,
            Quantity = 3m,
            UnitPrice = 5_000m,
            TransactionCurrency = "TRY",
            FxRateToTry = 1m,
            ExecutedAtUtc = DateTime.UtcNow.AddDays(-2),
        }, ct);
        await wealthRepo.AddTransactionAsync(new WealthTransaction
        {
            PortfolioId = p2.Id,
            AssetId = goldAsset.Id,
            TransactionType = WealthTransactionType.Buy,
            Quantity = 4m,
            UnitPrice = 5_200m,
            TransactionCurrency = "TRY",
            FxRateToTry = 1m,
            ExecutedAtUtc = DateTime.UtcNow.AddDays(-1),
        }, ct);

        var vm = new PortfolioViewModel(messenger, auth, portfolioService, stockList, wrapped, NullLogger<PortfolioViewModel>.Instance, wealthRepo);
        await vm.RefreshAsync(ct);

        // 1. Fiyatı bilinen THYAO'dan fiyatı olmayan XAU_GR'ye geçince önceki fiyat kalmamalı
        vm.SelectedSymbol = "THYAO";
        Assert.False(string.IsNullOrWhiteSpace(vm.UnitPriceText));
        vm.SelectedSymbol = "XAU_GR";
        Assert.Equal(string.Empty, vm.UnitPriceText);

        // 2. Kesirli miktar +10 ile sıfırlanmamalı
        vm.QuantityText = "0,5";
        vm.AddQuantityCommand.Execute("10");
        Assert.Equal("10,5", vm.QuantityText);

        // 3. İki cüzdandaki toplam 7 gr altının 5 gr'ı satılınca iki cüzdana bölünerek toplam 2 gr kalmalı
        vm.SelectSellModeCommand.Execute(null);
        vm.SelectedSymbol = "XAU_GR";
        vm.QuantityText = "5";
        vm.UnitPriceText = "5500";
        await vm.ExecuteTradeCommand.ExecuteAsync(null);

        Assert.False(vm.IsError);
        var goldPos = Assert.Single(vm.Positions, p => p.Symbol == "XAU_GR");
        Assert.Equal(2m, goldPos.Quantity);
    }

    private sealed class SimpleFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }
}
