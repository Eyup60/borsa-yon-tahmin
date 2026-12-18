using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using BorsaTahmin.Core.Options;
using BorsaTahmin.Core.Wealth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Data.Persistence;

/// <summary>
/// Sistem ve kullanıcı API anahtarlarını AES-256-GCM ile şifreleyerek SQLite'da saklar.
/// Kullanıcı borsa anahtarları için "Sadece Okuma (Read-Only)" onayı zorunludur.
/// </summary>
public sealed class SecureApiConnectionStore(
    IDbContextFactory<BorsaDbContext> dbFactory,
    IOptions<AppOptions> options) : ISecureApiConnectionStore
{
    private readonly Lock _keyLock = new();

    private string KeyFilePath => Path.Combine(options.Value.ResolveUserDataDirectory(), "wealth-key.bin");

    public async Task<IReadOnlyList<ApiConnection>> GetConnectionsAsync(string userEmail, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ApiConnections
            .AsNoTracking()
            .Where(c => c.UserEmail == email || c.Scope == ApiConnectionScope.SystemProvider)
            .OrderBy(c => c.Scope)
            .ThenBy(c => c.ProviderName)
            .ToListAsync(ct);
    }

    public async Task<ApiConnection> SaveConnectionAsync(
        string userEmail,
        string providerName,
        ApiConnectionScope scope,
        string apiKey,
        string? apiSecret,
        bool isReadOnlyConfirmed,
        CancellationToken ct = default)
    {
        var trimmedProvider = providerName?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedProvider))
        {
            throw new ArgumentException("Sağlayıcı adı boş olamaz.", nameof(providerName));
        }

        var trimmedKey = apiKey?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(trimmedKey))
        {
            throw new ArgumentException("API Anahtarı (Key) boş olamaz.", nameof(apiKey));
        }

        if (scope == ApiConnectionScope.UserExchangeReadOnly && !isReadOnlyConfirmed)
        {
            throw new InvalidOperationException("Kullanıcı borsa bağlantılarında yalnızca 'Sadece Okuma (Read-Only)' anahtar izni onaylanmalıdır.");
        }

        var ownerEmail = scope == ApiConnectionScope.SystemProvider ? "system" : NormalizeEmail(userEmail);
        var payloadJson = JsonSerializer.Serialize(new SecretPayload(trimmedKey, apiSecret?.Trim()));
        var encrypted = Encrypt(payloadJson);
        var masked = MaskKey(trimmedKey);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.ApiConnections.FirstOrDefaultAsync(
            c => c.UserEmail == ownerEmail && c.ProviderName == trimmedProvider && c.Scope == scope,
            ct);

        if (existing is null)
        {
            existing = new ApiConnection
            {
                Id = Guid.NewGuid(),
                UserEmail = ownerEmail,
                ProviderName = trimmedProvider,
                Scope = scope,
                MaskedKey = masked,
                EncryptedPayload = encrypted,
                IsReadOnlyConfirmed = scope == ApiConnectionScope.SystemProvider || isReadOnlyConfirmed,
                UpdatedAtUtc = DateTime.UtcNow,
            };
            db.ApiConnections.Add(existing);
        }
        else
        {
            existing.MaskedKey = masked;
            existing.EncryptedPayload = encrypted;
            existing.IsReadOnlyConfirmed = scope == ApiConnectionScope.SystemProvider || isReadOnlyConfirmed;
            existing.UpdatedAtUtc = DateTime.UtcNow;
        }

        await db.SaveChangesAsync(ct);
        return existing;
    }

    public async Task<DecryptedApiConnection?> DecryptConnectionAsync(string userEmail, Guid connectionId, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var record = await db.ApiConnections
            .AsNoTracking()
            .FirstOrDefaultAsync(
                c => c.Id == connectionId && (c.UserEmail == email || c.Scope == ApiConnectionScope.SystemProvider),
                ct);

        if (record is null)
        {
            return null;
        }

        var json = Decrypt(record.EncryptedPayload);
        var payload = JsonSerializer.Deserialize<SecretPayload>(json)
                      ?? throw new CryptographicException("Şifreli API verisi çözülemedi.");

        return new DecryptedApiConnection(
            record.Id,
            record.ProviderName,
            record.Scope,
            record.MaskedKey,
            payload.ApiKey,
            payload.ApiSecret,
            record.IsReadOnlyConfirmed,
            record.UpdatedAtUtc);
    }

    public async Task<string?> ResolveSystemApiKeyAsync(string envVarOrProviderName, string userEmail = "system", CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(envVarOrProviderName))
        {
            return null;
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var record = await db.ApiConnections
            .AsNoTracking()
            .FirstOrDefaultAsync(
                c => c.Scope == ApiConnectionScope.SystemProvider
                     && c.ProviderName == envVarOrProviderName.Trim(),
                ct);

        if (record is not null)
        {
            try
            {
                var json = Decrypt(record.EncryptedPayload);
                var payload = JsonSerializer.Deserialize<SecretPayload>(json);
                if (!string.IsNullOrWhiteSpace(payload?.ApiKey))
                {
                    return payload.ApiKey;
                }
            }
            catch (CryptographicException)
            {
                // Şifre çözme başarısızsa ortam değişkenine düş.
            }
        }

        var envVal = Environment.GetEnvironmentVariable(envVarOrProviderName.Trim());
        return string.IsNullOrWhiteSpace(envVal) ? null : envVal.Trim();
    }

    public async Task DeleteConnectionAsync(string userEmail, Guid connectionId, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var entity = await db.ApiConnections.FirstOrDefaultAsync(
            c => c.Id == connectionId && (c.UserEmail == email || c.Scope == ApiConnectionScope.SystemProvider),
            ct);

        if (entity is not null)
        {
            db.ApiConnections.Remove(entity);
            await db.SaveChangesAsync(ct);
        }
    }

    public async Task DeleteUserConnectionsAsync(string userEmail, CancellationToken ct = default)
    {
        var email = NormalizeEmail(userEmail);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var userConnections = await db.ApiConnections
            .Where(c => c.UserEmail == email && c.Scope != ApiConnectionScope.SystemProvider)
            .ToListAsync(ct);

        if (userConnections.Count > 0)
        {
            db.ApiConnections.RemoveRange(userConnections);
            await db.SaveChangesAsync(ct);
        }
    }

    private string Encrypt(string plainText)
    {
        var key = GetOrCreateMasterKey();
        var nonce = RandomNumberGenerator.GetBytes(AesGcm.NonceByteSizes.MaxSize);
        var plainBytes = Encoding.UTF8.GetBytes(plainText);
        var cipherBytes = new byte[plainBytes.Length];
        var tag = new byte[AesGcm.TagByteSizes.MaxSize];

        using var aes = new AesGcm(key, AesGcm.TagByteSizes.MaxSize);
        aes.Encrypt(nonce, plainBytes, cipherBytes, tag);

        return $"v1:{Convert.ToBase64String(nonce)}:{Convert.ToBase64String(tag)}:{Convert.ToBase64String(cipherBytes)}";
    }

    private string Decrypt(string packed)
    {
        var parts = packed.Split(':', 4);
        if (parts.Length != 4 || parts[0] != "v1")
        {
            throw new CryptographicException("Desteklenmeyen şifreli veri biçimi.");
        }

        var key = GetOrCreateMasterKey();
        var nonce = Convert.FromBase64String(parts[1]);
        var tag = Convert.FromBase64String(parts[2]);
        var cipherBytes = Convert.FromBase64String(parts[3]);
        var plainBytes = new byte[cipherBytes.Length];

        using var aes = new AesGcm(key, AesGcm.TagByteSizes.MaxSize);
        aes.Decrypt(nonce, cipherBytes, tag, plainBytes);

        return Encoding.UTF8.GetString(plainBytes);
    }

    private byte[] GetOrCreateMasterKey()
    {
        lock (_keyLock)
        {
            if (File.Exists(KeyFilePath))
            {
                var bytes = File.ReadAllBytes(KeyFilePath);
                if (bytes.Length == 32)
                {
                    return bytes;
                }
            }

            var dir = Path.GetDirectoryName(KeyFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var generated = RandomNumberGenerator.GetBytes(32);
            File.WriteAllBytes(KeyFilePath, generated);
            return generated;
        }
    }

    internal static string MaskKey(string key)
    {
        if (key.Length <= 8)
        {
            return key.Length <= 2 ? "••••" : $"{key[0]}••••{key[^1]}";
        }

        return $"{key[..4]}••••{key[^4..]}";
    }

    private static string NormalizeEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? "guest@local" : email.Trim().ToLowerInvariant();

    private sealed record SecretPayload(string ApiKey, string? ApiSecret);
}
