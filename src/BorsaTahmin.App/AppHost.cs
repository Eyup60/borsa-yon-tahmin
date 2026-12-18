using BorsaTahmin.App.Logging;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Data;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.ML;
using BorsaTahmin.ML.Assistant;
using CommunityToolkit.Mvvm.Messaging;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App;

/// <summary>
/// Bağımlılık enjeksiyonu kurulumu (ALT-02). Yapılandırma sırası: appsettings.json → user-secrets → ortam değişkenleri.
/// Ör. ortam değişkeni: Borsa__UserDataDirectory=/tmp/borsa-test
/// </summary>
public static class AppHost
{
    public static IHost Build()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            ContentRootPath = AppContext.BaseDirectory,
        });
        builder.Configuration.AddUserSecrets(typeof(AppHost).Assembly, optional: true);
        builder.Configuration.AddEnvironmentVariables();

        var section = builder.Configuration.GetSection(AppOptions.SectionName);
        builder.Services.Configure<AppOptions>(section);
        builder.Services.PostConfigure<AppOptions>(opt =>
        {
            builder.Configuration.GetSection("Auth").Bind(opt.Auth);
            builder.Configuration.GetSection("Features").Bind(opt.Features);
        });

        // ALT-05: Günlükler ayrıca kullanıcı veri klasöründeki logs/ altına günlük dosyalara yazılır.
        var options = section.Get<AppOptions>() ?? new AppOptions();
        builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(options.ResolveUserDataDirectory(), "logs")));

        // Katman kayıtları
        builder.Services.AddBorsaData();
        builder.Services.AddBorsaML();
        AddAppServices(builder.Services);

        return builder.Build();
    }

    /// <summary>Uygulama açılışında EF Core migration'larını ve başlangıç hisselerini uygular (ALT-09).</summary>
    public static async Task InitializeDatabaseAsync(IHost host, CancellationToken ct = default)
    {
        var repo = host.Services.GetService<SqliteMarketDataRepository>();
        if (repo is null)
        {
            return;
        }

        var logger = host.Services.GetRequiredService<ILogger<App>>();
        try
        {
            await repo.EnsureInitializedAsync(ct);
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Açılışta veritabanı migration'ı uygulanamadı");
        }
    }

    /// <summary>Arayüz servisleri ve ViewModel'ler. Tek ana pencere olduğu için ViewModel'ler singleton'dır.</summary>
    public static IServiceCollection AddAppServices(IServiceCollection services)
    {
        services.AddSingleton<IUserSettingsStore, JsonUserSettingsStore>();
        services.AddSingleton<IAuthService, LocalAuthService>();
        services.AddSingleton<IPortfolioService, LocalPortfolioService>();
        services.AddSingleton<IMessenger>(WeakReferenceMessenger.Default);
        services.AddSingleton<INetworkStatus, SystemNetworkStatus>();
        services.AddSingleton<ErrorHandler>();
        services.AddSingleton<AlertMonitor>();

        // Veri katmanı kaydedilmemişse uygulama boş repository ile açılır (TryAdd: gerçek kayıt varsa dokunmaz).
        services.TryAddSingleton<IMarketDataRepository, EmptyMarketDataRepository>();

        // Gerçek duygu (SentimentService) ve yön (DirectionPredictor) servisleri AddBorsaML'de kaydedilir.
        // Sahteler yalnızca ML katmanı kaydedilmemişse devreye girer (TryAdd: gerçek kayıt varsa dokunmaz).
        services.TryAddSingleton<ISentimentService, FakeSentimentService>();
        services.TryAddSingleton<IDirectionPredictor, FakeDirectionPredictor>();

        services.AddSingleton<IntentParser>();

        services.AddSingleton<AuthViewModel>();
        services.AddSingleton<ProfileViewModel>();
        services.AddSingleton<AppGuideViewModel>();
        services.AddSingleton<PortfolioViewModel>();
        services.AddSingleton<WealthViewModel>();
        services.AddSingleton<StockListViewModel>();
        services.AddSingleton<ChartViewModel>();
        services.AddSingleton<PredictionPanelViewModel>();
        services.AddSingleton<NewsSentimentViewModel>();
        services.AddSingleton<DataSourcesViewModel>();
        services.AddSingleton<MethodologyViewModel>();
        services.AddSingleton<AssistantViewModel>();
        services.AddSingleton<MainWindowViewModel>();
        return services;
    }
}

