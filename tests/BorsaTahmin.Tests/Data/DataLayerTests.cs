using System.Diagnostics;
using System.Net;
using System.Text;
using BorsaTahmin.App;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data;
using BorsaTahmin.Data.Alignment;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Providers;
using BorsaTahmin.Data.Services;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Sentiment;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.ML;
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
    [InlineData("BİM yeni mağaza yatırımı duyurdu", "BIMAS")]
    [InlineData("Tüpraş rafineri bakımını tamamladı", "TUPRS")]
    [InlineData("Erdemir ihracat hedefini yükseltti", "EREGL")]
    [InlineData("Koç Holding temettü kararı aldı", "KCHOL")]
    [InlineData("Kocaeli'de yeni fabrika açıldı", null)]
    [InlineData("Merkez Bankası faiz kararını duyurdu", null)]
    public void StockNewsMatcher_TurkceEkVeBuyukKucukHarfiEsler(string headline, string? expected)
    {
        var matcher = new StockNewsMatcher([
            new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] },
            new StockOption { Symbol = "ASELS", Name = "Aselsan", Aliases = ["Aselsan"] },
            new StockOption { Symbol = "GARAN", Name = "Garanti BBVA", Aliases = ["Garanti"] },
            new StockOption { Symbol = "BIMAS", Name = "BİM Birleşik Mağazalar", Aliases = ["BİM"] },
            new StockOption { Symbol = "TUPRS", Name = "Tüpraş", Aliases = ["Tüpraş", "Türkiye Petrol Rafinerileri"] },
            new StockOption { Symbol = "KCHOL", Name = "Koç Holding", Aliases = ["Koç Holding"] },
            new StockOption { Symbol = "EREGL", Name = "Ereğli Demir Çelik", Aliases = ["Erdemir", "Ereğli Demir Çelik", "Ereğli"] },
        ]);

        Assert.Equal(expected, matcher.MatchSymbol(headline));
    }

    [Fact]
    public async Task InMemorySqlite_SyncAsync_TekrarKayitOlusturmaz()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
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

        var first = await sync.SyncAsync(ct: ct);
        var second = await sync.SyncAsync(ct: ct);

        Assert.Equal(1, first.NewPriceBars);
        Assert.Equal(1, first.NewNewsItems);
        Assert.Equal(0, second.NewPriceBars);
        Assert.Equal(0, second.NewNewsItems);
        Assert.Equal(0, second.UpdatedSentimentDays);
    }

    [Fact]
    public async Task GetPricesForSymbolsAsync_TekSorgudaCokluHisseGetirir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions
        {
            Stocks =
            [
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları" },
                new StockOption { Symbol = "ASELS", Name = "Aselsan" },
            ]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);
        await repo.EnsureInitializedAsync(ct);

        await repo.UpsertPricesAsync([
            new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 15), Open = 300, High = 305, Low = 298, Close = 304, AdjClose = 304, Volume = 1000 },
            new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 16), Open = 304, High = 308, Low = 301, Close = 306, AdjClose = 306, Volume = 1200 },
        ], ct);
        await repo.UpsertPricesAsync([
            new PriceBar { Symbol = "ASELS", Date = new DateOnly(2026, 12, 16), Open = 140, High = 143, Low = 139, Close = 142, AdjClose = 142, Volume = 900 },
        ], ct);

        var grouped = await repo.GetPricesForSymbolsAsync(["THYAO", "ASELS", "GARAN"], new DateOnly(2026, 12, 15), ct);

        Assert.Equal(2, grouped.Count);
        Assert.Equal(2, grouped["THYAO"].Count);
        Assert.Single(grouped["ASELS"]);
        Assert.False(grouped.ContainsKey("GARAN"));
    }

    [Fact]
    public async Task Migrations_InitialCreate_ModelGuncelVeBaslangicHisseleriEklenir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using var db = new BorsaDbContext(dbOptions);

        Assert.False(db.Database.HasPendingModelChanges());

        await db.Database.MigrateAsync(ct);

        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
        Assert.Contains("20261218075500_InitialCreate", applied);
        Assert.Contains("20261218083000_AddMoreBistStocks", applied);

        var stocks = await db.Stocks.OrderBy(s => s.Symbol).ToListAsync(ct);
        Assert.Equal(16, stocks.Count);
        Assert.Contains(stocks, s => s.Symbol == "THYAO");
        Assert.Contains(stocks, s => s.Symbol == "TUPRS");
        Assert.Contains(stocks, s => s.Symbol == "PGSUS");
        Assert.Contains(stocks, s => s.Symbol == "XU100" && s.IsIndex);
    }

    [Fact]
    public async Task EnsureInitializedAsync_EskiEnsureCreatedVeritabanindaHataVermez()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var init = new BorsaDbContext(dbOptions))
        {
            await init.Database.EnsureCreatedAsync(ct);
        }

        var appOptions = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] }]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);

        await repo.EnsureInitializedAsync(ct);

        await using var verify = new BorsaDbContext(dbOptions);
        var applied = (await verify.Database.GetAppliedMigrationsAsync(ct)).ToList();
        Assert.Contains("20261218075500_InitialCreate", applied);
        Assert.Contains("20261218083000_AddMoreBistStocks", applied);
        Assert.Contains("20261218100000_AddMultiAssetWealth", applied);
        Assert.Equal(16, await verify.Stocks.CountAsync(ct));
    }

    [Fact]
    public async Task EnsureInitializedAsync_EskiFarkliMigrationGecmisliVeritabanindaHataVermez()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        await using (var setup = conn.CreateCommand())
        {
            setup.CommandText = """
                CREATE TABLE "__EFMigrationsHistory" ("MigrationId" TEXT NOT NULL PRIMARY KEY, "ProductVersion" TEXT NOT NULL);
                INSERT INTO "__EFMigrationsHistory" VALUES ('20261126172217_InitialCreate', '10.0.14');
                CREATE TABLE "DailySentiments" ("Symbol" TEXT NOT NULL, "TradingDay" TEXT NOT NULL, "Score" REAL NOT NULL, "NewsCount" INTEGER NOT NULL, "Ema3" REAL NULL, PRIMARY KEY ("Symbol", "TradingDay"));
                CREATE TABLE "DataSourceStatuses" ("Source" TEXT NOT NULL PRIMARY KEY, "LastSuccessAt" TEXT NULL, "LastError" TEXT NULL, "RecordCount" INTEGER NOT NULL);
                CREATE TABLE "News" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "Symbol" TEXT NULL, "PublishedAt" TEXT NOT NULL, "TradingDay" TEXT NOT NULL, "Headline" TEXT NOT NULL, "Source" TEXT NOT NULL, "Url" TEXT NOT NULL, "ManualLabel" TEXT NULL, "PredictedLabel" TEXT NULL, "PPos" REAL NULL, "PNeg" REAL NULL, "PNeu" REAL NULL);
                CREATE TABLE "Predictions" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "Symbol" TEXT NOT NULL, "ForDate" TEXT NOT NULL, "ModelName" TEXT NOT NULL, "Direction" TEXT NOT NULL, "Probability" REAL NOT NULL, "CreatedAt" TEXT NOT NULL, "ActualDirection" TEXT NULL);
                CREATE TABLE "Prices" ("Id" INTEGER PRIMARY KEY AUTOINCREMENT, "Symbol" TEXT NOT NULL, "Date" TEXT NOT NULL, "Open" TEXT NOT NULL, "High" TEXT NOT NULL, "Low" TEXT NOT NULL, "Close" TEXT NOT NULL, "AdjClose" TEXT NOT NULL, "Volume" INTEGER NOT NULL);
                CREATE TABLE "Stocks" ("Symbol" TEXT NOT NULL PRIMARY KEY, "Name" TEXT NOT NULL, "IsIndex" INTEGER NOT NULL, "Aliases" TEXT NOT NULL);
                INSERT INTO "Stocks" VALUES
                    ('THYAO', 'Türk Hava Yolları', 0, 'THY;Türk Hava Yolları;Türk Hava'),
                    ('ASELS', 'Aselsan', 0, 'Aselsan'),
                    ('GARAN', 'Garanti BBVA', 0, 'Garanti'),
                    ('AKBNK', 'Akbank', 0, 'Akbank'),
                    ('BIMAS', 'BİM Birleşik Mağazalar', 0, 'BİM'),
                    ('XU100', 'BIST 100', 1, 'BIST;Borsa İstanbul;endeks');
                """;
            await setup.ExecuteNonQueryAsync(ct);
        }

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions
        {
            Stocks =
            [
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] },
                new StockOption { Symbol = "TUPRS", Name = "Tüpraş", Aliases = ["Tüpraş"] },
            ]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);

        await repo.EnsureInitializedAsync(ct);

        await using var verify = new BorsaDbContext(dbOptions);
        var applied = (await verify.Database.GetAppliedMigrationsAsync(ct)).ToList();
        Assert.Contains("20261218075500_InitialCreate", applied);
        Assert.Contains("20261218083000_AddMoreBistStocks", applied);
        Assert.Equal(16, await verify.Stocks.CountAsync(ct));
    }

    [Fact]
    public async Task SyncAsync_OncekiSkorsuzHaberleriPuanlarVeHisseHaberiniOnceSiralar()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions
        {
            Stocks =
            [
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] },
                new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true, Aliases = ["BIST"] },
            ]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);
        await repo.EnsureInitializedAsync(ct);

        // Eski oturumdan kalma skorsuz ve sembolsüz THYAO haberi + daha yeni bir genel haber
        await repo.InsertNewNewsAsync([
            new NewsItem
            {
                Symbol = null,
                PublishedAt = new DateTime(2026, 12, 15, 10, 0, 0),
                TradingDay = new DateOnly(2026, 12, 15),
                Headline = "Türk Hava Yolları rekor yolcu sayısına ulaştı",
                Source = "RSS",
                Url = "https://example.com/thyao-old"
            },
            new NewsItem
            {
                Symbol = null,
                PublishedAt = new DateTime(2026, 12, 16, 11, 0, 0),
                TradingDay = new DateOnly(2026, 12, 16),
                Headline = "Küresel piyasalarda yatay seyir",
                Source = "RSS",
                Url = "https://example.com/general-newer"
            }
        ], ct);

        var priceProvider = Substitute.For<IPriceProvider>();
        priceProvider.SourceName.Returns("Yahoo Finance");
        priceProvider.FetchPricesAsync(Arg.Any<string>(), Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns([]);
        var newsProvider = Substitute.For<INewsProvider>();
        newsProvider.SourceName.Returns("Finans RSS");
        newsProvider.FetchNewsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns([]);

        var sentiment = Substitute.For<ISentimentService>();
        sentiment.PredictSentiment(Arg.Any<string>()).Returns(new SentimentResult(Sentiment.Pozitif, 0.85f, 0.05f, 0.10f));

        var sync = new DataSyncService(repo, priceProvider, [newsProvider], sentiment, appOptions, NullLogger<DataSyncService>.Instance);
        var report = await sync.SyncAsync(ct: ct);

        Assert.True(report.UpdatedSentimentDays >= 2);
        var recent = await repo.GetRecentNewsAsync("THYAO", 10, ct);
        Assert.Equal(2, recent.Count);
        Assert.Equal("THYAO", recent[0].Symbol);
        Assert.NotNull(recent[0].PPos);
        var sentiments = await repo.GetDailySentimentsAsync("THYAO", new DateOnly(2026, 12, 14), ct);
        Assert.Contains(sentiments, s => s.TradingDay == new DateOnly(2026, 12, 15) && s.Score > 0);
    }

    [Fact]
    public void HaberSaglayicilari_NewsProviderBaseKalitimindanTurer()
    {
        Assert.True(typeof(NewsProviderBase).IsAbstract);
        Assert.True(typeof(NewsProviderBase).IsAssignableFrom(typeof(RssNewsProvider)));
        Assert.True(typeof(NewsProviderBase).IsAssignableFrom(typeof(GdeltNewsProvider)));
        Assert.True(typeof(NewsProviderBase).IsAssignableFrom(typeof(KapNewsProvider)));
    }

    [Fact]
    public async Task KapNewsProvider_BildirimleriCekerEslerVe1800Hizalar()
    {
        var ct = TestContext.Current.CancellationToken;
        const string kapJson = """
            [
              {
                "basic": {
                  "disclosureIndex": 1350001,
                  "stockCodes": "THYAO",
                  "companyTitle": "TÜRK HAVA YOLLARI A.O.",
                  "title": "Yeni Uçak Siparişi Hakkında",
                  "publishDate": "16.12.2026 18:15:00"
                }
              },
              {
                "basic": {
                  "disclosureIndex": 1350002,
                  "stockCodes": "XYZ",
                  "companyTitle": "TAKİP EDİLMEYEN A.Ş.",
                  "title": "Genel Kurul Duyurusu",
                  "publishDate": "16.12.2026 10:00:00"
                }
              },
              {
                "basic": {
                  "disclosureIndex": 1350003,
                  "stockCodes": "ASELS",
                  "companyTitle": "ASELSAN ELEKTRONİK",
                  "title": "Yeni Savunma Sözleşmesi",
                  "publishDate": "16.12.2026 14:30:00"
                }
              }
            ]
            """;

        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(kapJson, Encoding.UTF8, "application/json")
        });
        var options = Options.Create(new AppOptions
        {
            Stocks =
            [
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] },
                new StockOption { Symbol = "ASELS", Name = "Aselsan", Aliases = ["Aselsan"] },
            ]
        });

        var provider = new KapNewsProvider(new HttpClient(handler), options, NullLogger<KapNewsProvider>.Instance);
        var items = await provider.FetchNewsAsync("", ct);

        Assert.Equal(2, items.Count);
        var thyao = Assert.Single(items, x => x.Symbol == "THYAO");
        Assert.Equal("https://www.kap.org.tr/tr/Bildirim/1350001", thyao.Url);
        Assert.Equal(new DateOnly(2026, 12, 17), thyao.TradingDay); // 18:15 -> sonraki işlem günü
        Assert.Equal("KAP", thyao.Source);

        var asels = Assert.Single(items, x => x.Symbol == "ASELS");
        Assert.Equal(new DateOnly(2026, 12, 16), asels.TradingDay); // 14:30 -> aynı gün
    }

    [Fact]
    public async Task KapNewsProvider_YeniKapFormatiniVeKapTitleAlaniniAyristirir()
    {
        var ct = TestContext.Current.CancellationToken;
        const string kapJson = """
            [
              {
                "publishDate": "18.12.2026 11:45:00",
                "kapTitle": "TÜRKİYE GARANTİ BANKASI A.Ş.",
                "summary": "Payların Geri Alınmasına İlişkin Bildirim",
                "subject": "Pay Geri Alım Bildirimi",
                "disclosureIndex": 1713599,
                "stockCodes": "GARAN, TGB"
              }
            ]
            """;

        string? observedMethod = null;
        string? observedBody = null;
        var handler = new AsyncStubHttpMessageHandler(async (req, token) =>
        {
            observedMethod = req.Method.Method;
            observedBody = req.Content is not null ? await req.Content.ReadAsStringAsync(token) : null;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(kapJson, Encoding.UTF8, "application/json")
            };
        });

        var options = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "GARAN", Name = "Garanti BBVA", Aliases = ["Garanti"] }]
        });

        var provider = new KapNewsProvider(new HttpClient(handler), options, NullLogger<KapNewsProvider>.Instance);
        var items = await provider.FetchNewsAsync("", ct);

        Assert.Equal("POST", observedMethod);
        Assert.Contains("fromDate", observedBody);
        var item = Assert.Single(items);
        Assert.Equal("GARAN", item.Symbol);
        Assert.Contains("Pay Geri Alım Bildirimi", item.Headline);
        Assert.Equal("https://www.kap.org.tr/tr/Bildirim/1713599", item.Url);
    }

    [Fact]
    public async Task GdeltNewsProvider_GdeltErisilemezseGoogleHaberlerRssYedegineGecer()
    {
        var ct = TestContext.Current.CancellationToken;
        const string rssXml = """
            <?xml version="1.0" encoding="utf-8"?>
            <rss version="2.0">
              <channel>
                <title>Google Haberler</title>
                <item>
                  <title>Türk Hava Yolları yeni hat anlaşması imzaladı - Anadolu Ajansı</title>
                  <link>https://news.google.com/articles/thyao-1</link>
                  <pubDate>Fri, 18 Dec 2026 08:30:00 GMT</pubDate>
                  <source url="https://www.aa.com.tr">Anadolu Ajansı</source>
                </item>
              </channel>
            </rss>
            """;

        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri?.Host == "api.gdeltproject.org")
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(rssXml, Encoding.UTF8, "application/rss+xml")
            };
        });

        var options = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY", "Türk Hava Yolları"] }]
        });

        var provider = new GdeltNewsProvider(
            new HttpClient(handler),
            options,
            NullLogger<GdeltNewsProvider>.Instance,
            TimeSpan.Zero,
            enableRssFallback: true);

        var items = await provider.FetchNewsAsync("THYAO", ct);

        var item = Assert.Single(items);
        Assert.Equal("THYAO", item.Symbol);
        Assert.Equal("Türk Hava Yolları yeni hat anlaşması imzaladı", item.Headline);
        Assert.Equal("Anadolu Ajansı", item.Source);
        Assert.Equal(new DateTime(2026, 12, 18, 11, 30, 0), item.PublishedAt);
    }

    [Fact]
    public async Task HttpRetryHandler_429Ve503YanitlarindaYenidenDenerVeBasariliOlur()
    {
        var ct = TestContext.Current.CancellationToken;
        int attempts = 0;
        var inner = new StubHttpMessageHandler(_ =>
        {
            attempts++;
            return attempts switch
            {
                1 => new HttpResponseMessage(HttpStatusCode.TooManyRequests),
                2 => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("ok") }
            };
        });

        var retry = new HttpRetryHandler(
            maxRetries: 3,
            attemptTimeout: TimeSpan.FromSeconds(5),
            baseDelay: TimeSpan.FromMilliseconds(5),
            rateLimitDelay: TimeSpan.FromMilliseconds(5))
        {
            InnerHandler = inner
        };

        using var client = new HttpClient(retry);
        using var response = await client.GetAsync("https://example.test/api", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(3, attempts);
    }

    [Fact]
    public async Task HttpRetryHandler_ZamanAsimindaYenidenDener()
    {
        var ct = TestContext.Current.CancellationToken;
        int attempts = 0;
        var inner = new AsyncStubHttpMessageHandler(async (_, token) =>
        {
            attempts++;
            if (attempts == 1)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
            }

            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var retry = new HttpRetryHandler(
            maxRetries: 2,
            attemptTimeout: TimeSpan.FromMilliseconds(60),
            baseDelay: TimeSpan.FromMilliseconds(5),
            rateLimitDelay: TimeSpan.FromMilliseconds(5))
        {
            InnerHandler = inner
        };

        using var client = new HttpClient(retry);
        using var response = await client.GetAsync("https://example.test/slow", ct);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task GdeltNewsProvider_ArdisikIstekleriHizSinirinaGoreBekletir()
    {
        var ct = TestContext.Current.CancellationToken;
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"articles":[]}""", Encoding.UTF8, "application/json")
        });
        var options = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları" }]
        });
        var provider = new GdeltNewsProvider(
            new HttpClient(handler),
            options,
            NullLogger<GdeltNewsProvider>.Instance,
            minRequestInterval: TimeSpan.FromMilliseconds(120));

        var sw = Stopwatch.StartNew();
        await provider.FetchNewsAsync("", ct);
        await provider.FetchNewsAsync("THYAO", ct);
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds >= 100, $"Beklenen hız sınırı beklemesi oluşmadı: {sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public async Task NewsArchiveImporter_CsvIceAktarirTekrariAtlarVeHataliSatiriSayar()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);
        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] }]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);
        var importer = new NewsArchiveImporter(repo, appOptions);

        var tempFile = Path.Combine(Path.GetTempPath(), $"borsa-archive-{Guid.NewGuid():N}.csv");
        try
        {
            await File.WriteAllTextAsync(tempFile, """
                PublishedAt,Headline,Source,Url,Symbol
                2026-12-16 11:00:00,"THYAO, rekor yolcu sayısına ulaştı",Arşiv,https://example.test/a1,
                gecersiz-tarih,Bozuk satır,Arşiv,,
                """, ct);

            var first = await importer.ImportAsync(tempFile, ct);
            var second = await importer.ImportAsync(tempFile, ct);

            Assert.Equal(1, first.InsertedCount);
            Assert.Equal(0, first.SkippedDuplicateCount);
            Assert.Equal(1, first.ErrorCount);

            Assert.Equal(0, second.InsertedCount);
            Assert.Equal(1, second.SkippedDuplicateCount);
            Assert.Equal(1, second.ErrorCount);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task AppHost_InitializeDatabaseAsync_MigrationUygular()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempDir = Path.Combine(Path.GetTempPath(), $"borsa-apphost-init-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var builder = Host.CreateApplicationBuilder();
            builder.Services.Configure<AppOptions>(opt =>
            {
                opt.UserDataDirectory = tempDir;
                opt.Stocks =
                [
                    new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları" },
                    new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true },
                ];
            });
            builder.Services.AddBorsaData();

            using var host = builder.Build();
            await AppHost.InitializeDatabaseAsync(host, ct);

            var dbFactory = host.Services.GetRequiredService<IDbContextFactory<BorsaDbContext>>();
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
            Assert.Contains("20261218075500_InitialCreate", applied);
            Assert.Contains("20261218083000_AddMoreBistStocks", applied);

            var stocks = await db.Stocks.ToListAsync(ct);
            Assert.Equal(16, stocks.Count);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task EnsureInitializedAsync_TamSemaEnsureCreatedVeritabanindaHataVermez()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var init = new BorsaDbContext(dbOptions))
        {
            await init.Database.EnsureCreatedAsync(ct);
        }

        var appOptions = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] }]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);

        await repo.EnsureInitializedAsync(ct);

        await using var verify = new BorsaDbContext(dbOptions);
        var applied = (await verify.Database.GetAppliedMigrationsAsync(ct)).ToList();
        Assert.Equal(3, applied.Count);
        Assert.Contains("20261218075500_InitialCreate", applied);
        Assert.Contains("20261218083000_AddMoreBistStocks", applied);
        Assert.Contains("20261218100000_AddMultiAssetWealth", applied);
    }

    [Fact]
    public async Task TemizBilgisayardaIlkAcilis_MigrationSeedVePaketModelleriYuklenir()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempDir = Path.Combine(Path.GetTempPath(), $"borsa-temiz-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var prevUserDataDir = Environment.GetEnvironmentVariable("Borsa__UserDataDirectory");
        var prevModelsDir = Environment.GetEnvironmentVariable("Borsa__ModelsDirectory");

        try
        {
            Environment.SetEnvironmentVariable("Borsa__UserDataDirectory", tempDir);

            // 1. Tamamen boş veri klasörüyle açılış: migration + seed + MainWindowViewModel çökmeden kurulmalı.
            using (var host = AppHost.Build())
            {
                await AppHost.InitializeDatabaseAsync(host, ct);

                var dbFactory = host.Services.GetRequiredService<IDbContextFactory<BorsaDbContext>>();
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
                Assert.Contains("20261218075500_InitialCreate", applied);
                Assert.Contains("20261218083000_AddMoreBistStocks", applied);
                Assert.Contains("20261218100000_AddMultiAssetWealth", applied);

                var stocks = await db.Stocks.ToListAsync(ct);
                Assert.Equal(16, stocks.Count);
                Assert.True(File.Exists(Path.Combine(tempDir, "borsa.db")));

                var mainVm = host.Services.GetRequiredService<MainWindowViewModel>();
                Assert.NotNull(mainVm);
                Assert.NotEmpty(mainVm.StatusText);
            }

            // 2. App projesinin çıktı klasörüne kopyalanan paket modellerinin varlığını ve yüklenebildiğini doğrula
            // (Test projesinin kendi çıktısından ExcludeBundledModelsFromTestOutput ile models/ temizlenir).
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var appConfig = new DirectoryInfo(AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar)).Parent?.Name ?? "Release";
            var appBundledModelsDir = Path.Combine(repoRoot, "src", "BorsaTahmin.App", "bin", appConfig, "net10.0", "models");
            Assert.True(Directory.Exists(appBundledModelsDir), $"App models klasörü bulunamadı: {appBundledModelsDir}");

            Environment.SetEnvironmentVariable("Borsa__ModelsDirectory", appBundledModelsDir);
            using var hostWithModels = AppHost.Build();
            var modelStore = hostWithModels.Services.GetRequiredService<ModelStore>();
            Assert.True(modelStore.HasModel(ModelStore.SentimentModel));
            Assert.True(modelStore.HasModel(ModelStore.DirectionModelA));
            Assert.True(modelStore.HasModel(ModelStore.DirectionModelB));
            Assert.True(modelStore.HasModel(ModelStore.SentimentMetrics));
            Assert.True(modelStore.HasModel(ModelStore.DirectionMetrics));

            var sentiment = hostWithModels.Services.GetRequiredService<ISentimentService>();
            var pred = sentiment.PredictSentiment("BIST 100 günü yükselişle tamamladı");
            Assert.InRange(pred.PPos + pred.PNeg + pred.PNeu, 0.98f, 1.02f);
        }
        finally
        {
            Environment.SetEnvironmentVariable("Borsa__UserDataDirectory", prevUserDataDir);
            Environment.SetEnvironmentVariable("Borsa__ModelsDirectory", prevModelsDir);
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void EgitilmisDuyguModeli_ModelsKlasorundenYuklenirVeTahminUretir()
    {
        var modelsDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "models"));
        Assert.True(File.Exists(Path.Combine(modelsDir, ModelStore.SentimentModel)));

        var store = new ModelStore(
            new MLContext(seed: 42),
            Options.Create(new AppOptions { ModelsDirectory = modelsDir }),
            NullLogger<ModelStore>.Instance);
        var service = new SentimentService(store);

        var pos = service.PredictSentiment("Türk Hava Yolları rekor kâr açıkladı, yeni uçak siparişi verdi");
        var neg = service.PredictSentiment("Şirkete Rekabet Kurulu soruşturması ve ağır para cezası");
        var neu = service.PredictSentiment("Genel kurul toplantı tarihi KAP'a bildirildi");

        Assert.InRange(pos.PPos + pos.PNeg + pos.PNeu, 0.98f, 1.02f);
        Assert.InRange(neg.PPos + neg.PNeg + neg.PNeu, 0.98f, 1.02f);
        Assert.InRange(neu.PPos + neu.PNeg + neu.PNeu, 0.98f, 1.02f);
        Assert.True(pos.PPos > pos.PNeg);
        Assert.True(neg.PNeg > neg.PPos);
    }

    [Fact]
    public async Task SyncAsync_YavasHaberSaglayicisiZamanAsiminaUgrasaDaHizliTamamlanir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] }]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);
        await repo.EnsureInitializedAsync(ct);

        var priceProvider = Substitute.For<IPriceProvider>();
        priceProvider.SourceName.Returns("Yahoo Finance");
        priceProvider.FetchPricesAsync("THYAO", Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns([new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 16), Open = 300, High = 305, Low = 298, Close = 304, AdjClose = 304, Volume = 1000 }]);

        var fastProvider = Substitute.For<INewsProvider>();
        fastProvider.SourceName.Returns("Finans RSS");
        fastProvider.FetchNewsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns([new NewsItem { Symbol = "THYAO", PublishedAt = new DateTime(2026, 12, 16, 10, 0, 0), TradingDay = new DateOnly(2026, 12, 16), Headline = "THYAO hızlı haber", Source = "Finans RSS", Url = "https://example.com/fast" }]);

        var slowProvider = Substitute.For<INewsProvider>();
        slowProvider.SourceName.Returns("GDELT");
        slowProvider.FetchNewsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(async ci =>
            {
                await Task.Delay(TimeSpan.FromSeconds(10), ci.ArgAt<CancellationToken>(1));
                return (IReadOnlyList<NewsItem>)[];
            });

        var sentiment = Substitute.For<ISentimentService>();
        sentiment.PredictSentiment(Arg.Any<string>()).Returns(new SentimentResult(Sentiment.Pozitif, 0.9f, 0.05f, 0.05f));

        var sync = new DataSyncService(repo, priceProvider, [slowProvider, fastProvider], sentiment, appOptions, NullLogger<DataSyncService>.Instance)
        {
            NewsCallTimeout = TimeSpan.FromMilliseconds(150),
            GdeltCallTimeout = TimeSpan.FromMilliseconds(150),
        };

        var report = await sync.SyncAsync(ct: ct);

        Assert.Equal(1, report.NewNewsItems);
        Assert.Contains(report.Warnings, w => w.Contains("zaman aşımı", StringComparison.OrdinalIgnoreCase));
        var statuses = await repo.GetSourceStatusesAsync(ct);
        var rssStatus = Assert.Single(statuses, s => s.Source == "Finans RSS");
        Assert.NotNull(rssStatus.LastSuccessAt);
        var gdeltStatus = Assert.Single(statuses, s => s.Source == "GDELT");
        Assert.Null(gdeltStatus.LastSuccessAt);
        Assert.Contains("zaman aşımı", gdeltStatus.LastError, StringComparison.OrdinalIgnoreCase);

        // Başarısız durum güncellemesi önceki başarılı çekim saatini ve kayıt sayısını silmemeli
        var successTime = new DateTime(2026, 12, 18, 12, 0, 0);
        await repo.UpsertSourceStatusAsync(new DataSourceStatus { Source = "KAP", LastSuccessAt = successTime, RecordCount = 42 }, ct);
        await repo.UpsertSourceStatusAsync(new DataSourceStatus { Source = "KAP", LastSuccessAt = null, LastError = "Geçici ağ hatası", RecordCount = 0 }, ct);
        var kapAfterFail = (await repo.GetSourceStatusesAsync(ct)).Single(s => s.Source == "KAP");
        Assert.Equal(successTime, kapAfterFail.LastSuccessAt);
        Assert.Equal(42, kapAfterFail.RecordCount);
        Assert.Equal("Geçici ağ hatası", kapAfterFail.LastError);

        // Aynı grupta tekrar eden tarihli barlar UNIQUE hatası vermeden güncellenmeli
        var inserted = await repo.UpsertPricesAsync(
        [
            new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 17), Open = 300, High = 305, Low = 299, Close = 301, AdjClose = 301, Volume = 100 },
            new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 17), Open = 300, High = 310, Low = 299, Close = 308, AdjClose = 308, Volume = 200 },
        ], ct);
        Assert.Equal(1, inserted);
        var savedBar = (await repo.GetPricesAsync("THYAO", new DateOnly(2026, 12, 17), ct)).Single();
        Assert.Equal(308m, savedBar.Close);
    }

    private sealed class SimpleFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }

    private sealed class StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class AsyncStubHttpMessageHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            responder(request, cancellationToken);
    }

    [Fact]
    public async Task BistTradingCalendar_Xu100VerisindeBulunmayanHaftaIciGunu_TatilSayilirVeGelecekYedekTakvimeGecer()
    {
        // 16 Aralık 2026 Çarşamba günü normalde hafta içidir, ancak XU100 serisinde yoksa o gün tatil/kapalı sayılmalı.
        var xu100Days = new HashSet<DateOnly>
        {
            new(2026, 12, 14), // Pazartesi
            new(2026, 12, 15), // Salı
            // 16 Aralık Çarşamba yok
            new(2026, 12, 17), // Perşembe
            new(2026, 12, 18), // Cuma
        };

        Assert.False(BorsaTahmin.Core.Calendar.BistTradingCalendar.IsTradingDay(new DateOnly(2026, 12, 16), xu100Days));
        Assert.False(BistTradingCalendar.IsTradingDay(new DateOnly(2026, 12, 16), xu100Days));
        Assert.False(BorsaTahmin.ML.Features.BistIslemTakvimi.IsTradingDay(new DateOnly(2026, 12, 16), xu100Days));

        // Salı kapanış sonrası (18:10) haber ve ertesi işlem günü Perşembe (17.12) olmalı
        Assert.Equal(
            new DateOnly(2026, 12, 17),
            BistTradingCalendar.AlignNewsPublishTime(new DateTime(2026, 12, 15, 18, 10, 0), new TimeOnly(18, 0), xu100Days));
        Assert.Equal(
            new DateOnly(2026, 12, 17),
            BorsaTahmin.ML.Features.BistIslemTakvimi.ErtesiIslemGunu(new DateOnly(2026, 12, 15), xu100Days));

        // Veride henüz olmayan gelecek hafta içi (21.12 Pazartesi) hafta içi + resmî tatil kuralıyla açık sayılmalı
        Assert.True(BorsaTahmin.Core.Calendar.BistTradingCalendar.IsTradingDay(new DateOnly(2026, 12, 21), xu100Days));
        Assert.Equal(
            new DateOnly(2026, 12, 21),
            BorsaTahmin.ML.Features.BistIslemTakvimi.ErtesiIslemGunu(new DateOnly(2026, 12, 18), xu100Days));

        // DataSyncService NewsCutoffTime ve XU100 takvimini senkronizasyonda uygulamalı
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions
        {
            NewsCutoffTime = new TimeOnly(17, 30),
            Stocks =
            [
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] },
                new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true, Aliases = ["BIST"] },
            ]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);
        await repo.EnsureInitializedAsync(ct);

        var priceProvider = Substitute.For<IPriceProvider>();
        priceProvider.SourceName.Returns("Yahoo Finance");
        priceProvider.FetchPricesAsync("XU100", Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns(xu100Days.Select(d => new PriceBar { Symbol = "XU100", Date = d, Open = 10000, High = 10050, Low = 9950, Close = 10020, AdjClose = 10020, Volume = 1000000 }).ToList());
        priceProvider.FetchPricesAsync("THYAO", Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns([new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 15), Open = 300, High = 305, Low = 298, Close = 304, AdjClose = 304, Volume = 1000 }]);

        var newsProvider = Substitute.For<INewsProvider>();
        newsProvider.SourceName.Returns("RSS");
        newsProvider.FetchNewsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns([
                new NewsItem
                {
                    Symbol = "THYAO",
                    PublishedAt = new DateTime(2026, 12, 15, 17, 45, 0),
                    TradingDay = new DateOnly(2026, 12, 15),
                    Headline = "THYAO yeni hat açılışını duyurdu",
                    Source = "RSS",
                    Url = "https://example.com/xu100-takvim-test"
                }
            ]);

        var sentiment = Substitute.For<ISentimentService>();
        sentiment.PredictSentiment(Arg.Any<string>()).Returns(new SentimentResult(Sentiment.Pozitif, 0.7f, 0.1f, 0.2f));
        var sync = new DataSyncService(repo, priceProvider, [newsProvider], sentiment, appOptions, NullLogger<DataSyncService>.Instance);

        await sync.SyncAsync(ct: ct);

        var saved = await repo.GetRecentNewsAsync("THYAO", 5, ct);
        Assert.Single(saved);
        Assert.Equal(new DateOnly(2026, 12, 17), saved[0].TradingDay);
    }

    [Fact]
    public async Task KapNewsProvider_DogruPostIstegiVeHeaderGonderir_RelatedStocksIleEslesir()
    {
        var ct = TestContext.Current.CancellationToken;
        HttpMethod? capturedMethod = null;
        string? capturedBody = null;
        string? capturedOrigin = null;
        string? capturedReferer = null;

        var handler = new AsyncStubHttpMessageHandler(async (req, token) =>
        {
            capturedMethod = req.Method;
            capturedOrigin = req.Headers.TryGetValues("Origin", out var o) ? o.FirstOrDefault() : null;
            capturedReferer = req.Headers.Referrer?.ToString();
            capturedBody = req.Content is not null ? await req.Content.ReadAsStringAsync(token) : null;

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    [
                      {
                        "basic": {
                          "publishDate": "18.12.2026 14:20:00",
                          "kapTitle": "GARANTİ PORTFÖY YÖNETİMİ A.Ş.",
                          "title": "Pay Alım Satım Bildirimi",
                          "summary": "GARAN payları hakkında açıklama",
                          "stockCodes": "GPY",
                          "relatedStocks": "GARAN, THYAO",
                          "disclosureIndex": 1713999
                        }
                      }
                    ]
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var options = Options.Create(new AppOptions
        {
            Stocks =
            [
                new StockOption { Symbol = "GARAN", Name = "Garanti BBVA" },
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları" }
            ]
        });

        var provider = new KapNewsProvider(
            new HttpClient(handler),
            options,
            NullLogger<KapNewsProvider>.Instance,
            "https://kap.example.test/api");

        var items = await provider.FetchNewsAsync("", ct);

        Assert.Equal(HttpMethod.Post, capturedMethod);
        Assert.Equal("https://www.kap.org.tr", capturedOrigin);
        Assert.Equal("https://www.kap.org.tr/tr/bildirim-sorgu", capturedReferer);
        Assert.NotNull(capturedBody);
        Assert.Contains("\"fromDate\"", capturedBody);
        Assert.Contains("\"mkkMemberOidList\"", capturedBody);

        var item = Assert.Single(items);
        Assert.Equal("GARAN", item.Symbol);
        Assert.Equal("KAP", item.Source);
        Assert.Equal("https://www.kap.org.tr/tr/Bildirim/1713999", item.Url);
    }

    [Fact]
    public async Task KapBasarisizOlunca_DurumMesajiYazilirVeDigerKaynaklarDurmaz()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY"] }]
        });
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);
        await repo.EnsureInitializedAsync(ct);

        var priceProvider = Substitute.For<IPriceProvider>();
        priceProvider.SourceName.Returns("Yahoo Finance");
        priceProvider.FetchPricesAsync("THYAO", Arg.Any<DateOnly?>(), Arg.Any<CancellationToken>())
            .Returns([new PriceBar { Symbol = "THYAO", Date = new DateOnly(2026, 12, 18), Open = 300, High = 305, Low = 298, Close = 304, AdjClose = 304, Volume = 1000 }]);

        var failingKapHandler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var kapProvider = new KapNewsProvider(
            new HttpClient(failingKapHandler),
            appOptions,
            NullLogger<KapNewsProvider>.Instance,
            "https://kap.example.test/fail");

        var rssProvider = Substitute.For<INewsProvider>();
        rssProvider.SourceName.Returns("Finans RSS");
        rssProvider.FetchNewsAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns([new NewsItem { Symbol = "THYAO", PublishedAt = new DateTime(2026, 12, 18, 11, 0, 0), TradingDay = new DateOnly(2026, 12, 18), Headline = "THYAO yeni hat duyurusu", Source = "Finans RSS", Url = "https://example.com/rss-ok" }]);

        var sentiment = Substitute.For<ISentimentService>();
        sentiment.PredictSentiment(Arg.Any<string>()).Returns(new SentimentResult(Sentiment.Pozitif, 0.8f, 0.1f, 0.1f));

        var sync = new DataSyncService(repo, priceProvider, [kapProvider, rssProvider], sentiment, appOptions, NullLogger<DataSyncService>.Instance);
        var report = await sync.SyncAsync(ct: ct);

        Assert.Equal(1, report.NewNewsItems);
        Assert.Contains(report.Warnings, w => w.Contains("KAP bildirim servisi HTTP 503", StringComparison.OrdinalIgnoreCase));

        var statuses = await repo.GetSourceStatusesAsync(ct);
        var kapStatus = Assert.Single(statuses, s => s.Source == "KAP");
        Assert.Contains("503", kapStatus.LastError);
        var rssStatus = Assert.Single(statuses, s => s.Source == "Finans RSS");
        Assert.NotNull(rssStatus.LastSuccessAt);
    }

    [Fact]
    public async Task GdeltNewsProvider_429Yanitinda_RetryAfterBekleyipYenidenDener()
    {
        var ct = TestContext.Current.CancellationToken;
        int attempts = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            attempts++;
            if (attempts == 1)
            {
                var r429 = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                r429.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMilliseconds(120));
                return r429;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "articles": [
                        {
                          "title": "THYAO yeni sefer ağını genişletiyor",
                          "url": "https://example.test/gdelt-retry-ok",
                          "seendate": "20261218T093000Z"
                        }
                      ]
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var options = Options.Create(new AppOptions
        {
            Stocks = [new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları" }]
        });
        var provider = new GdeltNewsProvider(
            new HttpClient(handler),
            options,
            NullLogger<GdeltNewsProvider>.Instance,
            minRequestInterval: TimeSpan.Zero,
            enableRssFallback: false,
            maxRetryAfterDelay: TimeSpan.FromSeconds(2));

        var sw = Stopwatch.StartNew();
        var items = await provider.FetchNewsAsync("THYAO", ct);
        sw.Stop();

        Assert.Equal(2, attempts);
        Assert.True(sw.ElapsedMilliseconds >= 100, $"Retry-After beklemesi kısa kaldı: {sw.ElapsedMilliseconds} ms");
        var item = Assert.Single(items);
        Assert.Equal("THYAO", item.Symbol);
        Assert.Equal("THYAO yeni sefer ağını genişletiyor", item.Headline);
    }
}
