using BorsaTahmin.Core.Models;
using Microsoft.ML.Data;

namespace BorsaTahmin.ML.Prediction;

public sealed class ModelGirdiSatiri
{
    public string Sembol { get; set; } = "";
    public float GunlukGetiri { get; set; }
    public float GetiriGecikme1 { get; set; }
    public float GetiriGecikme2 { get; set; }
    public float GetiriGecikme3 { get; set; }
    public float GetiriGecikme4 { get; set; }
    public float Sma5Sma20Orani { get; set; }
    public float Rsi14 { get; set; }
    public float Volatilite5 { get; set; }
    public float HacimOrani20 { get; set; }
    public float SsaTrend { get; set; }
    public float Xu100Getiri { get; set; }
    public float GunlukDuyguSkoru { get; set; }
    public float HaberSayisi { get; set; }
    public bool Label { get; set; }
}

public sealed class ModelTahminCiktisi
{
    [ColumnName("PredictedLabel")]
    public bool PredictedLabel { get; set; }

    public float Probability { get; set; }

    public float Score { get; set; }
}

public sealed record HisseKarsilastirmaSatiri(
    string Sembol,
    int TestOrnekSayisi,
    double ModelAAccuracy,
    double ModelBAccuracy,
    double ModelBF1)
{
    public double DuyguKatkisi => ModelBAccuracy - ModelAAccuracy;
}

public sealed record WalkForwardKatSonucu(
    int KatNo,
    DateOnly BaslangicTarihi,
    DateOnly BitisTarihi,
    int TestOrnekSayisi,
    double ModelAAccuracy,
    double ModelBAccuracy);

public sealed record WalkForwardSonucu(
    IReadOnlyList<WalkForwardKatSonucu> Katlar,
    double OrtalamaModelAAccuracy,
    double OrtalamaModelBAccuracy)
{
    public double OrtalamaDuyguKatkisi => OrtalamaModelBAccuracy - OrtalamaModelAAccuracy;
}

public sealed record YuksekGuvenSonucu(
    double Esik,
    int ModelAOrnekSayisi,
    double ModelAAccuracy,
    int ModelBOrnekSayisi,
    double ModelBAccuracy);

public sealed record BesGunUfukSonucu(
    int TestSayisi,
    double CogunlukBaselineAccuracy,
    double ModelAAccuracy,
    double ModelBAccuracy,
    double ModelBAuc);

public sealed record EgitimKarsilastirmaSonucu(
    ModelMetrics ModelAMetrik,
    ModelMetrics ModelBMetrik,
    double DuyguKatkisiAccuracy,
    double DuyguKatkisiF1,
    double DuyguKatkisiAuc,
    double CogunlukSinifiBaselineAccuracy,
    double DunkuYonBaselineAccuracy,
    int EgitimSayisi,
    int DogrulamaSayisi,
    int TestSayisi,
    DateOnly? TestBaslangicTarihi = null,
    DateOnly? TestBitisTarihi = null,
    double DogrulamaAccuracyA = 0.0,
    double DogrulamaAccuracyB = 0.0,
    IReadOnlyList<HisseKarsilastirmaSatiri>? HisseBazliSonuclar = null,
    WalkForwardSonucu? WalkForward = null,
    int EgitimHaberliSatirSayisi = 0,
    int TestHaberliSatirSayisi = 0,
    double EgitimHaberKapsamaOrani = 0.0,
    double TestHaberKapsamaOrani = 0.0,
    string? EgitimDonemNotu = null,
    string? SecilenAlgoritmaA = null,
    string? SecilenAlgoritmaB = null,
    YuksekGuvenSonucu? YuksekGuven = null,
    BesGunUfukSonucu? BesGunUfuk = null);
