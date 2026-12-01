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

    /// <summary>Akıllı uyarıların eşikleri.</summary>
    public AlertOptions Alerts { get; set; } = new();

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

    /// <summary>Hisseyi tanımak için başka yazılışlar, ör. "THY", "Aselsan" (asistan ve haber eşleştirme).</summary>
    public List<string> Aliases { get; set; } = [];
}

/// <summary>Akıllı uyarı ayarları (appsettings.json → Borsa:Alerts).</summary>
public sealed class AlertOptions
{
    public bool Enabled { get; set; } = true;

    /// <summary>Son işlem günündeki değişim bu yüzdeyi aşarsa uyarılır.</summary>
    public double PriceChangePercent { get; set; } = 3.0;

    /// <summary>Son fiyat bu kadar işlem gününden eskiyse "veriler güncel değil" uyarısı verilir.</summary>
    public int StaleTradingDays { get; set; } = 2;
}
