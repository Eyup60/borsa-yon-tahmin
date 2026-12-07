using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.ML.Features;
using BorsaTahmin.ML.Infrastructure;
using BorsaTahmin.ML.Prediction;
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
        services.AddSingleton<TechnicalIndicatorCalculator>();
        services.AddSingleton<SsaTrendCalculator>();
        services.AddSingleton<FeatureBuilder>();
        services.AddSingleton<IDirectionPredictor, DirectionPredictor>();
        return services;
    }
}
