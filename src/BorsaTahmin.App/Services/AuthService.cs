using System.Net.Mail;
using System.Security.Cryptography;
using System.Text.Json;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.Services;

public sealed record AuthResult(bool Success, string? ErrorMessage = null, string? Email = null);

public sealed record UserProfile(
    string Email,
    string? DisplayName,
    string? Note,
    string? FavoriteSymbol,
    DateTime CreatedAtUtc,
    DateTime? LastLoginAtUtc);

public interface IAuthService
{
    Task<AuthResult> RegisterAsync(string email, string password, CancellationToken ct = default);

    Task<AuthResult> LoginAsync(string email, string password, CancellationToken ct = default);

    bool UserExists(string email);

    UserProfile? GetProfile(string email);

    Task<AuthResult> UpdateProfileAsync(string email, string? displayName, string? note, string? favoriteSymbol, CancellationToken ct = default);

    Task<AuthResult> ChangePasswordAsync(string email, string currentPassword, string newPassword, CancellationToken ct = default);

    Task<AuthResult> DeleteAccountAsync(string email, CancellationToken ct = default);
}

/// <summary>
/// E-posta ve şifreyle yerel kullanıcı kaydı, profil yönetimi ve oturum doğrulaması yapar.
/// Şifreler PBKDF2 (SHA-256) ve rastgele salt ile özetlenerek kullanıcı veri klasöründeki users.json dosyasında saklanır.
/// </summary>
public sealed class LocalAuthService(IOptions<AppOptions> options, ILogger<LocalAuthService> logger) : IAuthService
{
    private const int SaltSize = 16;
    private const int HashSize = 32;
    private const int Iterations = 100_000;
    private const int MinPasswordLength = 6;
    private const int MaxDisplayNameLength = 80;
    private const int MaxNoteLength = 240;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly Lock _gate = new();

    private string UsersFilePath => Path.Combine(options.Value.ResolveUserDataDirectory(), "users.json");

    public Task<AuthResult> RegisterAsync(string email, string password, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new AuthResult(false, "Geçerli bir e-posta adresi girin."));
        }

        if (string.IsNullOrWhiteSpace(password) || password.Length < MinPasswordLength)
        {
            return Task.FromResult(new AuthResult(false, $"Şifre en az {MinPasswordLength} karakter olmalıdır."));
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                if (accounts.Any(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase)))
                {
                    return Task.FromResult(new AuthResult(false, "Bu e-posta adresiyle zaten bir hesap kayıtlı."));
                }

                var salt = RandomNumberGenerator.GetBytes(SaltSize);
                var hash = HashPassword(password, salt);
                var nowUtc = DateTime.UtcNow;

                accounts.Add(new StoredUserAccount
                {
                    Email = normalizedEmail,
                    Salt = Convert.ToBase64String(salt),
                    PasswordHash = Convert.ToBase64String(hash),
                    CreatedAtUtc = nowUtc,
                    LastLoginAtUtc = nowUtc,
                });

                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(true, Email: normalizedEmail));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Kullanıcı kaydı sırasında dosya hatası oluştu");
                return Task.FromResult(new AuthResult(false, "Hesap kaydedilirken bir hata oluştu. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<AuthResult> LoginAsync(string email, string password, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail) || string.IsNullOrEmpty(password))
        {
            return Task.FromResult(new AuthResult(false, "E-posta adresi veya şifre hatalı."));
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null || !VerifyPassword(password, account.Salt, account.PasswordHash))
                {
                    return Task.FromResult(new AuthResult(false, "E-posta adresi veya şifre hatalı."));
                }

                account.LastLoginAtUtc = DateTime.UtcNow;
                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(true, Email: account.Email));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Giriş doğrulaması sırasında dosya hatası oluştu");
                return Task.FromResult(new AuthResult(false, "Hesap bilgileri okunamadı. Lütfen tekrar deneyin."));
            }
        }
    }

    public bool UserExists(string email)
    {
        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return false;
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                return accounts.Any(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Kullanıcı varlığı kontrol edilemedi");
                return false;
            }
        }
    }

    public UserProfile? GetProfile(string email)
    {
        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return null;
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                return account is null
                    ? null
                    : new UserProfile(
                        account.Email,
                        account.DisplayName,
                        account.Note,
                        account.FavoriteSymbol,
                        account.CreatedAtUtc,
                        account.LastLoginAtUtc);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Profil bilgileri okunamadı");
                return null;
            }
        }
    }

    public Task<AuthResult> UpdateProfileAsync(
        string email,
        string? displayName,
        string? note,
        string? favoriteSymbol,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new AuthResult(false, "Geçerli bir hesap bulunamadı."));
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null)
                {
                    return Task.FromResult(new AuthResult(false, "Kullanıcı hesabı bulunamadı."));
                }

                account.DisplayName = NormalizeOptionalText(displayName, MaxDisplayNameLength);
                account.Note = NormalizeOptionalText(note, MaxNoteLength);
                account.FavoriteSymbol = string.IsNullOrWhiteSpace(favoriteSymbol)
                    ? null
                    : favoriteSymbol.Trim().ToUpperInvariant();

                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(true, Email: account.Email));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Profil güncellenirken dosya hatası oluştu");
                return Task.FromResult(new AuthResult(false, "Profil bilgileri kaydedilemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<AuthResult> ChangePasswordAsync(
        string email,
        string currentPassword,
        string newPassword,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new AuthResult(false, "Kullanıcı hesabı bulunamadı."));
        }

        if (string.IsNullOrWhiteSpace(newPassword) || newPassword.Length < MinPasswordLength)
        {
            return Task.FromResult(new AuthResult(false, $"Yeni şifre en az {MinPasswordLength} karakter olmalıdır."));
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null)
                {
                    return Task.FromResult(new AuthResult(false, "Kullanıcı hesabı bulunamadı."));
                }

                if (string.IsNullOrEmpty(currentPassword) || !VerifyPassword(currentPassword, account.Salt, account.PasswordHash))
                {
                    return Task.FromResult(new AuthResult(false, "Mevcut şifre hatalı."));
                }

                if (string.Equals(currentPassword, newPassword, StringComparison.Ordinal))
                {
                    return Task.FromResult(new AuthResult(false, "Yeni şifre mevcut şifreyle aynı olamaz."));
                }

                var salt = RandomNumberGenerator.GetBytes(SaltSize);
                var hash = HashPassword(newPassword, salt);
                account.Salt = Convert.ToBase64String(salt);
                account.PasswordHash = Convert.ToBase64String(hash);

                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(true, Email: account.Email));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Şifre değiştirilirken dosya hatası oluştu");
                return Task.FromResult(new AuthResult(false, "Şifre güncellenemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<AuthResult> DeleteAccountAsync(string email, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new AuthResult(false, "Kullanıcı hesabı bulunamadı."));
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var removed = accounts.RemoveAll(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (removed == 0)
                {
                    return Task.FromResult(new AuthResult(false, "Kullanıcı hesabı bulunamadı."));
                }

                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(true, Email: normalizedEmail));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogError(ex, "Hesap silinirken dosya hatası oluştu");
                return Task.FromResult(new AuthResult(false, "Hesap silinemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    internal static bool ValidateEmail(string? email) => TryNormalizeEmail(email, out _);

    private static string? NormalizeOptionalText(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length > maxLength ? trimmed[..maxLength] : trimmed;
    }

    private static bool TryNormalizeEmail(string? email, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(email))
        {
            return false;
        }

        var trimmed = email.Trim();
        if (trimmed.Any(char.IsWhiteSpace))
        {
            return false;
        }

        if (!MailAddress.TryCreate(trimmed, out var parsed) ||
            !string.Equals(parsed.Address, trimmed, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var atIndex = trimmed.LastIndexOf('@');
        if (atIndex <= 0 || atIndex >= trimmed.Length - 1)
        {
            return false;
        }

        var domain = trimmed[(atIndex + 1)..];
        var dotIndex = domain.IndexOf('.');
        if (dotIndex <= 0 || dotIndex >= domain.Length - 1 || domain.EndsWith('.'))
        {
            return false;
        }

        normalized = trimmed.ToLowerInvariant();
        return true;
    }

    private static byte[] HashPassword(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, HashSize);

    private static bool VerifyPassword(string password, string saltBase64, string hashBase64)
    {
        try
        {
            var salt = Convert.FromBase64String(saltBase64);
            var expectedHash = Convert.FromBase64String(hashBase64);
            var actualHash = HashPassword(password, salt);
            return CryptographicOperations.FixedTimeEquals(actualHash, expectedHash);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private List<StoredUserAccount> LoadAccountsLocked()
    {
        if (!File.Exists(UsersFilePath))
        {
            return [];
        }

        var json = File.ReadAllText(UsersFilePath);
        return string.IsNullOrWhiteSpace(json)
            ? []
            : JsonSerializer.Deserialize<List<StoredUserAccount>>(json, JsonOptions) ?? [];
    }

    private void SaveAccountsLocked(List<StoredUserAccount> accounts)
    {
        var dir = Path.GetDirectoryName(UsersFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.WriteAllText(UsersFilePath, JsonSerializer.Serialize(accounts, JsonOptions));
    }

    private sealed class StoredUserAccount
    {
        public required string Email { get; set; }

        public required string Salt { get; set; }

        public required string PasswordHash { get; set; }

        public string? DisplayName { get; set; }

        public string? Note { get; set; }

        public string? FavoriteSymbol { get; set; }

        public DateTime CreatedAtUtc { get; set; }

        public DateTime? LastLoginAtUtc { get; set; }
    }
}
