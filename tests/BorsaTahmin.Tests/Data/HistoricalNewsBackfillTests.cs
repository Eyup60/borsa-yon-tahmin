using System.Net;
using System.Text;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace BorsaTahmin.Tests.Data;

public sealed class HistoricalNewsBackfillTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"borsa-history-test-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public async Task FetchAsync_CsvYazmaVeArchiveImport_GecmisHaberVeDailySentimentDoldurur()
    {
        var ct = TestContext.Current.CancellationToken;
        Directory.CreateDirectory(_tempDir);

        var handler = new FakeHistoricalHttpHandler();
        using var http = new HttpClient(handler);
        var options = Options.Create(new AppOptions
        {
            UserDataDirectory = _tempDir,
            NewsCutoffTime = new TimeOnly(18, 0),
            Stocks =
            [
                new StockOption { Symbol = "THYAO", Name = "Türk Hava Yolları", Aliases = ["THY", "Türk Hava Yolları"] },
                new StockOption { Symbol = "XU100", Name = "BIST 100", IsIndex = true }
            ]
        });

        var backfill = new HistoricalNewsBackfillService(
            http,
            options,
            NullLogger<HistoricalNewsBackfillService>.Instance,
            requestDelay: TimeSpan.Zero,
            bistCompaniesUrl: "https://kap.test/bist-sirketler",
            kapCriteriaUrl: "https://kap.test/byCriteria",
            googleNewsBaseUrl: "https://news.test/rss/search");

        var result = await backfill.FetchAsync(new DateOnly(2026, 3, 1), new DateOnly(2026, 3, 15), ct: ct);

        Assert.Equal(2, result.KapCount);
        Assert.Equal(2, result.GoogleNewsCount);
        Assert.Equal(4, result.Items.Count);
        Assert.Empty(result.Warnings);

        var kapBeforeCutoff = result.Items.First(x => x.Url.EndsWith("/1001", StringComparison.Ordinal));
        var kapAfterCutoff = result.Items.First(x => x.Url.EndsWith("/1002", StringComparison.Ordinal));
        Assert.Equal("THYAO", kapBeforeCutoff.Symbol);
        Assert.Equal(new DateOnly(2026, 3, 9), kapBeforeCutoff.TradingDay);
        Assert.Equal(new DateOnly(2026, 3, 10), kapAfterCutoff.TradingDay);

        var googleStockItem = result.Items.First(x => x.Url.Contains("article-1", StringComparison.Ordinal));
        Assert.DoesNotContain("- Anadolu Ajansı", googleStockItem.Headline, StringComparison.Ordinal);
        Assert.Equal("Anadolu Ajansı", googleStockItem.Source);
        Assert.Equal("THYAO", googleStockItem.Symbol);

        var googleMacroItem = result.Items.First(x => x.Url.Contains("macro-1", StringComparison.Ordinal));
        Assert.Null(googleMacroItem.Symbol);
        Assert.Equal(new DateOnly(2026, 3, 12), googleMacroItem.TradingDay);

        var csvPath = Path.Combine(_tempDir, "gecmis-arsiv.csv");
        await HistoricalNewsBackfillService.WriteCsvArchiveAsync(csvPath, result.Items, ct);
        Assert.True(File.Exists(csvPath));

        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);
        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var repo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), options);

        var fakeSentiment = Substitute.For<ISentimentService>();
        fakeSentiment.PredictSentiment(Arg.Any<string>())
            .Returns(ci => new SentimentResult(
                ci.ArgAt<string>(0).Contains("artış", StringComparison.OrdinalIgnoreCase) ? Sentiment.Pozitif : Sentiment.Negatif,
                0.75f,
                0.15f,
                0.10f));

        var importer = new NewsArchiveImporter(repo, options, fakeSentiment);
        var importResult = await importer.ImportAsync(csvPath, ct);

        Assert.Equal(4, importResult.InsertedCount);
        Assert.Equal(0, importResult.ErrorCount);
        Assert.True(importResult.UpdatedSentimentDays >= 3);

        var dailySentiments = await repo.GetDailySentimentsAsync("THYAO", new DateOnly(2026, 3, 1), ct);
        Assert.Contains(dailySentiments, d => d.TradingDay == new DateOnly(2026, 3, 9) && d.NewsCount > 0 && d.Score != 0);
        Assert.Contains(dailySentiments, d => d.TradingDay == new DateOnly(2026, 3, 10) && d.NewsCount > 0);
        Assert.Contains(dailySentiments, d => d.TradingDay == new DateOnly(2026, 3, 12) && d.NewsCount == 1);
    }

    private sealed class FakeHistoricalHttpHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? "";
            if (url.Contains("bist-sirketler", StringComparison.OrdinalIgnoreCase))
            {
                const string html = """
                    <script>self.__next_f.push([1,"{\"mkkMemberOid\":\"4028e4a240f2ef470141167b777b0437\",\"stockCode\":\"THYAO\"}"])</script>
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(html, Encoding.UTF8, "text/html")
                };
            }

            if (url.Contains("byCriteria", StringComparison.OrdinalIgnoreCase))
            {
                var body = request.Content is not null ? await request.Content.ReadAsStringAsync(cancellationToken) : "";
                Assert.Contains("4028e4a240f2ef470141167b777b0437", body, StringComparison.Ordinal);

                const string kapJson = """
                    [
                      {
                        "publishDate": "09.03.2026 14:15:00",
                        "subject": "Özel Durum Açıklaması",
                        "summary": "Yolcu sayısında güçlü artış kaydedildi",
                        "disclosureIndex": 1001
                      },
                      {
                        "publishDate": "09.03.2026 18:30:00",
                        "subject": "Finansal Rapor",
                        "summary": "Çeyreklik bilanço açıklandı",
                        "disclosureIndex": 1002
                      }
                    ]
                    """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(kapJson, Encoding.UTF8, "application/json")
                };
            }

            if (url.Contains("news.test/rss/search", StringComparison.OrdinalIgnoreCase))
            {
                var decoded = Uri.UnescapeDataString(url);
                var xml = decoded.Contains("THYAO", StringComparison.Ordinal)
                    ? """
                      <rss version="2.0"><channel>
                        <item>
                          <title>THYAO yeni hat yatırımlarında artış açıkladı - Anadolu Ajansı</title>
                          <link>https://haber.test/article-1</link>
                          <pubDate>Tue, 10 Mar 2026 09:00:00 GMT</pubDate>
                          <source>Anadolu Ajansı</source>
                        </item>
                      </channel></rss>
                      """
                    : """
                      <rss version="2.0"><channel>
                        <item>
                          <title>Borsa İstanbul güne yatay başladı - BloombergHT</title>
                          <link>https://haber.test/macro-1</link>
                          <pubDate>Thu, 12 Mar 2026 07:30:00 GMT</pubDate>
                          <source>BloombergHT</source>
                        </item>
                      </channel></rss>
                      """;
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(xml, Encoding.UTF8, "application/xml")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }
    }

    private sealed class SimpleFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }
}
