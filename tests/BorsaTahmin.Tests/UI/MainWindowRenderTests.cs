using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.App.Views;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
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

    [AvaloniaFact]
    public async Task ModelKarsilastirmaVeVeriKaynaklari_SutunlarCakismadanCizilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(TestServices.CreateRepository(), TestServices.CreateOptions());
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();

        // Model Karşılaştırma verilerini doldur
        viewModel.Prediction.HasMetrics = true;
        viewModel.Prediction.TestPeriodText = "10.09.2026 – 17.12.2026 (1046 test satırı)";
        viewModel.Prediction.MajorityBaselineText = "%56,69";
        viewModel.Prediction.YesterdayBaselineText = "%48,47";
        viewModel.Prediction.ModelAAccuracyText = "%55,45";
        viewModel.Prediction.ModelAF1Text = "0,5011";
        viewModel.Prediction.ModelAAucText = "0,5535";
        viewModel.Prediction.ModelBAccuracyText = "%57,10";
        viewModel.Prediction.ModelBF1Text = "0,5240";
        viewModel.Prediction.ModelBAucText = "0,5810";
        viewModel.Prediction.SentimentGainAccuracyText = "+%1,65";
        viewModel.Prediction.SentimentGainF1Text = "+0,0229";
        viewModel.Prediction.SentimentGainAucText = "+0,0275";
        viewModel.Prediction.HasStockBreakdown = true;
        viewModel.Prediction.StockRows.Add(new HisseKarsilastirmaItemViewModel("THYAO", "69", "%56,52", "%59,42", "+%2,90", true));
        viewModel.Prediction.StockRows.Add(new HisseKarsilastirmaItemViewModel("ASELS", "69", "%50,72", "%52,17", "+%1,45", true));
        viewModel.Prediction.HistoryPoints =
        [
            new Prediction { Symbol = "THYAO", ForDate = new DateOnly(2026, 12, 16), ModelName = ModelNames.B, Direction = Direction.Yukselis, Probability = 0.72f, ActualDirection = Direction.Yukselis },
            new Prediction { Symbol = "THYAO", ForDate = new DateOnly(2026, 12, 17), ModelName = ModelNames.B, Direction = Direction.Dusus, Probability = 0.65f, ActualDirection = Direction.Dusus },
        ];
        viewModel.Prediction.HistorySummaryText = "THYAO · 2 tahmin · 2/2 isabet (%100,0)";

        viewModel.SelectedPageIndex = 1;
        Dispatcher.UIThread.RunJobs();
        var modelFrame = window.CaptureRenderedFrame();
        Assert.NotNull(modelFrame);
        var modelPath = Path.Combine(AppContext.BaseDirectory, "model-comparison-page.png");
        modelFrame.Save(modelPath, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(modelPath));

        // Veri Kaynakları satırlarını doldur
        viewModel.DataSources.Sources.Clear();
        viewModel.DataSources.Sources.Add(new DataSourceStatusItemViewModel(new DataSourceStatus { Source = "Yahoo Finance", LastSuccessAt = new DateTime(2026, 12, 18, 11, 55, 0), RecordCount = 80 }));
        viewModel.DataSources.Sources.Add(new DataSourceStatusItemViewModel(new DataSourceStatus { Source = "Finans RSS", LastSuccessAt = new DateTime(2026, 12, 18, 11, 56, 0), RecordCount = 90 }));
        viewModel.DataSources.Sources.Add(new DataSourceStatusItemViewModel(new DataSourceStatus { Source = "KAP", LastError = "KAP zaman aşımına uğradı (sunucu yanıt vermedi)." }));
        viewModel.DataSources.Sources.Add(new DataSourceStatusItemViewModel(new DataSourceStatus { Source = "GDELT", LastError = "GDELT zaman aşımına uğradı (sunucu yanıt vermedi)." }));

        viewModel.SelectedPageIndex = 2;
        Dispatcher.UIThread.RunJobs();
        var dsFrame = window.CaptureRenderedFrame();
        Assert.NotNull(dsFrame);
        var dsPath = Path.Combine(AppContext.BaseDirectory, "data-sources-page.png");
        dsFrame.Save(dsPath, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(dsPath));
    }
}
