using System.Net;
using System.Text;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Providers;
using BorsaTahmin.Data.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace BorsaTahmin.Tests.Data;

public sealed class TwelveDataPriceProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void ParseBatchQuoteJson_CokluSembolleriVeTryDegeriniAyrıştırır()
    {
        const string json = """
        {
          "AAPL": { "symbol": "AAPL", "close": "230.15", "percent_change": "1.45" },
          "MSFT": { "symbol": "MSFT", "close": "445.80", "percent_change": "-0.62" },
          "SPY":  { "symbol": "SPY",  "close": "592.10", "percent_change": "0.38" },
          "NVDA": { "status": "error", "message": "rate limit" }
        }
        """;

        var (quotes, error) = TwelveDataPriceProvider.ParseBatchQuoteJson(json, usdTryRate: 50m);

        Assert.Null(error);
        Assert.Equal(3, quotes.Count);

        var aapl = quotes.Single(q => q.Symbol == "AAPL");
        Assert.Equal("Twelve Data", aapl.Source);
        Assert.Equal(AssetClass.EquityUs, aapl.AssetClass);
        Assert.Equal(230.15m, aapl.Price);
        Assert.Equal(11507.50m, aapl.PriceTry);
        Assert.Equal(1.45, aapl.ChangePercent);

        var spy = quotes.Single(q => q.Symbol == "SPY");
        Assert.Equal(AssetClass.Etf, spy.AssetClass);
        Assert.Equal("Twelve Data", spy.Source);
    }

    [Fact]
    public async Task FetchUsQuotesAsync_HataliAnahtardaHataFirlatmazVeAnahtariSizdirmaz()
    {
        const string secretKey = "gizli-anahtar-12345";
        Uri? seenUri = null;
        string? seenAuth = null;
        var handler = new FakeHandler(req =>
        {
            seenUri = req.RequestUri;
            seenAuth = req.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(
                    $$"""{"status":"error","message":"apikey {{secretKey}} is invalid"}""",
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var provider = new TwelveDataPriceProvider(new HttpClient(handler), NullLogger<TwelveDataPriceProvider>.Instance);
        var (quotes, error) = await provider.FetchUsQuotesAsync(secretKey, usdTryRate: 50m, Ct);

        Assert.NotNull(seenUri);
        Assert.DoesNotContain("apikey=", seenUri!.Query, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(secretKey, seenUri.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal($"apikey {secretKey}", seenAuth);

        Assert.Empty(quotes);
        Assert.NotNull(error);
        Assert.DoesNotContain(secretKey, error, StringComparison.Ordinal);
        Assert.Contains("***", error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TestConnectionAsync_BasariVeHataDurumlariniDoner()
    {
        Uri? okUri = null;
        string? okAuth = null;
        var okHandler = new FakeHandler(req =>
        {
            okUri = req.RequestUri;
            okAuth = req.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"price":"230.15"}""", Encoding.UTF8, "application/json")
            };
        });
        var okProvider = new TwelveDataPriceProvider(new HttpClient(okHandler), NullLogger<TwelveDataPriceProvider>.Instance);
        var (ok, okMessage) = await okProvider.TestConnectionAsync("ornek-key", Ct);

        Assert.True(ok);
        Assert.NotNull(okUri);
        Assert.DoesNotContain("apikey=", okUri!.Query, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("apikey ornek-key", okAuth);
        Assert.Contains("$230,15", okMessage);
        Assert.Contains("başarılı", okMessage, StringComparison.OrdinalIgnoreCase);

        var errHandler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"status":"error","message":"API key invalid"}""", Encoding.UTF8, "application/json")
        });
        var errProvider = new TwelveDataPriceProvider(new HttpClient(errHandler), NullLogger<TwelveDataPriceProvider>.Instance);
        var (fail, failMessage) = await errProvider.TestConnectionAsync("bozuk-key", Ct);

        Assert.False(fail);
        Assert.Contains("API key invalid", failMessage);
        Assert.DoesNotContain("bozuk-key", failMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MultiAssetMarketDataService_AnahtarVarsaTwelveDataYoksaYahooKullanir()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(Ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions { Stocks = [] });
        var marketRepo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);
        await marketRepo.EnsureInitializedAsync(Ct);

        var wealthRepo = Substitute.For<IWealthRepository>();
        List<AssetQuote> savedQuotes = [];
        wealthRepo.UpsertAssetQuotesAsync(Arg.Do<IEnumerable<AssetQuote>>(q => savedQuotes = q.ToList()), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var tcmb = new TcmbFxProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                <?xml version="1.0" encoding="UTF-8"?>
                <Tarih_Date Date="19.12.2026">
                  <Currency Kod="USD"><ForexSelling>50.0000</ForexSelling></Currency>
                </Tarih_Date>
                """,
                Encoding.UTF8,
                "application/xml")
        })), NullLogger<TcmbFxProvider>.Instance);

        var crypto = new CryptoPriceProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))), NullLogger<CryptoPriceProvider>.Instance);

        var global = new GlobalAssetPriceProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                {"chart":{"result":[{"meta":{"regularMarketPrice":225.00,"regularMarketPreviousClose":220.00}}]}}
                """,
                Encoding.UTF8,
                "application/json")
        })), NullLogger<GlobalAssetPriceProvider>.Instance);

        var twelve = new TwelveDataPriceProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """
                {"AAPL":{"symbol":"AAPL","close":"231.50","percent_change":"2.00"}}
                """,
                Encoding.UTF8,
                "application/json")
        })), NullLogger<TwelveDataPriceProvider>.Instance);

        var registry = new SystemApiProviderRegistry([twelve]);
        var apiStore = Substitute.For<ISecureApiConnectionStore>();
        var service = new MultiAssetMarketDataService(
            wealthRepo, marketRepo, tcmb, crypto, global, registry, apiStore, appOptions, NullLogger<MultiAssetMarketDataService>.Instance);

        // 1) Anahtar yok -> Yahoo Finance kullanılır
        apiStore.ResolveSystemApiKeyAsync(TwelveDataPriceProvider.ApiKeyEnvName, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>(null));

        var reportNoKey = await service.SyncQuotesAndFxAsync(Ct);
        Assert.DoesNotContain("Twelve Data", reportNoKey.ActiveSources);
        Assert.Equal("Yahoo Finance", savedQuotes.Single(q => q.Symbol == "AAPL").Source);

        // 2) Anahtar var -> Twelve Data AAPL kaydını üzerine yazar
        apiStore.ResolveSystemApiKeyAsync(TwelveDataPriceProvider.ApiKeyEnvName, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromResult<string?>("aktif-anahtar"));

        var reportWithKey = await service.SyncQuotesAndFxAsync(Ct);
        Assert.Contains("Twelve Data", reportWithKey.ActiveSources);
        var aapl = savedQuotes.Single(q => q.Symbol == "AAPL");
        Assert.Equal("Twelve Data", aapl.Source);
        Assert.Equal(231.50m, aapl.Price);
        Assert.Equal(11575.00m, aapl.PriceTry);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    private sealed class SimpleFactory(DbContextOptions<BorsaDbContext> options) : IDbContextFactory<BorsaDbContext>
    {
        public BorsaDbContext CreateDbContext() => new(options);
    }
}
