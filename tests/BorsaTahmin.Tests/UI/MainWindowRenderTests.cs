using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.Views;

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
}
