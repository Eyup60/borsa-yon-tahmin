using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace BorsaTahmin.Tests.Data;

public sealed class DataLayerTests
{
    [Theory]
    [InlineData("2026-12-16 17:59:00", "2026-12-16")] // Seans içi (Çarşamba)
    [InlineData("2026-12-16 18:00:00", "2026-12-17")] // 18:00 sonrası ertesi gün
    [InlineData("2026-12-18 19:30:00", "2026-12-21")] // Cuma akşamı -> Pazartesi
    [InlineData("2026-04-22 18:05:00", "2026-04-24")] // 23 Nisan tatili öncesi akşam -> 24 Nisan
    public void AlignTradingDay_KurallaraGoreHizalanir(string publishTr, string expectedDay)
    {
        var dt = DateTime.Parse(publishTr);
        Assert.Equal(DateOnly.Parse(expectedDay), BistTradingCalendar.AlignNewsPublishTime(dt));
    }

    [Theory]
    [InlineData("THYAO'nun yeni uçak siparişi", "THYAO")]
    [InlineData("Aselsan'dan dev savunma anlaşması", "ASELS")]
    [InlineData("Garanti BBVA kârını açıkladı", "GARAN")]
    [InlineData("Merkez Bankası faiz kararını duyurdu", null)]
    public void StockNewsMatcher_TurkceEkVeBuyukKucukHarfiEsler(string headline, string? expected)
    {
        var matcher = new StockNewsMatcher([
            new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] },
            new StockOption { Symbol = "ASELS", Name = "Aselsan", Aliases = ["Aselsan"] },
            new StockOption { Symbol = "GARAN", Name = "Garanti BBVA", Aliases = ["Garanti"] },
        ]);

        Assert.Equal(expected, matcher.MatchSymbol(headline));
    }

    [Fact]
    public async Task InMemorySqlite_SyncAsync_TekrarKayitOlusturmaz()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync();

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var init = new BorsaDbContext(dbOptions))
        {
            await init.Database.EnsureCreatedAsync();
        }

        var appOptions = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] }]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);

        var priceProvider = Substitute.For<IPriceProvider>();
        priceProvider.SourceName.Returns("Yahoo Finance");
        priceProvider.FetchPricesAsync("THYAO", Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns([new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 16), Open = 300, High = 305, Low = 298, Close = 304, AdjClose = 304, Volume = 1000 }]);

        var newsProvider = Substitute.For<INewsProvider>();
        newsProvider.SourceName.Returns("Finans RSS");
        newsProvider.FetchNewsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns([new NewsItem { Symbol = "THYAO", PublishedAt = new DateTime(2026, 12, 16, 10, 0, 0), TradingDay = new DateOnly(2026, 12, 16), Headline = "THYAO rekor kırdı", Source = "Test", Url = "https://example.com/1" }]);

        var sentiment = Substitute.For<ISentimentService>();
        sentiment.PredictSentiment(Arg.Any<string>()).Returns(new SentimentResult(Sentiment.Pozitif, 0.9f, 0.05f, 0.05f));

        var sync = new DataSyncService(repo, priceProvider, [newsProvider], sentiment, appOptions, NullLogger<DataSyncService>.Instance);

        var first = await sync.SyncAsync();
        var second = await sync.SyncAsync();

        Assert.Equal(1, first.NewPriceBars);
        Assert.Equal(1, first.NewNewsItems);
        Assert.Equal(0, second.NewPriceBars);
        Assert.Equal(0, second.NewNewsItems);
    }

    private sealed class SimpleFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }
}
