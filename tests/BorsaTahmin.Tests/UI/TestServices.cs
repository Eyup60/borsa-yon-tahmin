using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Options;
using BorsaTahmin.ML.Infrastructure;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

/// <summary>
/// ViewModel ve arayüz testleri için sahte servisler. Fiyatlar testlere özel ÖRNEK verilerdir;
/// gerçek piyasa verisi değildir.
/// </summary>
internal static class TestServices
{
    public static AppOptions CreateOptions() => new()
    {
        UserDataDirectory = Path.Combine(Path.GetTempPath(), "borsa-tests-" + Guid.NewGuid().ToString("N")),
        Stocks =
        [
            new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları" },
            new StockOption { Symbol = "ASELS", Name = "Aselsan" },
            new StockOption { Symbol = "GARAN", Name = "Garanti BBVA" },
            new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true },
        ],
    };

    /// <summary>Hafta içi günler için rastgele yürüyüşle üretilmiş örnek fiyatlar.</summary>
    public static List<PriceBar> SampleBars(string symbol, decimal start, int seed)
    {
        var random = new Random(seed);
        var bars = new List<PriceBar>();
        var price = start;
        var today = DateOnly.FromDateTime(DateTime.Today);
        for (var day = today.AddDays(-200); day <= today; day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday)
            {
                continue;
            }

            var open = price;
            var close = Math.Round(open * (1 + (decimal)((random.NextDouble() - 0.48) * 0.04)), 2);
            var high = Math.Round(Math.Max(open, close) * (1 + (decimal)(random.NextDouble() * 0.01)), 2);
            var low = Math.Round(Math.Min(open, close) * (1 - (decimal)(random.NextDouble() * 0.01)), 2);
            bars.Add(new PriceBar
            {
                Symbol = symbol, Date = day, Open = open, High = high, Low = low, Close = close, AdjClose = close,
                Volume = random.Next(5_000_000, 20_000_000),
            });
            price = close;
        }

        return bars;
    }

    public static IMarketDataRepository CreateRepository()
    {
        var bars = SampleBars("THYAO", 300m, 1)
            .Concat(SampleBars("ASELS", 140m, 2))
            .Concat(SampleBars("GARAN", 120m, 3))
            .Concat(SampleBars("XU100", 10_000m, 4))
            .ToList();

        var repository = Substitute.For<IMarketDataRepository>();
        repository.GetPricesAsync(Arg.Any<string>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<PriceBar>>(
                bars.Where(b => b.Symbol == ci.ArgAt<string>(0) && b.Date >= ci.ArgAt<DateOnly>(1)).ToList()));
        return repository;
    }

    public static IUserSettingsStore CreateSettings()
    {
        var settings = Substitute.For<IUserSettingsStore>();
        settings.Load().Returns(_ => new UserSettings());
        return settings;
    }

    public static MainWindowViewModel CreateMainWindowViewModel(IMarketDataRepository repository, AppOptions options)
    {
        var messenger = new WeakReferenceMessenger();
        var wrapped = Options.Create(options);

        var stockList = new StockListViewModel(messenger, repository, CreateSettings(), wrapped, NullLogger<StockListViewModel>.Instance);
        var chart = new ChartViewModel(messenger, repository, NullLogger<ChartViewModel>.Instance);
        var models = new ModelStore(new MLContext(seed: 42), wrapped, NullLogger<ModelStore>.Instance);

        return new MainWindowViewModel(stockList, chart, models, NullLogger<MainWindowViewModel>.Instance);
    }
}
