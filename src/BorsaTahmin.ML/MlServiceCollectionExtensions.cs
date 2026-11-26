using BorsaTahmin.ML.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.ML;

namespace BorsaTahmin.ML;

/// <summary>ML katmanının DI kayıtları (ALT-02). Duygu ve yön modeli servisleri de buraya eklenir.</summary>
public static class MlServiceCollectionExtensions
{
    public static IServiceCollection AddBorsaML(this IServiceCollection services)
    {
        // Sabit seed: aynı veriyle aynı sonuç.
        services.AddSingleton(_ => new MLContext(seed: 42));
        services.AddSingleton<ModelStore>();
        return services;
    }
}
