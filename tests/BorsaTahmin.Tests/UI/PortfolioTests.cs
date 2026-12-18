using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.App.Views;
using BorsaTahmin.Core.Options;
using CommunityToolkit.Mvvm.Messaging;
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
    public async Task LocalPortfolioService_AlimSatimOrtalamaMaliyetVeGerceklesenKarHesaplar()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalPortfolioService(Options.Create(CreateTempOptions()), NullLogger<LocalPortfolioService>.Instance);
        const string email = "yatirimci@borsa.com";

        var initial = service.GetPortfolio(email);
        Assert.Equal(100_000m, initial.CashBalance);
        Assert.Empty(initial.Positions);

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
        Assert.True(File.Exists(Path.Combine(_tempDir, "portfolios.json")));
    }

    [Fact]
    public async Task LocalPortfolioService_YetersizBakiyeVeYetersizAdetReddedilir_NakitVeSifirlamaCalisir()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalPortfolioService(Options.Create(CreateTempOptions()), NullLogger<LocalPortfolioService>.Instance);
        const string email = "limit@borsa.com";

        var tooExpensive = await service.BuyAsync(email, "ASELS", 1_000, 200m, ct);
        Assert.False(tooExpensive.Success);
        Assert.Contains("Yetersiz", tooExpensive.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var sellMissing = await service.SellAsync(email, "ASELS", 10, 100m, ct);
        Assert.False(sellMissing.Success);
        Assert.Contains("yeterli", sellMissing.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var deposit = await service.DepositCashAsync(email, 25_000m, ct);
        Assert.True(deposit.Success);
        Assert.Equal(125_000m, deposit.Snapshot!.CashBalance);
        Assert.Equal(125_000m, deposit.Snapshot.InitialCash);

        await service.BuyAsync(email, "GARAN", 10, 120m, ct);
        var reset = await service.ResetAsync(email, ct);
        Assert.True(reset.Success);
        Assert.Equal(100_000m, reset.Snapshot!.CashBalance);
        Assert.Equal(100_000m, reset.Snapshot.InitialCash);
        Assert.Empty(reset.Snapshot.Positions);
        Assert.Empty(reset.Snapshot.Transactions);
    }

    [Fact]
    public async Task PortfolioViewModel_AlimSatimVeHizliSat_Calisir()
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

        Assert.False(string.IsNullOrWhiteSpace(portfolio.UnitPriceText));
        Assert.True(PortfolioViewModel.TryParsePrice("290,50", out var trPrice) && trPrice == 290.50m);
        Assert.True(PortfolioViewModel.TryParsePrice("290.50", out var invPrice) && invPrice == 290.50m);

        portfolio.SelectedSymbol = "THYAO";
        portfolio.QuantityText = "20";
        portfolio.UnitPriceText = "250,00";
        await portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        Assert.False(portfolio.IsError);
        Assert.True(portfolio.HasPositions);
        Assert.True(portfolio.HasTransactions);
        Assert.Equal("95.000,00 TL", portfolio.CashBalanceText);

        // Açık pozisyondan "Sat" düğmesi satım modunu ve adedini otomatik doldurmalı
        var posItem = Assert.Single(portfolio.Positions);
        portfolio.PrepareSellPositionCommand.Execute(posItem);
        Assert.True(portfolio.IsSellMode);
        Assert.Equal("THYAO", portfolio.SelectedSymbol);
        Assert.Equal("20", portfolio.QuantityText);

        portfolio.QuantityText = "10";
        portfolio.UnitPriceText = "270,00";
        await portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        Assert.False(portfolio.IsError);
        Assert.Equal("97.700,00 TL", portfolio.CashBalanceText);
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

        viewModel.Portfolio.SelectedSymbol = "THYAO";
        viewModel.Portfolio.QuantityText = "50";
        viewModel.Portfolio.UnitPriceText = "280,00";
        await viewModel.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        viewModel.Portfolio.SelectedSymbol = "ASELS";
        viewModel.Portfolio.QuantityText = "80";
        viewModel.Portfolio.UnitPriceText = "135,00";
        await viewModel.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        viewModel.Portfolio.SelectSellModeCommand.Execute(null);
        viewModel.Portfolio.SelectedSymbol = "THYAO";
        viewModel.Portfolio.QuantityText = "15";
        viewModel.Portfolio.UnitPriceText = "295,00";
        await viewModel.Portfolio.ExecuteTradeCommand.ExecuteAsync(null);

        viewModel.OpenPortfolioCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(4, viewModel.SelectedPageIndex);
        Assert.Equal("Portföy", viewModel.PageTitle);
        Assert.Equal(2, viewModel.Portfolio.Positions.Count);
        Assert.Equal(3, viewModel.Portfolio.Transactions.Count);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "portfolio-page.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }
}
