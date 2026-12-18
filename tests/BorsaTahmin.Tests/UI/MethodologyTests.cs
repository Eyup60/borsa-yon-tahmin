using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.App.Views;
using BorsaTahmin.Core.Options;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Tests.UI;

public sealed class MethodologyTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "borsa-method-tests-" + Guid.NewGuid().ToString("N"));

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
    public async Task MethodologyViewModel_CanliDuyguVeTeknikDokumHesaplarVeFiltreler()
    {
        var ct = TestContext.Current.CancellationToken;
        var messenger = new WeakReferenceMessenger();
        var repo = TestServices.CreateRepository();
        var options = Options.Create(CreateTempOptions());

        var vm = new MethodologyViewModel(messenger, repo, options, NullLogger<MethodologyViewModel>.Instance);
        Assert.Equal(5, vm.AllSections.Count);
        Assert.Equal(5, vm.VisibleSections.Count);
        Assert.True(vm.ShowLivePanels);

        vm.SelectedSymbol = "THYAO";
        await vm.RefreshAsync(ct);

        Assert.True(vm.HasLiveHeadlines);
        Assert.Equal(2, vm.LiveSentimentHeadlines.Count);
        Assert.Equal("+0,35", vm.LiveDailyScoreText);
        Assert.Contains("S_d =", vm.LiveSentimentEquationText);
        Assert.Contains("Pozitif", vm.LiveSentimentHeadlines[0].LabelText);

        Assert.True(vm.HasLiveTechnicalMetrics);
        Assert.Contains(vm.LiveTechnicalMetrics, m => m.Name.Contains("RSI(14)", StringComparison.Ordinal));
        Assert.Contains(vm.LiveTechnicalMetrics, m => m.Name.Contains("SMA(5) / SMA(20)", StringComparison.Ordinal));
        Assert.Contains(vm.LiveTechnicalMetrics, m => m.Name.Contains("Volatilite", StringComparison.Ordinal));
        Assert.Contains(vm.LiveTechnicalMetrics, m => m.Name.Contains("Hacim Oranı", StringComparison.Ordinal));
        Assert.Contains(vm.LiveTechnicalMetrics, m => m.Name.Contains("SSA Trendi", StringComparison.Ordinal));
        Assert.Contains(vm.LiveTechnicalMetrics, m => m.Name.Contains("XU100 Getirisi", StringComparison.Ordinal));

        // Kategori filtreleri
        vm.SelectSentimentTabCommand.Execute(null);
        Assert.Single(vm.VisibleSections);
        Assert.Equal(1, vm.VisibleSections[0].SectionIndex);
        Assert.True(vm.ShowLiveSentimentPanel);
        Assert.False(vm.ShowLiveTechnicalPanel);
        Assert.Equal(2, vm.LiveSentimentColumnSpan);

        vm.SelectPortfolioTabCommand.Execute(null);
        Assert.Single(vm.VisibleSections);
        Assert.Equal(4, vm.VisibleSections[0].SectionIndex);
        Assert.False(vm.ShowLivePanels);

        vm.SelectAllTabCommand.Execute(null);
        Assert.Equal(5, vm.VisibleSections.Count);
        Assert.True(vm.ShowLiveSentimentPanel);
        Assert.True(vm.ShowLiveTechnicalPanel);
        Assert.Equal(1, vm.LiveSentimentColumnSpan);
    }

    [AvaloniaFact]
    public async Task HesaplamalarSayfasi_TemizCizilir()
    {
        var vm = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), CreateTempOptions(), isAuthenticated: true);
        var window = new MainWindow { DataContext = vm };

        window.Show();
        await vm.InitializeAsync();
        vm.SelectedPageIndex = 6;
        await vm.Methodology.RefreshAsync(TestContext.Current.CancellationToken);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Hesaplamalar & Formüller", vm.PageTitle);
        Assert.True(vm.Methodology.HasLiveHeadlines);
        Assert.True(vm.Methodology.HasLiveTechnicalMetrics);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "methodology-page.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));

        // Asistan üzerinden de "hesaplamaları aç" sayfası 6'yı açmalı
        vm.SelectedPageIndex = 0;
        await vm.Assistant.AskAsync("hesaplamaları aç", TestContext.Current.CancellationToken);
        Assert.Equal(6, vm.SelectedPageIndex);

        window.Close();
    }
}
