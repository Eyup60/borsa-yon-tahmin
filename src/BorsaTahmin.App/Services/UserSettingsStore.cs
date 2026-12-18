using System.Text.Json;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.Services;

/// <summary>Kullanıcıya özel ayarlar; repoya değil, kullanıcının veri klasörüne yazılır.</summary>
public sealed class UserSettings
{
    /// <summary>Uygulama bir sonraki açılışta bu hisseyle başlar (UI-02).</summary>
    public string? LastSymbol { get; set; }

    /// <summary>"Oturumu açık tut" seçildiyse hatırlanan e-posta adresi.</summary>
    public string? RememberedEmail { get; set; }

    /// <summary>Kullanıcı uygulama içi adım adım rehberi tamamladı veya kapattı mı?</summary>
    public bool HasSeenGuide { get; set; }
}

public interface IUserSettingsStore
{
    UserSettings Load();

    void Save(UserSettings settings);
}

/// <summary>Ayarları kullanıcı veri klasöründeki user-settings.json dosyasında tutar.</summary>
public sealed class JsonUserSettingsStore(IOptions<AppOptions> options, ILogger<JsonUserSettingsStore> logger) : IUserSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Lock _gate = new();

    private string FilePath => Path.Combine(options.Value.ResolveUserDataDirectory(), "user-settings.json");

    public UserSettings Load()
    {
        lock (_gate)
        {
            try
            {
                return File.Exists(FilePath)
                    ? JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new UserSettings()
                    : new UserSettings();
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Kullanıcı ayarları okunamadı");
                return new UserSettings();
            }
        }
    }

    public void Save(UserSettings settings)
    {
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, JsonOptions));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Kullanıcı ayarları kaydedilemedi");
            }
        }
    }
}
