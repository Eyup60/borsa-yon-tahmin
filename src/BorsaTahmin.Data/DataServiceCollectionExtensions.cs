using BorsaTahmin.Core.Abstractions;
using BorsaTahmin.Core.Options;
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

        services.AddHttpClient<YahooPriceProvider>(client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddHttpClient<RssNewsProvider>(client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddHttpClient<GdeltNewsProvider>(client => client.Timeout = TimeSpan.FromSeconds(10));
        services.AddHttpClient<KapNewsProvider>(client => client.Timeout = TimeSpan.FromSeconds(10));

        services.AddSingleton<IPriceProvider>(sp => sp.GetRequiredService<YahooPriceProvider>());
        services.AddSingleton<INewsProvider>(sp => sp.GetRequiredService<RssNewsProvider>());
        services.AddSingleton<INewsProvider>(sp => sp.GetRequiredService<GdeltNewsProvider>());
        services.AddSingleton<INewsProvider>(sp => sp.GetRequiredService<KapNewsProvider>());

        services.AddSingleton<NewsArchiveImporter>();
        services.AddSingleton<DataSyncService>();
        services.AddSingleton<IDataSyncService>(sp => sp.GetRequiredService<DataSyncService>());
        return services;
    }
}
