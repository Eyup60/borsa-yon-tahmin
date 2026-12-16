using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

/// <summary>Açık pencerenin yerel veritabanından kendiliğinden yenilenmesi.</summary>
public sealed class AutoRefreshTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Veritabanında değişiklik yoksa paneller yeniden yüklenmez; alt çubuk son kontrol saatini gösterir.</summary>
    [Fact]
    public async Task VeriDegismezse_EkranYenilenmez()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(TestServices.CreateRepository(), TestServices.CreateOptions());
        await viewModel.InitializeAsync();
        var chartBars = viewModel.Chart.Bars;

        Assert.False(await viewModel.RefreshFromDatabaseAsync(Ct));
        Assert.Same(chartBars, viewModel.Chart.Bars);
        Assert.Contains("Son kontrol", viewModel.StatusText);
    }

    /// <summary>Yeni fiyat gelince hisse listesi ve grafik yenilenir.</summary>
    [Fact]
    public async Task FiyatDegisince_ListeVeGrafikYenilenir()
    {
        var repository = TestServices.CreateRepository();
        var viewModel = TestServices.CreateMainWindowViewModel(repository, TestServices.CreateOptions());
        await viewModel.InitializeAsync();
        var chartBars = viewModel.Chart.Bars;

        var bars = TestServices.SampleBars("THYAO", 300m, 1);
        bars[^1].Close += 10m;
        repository.GetPricesAsync("THYAO", Arg.Any<DateOnly>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<PriceBar>>(bars.Where(b => b.Date >= ci.ArgAt<DateOnly>(1)).ToList()));

        Assert.True(await viewModel.RefreshFromDatabaseAsync(Ct));
        Assert.Equal(bars[^1].Close, viewModel.StockList.Stocks.First(s => s.Symbol == "THYAO").LastClose);
        Assert.NotSame(chartBars, viewModel.Chart.Bars);
        Assert.Equal(bars[^1].Close, viewModel.Chart.Bars[^1].Close);
    }

    /// <summary>Yalnızca yeni haber geldiyse haber paneli yenilenir; grafik (ve yakınlaştırması) olduğu gibi kalır.</summary>
    [Fact]
    public async Task YalnizcaHaberGelince_GrafikYenidenCizilmez()
    {
        var repository = TestServices.CreateRepository();
        var viewModel = TestServices.CreateMainWindowViewModel(repository, TestServices.CreateOptions());
        await viewModel.InitializeAsync();
        var chartBars = viewModel.Chart.Bars;
        Assert.Equal(3, viewModel.News.NewsItems.Count);

        var news = TestServices.SampleNews("THYAO");
        news.Insert(0, new NewsItem
        {
            Symbol = "THYAO", TradingDay = DateOnly.FromDateTime(DateTime.Today), PublishedAt = DateTime.Now,
            Source = "Örnek", Url = "test:yeni", Headline = "Örnek başlık: yeni bir haber geldi",
            PredictedLabel = Sentiment.Pozitif, PPos = 0.7f, PNeg = 0.1f, PNeu = 0.2f,
        });
        repository.GetRecentNewsAsync("THYAO", Arg.Any<int>(), Arg.Any<CancellationToken>())
            .Returns(ci => Task.FromResult<IReadOnlyList<NewsItem>>(news.Take(ci.ArgAt<int>(1)).ToList()));

        Assert.True(await viewModel.RefreshFromDatabaseAsync(Ct));
        Assert.Equal(4, viewModel.News.NewsItems.Count);
        Assert.Equal("Örnek başlık: yeni bir haber geldi", viewModel.News.NewsItems[0].Headline);
        Assert.Same(chartBars, viewModel.Chart.Bars);
    }

    /// <summary>Yenileme aralığı ayardan gelir: varsayılan 60 saniye, 0 kapalı.</summary>
    [Fact]
    public void YenilemeAraligi_AyardanOkunur()
    {
        var repository = TestServices.CreateRepository();
        Assert.Equal(TimeSpan.FromSeconds(60),
            TestServices.CreateMainWindowViewModel(repository, TestServices.CreateOptions()).AutoRefreshInterval);

        var off = TestServices.CreateOptions();
        off.AutoRefreshSeconds = 0;
        Assert.Equal(TimeSpan.Zero, TestServices.CreateMainWindowViewModel(repository, off).AutoRefreshInterval);
        Assert.Equal(60, new AppOptions().AutoRefreshSeconds);
    }
}
