using System.Net;
using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using BorsaTahmin.Data.Persistence;
using BorsaTahmin.Data.Providers;
using BorsaTahmin.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data;

public static class DataServiceCollectionExtensions
{
    public static IServiceCollection AddBorsaData(this IServiceCollection services)
    {
        services.AddDbContextFactory<BorsaDbContext>((sp, builder) =>
        {
            var options = sp.GetRequiredService<IOptions<AppOptions>>().Value;
            var dbPath = options.ResolveDatabasePath();
            var dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            builder.UseSqlite($"Data Source={dbPath}");
        });

        services.AddSingleton<SqliteMarketDataRepository>();
        services.AddSingleton<IMarketDataRepository>(sp => sp.GetRequiredService<SqliteMarketDataRepository>());

        services.AddTransient<HttpRetryHandler>();

        services.AddHttpClient<YahooPriceProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<RssNewsProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<GdeltNewsProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<KapNewsProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AutomaticDecompression = DecompressionMethods.All })
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<TcmbFxProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<CryptoPriceProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<GlobalAssetPriceProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<TwelveDataPriceProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<CoinGeckoPriceProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<ExchangeRateApiProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<TcmbEvdsFxProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<BinanceExchangeProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<BtcTurkExchangeProvider>(client => client.Timeout = Timeout.InfiniteTimeSpan)
            .AddHttpMessageHandler<HttpRetryHandler>();
        services.AddHttpClient<HistoricalNewsBackfillService>(client => client.Timeout = TimeSpan.FromSeconds(25))
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.All
            })
            .AddHttpMessageHandler<HttpRetryHandler>();

        services.AddSingleton<IPriceProvider>(sp => sp.GetRequiredService<YahooPriceProvider>());
        services.AddSingleton<INewsProvider>(sp => sp.GetRequiredService<RssNewsProvider>());
        services.AddSingleton<INewsProvider>(sp => sp.GetRequiredService<GdeltNewsProvider>());
        services.AddSingleton<INewsProvider>(sp => sp.GetRequiredService<KapNewsProvider>());

        services.AddSingleton<ISystemApiKeyProvider>(sp => sp.GetRequiredService<TwelveDataPriceProvider>());
        services.AddSingleton<ISystemApiKeyProvider>(sp => sp.GetRequiredService<CoinGeckoPriceProvider>());
        services.AddSingleton<ISystemApiKeyProvider>(sp => sp.GetRequiredService<ExchangeRateApiProvider>());
        services.AddSingleton<ISystemApiKeyProvider>(sp => sp.GetRequiredService<TcmbEvdsFxProvider>());
        services.AddSingleton<ISystemApiKeyProvider>(_ =>
            new InstitutionalApiKeyProvider(InstitutionalApiKeyProvider.MatriksKeyEnvName, "Matriks"));
        services.AddSingleton<ISystemApiKeyProvider>(_ =>
            new InstitutionalApiKeyProvider(InstitutionalApiKeyProvider.OpenBankingClientIdEnvName, "Açık Bankacılık"));
        services.AddSingleton<SystemApiProviderRegistry>();

        services.AddSingleton<IUserCryptoExchangeProvider>(sp => sp.GetRequiredService<BinanceExchangeProvider>());
        services.AddSingleton<IUserCryptoExchangeProvider>(sp => sp.GetRequiredService<BtcTurkExchangeProvider>());
        services.AddSingleton<IUserCryptoExchangeProvider>(_ => new ReadOnlyExchangeFallbackProvider(
            "Paribu",
            "Canlı bakiye adaptörü bu sürümde yok; anahtar biçimi doğrulanır ve yerel AES-256-GCM + işletim sistemi kasasında şifreli saklanır."));
        services.AddSingleton<IUserCryptoExchangeProvider>(_ => new ReadOnlyExchangeFallbackProvider(
            "Coinbase",
            "Canlı bakiye adaptörü bu sürümde yok; anahtar biçimi doğrulanır ve yerel AES-256-GCM + işletim sistemi kasasında şifreli saklanır."));
        services.AddSingleton<CryptoExchangeProviderRegistry>();

        services.AddSingleton<IWealthRepository, SqliteWealthRepository>();
        services.AddSingleton<ISecureApiConnectionStore, SecureApiConnectionStore>();
        services.AddSingleton<IMultiAssetQuoteService, MultiAssetMarketDataService>();

        services.AddSingleton<NewsArchiveImporter>();
        services.AddSingleton<INewsArchiveImporter>(sp => sp.GetRequiredService<NewsArchiveImporter>());
        services.AddSingleton<DataSyncService>();
        services.AddSingleton<IDataSyncService>(sp => sp.GetRequiredService<DataSyncService>());
        return services;
    }
}
