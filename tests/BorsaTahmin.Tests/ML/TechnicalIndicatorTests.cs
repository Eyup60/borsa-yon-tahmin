using BorsaTahmin.Core.Entities;
using BorsaTahmin.ML.Features;
using Xunit;

namespace BorsaTahmin.Tests.ML;

public sealed class TechnicalIndicatorTests
{
    private readonly TechnicalIndicatorCalculator _hesaplayici = new();

    private static PriceBar BarOlustur(DateOnly tarih, decimal kapanis, long hacim = 1000, string sembol = "THYAO") => new()
    {
        Symbol = sembol,
        Date = tarih,
        Open = kapanis,
        High = kapanis,
        Low = kapanis,
        Close = kapanis,
        AdjClose = kapanis,
        Volume = hacim
    };

    [Fact]
    public void YetersizVeri_YirmiGundenAz_BosListeDonmeli()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var fiyatlar = Enumerable.Range(0, 19)
            .Select(i => BarOlustur(baslangic.AddDays(i), 100m + i))
            .ToList();

        var sonuc = _hesaplayici.Hesapla(fiyatlar);

        Assert.Empty(sonuc);
    }

    [Fact]
    public void SabitFiyat_SmaOraniBir_RsiElli_VolatiliteSifirOlmali()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var fiyatlar = Enumerable.Range(0, 25)
            .Select(i => BarOlustur(baslangic.AddDays(i), 50m, 2000))
            .ToList();

        var sonuc = _hesaplayici.Hesapla(fiyatlar);

        Assert.Equal(6, sonuc.Count);
        var son = sonuc[^1];
        Assert.Equal(0f, son.GunlukGetiri, precision: 5);
        Assert.Equal(1f, son.Sma5Sma20Orani, precision: 5);
        Assert.Equal(50f, son.Rsi14, precision: 4);
        Assert.Equal(0f, son.Volatilite5, precision: 5);
        Assert.Equal(1f, son.HacimOrani20, precision: 5);
    }

    [Fact]
    public void SurekliYukselis_RsiYuzVeSmaOraniBirdenBuyukOlmali()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var fiyatlar = Enumerable.Range(0, 25)
            .Select(i => BarOlustur(baslangic.AddDays(i), 100m + i * 2m))
            .ToList();

        var sonuc = _hesaplayici.Hesapla(fiyatlar);
        var son = sonuc[^1];

        Assert.Equal(100f, son.Rsi14, precision: 4);
        Assert.True(son.Sma5Sma20Orani > 1f);
        Assert.True(son.GunlukGetiri > 0f);
    }

    [Fact]
    public void SurekliDusus_RsiSifirVeSmaOraniBirdenKucukOlmali()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var fiyatlar = Enumerable.Range(0, 25)
            .Select(i => BarOlustur(baslangic.AddDays(i), 200m - i * 2m))
            .ToList();

        var sonuc = _hesaplayici.Hesapla(fiyatlar);
        var son = sonuc[^1];

        Assert.Equal(0f, son.Rsi14, precision: 4);
        Assert.True(son.Sma5Sma20Orani < 1f);
        Assert.True(son.GunlukGetiri < 0f);
    }
}
