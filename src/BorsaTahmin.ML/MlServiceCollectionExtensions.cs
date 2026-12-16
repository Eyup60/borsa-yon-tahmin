using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
using BorsaTahmin.ML.Sentiment;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.ML;

namespace BorsaTahmin.ML;

/// <summary>ML katmanının DI kayıtları (ALT-02).</summary>
public static class MlServiceCollectionExtensions
{
    public static IServiceCollection AddBorsaML(this IServiceCollection services)
    {
        services.AddSingleton(_ => new MLContext(seed: 42));
        services.AddSingleton<ModelStore>();
        services.AddSingleton<SentimentService>();
        services.AddSingleton<ISentimentService>(sp => sp.GetRequiredService<SentimentService>());
        services.AddSingleton<TechnicalIndicatorCalculator>();
        services.AddSingleton<SsaTrendCalculator>();
        services.AddSingleton<FeatureBuilder>();
        services.AddSingleton<IFeatureBuilder>(sp => sp.GetRequiredService<FeatureBuilder>());
        services.AddSingleton<IDirectionModelStrategy, PriceOnlyDirectionStrategy>();
        services.AddSingleton<IDirectionModelStrategy, HybridDirectionStrategy>();
        services.AddSingleton<IDirectionPredictor, DirectionPredictor>();
        return services;
    }
}
