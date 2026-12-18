using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.ML.Assistant;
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
    private static readonly Lazy<IntentParser> SharedParser = new(() => new IntentParser(
        new MLContext(seed: 42), Options.Create(CreateParserOptions()), NullLogger<IntentParser>.Instance));

    /// <summary>Asistanın niyet modeli; eğitim bir kez yapılır, testler paylaşır.</summary>
    public static IntentParser Parser => SharedParser.Value;

    public static AppOptions CreateOptions() => new()
    {
        UserDataDirectory = Path.Combine(Path.GetTempPath(), "borsa-tests-" + Guid.NewGuid().ToString("N")),
        Stocks =
        [
            new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY", "Türk Hava"] },
            new StockOption { Symbol = "ASELS", Name = "Aselsan", Aliases = ["Aselsan"] },
            new StockOption { Symbol = "GARAN", Name = "Garanti BBVA", Aliases = ["Garanti"] },
            new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true, Aliases = ["BIST", "endeks"] },
        ],
    };

    /// <summary>Asistan testleri için uygulamadaki (appsettings.json) 6 hisse ve diğer adları.</summary>
    public static AppOptions CreateParserOptions() => new()
    {
        Stocks =
        [
            new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY", "Türk Hava Yolları", "Türk Hava"] },
            new StockOption { Symbol = "ASELS", Name = "Aselsan", Aliases = ["Aselsan"] },
            new StockOption { Symbol = "GARAN", Name = "Garanti BBVA", Aliases = ["Garanti"] },
            new StockOption { Symbol = "AKBNK", Name = "Akbank", Aliases = ["Akbank"] },
            new StockOption { Symbol = "BIMAS", Name = "BİM Birleşik Mağazalar", Aliases = ["BİM"] },
            new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true, Aliases = ["BIST", "Borsa İstanbul", "endeks"] },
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

        var news = SampleNews("THYAO");
        repository.GetRecentNewsAsync(Arg.Any<string>(), Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<NewsItem>>(
                news.Where(n => n.Symbol == ci.ArgAt<string>(0)).ToList()));
        repository.GetDailySentimentsAsync(Arg.Any<string>(), Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<DailySentiment>>(ci.ArgAt<string>(0) == "THYAO"
                ? [new DailySentiment { Symbol = "THYAO", TradingDay = news[0].TradingDay, Score = 0.35, NewsCount = news.Count }]
                : []));
        return repository;
    }

    /// <summary>Haber paneli için uydurma ÖRNEK başlıklar (gerçek haber değildir): biri olumlu, biri olumsuz, biri etiketsiz.</summary>
    public static List<NewsItem> SampleNews(string symbol)
    {
        var day = DateOnly.FromDateTime(DateTime.Today);
        return
        [
            new NewsItem
            {
                Symbol = symbol, TradingDay = day, PublishedAt = DateTime.Today.AddHours(10), Source = "Örnek",
                Url = "test:1", Headline = "Örnek başlık: şirket yeni bir sipariş anlaşması duyurdu",
                PredictedLabel = Sentiment.Pozitif, PPos = 0.82f, PNeg = 0.05f, PNeu = 0.13f,
            },
            new NewsItem
            {
                Symbol = symbol, TradingDay = day, PublishedAt = DateTime.Today.AddHours(9), Source = "Örnek",
                Url = "test:2", Headline = "Örnek başlık: çeyrek kârı beklentinin altında kaldı",
                PredictedLabel = Sentiment.Negatif, PPos = 0.07f, PNeg = 0.71f, PNeu = 0.22f,
            },
            new NewsItem
            {
                Symbol = symbol, TradingDay = day.AddDays(-1), PublishedAt = DateTime.Today.AddDays(-1), Source = "Örnek",
                Url = "test:3", Headline = "Örnek başlık: genel kurul toplantı tarihi açıklandı",
            },
        ];
    }

    public static IUserSettingsStore CreateSettings()
    {
        var settings = Substitute.For<IUserSettingsStore>();
        settings.Load().Returns(_ => new UserSettings { HasSeenGuide = true });
        return settings;
    }

    /// <summary>Ağ durumu sahtesi; <paramref name="available"/> false ise bilgisayar çevrimdışı gibi davranır.</summary>
    public static INetworkStatus CreateNetwork(bool available = true)
    {
        var network = Substitute.For<INetworkStatus>();
        network.IsAvailable.Returns(available);
        return network;
    }

    /// <param name="predictor">Yön tahmini; verilmezse sahte servis (her zaman %50 Yükseliş).</param>
    /// <param name="sentiment">Duygu modeli; verilmezse sahte servis (her başlığa "Nötr").</param>
    public static MainWindowViewModel CreateMainWindowViewModel(
        IMarketDataRepository repository, AppOptions options, INetworkStatus? network = null,
        IDirectionPredictor? predictor = null, ISentimentService? sentiment = null,
        bool isAuthenticated = true,
        IUserSettingsStore? settingsStoreOverride = null)
    {
        predictor ??= new FakeDirectionPredictor();
        sentiment ??= new FakeSentimentService();
        var messenger = new WeakReferenceMessenger();
        var wrapped = Options.Create(options);
        var settingsStore = settingsStoreOverride ?? CreateSettings();
        var authService = new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance);
        var auth = new AuthViewModel(authService, settingsStore, NullLogger<AuthViewModel>.Instance, wrapped);
        if (isAuthenticated)
        {
            auth.IsAuthenticated = true;
        }

        var portfolioService = new LocalPortfolioService(wrapped, NullLogger<LocalPortfolioService>.Instance);
        var stockList = new StockListViewModel(messenger, repository, settingsStore, wrapped, NullLogger<StockListViewModel>.Instance);
        var wealthRepo = Substitute.For<IWealthRepository>();
        wealthRepo.EnsureDefaultPortfolioAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ci => new WealthPortfolio { Id = Guid.NewGuid(), UserEmail = ci.ArgAt<string>(0), Name = "Ana Portföy" });
        wealthRepo.GetPortfoliosAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        wealthRepo.GetAssetsAsync(Arg.Any<CancellationToken>()).Returns([]);
        wealthRepo.GetFxRatesAsync(Arg.Any<CancellationToken>()).Returns([]);
        wealthRepo.GetAssetQuotesAsync(Arg.Any<CancellationToken>()).Returns([]);
        wealthRepo.GetLiabilitiesAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        wealthRepo.GetTransactionsAsync(Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>()).Returns([]);
        var quoteService = Substitute.For<IMultiAssetQuoteService>();
        var apiStore = Substitute.For<ISecureApiConnectionStore>();
        apiStore.GetConnectionsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);
        var profile = new ProfileViewModel(auth, authService, settingsStore, wrapped, NullLogger<ProfileViewModel>.Instance, portfolioService, wealthRepo, apiStore);
        var portfolio = new PortfolioViewModel(messenger, auth, portfolioService, stockList, wrapped, NullLogger<PortfolioViewModel>.Instance, wealthRepo);
        var wealth = new WealthViewModel(messenger, auth, portfolioService, wealthRepo, quoteService, apiStore, NullLogger<WealthViewModel>.Instance);
        var chart = new ChartViewModel(messenger, repository, NullLogger<ChartViewModel>.Instance);
        var models = new ModelStore(new MLContext(seed: 42), wrapped, NullLogger<ModelStore>.Instance);

        var errors = new ErrorHandler(network ?? CreateNetwork(), NullLogger<ErrorHandler>.Instance);

        var alerts = new AlertMonitor(wrapped, predictor, NullLogger<AlertMonitor>.Instance);

        var prediction = new PredictionPanelViewModel(
            messenger, predictor, repository, models, NullLogger<PredictionPanelViewModel>.Instance);

        var news = new NewsSentimentViewModel(repository, sentiment, messenger, NullLogger<NewsSentimentViewModel>.Instance);

        var dataSources = new DataSourcesViewModel(
            messenger, null, null, null, errors, wrapped, NullLogger<DataSourcesViewModel>.Instance);

        var methodology = new MethodologyViewModel(
            messenger, repository, wrapped, NullLogger<MethodologyViewModel>.Instance);

        var assistant = new AssistantViewModel(
            Parser, stockList, chart, predictor, repository, models, NullLogger<AssistantViewModel>.Instance,
            portfolio, wealth, dataSources, auth, wealthRepo, wrapped);

        var guide = new AppGuideViewModel(settingsStore);
        return new MainWindowViewModel(auth, profile, portfolio, wealth, stockList, chart, prediction, news, dataSources, assistant, alerts, models, errors,
            repository, messenger, wrapped, NullLogger<MainWindowViewModel>.Instance, guide, methodology);
    }

    /// <summary>İlk kayıtta/girişte zorunlu tek seferlik QR doğrulamasını test ortamında tamamlar.</summary>
    public static async Task<string> CompleteMandatoryQrSetupAsync(AuthViewModel auth)
    {
        Assert.True(auth.IsTwoFactorSetupStep);
        Assert.False(auth.IsAuthenticated);
        var secret = auth.PendingSetupSecretBase32;
        Assert.False(string.IsNullOrWhiteSpace(secret));

        auth.TwoFactorCode = TotpHelper.ComputeCode(secret!, TotpHelper.GetTimeStep(DateTime.UtcNow));
        await auth.ConfirmTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.True(auth.IsTwoFactorCompleteStep);

        auth.FinishTwoFactorSetupCommand.Execute(null);
        Assert.True(auth.IsAuthenticated);
        return secret!;
    }
}
