using BorsaTahmin.Core.Entities;
using BorsaTahmin.ML.Features;
using Xunit;

namespace BorsaTahmin.Tests.ML;

public sealed class FeatureBuilderTests
{
    private readonly FeatureBuilder _builder = new();

    private static List<PriceBar> SeriUret(string sembol, int gunSayisi, Func<int, decimal> kapanisFonksiyonu)
    {
        var baslangic = new DateOnly(2025, 1, 1);
        return Enumerable.Range(0, gunSayisi)
            .Select(i =>
            {
                var k = kapanisFonksiyonu(i);
                return new PriceBar
                {
                    Symbol = sembol,
                    Date = baslangic.AddDays(i),
                    Open = k,
                    High = k,
                    Low = k,
                    Close = k,
                    AdjClose = k,
                    Volume = 5000 + i * 10
                };
            })
            .ToList();
    }

    [Fact]
    public void YetersizVeri_KirkBirGundenAz_BosListeDonmeli()
    {
        var fiyatlar = SeriUret("THYAO", 40, i => 100m + i);

        var satirlar = _builder.EgitimSatirlariOlustur("THYAO", fiyatlar);

        Assert.Empty(satirlar);
    }

    [Fact]
    public void TeknikSsaVeDailySentiment_DogruTarihteBirlesmeli()
    {
        var fiyatlar = SeriUret("ASELS", 45, i => 100m + i * 0.5m);
        var hedefTarih = fiyatlar[39].Date;

        var duygular = new List<DailySentiment>
        {
            new() { Symbol = "ASELS", TradingDay = hedefTarih, Score = 0.75, NewsCount = 4 }
        };

        var satirlar = _builder.EgitimSatirlariOlustur("ASELS", fiyatlar, duygular);

        // 45 gün -> SSA 39..44 arası 6 gün üretir, son gün (44) t+1 olmadığı için elenir -> 5 satır
        Assert.Equal(5, satirlar.Count);
        Assert.Equal("ASELS", satirlar[0].Sembol);
        Assert.Equal(hedefTarih, satirlar[0].Tarih);
        Assert.Equal(0.75f, satirlar[0].GunlukDuyguSkoru, precision: 4);
        Assert.Equal(0f, satirlar[1].GunlukDuyguSkoru, precision: 4);
    }

    [Fact]
    public void ErtesiGunHedefEtiketi_DogruAtanmali()
    {
        // 39->40: Yükseliş, 40->41: Yükseliş, 41->42: Düşüş, 42->43: Yükseliş
        var fiyatlar = SeriUret("GARAN", 44, i => i switch
        {
            40 => 120m,
            41 => 130m,
            42 => 125m,
            43 => 140m,
            _ => 100m + i * 0.4m
        });

        var satirlar = _builder.EgitimSatirlariOlustur("GARAN", fiyatlar);

        Assert.Equal(4, satirlar.Count);
        Assert.True(satirlar[0].ErtesiGunYukselis);
        Assert.True(satirlar[1].ErtesiGunYukselis);
        Assert.False(satirlar[2].ErtesiGunYukselis);
        Assert.True(satirlar[3].ErtesiGunYukselis);
    }

    [Fact]
    public void Xu100EndeksGetirisi_TariheGoreEslenmeli()
    {
        var hisse = SeriUret("AKBNK", 43, i => 50m + i * 0.2m);
        var xu100 = SeriUret("XU100", 43, i => i == 40 ? 11000m : 10000m);

        var satirlar = _builder.EgitimSatirlariOlustur("AKBNK", hisse, xu100Fiyatlar: xu100);

        Assert.Equal(0.10f, satirlar[1].Xu100Getiri, precision: 4);
    }

    [Fact]
    public void TarihIcinTahminSatiriOlustur_GelecekVeriyiDisaridaBirakmali()
    {
        var fiyatlar = SeriUret("BIMAS", 45, i => 300m + i);
        var araTarih = fiyatlar[40].Date;

        var tahminSatiri = _builder.TarihIcinTahminSatiriOlustur("BIMAS", fiyatlar, araTarih);

        Assert.NotNull(tahminSatiri);
        Assert.Equal(araTarih, tahminSatiri.Tarih);
        Assert.Equal("BIMAS", tahminSatiri.Sembol);
    }

    [Fact]
    public void BesGunSonraYukselisVeEtiketVarligi_DogruVeSizintisizHesaplanmali()
    {
        // 50 gün -> SSA 39..49 arası; eğitimde 49 elenir -> 39..48 arası 10 satır.
        // indeks + 5 < 50 koşulu: 39..44 için true (6 satır), 45..48 için false (4 satır).
        var fiyatlar = SeriUret("THYAO", 50, i => i switch
        {
            44 => 200m, // 39 (139) -> 44 (200) yükseliş
            45 => 100m, // 40 (140) -> 45 (100) düşüş
            _ => 100m + i
        });

        var satirlar = _builder.EgitimSatirlariOlustur("THYAO", fiyatlar);

        Assert.Equal(10, satirlar.Count);

        // 39..44 (6 satır): etiket var
        for (int i = 0; i < 6; i++)
            Assert.True(satirlar[i].BesGunEtiketiVar);

        Assert.True(satirlar[0].BesGunSonraYukselis);  // 39 -> 44
        Assert.False(satirlar[1].BesGunSonraYukselis); // 40 -> 45

        // 45..48 (son 4 satır): 5 işlem günü sonrası yok
        for (int i = 6; i < 10; i++)
        {
            Assert.False(satirlar[i].BesGunEtiketiVar);
            Assert.False(satirlar[i].BesGunSonraYukselis);
        }

        // Gelecekteki tahmin çağrısında 5 günlük etiket üretilmemeli
        var tahmin = _builder.TarihIcinTahminSatiriOlustur("THYAO", fiyatlar, fiyatlar[42].Date);
        Assert.NotNull(tahmin);
        Assert.False(tahmin.BesGunEtiketiVar);
        Assert.False(tahmin.BesGunSonraYukselis);
    }
}
