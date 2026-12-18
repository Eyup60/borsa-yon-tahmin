using BorsaTahmin.Core.Entities;
using BorsaTahmin.ML.Features;
using Xunit;

namespace BorsaTahmin.Tests.ML;

public sealed class SsaTrendTests
{
    private readonly SsaTrendCalculator _hesaplayici = new(pencereBoyutu: 40, windowSize: 10);

    private static PriceBar BarOlustur(DateOnly tarih, decimal kapanis) => new()
    {
        Symbol = "THYAO",
        Date = tarih,
        Open = kapanis,
        High = kapanis,
        Low = kapanis,
        Close = kapanis,
        AdjClose = kapanis,
        Volume = 1000
    };

    [Fact]
    public void YetersizVeri_KirkGundenAz_BosListeDonmeli()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var fiyatlar = Enumerable.Range(0, 39)
            .Select(i => BarOlustur(baslangic.AddDays(i), 100m + i))
            .ToList();

        var sonuc = _hesaplayici.Hesapla(fiyatlar);

        Assert.Empty(sonuc);
    }

    [Fact]
    public void ArtanSeride_SsaTrendPozitifOlmali()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var fiyatlar = Enumerable.Range(0, 42)
            .Select(i => BarOlustur(baslangic.AddDays(i), 100m + i * 0.5m))
            .ToList();

        var sonuc = _hesaplayici.Hesapla(fiyatlar);

        Assert.Equal(3, sonuc.Count);
        Assert.All(sonuc, s => Assert.True(s.SsaTrend > 0f));
    }

    [Fact]
    public void DusenSeride_SsaTrendNegatifOlmali()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var fiyatlar = Enumerable.Range(0, 42)
            .Select(i => BarOlustur(baslangic.AddDays(i), 200m - i * 0.5m))
            .ToList();

        var sonuc = _hesaplayici.Hesapla(fiyatlar);

        Assert.Equal(3, sonuc.Count);
        Assert.All(sonuc, s => Assert.True(s.SsaTrend < 0f));
    }

    [Fact]
    public void GelecekFiyatDegisince_OncekiGununTrendiDegismemeli_VeriSizintisiYok()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var veriA = Enumerable.Range(0, 45)
            .Select(i => BarOlustur(baslangic.AddDays(i), 100m + i * 0.5f.ToDecimal()))
            .ToList();

        var veriB = Enumerable.Range(0, 45)
            .Select(i => BarOlustur(baslangic.AddDays(i), i == 44 ? 9999m : 100m + i * 0.5m))
            .ToList();

        var sonucA = _hesaplayici.Hesapla(veriA);
        var sonucB = _hesaplayici.Hesapla(veriB);

        Assert.Equal(sonucA[0].SsaTrend, sonucB[0].SsaTrend, precision: 5);
    }

    [Fact]
    public void SabitVeTekrarliSeride_DeterministikVeSifirSapmasizOlmali()
    {
        var baslangic = new DateOnly(2025, 1, 1);
        var sabit = Enumerable.Range(0, 45)
            .Select(i => BarOlustur(baslangic.AddDays(i), 150m))
            .ToList();

        var sabitSonuc = _hesaplayici.Hesapla(sabit);
        Assert.NotEmpty(sabitSonuc);
        Assert.All(sabitSonuc, s => Assert.Equal(0f, s.SsaTrend));

        var egimli = Enumerable.Range(0, 55)
            .Select(i => BarOlustur(baslangic.AddDays(i), 100m + i * 0.75m + (decimal)Math.Sin(i * 0.3)))
            .ToList();

        var referans = _hesaplayici.Hesapla(egimli);
        var paralel = Enumerable.Range(0, 4)
            .AsParallel()
            .Select(_ => new SsaTrendCalculator(pencereBoyutu: 40, windowSize: 10).Hesapla(egimli))
            .ToList();

        foreach (var sonuc in paralel)
        {
            Assert.Equal(referans.Count, sonuc.Count);
            for (int i = 0; i < referans.Count; i++)
            {
                Assert.Equal(referans[i].SsaTrend, sonuc[i].SsaTrend);
            }
        }
    }
}

file static class FloatDecimalExtensions
{
    public static decimal ToDecimal(this float value) => (decimal)value;
}
