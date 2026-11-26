using System.Globalization;
using BorsaTahmin.App.Messages;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Entities;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Tests.UI;

public sealed class StockListViewModelTests
{
    [Fact]
    public async Task HisseSecilince_MesajYayinlanir()
    {
        var messenger = new WeakReferenceMessenger();
        string? received = null;
        var recipient = new object();
        messenger.Register<SelectedStockChangedMessage>(recipient, (_, message) => received = message.Symbol);

        var viewModel = new StockListViewModel(
            messenger, TestServices.CreateRepository(), TestServices.CreateSettings(),
            Options.Create(TestServices.CreateOptions()), NullLogger<StockListViewModel>.Instance);

        await viewModel.LoadAsync(TestContext.Current.CancellationToken);
        Assert.Equal("THYAO", received);
        Assert.NotNull(viewModel.Stocks[0].LastClose);

        viewModel.SelectedStock = viewModel.Stocks.Single(s => s.Symbol == "ASELS");
        Assert.Equal("ASELS", received);
        GC.KeepAlive(recipient);
    }
}

public sealed class ChartViewModelTests
{
    // Çarşamba, Perşembe, Cuma, (hafta sonu yok), Pazartesi
    private static readonly PriceBar[] Week =
    [
        Bar(new DateOnly(2026, 11, 18), 300m),
        Bar(new DateOnly(2026, 11, 19), 302m),
        Bar(new DateOnly(2026, 11, 20), 301m),
        Bar(new DateOnly(2026, 11, 23), 305m),
    ];

    [Theory]
    [InlineData("1A", 1)]
    [InlineData("3A", 3)]
    [InlineData("6A", 6)]
    public void AralikBaslangici_AySayisinaGoreHesaplanir(string range, int months)
    {
        var today = new DateTime(2026, 11, 26);
        Assert.Equal(DateOnly.FromDateTime(today.AddMonths(-months)), ChartViewModel.RangeStart(range, today));
    }

    [Theory]
    [InlineData("2026-11-19", "2026-11-19")] // tam gün
    [InlineData("2026-11-21", "2026-11-20")] // Cumartesi → Cuma daha yakın
    [InlineData("2026-11-22", "2026-11-23")] // Pazar → Pazartesi daha yakın
    [InlineData("2026-11-15", "2026-11-18")] // ilk günden 3 gün önce → ilk gün
    [InlineData("2026-11-26", "2026-11-23")] // son günden 3 gün sonra → son gün
    public void EnYakinGunBulunur(string pointer, string expected)
    {
        var bar = ChartViewModel.FindNearestBar(Week, DateOnly.Parse(pointer, CultureInfo.InvariantCulture));

        Assert.Equal(DateOnly.Parse(expected, CultureInfo.InvariantCulture), bar?.Date);
    }

    [Fact]
    public void GrafikDisindaBilgiKutusuGizlenir()
    {
        Assert.Null(ChartViewModel.FindNearestBar(Week, new DateOnly(2026, 11, 10))); // 8 gün önce
        Assert.Null(ChartViewModel.FindNearestBar(Week, new DateOnly(2027, 6, 1)));
        Assert.Null(ChartViewModel.FindNearestBar([], new DateOnly(2026, 11, 19)));
    }

    [Fact]
    public void BilgiKutusuMetniTurkceBicimlenir()
    {
        var viewModel = new ChartViewModel(new WeakReferenceMessenger(), TestServices.CreateRepository(), NullLogger<ChartViewModel>.Instance)
        {
            Bars = Week,
        };

        var bar = viewModel.UpdateHover(new DateTime(2026, 11, 19, 13, 0, 0));

        Assert.Equal(new DateOnly(2026, 11, 19), bar?.Date);
        Assert.Equal("19.11.2026 Per · Açılış 302,00 · Yüksek 303,00 · Düşük 301,00 · Kapanış 302,00 · Hacim 1.234.567", viewModel.HoverText);

        viewModel.UpdateHover(null);
        Assert.Null(viewModel.HoverText);
        Assert.Contains("fareyi", viewModel.HoverDisplay);
    }

    private static PriceBar Bar(DateOnly date, decimal close) => new()
    {
        Symbol = "THYAO", Date = date, Open = close, High = close + 1, Low = close - 1, Close = close, AdjClose = close, Volume = 1_234_567,
    };
}
