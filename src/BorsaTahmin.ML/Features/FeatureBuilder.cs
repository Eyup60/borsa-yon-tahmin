using BorsaTahmin.Core.Entities;

namespace BorsaTahmin.ML.Features;

public sealed class HibritOzellikSatiri
{
    public string Sembol { get; init; } = "";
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
    public float SsaTrend { get; init; }
    public float Xu100Getiri { get; init; }
    public float GunlukDuyguSkoru { get; init; }
    /// <summary>O işlem gününe hizalanmış haber sayısı (N_d) — ZS-03.</summary>
    public float HaberSayisi { get; init; }
    public bool ErtesiGunYukselis { get; init; }
    /// <summary>5 işlem günü sonraki kapanışın mevcut kapanıştan yüksek olup olmadığı (opsiyonel haftalık analiz).</summary>
    public bool BesGunSonraYukselis { get; init; }
    /// <summary>5 işlem günü sonrası fiyat verisi mevcut mu?</summary>
    public bool BesGunEtiketiVar { get; init; }
}

/// <summary>Hibrit özellik satırı oluşturucu sözleşmesi (ZS-03).</summary>
public interface IFeatureBuilder
{
    List<HibritOzellikSatiri> EgitimSatirlariOlustur(
        string sembol,
        IReadOnlyList<PriceBar> fiyatlar,
        IReadOnlyList<DailySentiment>? duygular = null,
        IReadOnlyList<PriceBar>? xu100Fiyatlar = null);

    HibritOzellikSatiri? TarihIcinTahminSatiriOlustur(
        string sembol,
        IReadOnlyList<PriceBar> fiyatlar,
        DateOnly hedefTarih,
        IReadOnlyList<DailySentiment>? duygular = null,
        IReadOnlyList<PriceBar>? xu100Fiyatlar = null);
}

/// <summary>
/// Teknik göstergeleri, SSA trendini, XU100 getirisini, Günlük Duygu Skorunu (DailySentiment)
/// ve haber sayısını (N_d) aynı işlem günü satırında birleştirir.
/// </summary>
public sealed class FeatureBuilder : IFeatureBuilder
{
    private readonly TechnicalIndicatorCalculator _teknikHesaplayici;
    private readonly SsaTrendCalculator _ssaHesaplayici;

    public FeatureBuilder(
        TechnicalIndicatorCalculator? teknikHesaplayici = null,
        SsaTrendCalculator? ssaHesaplayici = null)
    {
        _teknikHesaplayici = teknikHesaplayici ?? new TechnicalIndicatorCalculator();
        _ssaHesaplayici = ssaHesaplayici ?? new SsaTrendCalculator();
    }

    public List<HibritOzellikSatiri> EgitimSatirlariOlustur(
        string sembol,
        IReadOnlyList<PriceBar> fiyatlar,
        IReadOnlyList<DailySentiment>? duygular = null,
        IReadOnlyList<PriceBar>? xu100Fiyatlar = null)
    {
        var duyguSozluk = (duygular ?? [])
            .GroupBy(d => d.TradingDay)
            .ToDictionary(
                g => g.Key,
                g => (Skor: (float)g.Last().Score, HaberSayisi: (float)g.Last().NewsCount));

        return EgitimSatirlariOlusturDahili(
            sembol,
            fiyatlar,
            (_, tarih) => duyguSozluk.GetValueOrDefault(tarih, (0f, 0f)),
            xu100Fiyatlar);
    }

    public List<HibritOzellikSatiri> EgitimSatirlariOlustur(
        string sembol,
        IReadOnlyList<PriceBar> fiyatlar,
        Func<string, DateOnly, float> gunlukDuyguGetir,
        IReadOnlyList<PriceBar>? xu100Fiyatlar = null) =>
        EgitimSatirlariOlusturDahili(
            sembol,
            fiyatlar,
            (s, tarih) => (gunlukDuyguGetir(s, tarih), 0f),
            xu100Fiyatlar);

    private List<HibritOzellikSatiri> EgitimSatirlariOlusturDahili(
        string sembol,
        IReadOnlyList<PriceBar> fiyatlar,
        Func<string, DateOnly, (float Skor, float HaberSayisi)> gunlukDuyguVeSayiGetir,
        IReadOnlyList<PriceBar>? xu100Fiyatlar)
    {
        if (fiyatlar is null || fiyatlar.Count < 41)
            return [];

        var barlar = fiyatlar.OrderBy(x => x.Date).ToList();
        var teknikSozluk = _teknikHesaplayici.Hesapla(barlar).ToDictionary(x => x.Tarih);
        var ssaSatirlari = _ssaHesaplayici.Hesapla(barlar);
        var xu100Getiriler = Xu100GetiriSozluguOlustur(xu100Fiyatlar);

        var tarihIndeksleri = new Dictionary<DateOnly, int>(barlar.Count);
        for (int i = 0; i < barlar.Count; i++)
            tarihIndeksleri[barlar[i].Date] = i;

        var sonuclar = new List<HibritOzellikSatiri>();

        foreach (var ssa in ssaSatirlari)
        {
            if (!teknikSozluk.TryGetValue(ssa.Tarih, out var teknik))
                continue;

            int indeks = tarihIndeksleri[ssa.Tarih];
            if (indeks + 1 >= barlar.Count)
                continue;

            bool ertesiGunYukselis = barlar[indeks + 1].AdjClose > barlar[indeks].AdjClose;
            bool besGunEtiketiVar = indeks + 5 < barlar.Count;
            bool besGunSonraYukselis = besGunEtiketiVar && barlar[indeks + 5].AdjClose > barlar[indeks].AdjClose;
            var (duyguSkoru, haberSayisi) = gunlukDuyguVeSayiGetir(sembol, ssa.Tarih);
            xu100Getiriler.TryGetValue(ssa.Tarih, out float xu100Getiri);

            sonuclar.Add(SatirKur(sembol, teknik, ssa.SsaTrend, xu100Getiri, duyguSkoru, haberSayisi, ertesiGunYukselis, besGunSonraYukselis, besGunEtiketiVar));
        }

        return sonuclar;
    }

    public HibritOzellikSatiri? TarihIcinTahminSatiriOlustur(
        string sembol,
        IReadOnlyList<PriceBar> fiyatlar,
        DateOnly hedefTarih,
        IReadOnlyList<DailySentiment>? duygular = null,
        IReadOnlyList<PriceBar>? xu100Fiyatlar = null)
    {
        var duyguSozluk = (duygular ?? [])
            .GroupBy(d => d.TradingDay)
            .ToDictionary(
                g => g.Key,
                g => (Skor: (float)g.Last().Score, HaberSayisi: (float)g.Last().NewsCount));

        return TarihIcinTahminSatiriOlusturDahili(
            sembol,
            fiyatlar,
            hedefTarih,
            (_, tarih) => duyguSozluk.GetValueOrDefault(tarih, (0f, 0f)),
            xu100Fiyatlar);
    }

    public HibritOzellikSatiri? TarihIcinTahminSatiriOlustur(
        string sembol,
        IReadOnlyList<PriceBar> fiyatlar,
        DateOnly hedefTarih,
        Func<string, DateOnly, float> gunlukDuyguGetir,
        IReadOnlyList<PriceBar>? xu100Fiyatlar = null) =>
        TarihIcinTahminSatiriOlusturDahili(
            sembol,
            fiyatlar,
            hedefTarih,
            (s, tarih) => (gunlukDuyguGetir(s, tarih), 0f),
            xu100Fiyatlar);

    private HibritOzellikSatiri? TarihIcinTahminSatiriOlusturDahili(
        string sembol,
        IReadOnlyList<PriceBar> fiyatlar,
        DateOnly hedefTarih,
        Func<string, DateOnly, (float Skor, float HaberSayisi)> gunlukDuyguVeSayiGetir,
        IReadOnlyList<PriceBar>? xu100Fiyatlar)
    {
        if (fiyatlar is null)
            return null;

        var barlar = fiyatlar
            .Where(x => x.Date <= hedefTarih)
            .OrderBy(x => x.Date)
            .ToList();

        if (barlar.Count < 40)
            return null;

        var teknikListe = _teknikHesaplayici.Hesapla(barlar);
        var ssaListe = _ssaHesaplayici.Hesapla(barlar);

        if (teknikListe.Count == 0 || ssaListe.Count == 0)
            return null;

        var sonTeknik = teknikListe[^1];
        var sonSsa = ssaListe[^1];

        var xu100Filtreli = xu100Fiyatlar?.Where(x => x.Date <= hedefTarih).ToList();
        var xu100Getiriler = Xu100GetiriSozluguOlustur(xu100Filtreli);
        xu100Getiriler.TryGetValue(sonSsa.Tarih, out float xu100Getiri);

        var (duyguSkoru, haberSayisi) = gunlukDuyguVeSayiGetir(sembol, sonSsa.Tarih);
        return SatirKur(sembol, sonTeknik, sonSsa.SsaTrend, xu100Getiri, duyguSkoru, haberSayisi, ertesiGunYukselis: false, besGunSonraYukselis: false, besGunEtiketiVar: false);
    }

    private static Dictionary<DateOnly, float> Xu100GetiriSozluguOlustur(IReadOnlyList<PriceBar>? xu100Fiyatlar)
    {
        var sozluk = new Dictionary<DateOnly, float>();
        if (xu100Fiyatlar is null || xu100Fiyatlar.Count < 2)
            return sozluk;

        var sirali = xu100Fiyatlar.OrderBy(x => x.Date).ToList();
        for (int i = 1; i < sirali.Count; i++)
        {
            float onceki = (float)sirali[i - 1].AdjClose;
            float simdiki = (float)sirali[i].AdjClose;
            sozluk[sirali[i].Date] = onceki != 0f ? (simdiki - onceki) / onceki : 0f;
        }

        return sozluk;
    }

    private static HibritOzellikSatiri SatirKur(
        string sembol,
        TeknikOzellikSatiri teknik,
        float ssaTrend,
        float xu100Getiri,
        float duyguSkoru,
        float haberSayisi,
        bool ertesiGunYukselis,
        bool besGunSonraYukselis,
        bool besGunEtiketiVar) => new()
        {
            Sembol = sembol,
            Tarih = teknik.Tarih,
            GunlukGetiri = teknik.GunlukGetiri,
            GetiriGecikme1 = teknik.GetiriGecikme1,
            GetiriGecikme2 = teknik.GetiriGecikme2,
            GetiriGecikme3 = teknik.GetiriGecikme3,
            GetiriGecikme4 = teknik.GetiriGecikme4,
            Sma5Sma20Orani = teknik.Sma5Sma20Orani,
            Rsi14 = teknik.Rsi14,
            Volatilite5 = teknik.Volatilite5,
            HacimOrani20 = teknik.HacimOrani20,
            SsaTrend = ssaTrend,
            Xu100Getiri = xu100Getiri,
            GunlukDuyguSkoru = duyguSkoru,
            HaberSayisi = haberSayisi,
            ErtesiGunYukselis = ertesiGunYukselis,
            BesGunSonraYukselis = besGunSonraYukselis,
            BesGunEtiketiVar = besGunEtiketiVar
        };
}
