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
/// ML.NET ForecastBySsa ile her t günü için yalnızca geçmiş pencereyi kullanarak
/// 1 gün sonrası yüzdesel trend (SsaTrend) çıkarır.
/// </summary>
public sealed class SsaTrendCalculator
{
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
        var dataView = _ml.Data.LoadFromEnumerable(pencere);

        var pipeline = _ml.Forecasting.ForecastBySsa(
            outputColumnName: nameof(SsaTahminSonuc.Tahminler),
            inputColumnName: nameof(SsaFiyatGirdi.Kapanis),
            windowSize: _windowSize,
            seriesLength: pencere.Count,
            trainSize: pencere.Count,
            horizon: 1);

        var model = pipeline.Fit(dataView);
        using var engine = model.CreateTimeSeriesEngine<SsaFiyatGirdi, SsaTahminSonuc>(_ml);
        var sonuc = engine.Predict();

        return (sonuc.Tahminler.Length > 0 && float.IsFinite(sonuc.Tahminler[0]))
            ? sonuc.Tahminler[0]
            : yedekDeger;
    }
}
