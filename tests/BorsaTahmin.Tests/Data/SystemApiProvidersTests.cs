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

public sealed class SystemApiProvidersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void CoinGeckoPriceProvider_SimplePriceJsonAyristirir()
    {
        const string json = """
        {
          "bitcoin":  { "try": 3250000.50, "usd": 65000.10, "try_24h_change": 2.34 },
          "ethereum": { "try": 160000.00,  "usd": 3200.00,  "usd_24h_change": -1.15 }
        }
        """;

        var (quotes, error) = CoinGeckoPriceProvider.ParseSimplePriceJson(json, currentUsdTry: 50m);

        Assert.Null(error);
        Assert.Equal(2, quotes.Count);

        var btc = quotes.Single(q => q.Symbol == "BTC");
        Assert.Equal("CoinGecko", btc.Source);
        Assert.Equal(AssetClass.Crypto, btc.AssetClass);
        Assert.Equal(65000.10m, btc.Price);
        Assert.Equal(3250000.50m, btc.PriceTry);
        Assert.Equal(2.34, btc.ChangePercent);

        var eth = quotes.Single(q => q.Symbol == "ETH");
        Assert.Equal(-1.15, eth.ChangePercent);
    }

    [Fact]
    public async Task CoinGeckoPriceProvider_TestVeProFallbackCalisir()
    {
        var seenUrls = new List<string>();
        var handler = new FakeHandler(req =>
        {
            seenUrls.Add(req.RequestUri!.Host);
            if (req.RequestUri.Host == "api.coingecko.com")
            {
                return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                {
                    Content = new StringContent("""{"status":{"error_message":"invalid demo key"}}""", Encoding.UTF8, "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"bitcoin":{"usd":64500.25}}""", Encoding.UTF8, "application/json")
            };
        });

        var provider = new CoinGeckoPriceProvider(new HttpClient(handler), NullLogger<CoinGeckoPriceProvider>.Instance);
        var result = await provider.TestConnectionAsync("pro-secret-key", ct: Ct);

        Assert.True(result.Ok);
        Assert.Contains("$64.500,25", result.Message);
        Assert.Equal(["api.coingecko.com", "pro-api.coingecko.com"], seenUrls);
    }

    [Fact]
    public async Task ExchangeRateApiProvider_TersOranHesaplarVeAnahtariMaskeler()
    {
        const string json = """
        {
          "result": "success",
          "conversion_rates": {
            "USD": 0.02,
            "EUR": 0.0181818,
            "GBP": 0.015625,
            "CHF": 0.0175439
          }
        }
        """;

        var (rates, error) = ExchangeRateApiProvider.ParseLatestTryJson(json, new DateOnly(2026, 12, 20));
        Assert.Null(error);
        Assert.Equal(4, rates.Count);
        Assert.Equal(50.00m, rates.Single(r => r.BaseCurrency == "USD").Rate);
        Assert.Equal("ExchangeRate-API", rates.Single(r => r.BaseCurrency == "USD").Source);

        const string secret = "er-gizli-99999";
        Uri? seenUri = null;
        string? seenAuth = null;
        var errHandler = new FakeHandler(req =>
        {
            seenUri = req.RequestUri;
            seenAuth = req.Headers.Authorization?.ToString();
            return new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent($$"""{"result":"error","error-type":"invalid-key {{secret}}"}""", Encoding.UTF8, "application/json")
            };
        });
        var provider = new ExchangeRateApiProvider(new HttpClient(errHandler), NullLogger<ExchangeRateApiProvider>.Instance);
        var testResult = await provider.TestConnectionAsync(secret, ct: Ct);

        Assert.NotNull(seenUri);
        Assert.DoesNotContain(secret, seenUri!.AbsoluteUri, StringComparison.Ordinal);
        Assert.Equal($"Bearer {secret}", seenAuth);

        Assert.False(testResult.Ok);
        Assert.DoesNotContain(secret, testResult.Message, StringComparison.Ordinal);
        Assert.Contains("***", testResult.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void TcmbEvdsFxProvider_EnSonGecerliKuruAlir()
    {
        const string json = """
        {
          "totalCount": 2,
          "items": [
            { "Tarih": "18-12-2026", "TP_DK_USD_S_YTL": "50.10", "TP_DK_EUR_S_YTL": "54.20" },
            { "Tarih": "19-12-2026", "TP_DK_USD_S_YTL": "51.35", "TP_DK_EUR_S_YTL": "" }
          ]
        }
        """;

        var (rates, error) = TcmbEvdsFxProvider.ParseEvdsJson(json);
        Assert.Null(error);
        Assert.Equal(2, rates.Count);

        var usd = rates.Single(r => r.BaseCurrency == "USD");
        Assert.Equal(51.35m, usd.Rate);
        Assert.Equal(new DateOnly(2026, 12, 19), usd.RateDate);
        Assert.Equal("TCMB EVDS", usd.Source);

        // 19-12 boş olduğu için 18-12 EUR değeri korunmalı
        var eur = rates.Single(r => r.BaseCurrency == "EUR");
        Assert.Equal(54.20m, eur.Rate);
    }

    [Fact]
    public async Task InstitutionalApiKeyProvider_BicimDogrular()
    {
        var matriks = new InstitutionalApiKeyProvider(InstitutionalApiKeyProvider.MatriksKeyEnvName, "Matriks");

        var shortRes = await matriks.TestConnectionAsync("123", ct: Ct);
        Assert.False(shortRes.Ok);

        var okRes = await matriks.TestConnectionAsync("matriks-demo-key", ct: Ct);
        Assert.True(okRes.Ok);
        Assert.Contains("Matriks", okRes.Message);
        Assert.Contains("mTLS", okRes.Message);
    }

    [Fact]
    public async Task MultiAssetMarketDataService_TumKayitliSaglayicilariOncelikSirasiylaKullanir()
    {
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(Ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        var appOptions = Options.Create(new AppOptions { Stocks = [] });
        var marketRepo = new SqliteMarketDataRepository(new SimpleFactory(dbOptions), appOptions);
        await marketRepo.EnsureInitializedAsync(Ct);

        var wealthRepo = Substitute.For<IWealthRepository>();
        List<AssetQuote> savedQuotes = [];
        List<FxRate> savedFx = [];
        wealthRepo.UpsertAssetQuotesAsync(Arg.Do<IEnumerable<AssetQuote>>(q => savedQuotes = q.ToList()), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);
        wealthRepo.UpsertFxRatesAsync(Arg.Do<IEnumerable<FxRate>>(f => savedFx = f.ToList()), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

        var tcmbXml = new TcmbFxProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                """<Tarih_Date Date="19.12.2026"><Currency Kod="USD"><ForexSelling>49.0000</ForexSelling></Currency></Tarih_Date>""",
                Encoding.UTF8, "application/xml")
        })), NullLogger<TcmbFxProvider>.Instance);

        var cryptoFree = new CryptoPriceProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound))), NullLogger<CryptoPriceProvider>.Instance);
        var globalFree = new GlobalAssetPriceProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"chart":{"result":[{"meta":{"regularMarketPrice":220.00,"regularMarketPreviousClose":218.00}}]}}""", Encoding.UTF8, "application/json")
        })), NullLogger<GlobalAssetPriceProvider>.Instance);

        var twelve = new TwelveDataPriceProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"AAPL":{"symbol":"AAPL","close":"235.00","percent_change":"1.5"}}""", Encoding.UTF8, "application/json")
        })), NullLogger<TwelveDataPriceProvider>.Instance);

        var coinGecko = new CoinGeckoPriceProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"bitcoin":{"try":3300000,"usd":64000,"try_24h_change":3.1}}""", Encoding.UTF8, "application/json")
        })), NullLogger<CoinGeckoPriceProvider>.Instance);

        var exchangeRate = new ExchangeRateApiProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"result":"success","conversion_rates":{"USD":0.0199}}""", Encoding.UTF8, "application/json")
        })), NullLogger<ExchangeRateApiProvider>.Instance);

        var evds = new TcmbEvdsFxProvider(new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"items":[{"Tarih":"19-12-2026","TP_DK_USD_S_YTL":"51.50"}]}""", Encoding.UTF8, "application/json")
        })), NullLogger<TcmbEvdsFxProvider>.Instance);

        var registry = new SystemApiProviderRegistry([twelve, coinGecko, exchangeRate, evds]);
        var apiStore = Substitute.For<ISecureApiConnectionStore>();
        apiStore.ResolveSystemApiKeyAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns("dummy-key");

        var service = new MultiAssetMarketDataService(
            wealthRepo, marketRepo, tcmbXml, cryptoFree, globalFree, registry, apiStore, appOptions, NullLogger<MultiAssetMarketDataService>.Instance);

        var report = await service.SyncQuotesAndFxAsync(Ct);

        Assert.Contains("TCMB EVDS", report.ActiveSources);
        Assert.Contains("CoinGecko", report.ActiveSources);
        Assert.Contains("Twelve Data", report.ActiveSources);

        // TCMB EVDS Priority=20 > ExchangeRate-API Priority=10
        Assert.Equal("TCMB EVDS", savedFx.Single(f => f.BaseCurrency == "USD").Source);
        Assert.Equal(51.50m, savedFx.Single(f => f.BaseCurrency == "USD").Rate);
        Assert.Equal("CoinGecko", savedQuotes.Single(q => q.Symbol == "BTC").Source);
        Assert.Equal("Twelve Data", savedQuotes.Single(q => q.Symbol == "AAPL").Source);
        Assert.Equal(235.00m * 51.50m, savedQuotes.Single(q => q.Symbol == "AAPL").PriceTry);
    }

    [Fact]
    public void OsProtectedMasterKeyStore_EskiAnahtariKorurVePlatformKorumasiUygular()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"borsa-key-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        try
        {
            var rawPath = Path.Combine(dir, "wealth-key.bin");
            var legacyRaw = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();
            File.WriteAllBytes(rawPath, legacyRaw);

            OsProtectedMasterKeyStore.ClearCacheForTests();
            var loadedRaw = OsProtectedMasterKeyStore.GetOrCreateKey("wealth-test", rawPath, legacyIsBase64Text: false);
            Assert.Equal(legacyRaw, loadedRaw);

            // Cache temizlendiğinde aynı anahtar tekrar okunabilmeli
            OsProtectedMasterKeyStore.ClearCacheForTests();
            var reloadedRaw = OsProtectedMasterKeyStore.GetOrCreateKey("wealth-test", rawPath, legacyIsBase64Text: false);
            Assert.Equal(legacyRaw, reloadedRaw);

            if (OperatingSystem.IsWindows())
            {
                var content = File.ReadAllText(rawPath, Encoding.UTF8);
                Assert.StartsWith("dpapi-v1:", content, StringComparison.Ordinal);
            }
            else
            {
                var mode = File.GetUnixFileMode(rawPath);
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, mode);
            }

            // Base64 eski auth anahtarı geçişi
            var b64Path = Path.Combine(dir, "auth-master.key");
            var legacyAuth = Enumerable.Range(10, 32).Select(i => (byte)i).ToArray();
            File.WriteAllText(b64Path, Convert.ToBase64String(legacyAuth), Encoding.UTF8);

            OsProtectedMasterKeyStore.ClearCacheForTests();
            var loadedAuth = OsProtectedMasterKeyStore.GetOrCreateKey("auth-test", b64Path, legacyIsBase64Text: true);
            Assert.Equal(legacyAuth, loadedAuth);
        }
        finally
        {
            OsProtectedMasterKeyStore.ClearCacheForTests();
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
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
