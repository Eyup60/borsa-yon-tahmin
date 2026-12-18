using BorsaTahmin.Core.Entities;
using Microsoft.ML;
using Microsoft.ML.Transforms.TimeSeries;

namespace BorsaTahmin.ML.Features;

public sealed class SsaTrendSatiri
{
    public DateOnly Tarih { get; init; }
    public float GercekKapanis { get; init; }
    public float SsaTahminKapanis { get; init; }
    public float SsaTrend { get; init; }
}

internal sealed class SsaFiyatGirdi
{
    public float Kapanis { get; set; }
}

internal sealed class SsaTahminSonuc
{
    public float[] Tahminler { get; set; } = [];
}

/// <summary>
/// ML.NET ForecastBySsa (yerel MKL bağımlılığı bulunmayan ortamlarda saf C# SSA yedeği)
/// ile her t günü için yalnızca geçmiş pencereyi kullanarak 1 gün sonrası yüzdesel
/// trend (SsaTrend) çıkarır.
/// </summary>
public sealed class SsaTrendCalculator
{
    private static readonly object MklLock = new();
    private static volatile bool _mlNetSsaKullanilabilir = true;

    private readonly MLContext _ml;
    private readonly int _pencereBoyutu;
    private readonly int _windowSize;

    public SsaTrendCalculator(MLContext? ml = null, int pencereBoyutu = 40, int windowSize = 10)
    {
        if (pencereBoyutu < 12)
            throw new ArgumentOutOfRangeException(nameof(pencereBoyutu), "Pencere boyutu en az 12 olmalıdır.");

        _ml = ml ?? new MLContext(seed: 42);
        _pencereBoyutu = pencereBoyutu;
        _windowSize = Math.Min(windowSize, pencereBoyutu / 3);
    }

    public List<SsaTrendSatiri> Hesapla(IReadOnlyList<PriceBar> fiyatlar)
    {
        if (fiyatlar is null || fiyatlar.Count < _pencereBoyutu)
            return [];

        var barlar = fiyatlar.OrderBy(x => x.Date).ToList();
        var sonuclar = new List<SsaTrendSatiri>(barlar.Count - _pencereBoyutu + 1);

        for (int i = _pencereBoyutu - 1; i < barlar.Count; i++)
        {
            var pencere = new List<SsaFiyatGirdi>(_pencereBoyutu);
            for (int j = i - _pencereBoyutu + 1; j <= i; j++)
                pencere.Add(new SsaFiyatGirdi { Kapanis = (float)barlar[j].AdjClose });

            float bugunKapanis = (float)barlar[i].AdjClose;
            float tahmin = TekGunTahminEt(pencere, bugunKapanis);

            float trend = (bugunKapanis != 0f && float.IsFinite(tahmin))
                ? (tahmin - bugunKapanis) / bugunKapanis
                : 0f;

            sonuclar.Add(new SsaTrendSatiri
            {
                Tarih = barlar[i].Date,
                GercekKapanis = bugunKapanis,
                SsaTahminKapanis = tahmin,
                SsaTrend = trend
            });
        }

        return sonuclar;
    }

    private float TekGunTahminEt(List<SsaFiyatGirdi> pencere, float yedekDeger)
    {
        float min = pencere[0].Kapanis;
        float max = min;
        for (int i = 1; i < pencere.Count; i++)
        {
            float v = pencere[i].Kapanis;
            if (v < min) min = v;
            if (v > max) max = v;
        }

        if (min == max)
            return yedekDeger;

        if (_mlNetSsaKullanilabilir)
        {
            lock (MklLock)
            {
                if (_mlNetSsaKullanilabilir)
                {
                    try
                    {
                        var dataView = _ml.Data.LoadFromEnumerable(pencere);
                        int rank = Math.Min(2, _windowSize - 1);

                        // Sabit rank + stabilizasyonsuz yapı: PolynomialUtils.FindPolynomialRoots ve
                        // paralel MKL çağrılarından doğan determinizm sapmalarını önler.
                        var pipeline = _ml.Forecasting.ForecastBySsa(
                            outputColumnName: nameof(SsaTahminSonuc.Tahminler),
                            inputColumnName: nameof(SsaFiyatGirdi.Kapanis),
                            windowSize: _windowSize,
                            seriesLength: pencere.Count,
                            trainSize: pencere.Count,
                            horizon: 1,
                            rankSelectionMethod: RankSelectionMethod.Fixed,
                            rank: rank,
                            shouldStabilize: false);

                        var model = pipeline.Fit(dataView);
                        using var engine = model.CreateTimeSeriesEngine<SsaFiyatGirdi, SsaTahminSonuc>(_ml);
                        var sonuc = engine.Predict();

                        return (sonuc.Tahminler.Length > 0 && float.IsFinite(sonuc.Tahminler[0]))
                            ? sonuc.Tahminler[0]
                            : yedekDeger;
                    }
                    catch (Exception ex) when (ex is DllNotFoundException or TypeInitializationException or BadImageFormatException or EntryPointNotFoundException)
                    {
                        _mlNetSsaKullanilabilir = false;
                    }
                }
            }
        }

        return SafCSharpSsaTahminEt(pencere, _windowSize, yedekDeger);
    }

    private static float SafCSharpSsaTahminEt(List<SsaFiyatGirdi> pencere, int windowSize, float yedekDeger)
    {
        int n = pencere.Count;
        int l = Math.Clamp(windowSize, 2, n / 2);
        int k = n - l + 1;

        double ortalama = 0.0;
        for (int i = 0; i < n; i++)
            ortalama += pencere[i].Kapanis;
        ortalama /= n;

        var x = new double[n];
        for (int i = 0; i < n; i++)
            x[i] = pencere[i].Kapanis - ortalama;

        // L x L gecikme kovaryans matrisi: C = X * X^T
        var c = new double[l, l];
        for (int i = 0; i < l; i++)
        {
            for (int j = i; j < l; j++)
            {
                double toplam = 0.0;
                for (int col = 0; col < k; col++)
                    toplam += x[i + col] * x[j + col];

                c[i, j] = toplam;
                c[j, i] = toplam;
            }
        }

        JacobiOzdegerAyrisimi(c, l, out var ozdegerler, out var ozvektorler);

        int rank = Math.Min(2, l - 1);
        var rKatsayilar = new double[l - 1];
        double nuKare = 0.0;

        for (int idx = 0; idx < rank; idx++)
        {
            if (ozdegerler[idx] <= 1e-12)
                break;

            double pi = ozvektorler[l - 1, idx];
            nuKare += pi * pi;
            for (int row = 0; row < l - 1; row++)
                rKatsayilar[row] += pi * ozvektorler[row, idx];
        }

        if (nuKare >= 0.9999)
            return yedekDeger;

        double olcek = 1.0 / (1.0 - nuKare);
        double tahminMerkezsiz = 0.0;
        for (int row = 0; row < l - 1; row++)
            tahminMerkezsiz += (rKatsayilar[row] * olcek) * x[n - l + 1 + row];

        float sonuc = (float)(ortalama + tahminMerkezsiz);
        return float.IsFinite(sonuc) ? sonuc : yedekDeger;
    }

    private static void JacobiOzdegerAyrisimi(double[,] matris, int n, out double[] ozdegerler, out double[,] ozvektorler)
    {
        var a = (double[,])matris.Clone();
        ozvektorler = new double[n, n];
        for (int i = 0; i < n; i++)
            ozvektorler[i, i] = 1.0;

        for (int iter = 0; iter < 100; iter++)
        {
            int p = 0, q = 1;
            double maxDeger = 0.0;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    double abs = Math.Abs(a[i, j]);
                    if (abs > maxDeger)
                    {
                        maxDeger = abs;
                        p = i;
                        q = j;
                    }
                }
            }

            if (maxDeger < 1e-12)
                break;

            double app = a[p, p];
            double aqq = a[q, q];
            double apq = a[p, q];
            double tau = (aqq - app) / (2.0 * apq);
            double t = tau >= 0.0
                ? 1.0 / (tau + Math.Sqrt(1.0 + tau * tau))
                : -1.0 / (-tau + Math.Sqrt(1.0 + tau * tau));

            double cos = 1.0 / Math.Sqrt(1.0 + t * t);
            double sin = t * cos;

            a[p, p] = app - t * apq;
            a[q, q] = aqq + t * apq;
            a[p, q] = 0.0;
            a[q, p] = 0.0;

            for (int r = 0; r < n; r++)
            {
                if (r == p || r == q)
                    continue;

                double arp = a[r, p];
                double arq = a[r, q];
                a[r, p] = cos * arp - sin * arq;
                a[p, r] = a[r, p];
                a[r, q] = sin * arp + cos * arq;
                a[q, r] = a[r, q];
            }

            for (int r = 0; r < n; r++)
            {
                double vrp = ozvektorler[r, p];
                double vrq = ozvektorler[r, q];
                ozvektorler[r, p] = cos * vrp - sin * vrq;
                ozvektorler[r, q] = sin * vrp + cos * vrq;
            }
        }

        ozdegerler = new double[n];
        for (int i = 0; i < n; i++)
            ozdegerler[i] = a[i, i];

        // Özdeğerleri büyükten küçüğe sırala
        for (int i = 0; i < n - 1; i++)
        {
            int maxIdx = i;
            for (int j = i + 1; j < n; j++)
            {
                if (ozdegerler[j] > ozdegerler[maxIdx])
                    maxIdx = j;
            }

            if (maxIdx != i)
            {
                (ozdegerler[i], ozdegerler[maxIdx]) = (ozdegerler[maxIdx], ozdegerler[i]);
                for (int r = 0; r < n; r++)
                    (ozvektorler[r, i], ozvektorler[r, maxIdx]) = (ozvektorler[r, maxIdx], ozvektorler[r, i]);
            }
        }
    }
}
