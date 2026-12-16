using BorsaTahmin.Core.Models;
using BorsaTahmin.ML.Infrastructure;
using Microsoft.ML;

namespace BorsaTahmin.ML.Prediction;

/// <summary>
/// Bölüm 9 Strategy Deseni: Model A (yalnızca fiyat) ve Model B (fiyat + duygu)
/// aynı arayüzün farklı somut strateji uygulamaları olarak tanımlanır.
/// </summary>
public interface IDirectionModelStrategy
{
    string ModelName { get; }
    string ModelFileName { get; }
    string Description { get; }
    IReadOnlyList<string> FeatureColumns { get; }

    ITransformer Train(
        MLContext ml,
        IDataView trainData,
        int numberOfLeaves,
        int numberOfTrees,
        int minimumExampleCountPerLeaf);
}

/// <summary>Model A stratejisi: yalnızca teknik göstergeler, SSA trendi ve XU100 endeks getirisi.</summary>
public sealed class PriceOnlyDirectionStrategy : IDirectionModelStrategy
{
    public string ModelName => ModelNames.A;
    public string ModelFileName => ModelStore.DirectionModelA;
    public string Description => "Model A (Teknik + SSA + XU100)";

    public IReadOnlyList<string> FeatureColumns { get; } =
    [
        "SembolEncoded",
        nameof(ModelGirdiSatiri.GunlukGetiri),
        nameof(ModelGirdiSatiri.GetiriGecikme1),
        nameof(ModelGirdiSatiri.GetiriGecikme2),
        nameof(ModelGirdiSatiri.GetiriGecikme3),
        nameof(ModelGirdiSatiri.GetiriGecikme4),
        nameof(ModelGirdiSatiri.Sma5Sma20Orani),
        nameof(ModelGirdiSatiri.Rsi14),
        nameof(ModelGirdiSatiri.Volatilite5),
        nameof(ModelGirdiSatiri.HacimOrani20),
        nameof(ModelGirdiSatiri.SsaTrend),
        nameof(ModelGirdiSatiri.Xu100Getiri)
    ];

    public ITransformer Train(
        MLContext ml,
        IDataView trainData,
        int numberOfLeaves,
        int numberOfTrees,
        int minimumExampleCountPerLeaf)
    {
        var pipeline = ml.Transforms.Categorical
            .OneHotEncoding("SembolEncoded", nameof(ModelGirdiSatiri.Sembol))
            .Append(ml.Transforms.Concatenate("Features", [.. FeatureColumns]))
            .Append(ml.BinaryClassification.Trainers.FastTree(
                labelColumnName: nameof(ModelGirdiSatiri.Label),
                featureColumnName: "Features",
                numberOfLeaves: numberOfLeaves,
                numberOfTrees: numberOfTrees,
                minimumExampleCountPerLeaf: minimumExampleCountPerLeaf));

        return pipeline.Fit(trainData);
    }
}

/// <summary>Model B stratejisi: Model A fiyat özellikleri + günlük duygu skoru ve haber sayısı.</summary>
public sealed class HybridDirectionStrategy : IDirectionModelStrategy
{
    public string ModelName => ModelNames.B;
    public string ModelFileName => ModelStore.DirectionModelB;
    public string Description => "Model B (Fiyat + Günlük Duygu Skoru)";

    public IReadOnlyList<string> FeatureColumns { get; } =
    [
        "SembolEncoded",
        nameof(ModelGirdiSatiri.GunlukGetiri),
        nameof(ModelGirdiSatiri.GetiriGecikme1),
        nameof(ModelGirdiSatiri.GetiriGecikme2),
        nameof(ModelGirdiSatiri.GetiriGecikme3),
        nameof(ModelGirdiSatiri.GetiriGecikme4),
        nameof(ModelGirdiSatiri.Sma5Sma20Orani),
        nameof(ModelGirdiSatiri.Rsi14),
        nameof(ModelGirdiSatiri.Volatilite5),
        nameof(ModelGirdiSatiri.HacimOrani20),
        nameof(ModelGirdiSatiri.SsaTrend),
        nameof(ModelGirdiSatiri.Xu100Getiri),
        nameof(ModelGirdiSatiri.GunlukDuyguSkoru),
        nameof(ModelGirdiSatiri.HaberSayisi)
    ];

    public ITransformer Train(
        MLContext ml,
        IDataView trainData,
        int numberOfLeaves,
        int numberOfTrees,
        int minimumExampleCountPerLeaf)
    {
        var pipeline = ml.Transforms.Categorical
            .OneHotEncoding("SembolEncoded", nameof(ModelGirdiSatiri.Sembol))
            .Append(ml.Transforms.Concatenate("Features", [.. FeatureColumns]))
            .Append(ml.BinaryClassification.Trainers.FastTree(
                labelColumnName: nameof(ModelGirdiSatiri.Label),
                featureColumnName: "Features",
                numberOfLeaves: numberOfLeaves,
                numberOfTrees: numberOfTrees,
                minimumExampleCountPerLeaf: minimumExampleCountPerLeaf));

        return pipeline.Fit(trainData);
    }
}
