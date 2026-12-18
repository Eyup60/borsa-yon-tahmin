using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.App.Services;

public sealed record AuthResult(
    bool Success,
    string? ErrorMessage = null,
    string? Email = null,
    bool RequiresTwoFactor = false,
    bool UsedRecoveryCode = false,
    int RemainingRecoveryCodes = 0);

public sealed record UserProfile(
    string Email,
    string? DisplayName,
    string? Note,
    string? FavoriteSymbol,
    DateTime CreatedAtUtc,
    DateTime? LastLoginAtUtc,
    bool TwoFactorEnabled = false,
    int RemainingRecoveryCodes = 0);

public sealed record TwoFactorSetupInfo(
    string Email,
    string SecretBase32,
    string FormattedSecret,
    string OtpAuthUri,
    IReadOnlyList<string> RecoveryCodes);

public sealed record TwoFactorStatus(
    bool IsEnabled,
    DateTime? EnabledAtUtc,
    int RemainingRecoveryCodes);

public sealed record RecoveryCodeRegenerateResult(
    bool Success,
    IReadOnlyList<string> RecoveryCodes,
    string? ErrorMessage = null);

public interface IAuthService
{
    Task<AuthResult> RegisterAsync(string email, string password, CancellationToken ct = default);

    Task<AuthResult> LoginAsync(string email, string password, CancellationToken ct = default);

    Task<AuthResult> VerifyTwoFactorLoginAsync(string email, string code, CancellationToken ct = default);

    TwoFactorStatus GetTwoFactorStatus(string email);

    Task<TwoFactorSetupInfo?> BeginTwoFactorSetupAsync(string email, CancellationToken ct = default);

    Task<AuthResult> ConfirmTwoFactorSetupAsync(string email, string sixDigitCode, CancellationToken ct = default);

    Task CancelTwoFactorSetupAsync(string email, CancellationToken ct = default);

    Task<AuthResult> VerifyStepUpCodeAsync(string email, string code, CancellationToken ct = default);

    Task<AuthResult> DisableTwoFactorAsync(
        string email,
        string currentPassword,
        string? totpOrRecoveryCode,
        CancellationToken ct = default);

    Task<RecoveryCodeRegenerateResult> RegenerateRecoveryCodesAsync(
        string email,
        string currentPassword,
        string? totpOrRecoveryCode,
        CancellationToken ct = default);

    bool UserExists(string email);

    UserProfile? GetProfile(string email);

    Task<AuthResult> UpdateProfileAsync(string email, string? displayName, string? note, string? favoriteSymbol, CancellationToken ct = default);

    Task<AuthResult> ChangePasswordAsync(string email, string currentPassword, string newPassword, CancellationToken ct = default);

    Task<AuthResult> ChangePasswordAsync(
        string email,
        string currentPassword,
        string newPassword,
        string? totpOrRecoveryCode,
        CancellationToken ct = default)
        => ChangePasswordAsync(email, currentPassword, newPassword, ct);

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
    private string MasterKeyPath => Path.Combine(options.Value.ResolveUserDataDirectory(), "auth-master.key");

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

                if (account.TwoFactorEnabled && !string.IsNullOrWhiteSpace(account.EncryptedTotpSecret))
                {
                    return Task.FromResult(new AuthResult(
                        false,
                        Email: account.Email,
                        RequiresTwoFactor: true,
                        RemainingRecoveryCodes: CountRemainingRecoveryCodes(account)));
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

    public Task<AuthResult> VerifyTwoFactorLoginAsync(string email, string code, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new AuthResult(false, "Geçerli bir hesap bulunamadı."));
        }

        if (string.IsNullOrWhiteSpace(code))
        {
            return Task.FromResult(new AuthResult(false, "Lütfen 6 haneli doğrulama kodunu veya kurtarma kodunu girin."));
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null || !account.TwoFactorEnabled || string.IsNullOrWhiteSpace(account.EncryptedTotpSecret))
                {
                    return Task.FromResult(new AuthResult(false, "Bu hesap için 2FA yapılandırması bulunamadı."));
                }

                var (ok, usedRecovery, error) = VerifySecondFactorLocked(account, code);
                if (!ok)
                {
                    return Task.FromResult(new AuthResult(false, error ?? "Doğrulama kodu geçersiz.", Email: account.Email, RequiresTwoFactor: true));
                }

                account.LastLoginAtUtc = DateTime.UtcNow;
                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(
                    true,
                    Email: account.Email,
                    UsedRecoveryCode: usedRecovery,
                    RemainingRecoveryCodes: CountRemainingRecoveryCodes(account)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or CryptographicException)
            {
                logger.LogError(ex, "2FA giriş doğrulaması sırasında hata oluştu");
                return Task.FromResult(new AuthResult(false, "Doğrulama tamamlanamadı. Lütfen tekrar deneyin."));
            }
        }
    }

    public TwoFactorStatus GetTwoFactorStatus(string email)
    {
        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return new TwoFactorStatus(false, null, 0);
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null)
                {
                    return new TwoFactorStatus(false, null, 0);
                }

                return new TwoFactorStatus(
                    account.TwoFactorEnabled && !string.IsNullOrWhiteSpace(account.EncryptedTotpSecret),
                    account.TwoFactorEnabledAtUtc,
                    CountRemainingRecoveryCodes(account));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                return new TwoFactorStatus(false, null, 0);
            }
        }
    }

    public Task<TwoFactorSetupInfo?> BeginTwoFactorSetupAsync(string email, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult<TwoFactorSetupInfo?>(null);
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null)
                {
                    return Task.FromResult<TwoFactorSetupInfo?>(null);
                }

                var secret = TotpHelper.GenerateSecret();
                var recoveryCodes = TotpHelper.GenerateRecoveryCodes();

                account.PendingEncryptedTotpSecret = EncryptSecretLocked(secret);
                account.PendingRecoveryCodes = HashRecoveryCodes(recoveryCodes);
                SaveAccountsLocked(accounts);

                var info = new TwoFactorSetupInfo(
                    account.Email,
                    secret,
                    TotpHelper.FormatSecretForDisplay(secret),
                    TotpHelper.BuildOtpAuthUri(account.Email, secret),
                    recoveryCodes);

                return Task.FromResult<TwoFactorSetupInfo?>(info);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or CryptographicException)
            {
                logger.LogError(ex, "2FA kurulumu başlatılamadı");
                return Task.FromResult<TwoFactorSetupInfo?>(null);
            }
        }
    }

    public Task<AuthResult> ConfirmTwoFactorSetupAsync(string email, string sixDigitCode, CancellationToken ct = default)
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
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null || string.IsNullOrWhiteSpace(account.PendingEncryptedTotpSecret))
                {
                    return Task.FromResult(new AuthResult(false, "Aktif bir 2FA kurulumu bulunamadı."));
                }

                var secret = DecryptSecretLocked(account.PendingEncryptedTotpSecret);
                if (!TotpHelper.VerifyCode(secret, sixDigitCode, DateTime.UtcNow, null, out var matchedStep))
                {
                    return Task.FromResult(new AuthResult(false, "6 haneli doğrulama kodu geçersiz. Saatinizin doğru olduğundan emin olun."));
                }

                account.EncryptedTotpSecret = account.PendingEncryptedTotpSecret;
                account.RecoveryCodes = account.PendingRecoveryCodes ?? [];
                account.PendingEncryptedTotpSecret = null;
                account.PendingRecoveryCodes = null;
                account.TwoFactorEnabled = true;
                account.TwoFactorEnabledAtUtc = DateTime.UtcNow;
                account.LastTotpTimeStep = matchedStep;

                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(
                    true,
                    Email: account.Email,
                    RemainingRecoveryCodes: CountRemainingRecoveryCodes(account)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or CryptographicException)
            {
                logger.LogError(ex, "2FA kurulumu onaylanırken hata oluştu");
                return Task.FromResult(new AuthResult(false, "2FA etkinleştirilemedi. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task CancelTwoFactorSetupAsync(string email, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.CompletedTask;
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is not null && (account.PendingEncryptedTotpSecret is not null || account.PendingRecoveryCodes is not null))
                {
                    account.PendingEncryptedTotpSecret = null;
                    account.PendingRecoveryCodes = null;
                    SaveAccountsLocked(accounts);
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Bekleyen 2FA kurulumu temizlenemedi");
            }
        }

        return Task.CompletedTask;
    }

    public Task<AuthResult> VerifyStepUpCodeAsync(string email, string code, CancellationToken ct = default)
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
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null || !account.TwoFactorEnabled || string.IsNullOrWhiteSpace(account.EncryptedTotpSecret))
                {
                    return Task.FromResult(new AuthResult(true, Email: normalizedEmail));
                }

                var (ok, usedRecovery, error) = VerifySecondFactorLocked(account, code);
                if (!ok)
                {
                    return Task.FromResult(new AuthResult(false, error ?? "6 haneli doğrulama kodu hatalı."));
                }

                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(
                    true,
                    Email: account.Email,
                    UsedRecoveryCode: usedRecovery,
                    RemainingRecoveryCodes: CountRemainingRecoveryCodes(account)));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or CryptographicException)
            {
                logger.LogError(ex, "Ek doğrulama sırasında hata oluştu");
                return Task.FromResult(new AuthResult(false, "Doğrulama yapılamadı."));
            }
        }
    }

    public Task<AuthResult> DisableTwoFactorAsync(
        string email,
        string currentPassword,
        string? totpOrRecoveryCode,
        CancellationToken ct = default)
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
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null)
                {
                    return Task.FromResult(new AuthResult(false, "Kullanıcı hesabı bulunamadı."));
                }

                if (string.IsNullOrEmpty(currentPassword) || !VerifyPassword(currentPassword, account.Salt, account.PasswordHash))
                {
                    return Task.FromResult(new AuthResult(false, "Mevcut şifre hatalı."));
                }

                if (account.TwoFactorEnabled && !string.IsNullOrWhiteSpace(account.EncryptedTotpSecret))
                {
                    var (ok, _, error) = VerifySecondFactorLocked(account, totpOrRecoveryCode ?? string.Empty);
                    if (!ok)
                    {
                        return Task.FromResult(new AuthResult(false, error ?? "6 haneli Authenticator veya kurtarma kodu geçersiz."));
                    }
                }

                account.TwoFactorEnabled = false;
                account.TwoFactorEnabledAtUtc = null;
                account.EncryptedTotpSecret = null;
                account.PendingEncryptedTotpSecret = null;
                account.RecoveryCodes = [];
                account.PendingRecoveryCodes = null;
                account.LastTotpTimeStep = null;

                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(true, Email: account.Email));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or CryptographicException)
            {
                logger.LogError(ex, "2FA devre dışı bırakılırken hata oluştu");
                return Task.FromResult(new AuthResult(false, "2FA kapatılamadı. Lütfen tekrar deneyin."));
            }
        }
    }

    public Task<RecoveryCodeRegenerateResult> RegenerateRecoveryCodesAsync(
        string email,
        string currentPassword,
        string? totpOrRecoveryCode,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (!TryNormalizeEmail(email, out var normalizedEmail))
        {
            return Task.FromResult(new RecoveryCodeRegenerateResult(false, [], "Kullanıcı hesabı bulunamadı."));
        }

        lock (_gate)
        {
            try
            {
                var accounts = LoadAccountsLocked();
                var account = accounts.FirstOrDefault(a => string.Equals(a.Email, normalizedEmail, StringComparison.OrdinalIgnoreCase));
                if (account is null || !account.TwoFactorEnabled || string.IsNullOrWhiteSpace(account.EncryptedTotpSecret))
                {
                    return Task.FromResult(new RecoveryCodeRegenerateResult(false, [], "Önce iki aşamalı doğrulamayı etkinleştirin."));
                }

                if (string.IsNullOrEmpty(currentPassword) || !VerifyPassword(currentPassword, account.Salt, account.PasswordHash))
                {
                    return Task.FromResult(new RecoveryCodeRegenerateResult(false, [], "Mevcut şifre hatalı."));
                }

                var (ok, _, error) = VerifySecondFactorLocked(account, totpOrRecoveryCode ?? string.Empty);
                if (!ok)
                {
                    return Task.FromResult(new RecoveryCodeRegenerateResult(false, [], error ?? "6 haneli doğrulama kodu geçersiz."));
                }

                var newCodes = TotpHelper.GenerateRecoveryCodes();
                account.RecoveryCodes = HashRecoveryCodes(newCodes);
                SaveAccountsLocked(accounts);

                return Task.FromResult(new RecoveryCodeRegenerateResult(true, newCodes));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or CryptographicException)
            {
                logger.LogError(ex, "Kurtarma kodları yenilenemedi");
                return Task.FromResult(new RecoveryCodeRegenerateResult(false, [], "Kurtarma kodları yenilenemedi."));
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
                        account.LastLoginAtUtc,
                        account.TwoFactorEnabled && !string.IsNullOrWhiteSpace(account.EncryptedTotpSecret),
                        CountRemainingRecoveryCodes(account));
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
        => ChangePasswordAsync(email, currentPassword, newPassword, totpOrRecoveryCode: null, ct);

    public Task<AuthResult> ChangePasswordAsync(
        string email,
        string currentPassword,
        string newPassword,
        string? totpOrRecoveryCode,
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

                if (account.TwoFactorEnabled && !string.IsNullOrWhiteSpace(account.EncryptedTotpSecret))
                {
                    var (ok, _, error) = VerifySecondFactorLocked(account, totpOrRecoveryCode ?? string.Empty);
                    if (!ok)
                    {
                        return Task.FromResult(new AuthResult(false, error ?? "2FA etkin hesapta şifre değiştirmek için 6 haneli Authenticator kodu gereklidir."));
                    }
                }

                var salt = RandomNumberGenerator.GetBytes(SaltSize);
                var hash = HashPassword(newPassword, salt);
                account.Salt = Convert.ToBase64String(salt);
                account.PasswordHash = Convert.ToBase64String(hash);

                SaveAccountsLocked(accounts);
                return Task.FromResult(new AuthResult(true, Email: account.Email));
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException or CryptographicException)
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

    private (bool Success, bool UsedRecoveryCode, string? ErrorMessage) VerifySecondFactorLocked(StoredUserAccount account, string rawCode)
    {
        var trimmed = rawCode?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return (false, false, "Lütfen 6 haneli doğrulama kodunu veya kurtarma kodunu girin.");
        }

        var secret = DecryptSecretLocked(account.EncryptedTotpSecret!);
        var onlyDigitsOrSeparators = trimmed.Replace(" ", "", StringComparison.Ordinal).Replace("-", "", StringComparison.Ordinal);
        if (onlyDigitsOrSeparators.Length == 6 && onlyDigitsOrSeparators.All(char.IsAsciiDigit))
        {
            if (TotpHelper.VerifyCode(secret, trimmed, DateTime.UtcNow, account.LastTotpTimeStep, out var matchedStep))
            {
                account.LastTotpTimeStep = matchedStep;
                return (true, false, null);
            }

            return (false, false, "6 haneli Authenticator kodu geçersiz veya süresi dolmuş.");
        }

        var normalizedRecovery = TotpHelper.NormalizeRecoveryCode(trimmed);
        if (!string.IsNullOrEmpty(normalizedRecovery) && account.RecoveryCodes is { Count: > 0 })
        {
            foreach (var entry in account.RecoveryCodes)
            {
                if (entry.UsedAtUtc is null && VerifyPassword(normalizedRecovery, entry.Salt, entry.CodeHash))
                {
                    entry.UsedAtUtc = DateTime.UtcNow;
                    return (true, true, null);
                }
            }
        }

        return (false, false, "Doğrulama kodu veya kurtarma kodu geçersiz.");
    }

    private static int CountRemainingRecoveryCodes(StoredUserAccount account) =>
        account.RecoveryCodes?.Count(c => c.UsedAtUtc is null) ?? 0;

    private static List<StoredRecoveryCode> HashRecoveryCodes(IReadOnlyList<string> plainCodes)
    {
        var list = new List<StoredRecoveryCode>(plainCodes.Count);
        foreach (var plain in plainCodes)
        {
            var normalized = TotpHelper.NormalizeRecoveryCode(plain);
            var salt = RandomNumberGenerator.GetBytes(SaltSize);
            var hash = HashPassword(normalized, salt);
            list.Add(new StoredRecoveryCode
            {
                Salt = Convert.ToBase64String(salt),
                CodeHash = Convert.ToBase64String(hash),
            });
        }

        return list;
    }

    private string EncryptSecretLocked(string plaintext)
    {
        var key = GetOrCreateMasterKeyLocked();
        var plainBytes = Encoding.UTF8.GetBytes(plaintext);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plainBytes.Length];
        var tag = new byte[16];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Encrypt(nonce, plainBytes, cipher, tag);
        }

        var blob = new byte[nonce.Length + tag.Length + cipher.Length];
        nonce.CopyTo(blob, 0);
        tag.CopyTo(blob, 12);
        cipher.CopyTo(blob, 28);
        return Convert.ToBase64String(blob);
    }

    private string DecryptSecretLocked(string encryptedBase64)
    {
        var blob = Convert.FromBase64String(encryptedBase64);
        if (blob.Length < 28)
        {
            throw new CryptographicException("Şifreli TOTP gizli anahtarı geçersiz.");
        }

        var key = GetOrCreateMasterKeyLocked();
        var nonce = blob.AsSpan(0, 12);
        var tag = blob.AsSpan(12, 16);
        var cipher = blob.AsSpan(28);
        var plain = new byte[cipher.Length];
        using (var aes = new AesGcm(key, 16))
        {
            aes.Decrypt(nonce, cipher, tag, plain);
        }

        return Encoding.UTF8.GetString(plain);
    }

    private byte[] GetOrCreateMasterKeyLocked()
    {
        if (File.Exists(MasterKeyPath))
        {
            var existing = Convert.FromBase64String(File.ReadAllText(MasterKeyPath).Trim());
            if (existing.Length == 32)
            {
                return existing;
            }
        }

        var dir = Path.GetDirectoryName(MasterKeyPath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var key = RandomNumberGenerator.GetBytes(32);
        File.WriteAllText(MasterKeyPath, Convert.ToBase64String(key));
        return key;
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

    private sealed class StoredRecoveryCode
    {
        public required string Salt { get; set; }

        public required string CodeHash { get; set; }

        public DateTime? UsedAtUtc { get; set; }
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

        public bool TwoFactorEnabled { get; set; }

        public DateTime? TwoFactorEnabledAtUtc { get; set; }

        public string? EncryptedTotpSecret { get; set; }

        public string? PendingEncryptedTotpSecret { get; set; }

        public long? LastTotpTimeStep { get; set; }

        public List<StoredRecoveryCode>? RecoveryCodes { get; set; }

        public List<StoredRecoveryCode>? PendingRecoveryCodes { get; set; }
    }
}
