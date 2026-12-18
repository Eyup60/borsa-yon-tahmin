using BorsaTahmin.Core.Entities;
using BorsaTahmin.Core.Wealth;
using Microsoft.EntityFrameworkCore;

namespace BorsaTahmin.Data.Persistence;

public sealed class BorsaDbContext(DbContextOptions<BorsaDbContext> options) : DbContext(options)
{
    public DbSet<Stock> Stocks => Set<Stock>();
    public DbSet<PriceBar> Prices => Set<PriceBar>();
    public DbSet<NewsItem> News => Set<NewsItem>();
    public DbSet<DailySentiment> DailySentiments => Set<DailySentiment>();
    public DbSet<Prediction> Predictions => Set<Prediction>();
    public DbSet<DataSourceStatus> DataSourceStatuses => Set<DataSourceStatus>();
    public DbSet<WealthPortfolio> WealthPortfolios => Set<WealthPortfolio>();
    public DbSet<WealthAsset> WealthAssets => Set<WealthAsset>();
    public DbSet<WealthTransaction> WealthTransactions => Set<WealthTransaction>();
    public DbSet<AssetQuote> AssetQuotes => Set<AssetQuote>();
    public DbSet<FxRate> FxRates => Set<FxRate>();
    public DbSet<WealthLiability> WealthLiabilities => Set<WealthLiability>();
    public DbSet<ApiConnection> ApiConnections => Set<ApiConnection>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Stock>(entity =>
        {
            entity.ToTable("Stocks");
            entity.HasKey(x => x.Symbol);
            entity.Property(x => x.Symbol).HasMaxLength(20);
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.Property(x => x.Aliases).HasMaxLength(500);
            entity.HasData(
                new Stock { Symbol = "THYAO", Name = "Türk Hava Yolları", IsIndex = false, Aliases = "THY;Türk Hava Yolları;Türk Hava" },
                new Stock { Symbol = "ASELS", Name = "Aselsan", IsIndex = false, Aliases = "Aselsan" },
                new Stock { Symbol = "GARAN", Name = "Garanti BBVA", IsIndex = false, Aliases = "Garanti" },
                new Stock { Symbol = "AKBNK", Name = "Akbank", IsIndex = false, Aliases = "Akbank" },
                new Stock { Symbol = "BIMAS", Name = "BİM Birleşik Mağazalar", IsIndex = false, Aliases = "BİM" },
                new Stock { Symbol = "TUPRS", Name = "Tüpraş", IsIndex = false, Aliases = "Tüpraş;Türkiye Petrol Rafinerileri" },
                new Stock { Symbol = "KCHOL", Name = "Koç Holding", IsIndex = false, Aliases = "Koç Holding" },
                new Stock { Symbol = "EREGL", Name = "Ereğli Demir Çelik", IsIndex = false, Aliases = "Erdemir;Ereğli Demir Çelik;Ereğli" },
                new Stock { Symbol = "SAHOL", Name = "Sabancı Holding", IsIndex = false, Aliases = "Sabancı Holding;Sabancı" },
                new Stock { Symbol = "SISE", Name = "Şişecam", IsIndex = false, Aliases = "Şişecam;Türkiye Şişe" },
                new Stock { Symbol = "FROTO", Name = "Ford Otosan", IsIndex = false, Aliases = "Ford Otosan;Ford" },
                new Stock { Symbol = "TCELL", Name = "Turkcell", IsIndex = false, Aliases = "Turkcell" },
                new Stock { Symbol = "YKBNK", Name = "Yapı Kredi", IsIndex = false, Aliases = "Yapı Kredi;Yapı ve Kredi Bankası" },
                new Stock { Symbol = "ISCTR", Name = "İş Bankası C", IsIndex = false, Aliases = "İş Bankası;Türkiye İş Bankası" },
                new Stock { Symbol = "PGSUS", Name = "Pegasus", IsIndex = false, Aliases = "Pegasus;Pegasus Hava" },
                new Stock { Symbol = "XU100", Name = "BIST 100", IsIndex = true, Aliases = "BIST;Borsa İstanbul;endeks" }
            );
        });

        modelBuilder.Entity<PriceBar>(entity =>
        {
            entity.ToTable("Prices");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Symbol).HasMaxLength(20);
            entity.HasIndex(x => new { x.Symbol, x.Date }).IsUnique();
        });

        modelBuilder.Entity<NewsItem>(entity =>
        {
            entity.ToTable("News");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Symbol).HasMaxLength(20);
            entity.Property(x => x.Headline).HasMaxLength(600);
            entity.Property(x => x.Source).HasMaxLength(100);
            entity.Property(x => x.Url).HasMaxLength(1000);
            entity.HasIndex(x => x.Url).IsUnique();
            entity.HasIndex(x => new { x.Symbol, x.TradingDay });
        });

        modelBuilder.Entity<DailySentiment>(entity =>
        {
            entity.ToTable("DailySentiments");
            entity.HasKey(x => new { x.Symbol, x.TradingDay });
            entity.Property(x => x.Symbol).HasMaxLength(20);
        });

        modelBuilder.Entity<Prediction>(entity =>
        {
            entity.ToTable("Predictions");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Symbol).HasMaxLength(20);
            entity.Property(x => x.ModelName).HasMaxLength(20);
            entity.HasIndex(x => new { x.Symbol, x.ForDate, x.ModelName }).IsUnique();
        });

        modelBuilder.Entity<DataSourceStatus>(entity =>
        {
            entity.ToTable("DataSourceStatuses");
            entity.HasKey(x => x.Source);
            entity.Property(x => x.Source).HasMaxLength(100);
            entity.Property(x => x.LastError).HasMaxLength(1000);
        });

        modelBuilder.Entity<WealthPortfolio>(entity =>
        {
            entity.ToTable("WealthPortfolios");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserEmail).HasMaxLength(200);
            entity.Property(x => x.Name).HasMaxLength(120);
            entity.HasIndex(x => x.UserEmail);
        });

        modelBuilder.Entity<WealthAsset>(entity =>
        {
            entity.ToTable("WealthAssets");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.Symbol).HasMaxLength(30);
            entity.Property(x => x.Name).HasMaxLength(160);
            entity.Property(x => x.Currency).HasMaxLength(10);
            entity.Property(x => x.DataSource).HasMaxLength(40);
            entity.HasIndex(x => x.Symbol).IsUnique();
        });

        modelBuilder.Entity<WealthTransaction>(entity =>
        {
            entity.ToTable("WealthTransactions");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.TransactionCurrency).HasMaxLength(10);
            entity.Property(x => x.Notes).HasMaxLength(500);
            entity.HasIndex(x => new { x.PortfolioId, x.ExecutedAtUtc });
        });

        modelBuilder.Entity<AssetQuote>(entity =>
        {
            entity.ToTable("AssetQuotes");
            entity.HasKey(x => x.Symbol);
            entity.Property(x => x.Symbol).HasMaxLength(30);
            entity.Property(x => x.Currency).HasMaxLength(10);
            entity.Property(x => x.Source).HasMaxLength(60);
        });

        modelBuilder.Entity<FxRate>(entity =>
        {
            entity.ToTable("FxRates");
            entity.HasKey(x => new { x.BaseCurrency, x.TargetCurrency });
            entity.Property(x => x.BaseCurrency).HasMaxLength(10);
            entity.Property(x => x.TargetCurrency).HasMaxLength(10);
            entity.Property(x => x.Source).HasMaxLength(60);
        });

        modelBuilder.Entity<WealthLiability>(entity =>
        {
            entity.ToTable("WealthLiabilities");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserEmail).HasMaxLength(200);
            entity.Property(x => x.Title).HasMaxLength(160);
            entity.Property(x => x.Currency).HasMaxLength(10);
            entity.HasIndex(x => x.UserEmail);
        });

        modelBuilder.Entity<ApiConnection>(entity =>
        {
            entity.ToTable("ApiConnections");
            entity.HasKey(x => x.Id);
            entity.Property(x => x.UserEmail).HasMaxLength(200);
            entity.Property(x => x.ProviderName).HasMaxLength(80);
            entity.Property(x => x.MaskedKey).HasMaxLength(80);
            entity.Property(x => x.EncryptedPayload).HasMaxLength(2000);
            entity.HasIndex(x => new { x.UserEmail, x.ProviderName, x.Scope });
        });
    }
}

