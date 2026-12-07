using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Models;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NSubstitute;

namespace BorsaTahmin.Tests.UI;

/// <summary>Akıllı uyarı kuralları (örnek değerlerle).</summary>
public sealed class AlertMonitorTests
{
    private static readonly DateOnly Friday = new(2026, 11, 27);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task BuyukHareketteUyarilir_KucukteUyarilmaz()
    {
        var monitor = CreateMonitor();

        var alerts = await monitor.EvaluateAsync(
            [Stock("THYAO", -3.4, Friday), Stock("ASELS", 1.2, Friday)], Friday.AddDays(1), Ct);

        var alert = Assert.Single(alerts);
        Assert.Equal("THYAO ▼ %3,4", alert.Title);
        Assert.Equal("THYAO son işlem gününde (27.11) %3,4 düştü.", alert.Message);
    }

    [Fact]
    public async Task TahminTersDonunceUyarilir()
    {
        var predictor = Substitute.For<IDirectionPredictor>();
        predictor.PredictNextDayAsync("ASELS", Friday, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new DirectionResult("ASELS", Friday.AddDays(3), "B", Direction.Dusus, 0.61f));
        predictor.PredictNextDayAsync("ASELS", Friday.AddDays(-1), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new DirectionResult("ASELS", Friday, "B", Direction.Yukselis, 0.58f));
        var monitor = CreateMonitor(predictor: predictor);

        var alerts = await monitor.EvaluateAsync([Stock("ASELS", 0.5, Friday)], Friday.AddDays(1), Ct);

        var alert = Assert.Single(alerts);
        Assert.Equal("ASELS tahmini değişti", alert.Title);
        Assert.Equal("Model B: ASELS için tahmin Yükseliş → Düşüş (30.11). Yatırım tavsiyesi değildir.", alert.Message);
    }

    /// <summary>Yön modeli yeterli fiyat geçmişi bulamazsa (Ali'nin modeli hata verir) diğer uyarılar yine çalışır.</summary>
    [Fact]
    public async Task TahminHataVerirse_DigerUyarilarSurer()
    {
        var predictor = Substitute.For<IDirectionPredictor>();
        predictor.PredictNextDayAsync(Arg.Any<string>(), Arg.Any<DateOnly>(), Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<DirectionResult>(_ => throw new InvalidOperationException("en az 40 işlem günü gerekir"));
        var monitor = CreateMonitor(predictor: predictor);

        var alerts = await monitor.EvaluateAsync([Stock("THYAO", -4.0, Friday)], Friday.AddDays(1), Ct);

        Assert.Equal("THYAO ▼ %4,0", Assert.Single(alerts).Title);
    }

    [Fact]
    public async Task VerilerEskiyseTekUyari()
    {
        var monitor = CreateMonitor();
        var monday = new DateOnly(2026, 11, 23);

        // Pazartesi verisi, Cuma günü bakılıyor: arada Salı, Çarşamba, Perşembe (3 işlem günü).
        var alerts = await monitor.EvaluateAsync([Stock("THYAO", 0.1, monday), Stock("ASELS", 0.2, monday)], Friday, Ct);

        var alert = Assert.Single(alerts);
        Assert.True(alert.IsWarning);
        Assert.StartsWith("Son fiyatlar 23.11.2026 tarihli; 3 işlem günü geride.", alert.Message);
    }

    [Fact]
    public async Task HaftaSonuVeriEskiSayilmaz()
    {
        var monitor = CreateMonitor();

        // Cuma verisi, Pazartesi bakılıyor: aradaki günler hafta sonu.
        Assert.Empty(await monitor.EvaluateAsync([Stock("THYAO", 0.1, Friday)], Friday.AddDays(3), Ct));
    }

    [Fact]
    public async Task KapaliyseVeVeriYoksaUyariYok()
    {
        var disabled = CreateMonitor(new AlertOptions { Enabled = false });
        Assert.Empty(await disabled.EvaluateAsync([Stock("THYAO", -9, Friday)], Friday.AddDays(10), Ct));

        var noData = CreateMonitor();
        Assert.Empty(await noData.EvaluateAsync([new StockItemViewModel("THYAO", "THY", false)], Friday, Ct));
    }

    [Fact]
    public async Task AyniUyariIkinciKezGosterilmez()
    {
        var monitor = CreateMonitor();
        var raised = new List<MarketAlert>();
        monitor.AlertRaised += raised.Add;
        IReadOnlyList<StockItemViewModel> stocks = [Stock("THYAO", 5, DateOnly.FromDateTime(DateTime.Today))];

        await monitor.CheckAsync(stocks, Ct);
        await monitor.CheckAsync(stocks, Ct);

        Assert.Single(raised);
    }

    [Theory]
    [InlineData("2026-11-27", "2026-11-26")] // Cuma → Perşembe
    [InlineData("2026-11-30", "2026-11-27")] // Pazartesi → Cuma
    public void OncekiIslemGunuBulunur(string date, string expected) =>
        Assert.Equal(DateOnly.Parse(expected), AlertMonitor.PreviousTradingDay(DateOnly.Parse(date)));

    private static AlertMonitor CreateMonitor(AlertOptions? alerts = null, IDirectionPredictor? predictor = null) => new(
        Options.Create(new AppOptions { Alerts = alerts ?? new AlertOptions() }),
        predictor ?? new FakeDirectionPredictor(),
        NullLogger<AlertMonitor>.Instance);

    private static StockItemViewModel Stock(string symbol, double change, DateOnly date) =>
        new(symbol, symbol, false) { LastClose = 100m, ChangePercent = change, LastDate = date };
}
