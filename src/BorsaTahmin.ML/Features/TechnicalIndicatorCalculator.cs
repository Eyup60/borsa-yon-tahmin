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
/// Günlük OHLCV çubuklarından extension metotları (.Sma, .Rsi) kullanarak
/// ölçekten bağımsız teknik göstergeler üretir.
/// </summary>
public sealed class TechnicalIndicatorCalculator
{
    public List<TeknikOzellikSatiri> Hesapla(IReadOnlyList<PriceBar> fiyatlar)
    {
        if (fiyatlar is null || fiyatlar.Count < 20)
            return [];

        var barlar = fiyatlar.OrderBy(x => x.Date).ToList();
        var getiriler = barlar.DailyReturns();
        var sma5Serisi = barlar.Sma(5);
        var sma20Serisi = barlar.Sma(20);
        var rsi14Serisi = barlar.Rsi(14);
        var volatilite5Serisi = barlar.Volatility(5);
        var hacimOrani20Serisi = barlar.VolumeRatio(20);

        var sonuclar = new List<TeknikOzellikSatiri>(barlar.Count - 19);

        for (int i = 19; i < barlar.Count; i++)
        {
            double sma5 = sma5Serisi[i];
            double sma20 = sma20Serisi[i];
            float smaOrani = sma20 != 0.0 ? (float)(sma5 / sma20) : 1f;

            sonuclar.Add(new TeknikOzellikSatiri
            {
                Tarih = barlar[i].Date,
                GunlukGetiri = getiriler[i],
                GetiriGecikme1 = getiriler[i - 1],
                GetiriGecikme2 = getiriler[i - 2],
                GetiriGecikme3 = getiriler[i - 3],
                GetiriGecikme4 = getiriler[i - 4],
                Sma5Sma20Orani = smaOrani,
                Rsi14 = (float)rsi14Serisi[i],
                Volatilite5 = volatilite5Serisi[i],
                HacimOrani20 = hacimOrani20Serisi[i]
            });
        }

        return sonuclar;
    }
}
