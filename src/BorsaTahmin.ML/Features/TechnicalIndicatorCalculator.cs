using BorsaTahmin.Core.Entities;

namespace BorsaTahmin.ML.Features;

public sealed class TeknikOzellikSatiri
{
    public DateOnly Tarih { get; init; }
    public float GunlukGetiri { get; init; }
    public float GetiriGecikme1 { get; init; }
    public float GetiriGecikme2 { get; init; }
    public float GetiriGecikme3 { get; init; }
    public float GetiriGecikme4 { get; init; }
    public float Sma5Sma20Orani { get; init; }
    public float Rsi14 { get; init; }
    public float Volatilite5 { get; init; }
    public float HacimOrani20 { get; init; }
}

/// <summary>
/// Günlük OHLCV çubuklarından ölçekten bağımsız teknik göstergeler üretir.
/// Her t günü için yalnızca [0..t] aralığını kullanarak veri sızıntısını önler.
/// </summary>
public sealed class TechnicalIndicatorCalculator
{
    public List<TeknikOzellikSatiri> Hesapla(IReadOnlyList<PriceBar> fiyatlar)
    {
        if (fiyatlar is null || fiyatlar.Count < 20)
            return [];

        var barlar = fiyatlar.OrderBy(x => x.Date).ToList();
        var getiriler = new float[barlar.Count];

        for (int i = 1; i < barlar.Count; i++)
        {
            float onceki = (float)barlar[i - 1].AdjClose;
            float simdiki = (float)barlar[i].AdjClose;
            getiriler[i] = onceki != 0f ? (simdiki - onceki) / onceki : 0f;
        }

        var sonuclar = new List<TeknikOzellikSatiri>(barlar.Count - 19);

        for (int i = 19; i < barlar.Count; i++)
        {
            float sma5 = OrtalamaKapanis(barlar, i, 5);
            float sma20 = OrtalamaKapanis(barlar, i, 20);
            float smaOrani = sma20 != 0f ? sma5 / sma20 : 1f;

            float rsi14 = HesaplaRsi(barlar, i, 14);
            float volatilite5 = HesaplaVolatilite(getiriler, i, 5);
            float hacimOrani = HesaplaHacimOrani(barlar, i, 20);

            sonuclar.Add(new TeknikOzellikSatiri
            {
                Tarih = barlar[i].Date,
                GunlukGetiri = getiriler[i],
                GetiriGecikme1 = getiriler[i - 1],
                GetiriGecikme2 = getiriler[i - 2],
                GetiriGecikme3 = getiriler[i - 3],
                GetiriGecikme4 = getiriler[i - 4],
                Sma5Sma20Orani = smaOrani,
                Rsi14 = rsi14,
                Volatilite5 = volatilite5,
                HacimOrani20 = hacimOrani
            });
        }

        return sonuclar;
    }

    private static float OrtalamaKapanis(List<PriceBar> barlar, int bitisIndeks, int pencere)
    {
        double toplam = 0;
        for (int j = bitisIndeks - pencere + 1; j <= bitisIndeks; j++)
            toplam += (double)barlar[j].AdjClose;

        return (float)(toplam / pencere);
    }

    private static float HesaplaRsi(List<PriceBar> barlar, int bitisIndeks, int periyot)
    {
        double kazancToplam = 0;
        double kayipToplam = 0;

        for (int j = bitisIndeks - periyot + 1; j <= bitisIndeks; j++)
        {
            double fark = (double)(barlar[j].AdjClose - barlar[j - 1].AdjClose);
            if (fark > 0)
                kazancToplam += fark;
            else
                kayipToplam += -fark;
        }

        double ortKazanc = kazancToplam / periyot;
        double ortKayip = kayipToplam / periyot;

        if (ortKayip == 0 && ortKazanc == 0)
            return 50f;
        if (ortKayip == 0)
            return 100f;

        double rs = ortKazanc / ortKayip;
        return (float)(100.0 - (100.0 / (1.0 + rs)));
    }

    private static float HesaplaVolatilite(float[] getiriler, int bitisIndeks, int pencere)
    {
        double toplam = 0;
        for (int j = bitisIndeks - pencere + 1; j <= bitisIndeks; j++)
            toplam += getiriler[j];

        double ort = toplam / pencere;

        double kareFarkToplam = 0;
        for (int j = bitisIndeks - pencere + 1; j <= bitisIndeks; j++)
        {
            double fark = getiriler[j] - ort;
            kareFarkToplam += fark * fark;
        }

        return (float)Math.Sqrt(kareFarkToplam / pencere);
    }

    private static float HesaplaHacimOrani(List<PriceBar> barlar, int bitisIndeks, int pencere)
    {
        double toplamHacim = 0;
        for (int j = bitisIndeks - pencere + 1; j <= bitisIndeks; j++)
            toplamHacim += barlar[j].Volume;

        double ortHacim = toplamHacim / pencere;
        return ortHacim > 0 ? (float)(barlar[bitisIndeks].Volume / ortHacim) : 1f;
    }
}
