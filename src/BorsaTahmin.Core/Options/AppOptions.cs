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

    /// <summary>Kimlik doğrulama ve isteğe bağlı iki aşamalı doğrulama ayarları (appsettings.json → Borsa:Auth veya Auth).</summary>
    public AuthOptions Auth { get; set; } = new();

    /// <summary>Opsiyonel modül görünürlük ayarları (appsettings.json → Borsa:Features veya Features).</summary>
    public FeatureOptions Features { get; set; } = new();

    /// <summary>
    /// Haber kesim saati (Türkiye saati): bu saatte ve sonrasında yayımlanan haber bir sonraki işlem gününe sayılır (VR-07).
    /// </summary>
    public TimeOnly NewsCutoffTime { get; set; } = new(18, 0);

    /// <summary>Haber çekilen finans RSS akışları (VR-04). Boşsa veri katmanının varsayılan listesi kullanılır.</summary>
    public List<NewsFeedOption> RssFeeds { get; set; } = [];

    /// <summary>Eğitilmiş model dosyalarının (.zip) ve metriklerinin klasörü. Boşsa veri klasörünün altındaki models/.</summary>
    public string? ModelsDirectory { get; set; }

    /// <summary>Açık pencerenin yerel veritabanından kendiliğinden yenilenme aralığı (saniye). 0 kapatır.</summary>
    public int AutoRefreshSeconds { get; set; } = 60;

    public string ResolveUserDataDirectory() =>
        string.IsNullOrWhiteSpace(UserDataDirectory)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BorsaTahmin")
            : UserDataDirectory;

    public string ResolveDatabasePath() => Path.Combine(ResolveUserDataDirectory(), DatabaseFileName);

    public string ResolveModelsDirectory() =>
        string.IsNullOrWhiteSpace(ModelsDirectory)
            ? Path.Combine(ResolveUserDataDirectory(), "models")
            : ModelsDirectory;
}

/// <summary>Bir RSS haber akışı: arayüzde ve veritabanında görünen kaynak adı ve adresi.</summary>
public sealed class NewsFeedOption
{
    public string Name { get; set; } = "";

    public string Url { get; set; } = "";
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

/// <summary>Kimlik doğrulama ayarları (appsettings.json → Borsa:Auth veya Auth).</summary>
public sealed class AuthOptions
{
    /// <summary>
    /// True ise ilk kayıt ve girişte QR ile 2FA eşleştirmesi zorunludur;
    /// false ise doğrudan uygulamaya girilir ve 2FA Profil sayfasından isteğe bağlı açılır.
    /// </summary>
    public bool RequireTwoFactor { get; set; }
}

/// <summary>Opsiyonel uygulama modüllerinin açılıp kapanmasını kontrol eder (appsettings.json → Borsa:Features veya Features).</summary>
public sealed class FeatureOptions
{
    /// <summary>True ise çoklu varlık (kripto, döviz, yurt dışı hisse, API kasası) menüsü ve ekranı gösterilir; false ise gizlenir.</summary>
    public bool Wealth { get; set; } = true;
}
