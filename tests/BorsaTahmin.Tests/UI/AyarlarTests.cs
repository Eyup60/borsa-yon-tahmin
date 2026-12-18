using System.Net;
using BorsaTahmin.Core.Exceptions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data.Alignment;
using BorsaTahmin.Data.Providers;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Tests.UI;

/// <summary>Yapılandırma (ALT-08): kesim saati, RSS adresleri ve model klasörü appsettings.json'dan okunur.</summary>
public sealed class AyarlarTests
{
    private static AppOptions Bind(IConfiguration configuration) =>
        configuration.GetSection(AppOptions.SectionName).Get<AppOptions>() ?? new AppOptions();

    /// <summary>Uygulamanın kendi appsettings.json dosyası kesim saatini, üç RSS akışını ve hisseleri içerir.</summary>
    [Fact]
    public void UygulamaAyarDosyasi_KesimSaatiVeAkislariIcerir()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "appsettings.json");
        var options = Bind(new ConfigurationBuilder().AddJsonFile(path).Build());

        Assert.Equal(new TimeOnly(18, 0), options.NewsCutoffTime);
        Assert.Equal(3, options.RssFeeds.Count);
        Assert.All(options.RssFeeds, f => Assert.StartsWith("https://", f.Url));
        Assert.Equal(16, options.Stocks.Count);
        Assert.Contains(options.Stocks, s => s.Symbol == "TUPRS");
        Assert.Contains(options.Stocks, s => s.Symbol == "KCHOL");
        Assert.Contains(options.Stocks, s => s.Symbol == "PGSUS");
        Assert.Contains(options.Stocks, s => s.Symbol == "XU100" && s.IsIndex);
    }

    /// <summary>Ayarlar değiştirilebilir: farklı kesim saati ve model klasörü okunur.</summary>
    [Fact]
    public void AyarlarDegistirilebilir()
    {
        var models = Path.Combine(Path.GetTempPath(), "borsa-modeller");
        var options = Bind(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Borsa:NewsCutoffTime"] = "17:30",
            ["Borsa:ModelsDirectory"] = models,
        }).Build());

        Assert.Equal(new TimeOnly(17, 30), options.NewsCutoffTime);
        Assert.Equal(models, options.ResolveModelsDirectory());
        Assert.Empty(options.RssFeeds);
    }

    /// <summary>Kesim saati verilmezse 18:00 geçerlidir; ayardan gelen saat hizalamayı değiştirir.</summary>
    [Fact]
    public void KesimSaati_HizalamayiBelirler()
    {
        var wednesday1745 = new DateTime(2026, 12, 16, 17, 45, 0);

        Assert.Equal(new DateOnly(2026, 12, 16), BistTradingCalendar.AlignNewsPublishTime(wednesday1745));
        Assert.Equal(new DateOnly(2026, 12, 17), BistTradingCalendar.AlignNewsPublishTime(wednesday1745, new TimeOnly(17, 30)));
    }

    /// <summary>RSS sağlayıcısı ayardaki adresleri kullanır; hepsi hata verirse anlaşılır bir kaynak hatası fırlatır.</summary>
    [Fact]
    public async Task RssSaglayicisi_AyardakiAdresleriKullanir()
    {
        var handler = new RecordingHandler();
        var options = new AppOptions
        {
            RssFeeds =
            [
                new NewsFeedOption { Name = "Deneme 1", Url = "https://ornek.test/rss1" },
                new NewsFeedOption { Name = "Deneme 2", Url = "https://ornek.test/rss2" },
            ],
        };
        var provider = new RssNewsProvider(new HttpClient(handler), Options.Create(options), NullLogger<RssNewsProvider>.Instance);

        await Assert.ThrowsAsync<DataSourceException>(() => provider.FetchNewsAsync("", TestContext.Current.CancellationToken));
        Assert.Equal(["https://ornek.test/rss1", "https://ornek.test/rss2"], handler.Requested);
    }

    /// <summary>İstenen adresleri kaydeder ve ağa çıkmadan 404 döndürür.</summary>
    private sealed class RecordingHandler : HttpMessageHandler
    {
        public List<string> Requested { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requested.Add(request.RequestUri!.ToString());
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
