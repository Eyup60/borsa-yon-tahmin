using System.Diagnostics;
using System.Net;
using System.Text;
using BorsaTahmin.App;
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
}
