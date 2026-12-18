using System.Net;
using System.Text;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Providers;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Tests.Data;

public sealed class WealthDataTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "borsa-wealth-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task Migrations_AddMultiAssetWealth_ModelGuncelVeKatalogEklenir()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using var db = new BorsaDbContext(dbOptions);

        Assert.False(db.Database.HasPendingModelChanges());
        await db.Database.MigrateAsync(ct);

        var applied = (await db.Database.GetAppliedMigrationsAsync(ct)).ToList();
        Assert.Contains("20261218100000_AddMultiAssetWealth", applied);

        var opt = Options.Create(new AppOptions { UserDataDirectory = _tempDir });
        var repo = new SqliteWealthRepository(new SimpleFactory(dbOptions), opt);
        await repo.EnsureSeedCatalogAsync(ct);

        var assets = await repo.GetAssetsAsync(ct);
        Assert.Contains(assets, a => a.Symbol == "XAU_GR" && a.AssetClass == AssetClass.Gold);
        Assert.Contains(assets, a => a.Symbol == "AAPL" && a.AssetClass == AssetClass.EquityUs);
        Assert.Contains(assets, a => a.Symbol == "BTC" && a.AssetClass == AssetClass.Crypto);
        Assert.Contains(assets, a => a.Symbol == "MEVDUAT_TL" && a.AssetClass == AssetClass.TermDeposit);
        Assert.Contains(assets, a => a.Symbol == "BES_STANDART" && a.AssetClass == AssetClass.BesOks);
        Assert.Contains(assets, a => a.Symbol == "AFT" && a.AssetClass == AssetClass.FundTefas);
    }

    [Fact]
    public void WealthCalculators_CokluParaBirimiTarihselKurKilidiMevduatVeBesHesaplar()
    {
        // Vadeli Mevduat: 100.000 TL, %45 yıllık, 32 gün, %10 stopaj
        var deposit = WealthCalculators.CalculateTermDepositNetReturn(100_000m, 45m, 32, 10m);
        Assert.Equal(3_945.21m, deposit.GrossInterest);
        Assert.Equal(394.52m, deposit.WithholdingTax);
        Assert.Equal(3_550.69m, deposit.NetInterest);
        Assert.Equal(103_550.69m, deposit.MaturityTotal);

        // BES: 10.000 TL katkı payı -> %30 = 3.000 TL devlet katkısı
        var bes = WealthCalculators.CalculateBesSummary(10_000m, 30m);
        Assert.Equal(3_000m, bes.StateContribution);
        Assert.Equal(13_000m, bes.TotalAmount);

        // Tarihsel kur kilidi testi: AAPL 1 adet @ 200$ (kur 40 TL = 8.000 TL) + 1 adet @ 220$ (kur 50 TL = 11.000 TL)
        // Güncel fiyat = 230$, güncel kur = 52 TL -> Değer = 460$ = 23.920 TL
        // Orijinal USD K/Z = 460 - 420 = +40$ (%9.52)
        // TL K/Z = 23.920 - 19.000 = +4.920 TL (kur artışı dahil!)
        var portfolioId = Guid.NewGuid();
        var assetId = Guid.NewGuid();
        var asset = new WealthAsset { Id = assetId, Symbol = "AAPL", Name = "Apple", AssetClass = AssetClass.EquityUs, Currency = "USD" };

        var txs = new List<WealthTransaction>
        {
            new()
            {
                Id = Guid.NewGuid(), PortfolioId = portfolioId, AssetId = assetId, TransactionType = WealthTransactionType.Buy,
                Quantity = 1m, UnitPrice = 200m, TransactionCurrency = "USD", FxRateToTry = 40m, ExecutedAtUtc = DateTime.UtcNow.AddDays(-30)
            },
            new()
            {
                Id = Guid.NewGuid(), PortfolioId = portfolioId, AssetId = assetId, TransactionType = WealthTransactionType.Buy,
                Quantity = 1m, UnitPrice = 220m, TransactionCurrency = "USD", FxRateToTry = 50m, ExecutedAtUtc = DateTime.UtcNow.AddDays(-1)
            }
        };

        var quotes = new Dictionary<string, AssetQuote>(StringComparer.OrdinalIgnoreCase)
        {
            ["AAPL"] = new AssetQuote { Symbol = "AAPL", Currency = "USD", Price = 230m, PriceTry = 230m * 52m }
        };
        var fx = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["USD"] = 52m };

        var holdings = WealthCalculators.ComputeHoldings(txs, new Dictionary<Guid, WealthAsset> { [assetId] = asset }, quotes, fx);
        var aapl = Assert.Single(holdings);
        Assert.Equal(2m, aapl.TotalQuantity);
        Assert.Equal(210m, aapl.AvgCostNative);
        Assert.Equal(9_500m, aapl.AvgCostTry);
        Assert.Equal(460m, aapl.MarketValueNative);
        Assert.Equal(23_920m, aapl.MarketValueTry);
        Assert.Equal(40m, aapl.UnrealizedPnlNative);
        Assert.Equal(4_920m, aapl.UnrealizedPnlTry);
    }

    [Fact]
    public async Task Providers_TcmbXmlBtcTurkBinanceVeAltinTuretimiCalisir()
    {
        var ct = TestContext.Current.CancellationToken;
        const string tcmbXml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <Tarih_Date Tarih="18.12.2026" Date="12/18/2026">
              <Currency Kod="USD"><Unit>1</Unit><ForexSelling>51.3000</ForexSelling></Currency>
              <Currency Kod="EUR"><Unit>1</Unit><ForexSelling>54.2000</ForexSelling></Currency>
              <Currency Kod="GBP"><Unit>1</Unit><ForexSelling>65.1000</ForexSelling></Currency>
            </Tarih_Date>
            """;

        var tcmbRates = TcmbFxProvider.ParseTodayXml(tcmbXml);
        Assert.Equal(3, tcmbRates.Count);
        Assert.Equal(51.3000m, Assert.Single(tcmbRates, r => r.BaseCurrency == "USD").Rate);

        // BtcTurk arızalanırsa Binance yedeğine geçip USDTRY ile çarpmalı
        const string binanceJson = """
            [
              {"symbol":"BTCUSDT","price":"100000.00"},
              {"symbol":"ETHUSDT","price":"3500.00"}
            ]
            """;
        var handler = new StubHttpMessageHandler(req =>
        {
            if (req.RequestUri?.Host == "api.btcturk.com")
            {
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(binanceJson, Encoding.UTF8, "application/json")
            };
        });

        var cryptoProvider = new CryptoPriceProvider(new HttpClient(handler), NullLogger<CryptoPriceProvider>.Instance);
        var cryptoQuotes = await cryptoProvider.FetchQuotesAsync(50m, ct);
        Assert.Contains(cryptoQuotes, q => q.Symbol == "BTC" && q.PriceTry == 5_000_000m);
        Assert.Contains(cryptoQuotes, q => q.Symbol == "USDT" && q.PriceTry == 50m);

        // GC=F -> XAU_GR, XAU_CEYREK, XAU_TAM, ALTIN.S1 türetimi
        var goldQuotes = GlobalAssetPriceProvider.DeriveGoldQuotes(3110.34768m, 50m, 1.25);
        var gram = Assert.Single(goldQuotes, g => g.Symbol == "XAU_GR");
        Assert.Equal(5_000m, gram.PriceTry);
        Assert.Equal(50m, Assert.Single(goldQuotes, g => g.Symbol == "ALTIN.S1").PriceTry);
    }

    [Fact]
    public async Task SecureApiConnectionStore_Aes256GcmIleSifrelerVeReadOnlyZorunluKilar()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);

        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var db = new BorsaDbContext(dbOptions))
        {
            await db.Database.MigrateAsync(ct);
        }

        var store = new SecureApiConnectionStore(
            new SimpleFactory(dbOptions),
            Options.Create(new AppOptions { UserDataDirectory = _tempDir }));

        // Read-Only onayı olmadan kullanıcı borsa anahtarı reddedilmeli
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            store.SaveConnectionAsync("user@test.com", "Binance", ApiConnectionScope.UserExchangeReadOnly, "KEY1234567890", "SECRET_XYZ", isReadOnlyConfirmed: false, ct));

        var saved = await store.SaveConnectionAsync(
            "user@test.com", "Binance", ApiConnectionScope.UserExchangeReadOnly,
            "my-public-api-key-9988", "super-secret-value-123", isReadOnlyConfirmed: true, ct);

        Assert.Equal("my-p••••9988", saved.MaskedKey);
        Assert.DoesNotContain("super-secret-value-123", saved.EncryptedPayload);
        Assert.DoesNotContain("my-public-api-key-9988", saved.EncryptedPayload);

        var decrypted = await store.DecryptConnectionAsync("user@test.com", saved.Id, ct);
        Assert.NotNull(decrypted);
        Assert.Equal("my-public-api-key-9988", decrypted.ApiKey);
        Assert.Equal("super-secret-value-123", decrypted.ApiSecret);
        Assert.True(decrypted.IsReadOnlyConfirmed);
    }

    [Fact]
    public async Task WealthCalculators_KismiCekimFarkliDovizVeBorcSiralamasiDogruCalisir()
    {
        var ct = TestContext.Current.CancellationToken;
        // BES kısmi çekim (%40 çekilirse devlet katkısı %60 kalmalı) ve USD varlıkta TRY maliyet dönüşümü
        var portfolioId = Guid.NewGuid();
        var besId = Guid.NewGuid();
        var aaplId = Guid.NewGuid();
        var assets = new Dictionary<Guid, WealthAsset>
        {
            [besId] = new() { Id = besId, Symbol = "BES_STANDART", Name = "BES", AssetClass = AssetClass.BesOks, Currency = "TRY" },
            [aaplId] = new() { Id = aaplId, Symbol = "AAPL", Name = "Apple", AssetClass = AssetClass.EquityUs, Currency = "USD" },
        };

        var fx = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["USD"] = 50m };
        var txs = new List<WealthTransaction>
        {
            new()
            {
                Id = Guid.NewGuid(), PortfolioId = portfolioId, AssetId = besId, TransactionType = WealthTransactionType.Deposit,
                Quantity = 10_000m, UnitPrice = 1m, TransactionCurrency = "TRY", FxRateToTry = 1m, StateContributionRate = 30m,
                ExecutedAtUtc = DateTime.UtcNow.AddDays(-5)
            },
            new()
            {
                Id = Guid.NewGuid(), PortfolioId = portfolioId, AssetId = besId, TransactionType = WealthTransactionType.Withdraw,
                Quantity = 4_000m, UnitPrice = 1m, TransactionCurrency = "TRY", FxRateToTry = 1m,
                ExecutedAtUtc = DateTime.UtcNow.AddDays(-1)
            },
            new()
            {
                Id = Guid.NewGuid(), PortfolioId = portfolioId, AssetId = aaplId, TransactionType = WealthTransactionType.Buy,
                Quantity = 1m, UnitPrice = 10_000m, TransactionCurrency = "TRY", FxRateToTry = 1m,
                ExecutedAtUtc = DateTime.UtcNow.AddDays(-2)
            }
        };

        var holdings = WealthCalculators.ComputeHoldings(txs, assets, new Dictionary<string, AssetQuote>(), fx);
        var bes = Assert.Single(holdings, h => h.Symbol == "BES_STANDART");
        Assert.Equal(6_000m, bes.TotalQuantity);
        Assert.Equal(1_800m, bes.StateContributionTry);

        var aapl = Assert.Single(holdings, h => h.Symbol == "AAPL");
        Assert.Equal(200m, aapl.AvgCostNative);

        // Binance kur 0 iken sahte 1:1 TL fiyat üretmemeli
        Assert.Empty(CryptoPriceProvider.ParseBinanceJson("""[{"symbol":"BTCUSDT","price":"100000.00"}]""", usdTryRate: 0m));

        // Borç sıralaması sayısal olmalı ve anapara bitince kalan taksit sıfırlanmalı
        await using var conn = new SqliteConnection("Data Source=:memory:");
        await conn.OpenAsync(ct);
        var dbOptions = new DbContextOptionsBuilder<BorsaDbContext>().UseSqlite(conn).Options;
        await using (var db = new BorsaDbContext(dbOptions))
        {
            await db.Database.MigrateAsync(ct);
        }

        var repo = new SqliteWealthRepository(new SimpleFactory(dbOptions), Options.Create(new AppOptions { UserDataDirectory = _tempDir }));
        var p = await repo.EnsureDefaultPortfolioAsync("borc@test.com", ct);
        var due = DateOnly.FromDateTime(DateTime.Today.AddMonths(1));
        await repo.AddLiabilityAsync(new WealthLiability { UserEmail = "borc@test.com", PortfolioId = p.Id, Title = "Küçük", Currency = "TRY", PrincipalAmount = 9_000m, RemainingInstallments = 3, MonthlyPayment = 3_000m, NextPaymentDate = due }, ct);
        var big = await repo.AddLiabilityAsync(new WealthLiability { UserEmail = "borc@test.com", PortfolioId = p.Id, Title = "Büyük", Currency = "TRY", PrincipalAmount = 100_000m, RemainingInstallments = 5, MonthlyPayment = 100_000m, NextPaymentDate = due }, ct);

        var ordered = await repo.GetLiabilitiesAsync("borc@test.com", ct);
        Assert.Equal("Büyük", ordered[0].Title);
        Assert.Equal("Küçük", ordered[1].Title);

        await repo.PayLiabilityInstallmentAsync(big.Id, ct);
        var updatedBig = (await repo.GetLiabilitiesAsync("borc@test.com", ct)).First(l => l.Id == big.Id);
        Assert.Equal(0m, updatedBig.PrincipalAmount);
        Assert.Equal(0, updatedBig.RemainingInstallments);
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
}
