using System.Net;
using System.Security.Cryptography;
using System.Text;
using BorsaTahmin.Data.Providers;
using Microsoft.Extensions.Logging.Abstractions;

namespace BorsaTahmin.Tests.Data;

public sealed class CryptoExchangeProvidersTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BinanceExchangeProvider_RiskliYetkileriReddederVeBakiyeSorgulamaz()
    {
        const string apiKey = "bn-test-key-123456";
        const string apiSecret = "bn-test-secret-abcdef";
        var seenPaths = new List<string>();
        string? seenHeaderKey = null;

        var handler = new FakeHandler(req =>
        {
            seenPaths.Add(req.RequestUri!.AbsolutePath);
            seenHeaderKey = req.Headers.GetValues("X-MBX-APIKEY").FirstOrDefault();

            Assert.DoesNotContain(apiKey, req.RequestUri.AbsoluteUri, StringComparison.Ordinal);
            Assert.DoesNotContain(apiSecret, req.RequestUri.AbsoluteUri, StringComparison.Ordinal);

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "enableWithdrawals": true,
                      "enableSpotAndMarginTrading": true,
                      "enableFutures": false,
                      "enableInternalTransfer": false,
                      "enableMargin": false
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var provider = new BinanceExchangeProvider(new HttpClient(handler), NullLogger<BinanceExchangeProvider>.Instance);
        var result = await provider.FetchReadOnlyBalancesAsync(apiKey, apiSecret, Ct);

        Assert.False(result.Ok);
        Assert.NotNull(result.Permissions);
        Assert.True(result.Permissions.Verified);
        Assert.False(result.Permissions.IsReadOnlySafe);
        Assert.Contains("Para Çekme", result.Message, StringComparison.Ordinal);
        Assert.Contains("Spot/Marjin Al-Sat", result.Message, StringComparison.Ordinal);
        Assert.Equal(apiKey, seenHeaderKey);
        Assert.Equal(["/sapi/v1/account/apiRestrictions"], seenPaths);
        Assert.Empty(result.Balances);
    }

    [Fact]
    public async Task BinanceExchangeProvider_SaltOkunurBakiyeleriSiraliDoner()
    {
        const string apiKey = "bn-safe-key-987654";
        const string apiSecret = "bn-safe-secret-zyxwvu";
        var seenPaths = new List<string>();

        var handler = new FakeHandler(req =>
        {
            seenPaths.Add(req.RequestUri!.AbsolutePath);
            Assert.Equal(apiKey, req.Headers.GetValues("X-MBX-APIKEY").FirstOrDefault());
            Assert.DoesNotContain(apiKey, req.RequestUri.AbsoluteUri, StringComparison.Ordinal);
            Assert.DoesNotContain(apiSecret, req.RequestUri.AbsoluteUri, StringComparison.Ordinal);
            Assert.Contains("signature=", req.RequestUri.Query, StringComparison.Ordinal);

            if (req.RequestUri.AbsolutePath == "/sapi/v1/account/apiRestrictions")
            {
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(
                        """
                        {
                          "enableReading": true,
                          "enableWithdrawals": false,
                          "enableSpotAndMarginTrading": false,
                          "enableFutures": false,
                          "enableInternalTransfer": false,
                          "enableMargin": false
                        }
                        """,
                        Encoding.UTF8,
                        "application/json")
                };
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "balances": [
                        { "asset": "BTC",  "free": "0.15",  "locked": "0.05" },
                        { "asset": "USDT", "free": "1200.5", "locked": "0" },
                        { "asset": "ETH",  "free": "2.25",  "locked": "0.25" },
                        { "asset": "DOGE", "free": "0",     "locked": "0" }
                      ]
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var provider = new BinanceExchangeProvider(new HttpClient(handler), NullLogger<BinanceExchangeProvider>.Instance);
        var result = await provider.FetchReadOnlyBalancesAsync(apiKey, apiSecret, Ct);

        Assert.True(result.Ok);
        Assert.NotNull(result.Permissions);
        Assert.True(result.Permissions.Verified);
        Assert.True(result.Permissions.IsReadOnlySafe);
        Assert.Equal(["/sapi/v1/account/apiRestrictions", "/api/v3/account"], seenPaths);
        Assert.Equal(3, result.Balances.Count);
        Assert.Equal("USDT", result.Balances[0].Asset);
        Assert.Equal(1200.5m, result.Balances[0].Total);
        Assert.Equal("ETH", result.Balances[1].Asset);
        Assert.Equal(2.5m, result.Balances[1].Total);
        Assert.Equal("BTC", result.Balances[2].Asset);
        Assert.Equal(0.20m, result.Balances[2].Total);
    }

    [Fact]
    public async Task BinanceExchangeProvider_HataMesajindaAnahtarlariMaskeler()
    {
        const string apiKey = "bn-leak-key-111111";
        const string apiSecret = "bn-leak-secret-222222";

        var handler = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(
                $$"""{"code":-2015,"msg":"Invalid key {{apiKey}} or secret {{apiSecret}}"}""",
                Encoding.UTF8,
                "application/json")
        });

        var provider = new BinanceExchangeProvider(new HttpClient(handler), NullLogger<BinanceExchangeProvider>.Instance);
        var result = await provider.FetchReadOnlyBalancesAsync(apiKey, apiSecret, Ct);

        Assert.False(result.Ok);
        Assert.DoesNotContain(apiKey, result.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(apiSecret, result.Message, StringComparison.Ordinal);
        Assert.Contains("***", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BtcTurkExchangeProvider_HmacBasliklariVeBakiyeAyristirmasiCalisir()
    {
        const string apiKey = "bt-public-key-123456";
        var rawSecretBytes = Encoding.UTF8.GetBytes("btcturk-private-test-secret");
        var apiSecret = Convert.ToBase64String(rawSecretBytes);

        string? seenPck = null;
        string? seenStamp = null;
        string? seenSig = null;

        var handler = new FakeHandler(req =>
        {
            Assert.DoesNotContain(apiKey, req.RequestUri!.AbsoluteUri, StringComparison.Ordinal);
            Assert.DoesNotContain(apiSecret, req.RequestUri.AbsoluteUri, StringComparison.Ordinal);

            seenPck = req.Headers.GetValues("X-PCK").FirstOrDefault();
            seenStamp = req.Headers.GetValues("X-Stamp").FirstOrDefault();
            seenSig = req.Headers.GetValues("X-Signature").FirstOrDefault();

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    """
                    {
                      "data": [
                        { "asset": "BTC", "balance": "0.05", "locked": "0.01", "free": "0.04" },
                        { "asset": "TRY", "balance": 15000.25, "locked": 500.25, "free": 14500.00 },
                        { "asset": "ETH", "balance": "0", "locked": "0", "free": "0" }
                      ],
                      "success": true
                    }
                    """,
                    Encoding.UTF8,
                    "application/json")
            };
        });

        var provider = new BtcTurkExchangeProvider(new HttpClient(handler), NullLogger<BtcTurkExchangeProvider>.Instance);
        var result = await provider.FetchReadOnlyBalancesAsync(apiKey, apiSecret, Ct);

        Assert.True(result.Ok);
        Assert.Equal(apiKey, seenPck);
        Assert.False(string.IsNullOrWhiteSpace(seenStamp));

        var expectedHash = HMACSHA256.HashData(rawSecretBytes, Encoding.UTF8.GetBytes($"{apiKey}{seenStamp}"));
        Assert.Equal(Convert.ToBase64String(expectedHash), seenSig);

        Assert.Equal(2, result.Balances.Count);
        Assert.Equal("TRY", result.Balances[0].Asset);
        Assert.Equal(15000.25m, result.Balances[0].Total);
        Assert.Equal("BTC", result.Balances[1].Asset);
        Assert.Equal(0.05m, result.Balances[1].Total);
    }

    [Fact]
    public async Task BtcTurkExchangeProvider_GecersizBase64VeHataMaskelemeCalisir()
    {
        var provider = new BtcTurkExchangeProvider(
            new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.OK))),
            NullLogger<BtcTurkExchangeProvider>.Instance);

        var badBase64 = await provider.FetchReadOnlyBalancesAsync("bt-public-123456", "not-valid-base64!!!", Ct);
        Assert.False(badBase64.Ok);
        Assert.Contains("Base64", badBase64.Message, StringComparison.Ordinal);

        const string apiKey = "bt-err-key-123456";
        var apiSecret = Convert.ToBase64String(Encoding.UTF8.GetBytes("bt-err-secret-654321"));
        var errProvider = new BtcTurkExchangeProvider(
            new HttpClient(new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)
            {
                Content = new StringContent(
                    $$"""{"success":false,"message":"Bad key {{apiKey}} / {{apiSecret}}"}""",
                    Encoding.UTF8,
                    "application/json")
            })),
            NullLogger<BtcTurkExchangeProvider>.Instance);

        var errResult = await errProvider.FetchReadOnlyBalancesAsync(apiKey, apiSecret, Ct);
        Assert.False(errResult.Ok);
        Assert.DoesNotContain(apiKey, errResult.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(apiSecret, errResult.Message, StringComparison.Ordinal);
        Assert.Contains("***", errResult.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FallbackVeRegistry_ParibuCoinbaseDogrular()
    {
        var paribu = new ReadOnlyExchangeFallbackProvider("Paribu", "Paribu açıklama");
        var coinbase = new ReadOnlyExchangeFallbackProvider("Coinbase", "Coinbase açıklama");
        var registry = new CryptoExchangeProviderRegistry([paribu, coinbase]);

        Assert.NotNull(registry.Find("paribu"));
        Assert.NotNull(registry.Find("COINBASE"));
        Assert.Null(registry.Find("Unknown"));

        var shortKey = await paribu.FetchReadOnlyBalancesAsync("abc", null, Ct);
        Assert.False(shortKey.Ok);

        var validKey = await coinbase.FetchReadOnlyBalancesAsync("cb-valid-key-1234", null, Ct);
        Assert.True(validKey.Ok);
        Assert.Empty(validKey.Balances);
        Assert.Contains("AES-256-GCM", validKey.Message, StringComparison.Ordinal);
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(handler(request));
    }
}
