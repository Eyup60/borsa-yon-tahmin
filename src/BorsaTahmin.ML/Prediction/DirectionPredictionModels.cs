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
    public bool Label { get; set; }
}

public sealed class ModelTahminCiktisi
{
    [ColumnName("PredictedLabel")]
    public bool PredictedLabel { get; set; }

    public float Probability { get; set; }

    public float Score { get; set; }
}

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
    int TestSayisi);
