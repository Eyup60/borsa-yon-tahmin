namespace BorsaTahmin.Core.Options;

/// <summary>
/// Uygulama ayarları; appsettings.json içindeki "Borsa" bölümünden Options pattern ile okunur (ALT-08).
/// Diğer modüller kendi ayarlarını bu sınıfa ekleyebilir.
/// </summary>
public sealed class AppOptions
{
    public const string SectionName = "Borsa";

    public List<StockOption> Stocks { get; set; } = [];

    /// <summary>Veritabanı, modeller, günlükler ve kullanıcı ayarlarının klasörü. Boşsa işletim sisteminin uygulama veri klasörü kullanılır.</summary>
    public string? UserDataDirectory { get; set; }

    public string DatabaseFileName { get; set; } = "borsa.db";

    public string ResolveUserDataDirectory() =>
        string.IsNullOrWhiteSpace(UserDataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BorsaTahmin")
            : UserDataDirectory;

    public string ResolveDatabasePath() => Path.Combine(ResolveUserDataDirectory(), DatabaseFileName);

    public string ResolveModelsDirectory() => Path.Combine(ResolveUserDataDirectory(), "models");
}

/// <summary>Takip edilen bir hisse veya endeks.</summary>
public sealed class StockOption
{
    public string Symbol { get; set; } = "";

    public string Name { get; set; } = "";

    public bool IsIndex { get; set; }
}
