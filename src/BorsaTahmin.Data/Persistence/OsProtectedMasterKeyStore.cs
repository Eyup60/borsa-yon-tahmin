using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace BorsaTahmin.Data.Persistence;

/// <summary>
/// AES-256-GCM ana şifreleme anahtarlarını işletim sisteminin korumalı mekanizmasıyla saklar:
/// - macOS: Keychain (/usr/bin/security, stdin üzerinden; eski düz dosya otomatik taşınır ve sıfırlanıp silinir)
/// - Windows: CurrentUser DPAPI (crypt32.dll CryptProtectData / CryptUnprotectData)
/// - Linux (ve test temp dizinleri): yalnızca sahibi okuyabilen 0600 POSIX izinli dosya
/// </summary>
public static class OsProtectedMasterKeyStore
{
    private const string DpapiPrefix = "dpapi-v1:";
    private static readonly ConcurrentDictionary<string, byte[]> Cache = new(StringComparer.Ordinal);
    private static readonly object SyncLock = new();

    public static byte[] GetOrCreateKey(string keyName, string legacyFilePath, bool legacyIsBase64Text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(keyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(legacyFilePath);

        var fullPath = Path.GetFullPath(legacyFilePath);
        var cacheKey = $"{keyName}:{fullPath}";
        if (Cache.TryGetValue(cacheKey, out var cached))
        {
            return (byte[])cached.Clone();
        }

        lock (SyncLock)
        {
            if (Cache.TryGetValue(cacheKey, out cached))
            {
                return (byte[])cached.Clone();
            }

            byte[] resolved = ResolveOrCreateLocked(keyName, fullPath, legacyIsBase64Text);
            Cache[cacheKey] = (byte[])resolved.Clone();
            return resolved;
        }
    }

    internal static void ClearCacheForTests() => Cache.Clear();

    private static byte[] ResolveOrCreateLocked(string keyName, string fullPath, bool legacyIsBase64Text)
    {
        var isTempPath = IsUnderTempDirectory(fullPath);

        if (OperatingSystem.IsMacOS() && !isTempPath)
        {
            var service = $"BorsaTahmin.{keyName}";
            var account = ComputeAccountId(fullPath);

            var keychainKey = TryReadMacKeychain(service, account);
            if (keychainKey is { Length: 32 })
            {
                // Keychain'de zaten varsa geride kalmış eski düz dosyayı temizle.
                if (File.Exists(fullPath))
                {
                    SecureDeleteFile(fullPath);
                }

                return keychainKey;
            }

            var legacyKey = TryReadLegacyPlainKey(fullPath, legacyIsBase64Text);
            var keyToStore = legacyKey ?? RandomNumberGenerator.GetBytes(32);

            if (TryWriteMacKeychain(service, account, keyToStore))
            {
                var verify = TryReadMacKeychain(service, account);
                if (verify is { Length: 32 } && CryptographicOperations.FixedTimeEquals(verify, keyToStore))
                {
                    if (File.Exists(fullPath))
                    {
                        SecureDeleteFile(fullPath);
                    }

                    return keyToStore;
                }
            }

            // Kilitsiz Keychain olmayan ortamlarda 0600 POSIX izinli dosyaya güvenli geri düş.
            WriteProtectedPosixFile(fullPath, keyToStore, legacyIsBase64Text);
            return keyToStore;
        }

        if (OperatingSystem.IsWindows())
        {
            var entropy = Encoding.UTF8.GetBytes($"BorsaTahmin.{keyName}");
            var existingDpapi = TryReadWindowsDpapiFile(fullPath, entropy);
            if (existingDpapi is { Length: 32 })
            {
                return existingDpapi;
            }

            var legacyKey = TryReadLegacyPlainKey(fullPath, legacyIsBase64Text);
            var keyToStore = legacyKey ?? RandomNumberGenerator.GetBytes(32);
            WriteWindowsDpapiFile(fullPath, keyToStore, entropy);
            return keyToStore;
        }

        var existingPlain = TryReadLegacyPlainKey(fullPath, legacyIsBase64Text);
        if (existingPlain is { Length: 32 })
        {
            EnsureOwnerOnlyMode(fullPath);
            return existingPlain;
        }

        var generated = RandomNumberGenerator.GetBytes(32);
        WriteProtectedPosixFile(fullPath, generated, legacyIsBase64Text);
        return generated;
    }

    private static bool IsUnderTempDirectory(string fullPath)
    {
        var tempRoot = Path.GetFullPath(Path.GetTempPath());
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return fullPath.StartsWith(tempRoot, comparison);
    }

    private static string ComputeAccountId(string fullPath)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(fullPath));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }

    private static byte[]? TryReadLegacyPlainKey(string path, bool isBase64Text)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            if (isBase64Text)
            {
                var text = File.ReadAllText(path, Encoding.UTF8).Trim();
                if (text.StartsWith(DpapiPrefix, StringComparison.Ordinal))
                {
                    return null;
                }

                var decoded = Convert.FromBase64String(text);
                return decoded.Length == 32 ? decoded : null;
            }

            var bytes = File.ReadAllBytes(path);
            if (bytes.Length == 32)
            {
                return bytes;
            }

            var asText = Encoding.UTF8.GetString(bytes).Trim();
            if (!asText.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                var decoded = Convert.FromBase64String(asText);
                return decoded.Length == 32 ? decoded : null;
            }

            return null;
        }
        catch (Exception ex) when (ex is IOException or FormatException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void WriteProtectedPosixFile(string path, byte[] key, bool writeAsBase64Text)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        if (writeAsBase64Text)
        {
            File.WriteAllText(path, Convert.ToBase64String(key), Encoding.UTF8);
        }
        else
        {
            File.WriteAllBytes(path, key);
        }

        EnsureOwnerOnlyMode(path);
    }

    private static void EnsureOwnerOnlyMode(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Desteklenmeyen dosya sistemlerinde sessizce devam et.
            }
        }
    }

    private static void SecureDeleteFile(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.Length > 0 && info.Length <= 4096)
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None);
                var zeros = new byte[info.Length];
                fs.Write(zeros, 0, zeros.Length);
                fs.Flush(flushToDisk: true);
            }

            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Silme başarısızsa çalışma akışını kırma; sonraki açılışta tekrar denenir.
        }
    }

    [SupportedOSPlatform("macos")]
    private static byte[]? TryReadMacKeychain(string service, string account)
    {
        try
        {
            var psi = new ProcessStartInfo("/usr/bin/security")
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("find-generic-password");
            psi.ArgumentList.Add("-s");
            psi.ArgumentList.Add(service);
            psi.ArgumentList.Add("-a");
            psi.ArgumentList.Add(account);
            psi.ArgumentList.Add("-w");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return null;
            }

            var output = proc.StandardOutput.ReadToEnd().Trim();
            proc.WaitForExit(5000);
            if (proc.ExitCode != 0 || string.IsNullOrWhiteSpace(output))
            {
                return null;
            }

            var bytes = Convert.FromBase64String(output);
            return bytes.Length == 32 ? bytes : null;
        }
        catch
        {
            return null;
        }
    }

    [SupportedOSPlatform("macos")]
    private static bool TryWriteMacKeychain(string service, string account, byte[] key)
    {
        try
        {
            var base64 = Convert.ToBase64String(key);
            // Anahtar komut satırı argümanı olarak değil, stdin üzerinden verilir (ps çıktısında görünmez).
            var psi = new ProcessStartInfo("/usr/bin/security")
            {
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add("-i");

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            proc.StandardInput.WriteLine($"add-generic-password -U -s \"{service}\" -a \"{account}\" -w \"{base64}\"");
            proc.StandardInput.Close();
            proc.WaitForExit(5000);
            return proc.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[]? TryReadWindowsDpapiFile(string path, byte[] entropy)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var text = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (!text.StartsWith(DpapiPrefix, StringComparison.Ordinal))
            {
                return null;
            }

            var protectedBytes = Convert.FromBase64String(text[DpapiPrefix.Length..]);
            var plain = UnprotectWithDpapi(protectedBytes, entropy);
            return plain.Length == 32 ? plain : null;
        }
        catch
        {
            return null;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void WriteWindowsDpapiFile(string path, byte[] key, byte[] entropy)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var protectedBytes = ProtectWithDpapi(key, entropy);
        File.WriteAllText(path, DpapiPrefix + Convert.ToBase64String(protectedBytes), Encoding.UTF8);
    }

    [SupportedOSPlatform("windows")]
    private static byte[] ProtectWithDpapi(byte[] plainBytes, byte[] entropy)
    {
        const int CryptProtectUiForbidden = 0x1;
        var inBlob = CreateBlob(plainBytes);
        var entropyBlob = CreateBlob(entropy);
        var outBlob = new DataBlob();

        try
        {
            if (!CryptProtectData(ref inBlob, null, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
            {
                throw new CryptographicException("DPAPI şifreleme başarısız oldu.", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            FreeBlob(ref inBlob);
            FreeBlob(ref entropyBlob);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    [SupportedOSPlatform("windows")]
    private static byte[] UnprotectWithDpapi(byte[] protectedBytes, byte[] entropy)
    {
        const int CryptProtectUiForbidden = 0x1;
        var inBlob = CreateBlob(protectedBytes);
        var entropyBlob = CreateBlob(entropy);
        var outBlob = new DataBlob();

        try
        {
            if (!CryptUnprotectData(ref inBlob, IntPtr.Zero, ref entropyBlob, IntPtr.Zero, IntPtr.Zero, CryptProtectUiForbidden, out outBlob))
            {
                throw new CryptographicException("DPAPI şifre çözme başarısız oldu.", new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error()));
            }

            var result = new byte[outBlob.cbData];
            Marshal.Copy(outBlob.pbData, result, 0, outBlob.cbData);
            return result;
        }
        finally
        {
            FreeBlob(ref inBlob);
            FreeBlob(ref entropyBlob);
            if (outBlob.pbData != IntPtr.Zero)
            {
                LocalFree(outBlob.pbData);
            }
        }
    }

    private static DataBlob CreateBlob(byte[] bytes)
    {
        var ptr = Marshal.AllocHGlobal(bytes.Length);
        Marshal.Copy(bytes, 0, ptr, bytes.Length);
        return new DataBlob { cbData = bytes.Length, pbData = ptr };
    }

    private static void FreeBlob(ref DataBlob blob)
    {
        if (blob.pbData != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(blob.pbData);
            blob.pbData = IntPtr.Zero;
            blob.cbData = 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DataBlob
    {
        public int cbData;
        public IntPtr pbData;
    }

    [SupportedOSPlatform("windows")]
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptProtectData(
        ref DataBlob pDataIn,
        string? szDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [SupportedOSPlatform("windows")]
    [DllImport("crypt32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CryptUnprotectData(
        ref DataBlob pDataIn,
        IntPtr ppszDataDescr,
        ref DataBlob pOptionalEntropy,
        IntPtr pvReserved,
        IntPtr pPromptStruct,
        int dwFlags,
        out DataBlob pDataOut);

    [SupportedOSPlatform("windows")]
    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);
}
