using BorsaTahmin.Core.Entities;

namespace BorsaTahmin.ML.Features;

/// <summary>
/// PriceBar serileri üzerinde doğrudan .Sma(5), .Rsi(14) biçiminde çağrılabilen
/// teknik gösterge extension metotları (ZS-01).
/// Her t günü için yalnızca [0..t] aralığını kullanır.
/// </summary>
public static class PriceBarIndicatorExtensions
{
    public static double[] Sma(this IReadOnlyList<PriceBar> bars, int period)
    {
        ArgumentNullException.ThrowIfNull(bars);
        if (period <= 0)
            throw new ArgumentOutOfRangeException(nameof(period), "Periyot pozitif olmalıdır.");

        var sonuc = new double[bars.Count];
        Array.Fill(sonuc, double.NaN);

        if (bars.Count < period)
            return sonuc;

        double pencereToplam = 0.0;
        for (int i = 0; i < bars.Count; i++)
        {
            pencereToplam += (double)bars[i].AdjClose;
            if (i >= period)
                pencereToplam -= (double)bars[i - period].AdjClose;

            if (i >= period - 1)
                sonuc[i] = pencereToplam / period;
        }

        return sonuc;
    }

    public static double[] Rsi(this IReadOnlyList<PriceBar> bars, int period = 14)
    {
        ArgumentNullException.ThrowIfNull(bars);
        if (period <= 0)
            throw new ArgumentOutOfRangeException(nameof(period), "Periyot pozitif olmalıdır.");

        var sonuc = new double[bars.Count];
        Array.Fill(sonuc, double.NaN);

        if (bars.Count <= period)
            return sonuc;

        for (int i = period; i < bars.Count; i++)
        {
            double kazancToplam = 0.0;
            double kayipToplam = 0.0;

            for (int j = i - period + 1; j <= i; j++)
            {
                double fark = (double)(bars[j].AdjClose - bars[j - 1].AdjClose);
                if (fark > 0)
                    kazancToplam += fark;
                else
                    kayipToplam += -fark;
            }

            double ortKazanc = kazancToplam / period;
            double ortKayip = kayipToplam / period;

            if (ortKayip == 0.0 && ortKazanc == 0.0)
                sonuc[i] = 50.0;
            else if (ortKayip == 0.0)
                sonuc[i] = 100.0;
            else
            {
                double rs = ortKazanc / ortKayip;
                sonuc[i] = 100.0 - (100.0 / (1.0 + rs));
            }
        }

        return sonuc;
    }

    public static float[] DailyReturns(this IReadOnlyList<PriceBar> bars)
    {
        ArgumentNullException.ThrowIfNull(bars);
        var getiriler = new float[bars.Count];

        for (int i = 1; i < bars.Count; i++)
        {
            float onceki = (float)bars[i - 1].AdjClose;
            float simdiki = (float)bars[i].AdjClose;
            getiriler[i] = onceki != 0f ? (simdiki - onceki) / onceki : 0f;
        }

        return getiriler;
    }

    public static float[] Volatility(this IReadOnlyList<PriceBar> bars, int period = 5)
    {
        ArgumentNullException.ThrowIfNull(bars);
        if (period <= 0)
            throw new ArgumentOutOfRangeException(nameof(period));

        var getiriler = bars.DailyReturns();
        var sonuc = new float[bars.Count];
        Array.Fill(sonuc, float.NaN);

        for (int i = period - 1; i < bars.Count; i++)
        {
            double toplam = 0.0;
            for (int j = i - period + 1; j <= i; j++)
                toplam += getiriler[j];

            double ort = toplam / period;
            double kareFark = 0.0;
            for (int j = i - period + 1; j <= i; j++)
            {
                double fark = getiriler[j] - ort;
                kareFark += fark * fark;
            }

            sonuc[i] = (float)Math.Sqrt(kareFark / period);
        }

        return sonuc;
    }

    public static float[] VolumeRatio(this IReadOnlyList<PriceBar> bars, int period = 20)
    {
        ArgumentNullException.ThrowIfNull(bars);
        if (period <= 0)
            throw new ArgumentOutOfRangeException(nameof(period));

        var sonuc = new float[bars.Count];
        Array.Fill(sonuc, float.NaN);

        for (int i = period - 1; i < bars.Count; i++)
        {
            double toplamHacim = 0.0;
            for (int j = i - period + 1; j <= i; j++)
                toplamHacim += bars[j].Volume;

            double ortHacim = toplamHacim / period;
            sonuc[i] = ortHacim > 0.0 ? (float)(bars[i].Volume / ortHacim) : 1f;
        }

        return sonuc;
    }
}
