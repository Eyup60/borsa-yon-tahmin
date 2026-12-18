using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.Views;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Configuration;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

public sealed class MainWindowRenderTests
{
    /// <summary>
    /// Ana pencereyi örnek verilerle ekransız çizer ve görüntüsünü test çıktı klasörüne mainwindow.png olarak kaydeder.
    /// Tasarımı gözle kontrol etmek için: tests/BorsaTahmin.Tests/bin/Debug/net10.0/mainwindow.png
    /// </summary>
    [AvaloniaFact]
    public async Task AnaPencere_OrnekVeriyleCizilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(TestServices.CreateRepository(), TestServices.CreateOptions());
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("THYAO", viewModel.StockList.SelectedStock?.Symbol);
        Assert.True(viewModel.Chart.HasData);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "mainwindow.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }

    /// <summary>Veri katmanı yokken uygulama boş repository ile açılır ve çökmez.</summary>
    [AvaloniaFact]
    public async Task AnaPencere_VeriYokkenDeAcilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(new EmptyMarketDataRepository(), TestServices.CreateOptions());
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.False(viewModel.Errors.HasMessage);
        Assert.False(viewModel.Chart.HasData);
        Assert.Equal(4, viewModel.StockList.Stocks.Count);
    }

    [AvaloniaFact]
    public async Task MainWindow_OnAltiHisseIleUstSeritTemizCizilir()
    {
        var configPath = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var options = new AppOptions
        {
            UserDataDirectory = Path.Combine(Path.GetTempPath(), "borsa-tests-16-" + Guid.NewGuid().ToString("N")),
        };
        new ConfigurationBuilder().AddJsonFile(configPath).Build().GetSection(AppOptions.SectionName).Bind(options);

        var allBars = options.Stocks
            .SelectMany((stock, index) => TestServices.SampleBars(stock.Symbol, stock.IsIndex ? 10_000m : 50m + index * 25m, index + 1))
            .ToList();
        var repo = Substitute.For<IMarketDataRepository>();
        repo.GetPricesAsync(Arg.Any<string>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<PriceBar>>(
                allBars.Where(b => b.Symbol == ci.ArgAt<string>(0) && b.Date >= ci.ArgAt<DateOnly>(1)).ToList()));
        var news = TestServices.SampleNews("THYAO");
        repo.GetRecentNewsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<NewsItem>>(
                news.Where(n => n.Symbol == ci.ArgAt<string>(0)).ToList()));

        var viewModel = TestServices.CreateMainWindowViewModel(repo, options);
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(16, viewModel.StockList.Stocks.Count);
        Assert.Equal("THYAO", viewModel.StockList.SelectedStock?.Symbol);
        Assert.True(viewModel.Chart.HasData);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "mainwindow-16stocks.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }
}
