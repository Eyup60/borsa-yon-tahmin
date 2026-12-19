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
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

public sealed class ChartAndPredictionHistoryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ChartViewModel_DuyguSkorunuYuklerVeHoverMetnineEkler()
    {
        var repository = TestServices.CreateRepository();
        var bars = TestServices.SampleBars("THYAO", 300m, 1);
        var lastDay = bars[^1].Date;

        repository.GetDailySentimentsAsync("THYAO", Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DailySentiment>>(
            [
                new DailySentiment { Symbol = "THYAO", TradingDay = bars[^3].Date, Score = -0.30, NewsCount = 2 },
                new DailySentiment { Symbol = "THYAO", TradingDay = lastDay, Score = 0.45, NewsCount = 4 },
            ]));

        var vm = new ChartViewModel(new WeakReferenceMessenger(), repository, NullLogger<ChartViewModel>.Instance);
        await vm.LoadAsync("THYAO", Ct);

        Assert.True(vm.HasSentimentOverlay);
        Assert.Equal(2, vm.Sentiments.Count);

        var hovered = vm.UpdateHover(lastDay.ToDateTime(TimeOnly.MinValue));
        Assert.NotNull(hovered);
        Assert.Contains("Duygu +0,45 (4 haber)", vm.HoverText);
    }

    [Fact]
    public async Task PredictionPanelViewModel_TahminGecmisiniYuklerVeIsabetOraniniHesaplar()
    {
        var repository = Substitute.For<IMarketDataRepository>();
        var today = DateOnly.FromDateTime(DateTime.Today);
        var predictions = new List<Prediction>
        {
            new() { Symbol = "THYAO", ForDate = today.AddDays(-3), ModelName = ModelNames.B, Direction = Direction.Yukselis, Probability = 0.72f, ActualDirection = Direction.Yukselis },
            new() { Symbol = "THYAO", ForDate = today.AddDays(-2), ModelName = ModelNames.B, Direction = Direction.Dusus, Probability = 0.65f, ActualDirection = Direction.Yukselis },
            new() { Symbol = "THYAO", ForDate = today.AddDays(-1), ModelName = ModelNames.B, Direction = Direction.Yukselis, Probability = 0.80f, ActualDirection = Direction.Yukselis },
            new() { Symbol = "THYAO", ForDate = today, ModelName = ModelNames.B, Direction = Direction.Yukselis, Probability = 0.68f, ActualDirection = null },
        };

        repository.GetPredictionsAsync("THYAO", Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Prediction>>(predictions));

        var models = new ModelStore(new MLContext(seed: 42), Options.Create(TestServices.CreateOptions()), NullLogger<ModelStore>.Instance);
        var vm = new PredictionPanelViewModel(
            new WeakReferenceMessenger(),
            new FakeDirectionPredictor(),
            repository,
            models,
            NullLogger<PredictionPanelViewModel>.Instance);

        await vm.LoadPredictionHistoryAsync("THYAO", Ct);

        Assert.True(vm.HasPredictionHistory);
        Assert.Equal(4, vm.PredictionHistory.Count);
        Assert.True(vm.PredictionHistory[1].IsHit);
        Assert.True(vm.PredictionHistory[2].IsMiss);
        Assert.Equal("Bekliyor", vm.PredictionHistory[0].ResultText);
        Assert.Contains("2/3 isabet", vm.HistorySummaryText);
    }

    [AvaloniaFact]
    public async Task GrafikDuyguEkseniVeTahminGecmisi_Cizilir()
    {
        var repository = TestServices.CreateRepository();
        var bars = TestServices.SampleBars("THYAO", 300m, 1);

        var sentiments = bars
            .TakeLast(30)
            .Select((b, idx) => new DailySentiment
            {
                Symbol = "THYAO",
                TradingDay = b.Date,
                Score = Math.Round(Math.Sin(idx * 0.4) * 0.75, 2),
                NewsCount = (idx % 4) + 1
            })
            .ToList();
        repository.GetDailySentimentsAsync("THYAO", Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<DailySentiment>>(sentiments));

        var predictions = bars
            .TakeLast(10)
            .Select((b, idx) => new Prediction
            {
                Symbol = "THYAO",
                ForDate = b.Date,
                ModelName = ModelNames.B,
                Direction = idx % 3 == 0 ? Direction.Dusus : Direction.Yukselis,
                Probability = 0.55f + (idx % 4) * 0.08f,
                ActualDirection = idx == 9 ? null : (idx % 4 == 2 ? Direction.Dusus : Direction.Yukselis)
            })
            .ToList();
        repository.GetPredictionsAsync("THYAO", Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<IReadOnlyList<Prediction>>(predictions));

        var viewModel = TestServices.CreateMainWindowViewModel(repository, TestServices.CreateOptions());
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        await viewModel.Chart.LoadAsync("THYAO", Ct);
        await viewModel.Prediction.LoadPredictionHistoryAsync("THYAO", Ct);
        Dispatcher.UIThread.RunJobs();

        Assert.True(viewModel.Chart.HasSentimentOverlay);
        var chartFrame = window.CaptureRenderedFrame();
        Assert.NotNull(chartFrame);
        var chartPath = Path.Combine(AppContext.BaseDirectory, "chart-sentiment.png");
        chartFrame.Save(chartPath, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(chartPath));

        viewModel.SelectedPageIndex = 1;
        Dispatcher.UIThread.RunJobs();

        var historyFrame = window.CaptureRenderedFrame();
        Assert.NotNull(historyFrame);
        var historyPath = Path.Combine(AppContext.BaseDirectory, "prediction-history.png");
        historyFrame.Save(historyPath, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(historyPath));
    }

    [Fact]
    public async Task PredictionPanel_GuncelKayitliTahminVarsaMlTekrarCalistirmaz()
    {
        var tempModelsDir = Path.Combine(Path.GetTempPath(), "borsa-pred-cache-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempModelsDir);
        try
        {
            var modelFile = Path.Combine(tempModelsDir, ModelStore.DirectionModelB);
            File.WriteAllText(modelFile, "stub");
            File.SetLastWriteTimeUtc(modelFile, DateTime.UtcNow.AddMinutes(-10));

            var bars = TestServices.SampleBars("THYAO", 300m, 1);
            var targetDay = BistIslemTakvimi.ErtesiIslemGunu(bars[^1].Date);

            var repository = Substitute.For<IMarketDataRepository>();
            repository.GetPricesAsync("THYAO", Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IReadOnlyList<PriceBar>>(bars));
            repository.GetPredictionsAsync("THYAO", Arg.Any<int>(), Arg.Any<CancellationToken>())
                .Returns(Task.FromResult<IReadOnlyList<Prediction>>(
                [
                    new Prediction
                    {
                        Symbol = "THYAO",
                        ForDate = targetDay,
                        ModelName = ModelNames.B,
                        Direction = Direction.Yukselis,
                        Probability = 0.74f,
                        CreatedAt = DateTime.UtcNow
                    }
                ]));

            var predictor = Substitute.For<IDirectionPredictor>();
            predictor.PredictNextDayAsync("THYAO", bars[^1].Date, ModelNames.B, Arg.Any<CancellationToken>())
                .Returns(new DirectionResult("THYAO", targetDay, ModelNames.B, Direction.Dusus, 0.61f));

            var opt = TestServices.CreateOptions();
            opt.ModelsDirectory = tempModelsDir;
            var models = new ModelStore(new MLContext(seed: 42), Options.Create(opt), NullLogger<ModelStore>.Instance);
            var vm = new PredictionPanelViewModel(
                new WeakReferenceMessenger(),
                predictor,
                repository,
                models,
                NullLogger<PredictionPanelViewModel>.Instance);

            // İlk geçiş: güncel kayıtlı tahmin olduğu için ML yeniden çalıştırılmamalı
            await vm.PredictForSymbolAsync("THYAO", forceRecalculate: false, Ct);
            await predictor.DidNotReceive().PredictNextDayAsync(Arg.Any<string>(), Arg.Any<DateOnly>(), Arg.Any<string>(), Arg.Any<CancellationToken>());
            Assert.Equal(Direction.Yukselis, vm.ModelBDirection);
            Assert.Equal("Kayıtlı güncel tahmin yüklendi.", vm.StatusMessage);

            // forceRecalculate: true (Yenile düğmesi / yeni veri) ML tahminini çalıştırmalı
            await vm.PredictForSymbolAsync("THYAO", forceRecalculate: true, Ct);
            await predictor.Received(1).PredictNextDayAsync("THYAO", bars[^1].Date, ModelNames.B, Arg.Any<CancellationToken>());
            Assert.Equal(Direction.Dusus, vm.ModelBDirection);
        }
        finally
        {
            if (Directory.Exists(tempModelsDir))
            {
                Directory.Delete(tempModelsDir, recursive: true);
            }
        }
    }

    [Fact]
    public void HesaplaDuyguEgrisi_Ema3KullanirVeEksikseHesaplar()
    {
        var day = new DateOnly(2026, 12, 1);
        var liste = new List<DailySentiment>
        {
            new() { Symbol = "ASELS", TradingDay = day, Score = 0.80, NewsCount = 3, Ema3 = null },
            new() { Symbol = "ASELS", TradingDay = day.AddDays(1), Score = -0.20, NewsCount = 2, Ema3 = null },
            new() { Symbol = "ASELS", TradingDay = day.AddDays(2), Score = 0.50, NewsCount = 4, Ema3 = 0.42 },
            new() { Symbol = "ASELS", TradingDay = day.AddDays(3), Score = 1.50, NewsCount = 1, Ema3 = 1.40 },
        };

        var egri = PriceChartView.HesaplaDuyguEgrisi(liste);

        Assert.Equal(4, egri.Length);
        Assert.Equal(0.80, egri[0], precision: 4); // İlk gün Ema3 yok -> Score
        Assert.Equal(0.30, egri[1], precision: 4); // 0.5 * (-0.20) + 0.5 * 0.80
        Assert.Equal(0.42, egri[2], precision: 4); // Kayıtlı Ema3 doğrudan kullanılır
        Assert.Equal(1.00, egri[3], precision: 4); // [-1, +1] aralığına kırpılır
    }
}
