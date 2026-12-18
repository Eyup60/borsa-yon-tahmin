using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace BorsaTahmin.App.Services;

/// <summary>
/// RFC 6238 TOTP (6 haneli, 30 saniyelik, HMAC-SHA1) üretimi, doğrulaması ve tek kullanımlık kurtarma kodu yardımcıları.
/// </summary>
public static class TotpHelper
{
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private const string RecoveryAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private const int TimeStepSeconds = 30;
    private const int CodeDigits = 6;
    private const int CodeModulo = 1_000_000;

    /// <summary>Yeni bir TOTP gizli anahtarı üretir (varsayılan 160 bit = 32 Base32 karakteri).</summary>
    public static string GenerateSecret(int byteLength = 20)
    {
        var bytes = RandomNumberGenerator.GetBytes(byteLength);
        return ToBase32(bytes);
    }

    /// <summary>Base32 gizli anahtarı elle giriş için 4 karakterlik gruplara ayırır.</summary>
    public static string FormatSecretForDisplay(string base32Secret)
    {
        var clean = CleanToken(base32Secret).ToUpperInvariant();
        if (clean.Length <= 4)
        {
            return clean;
        }

        var sb = new StringBuilder(clean.Length + clean.Length / 4);
        for (var i = 0; i < clean.Length; i++)
        {
            if (i > 0 && i % 4 == 0)
            {
                sb.Append(' ');
            }

            sb.Append(clean[i]);
        }

        return sb.ToString();
    }

    /// <summary>Google / Microsoft Authenticator için standart otpauth:// URI üretir.</summary>
    public static string BuildOtpAuthUri(string email, string base32Secret, string issuer = "Borsa Yon Tahmin")
    {
        var cleanSecret = CleanToken(base32Secret).ToUpperInvariant();
        var escapedIssuer = Uri.EscapeDataString(issuer);
        var escapedLabel = $"{escapedIssuer}:{Uri.EscapeDataString(email.Trim().ToLowerInvariant())}";
        return $"otpauth://totp/{escapedLabel}?secret={cleanSecret}&issuer={escapedIssuer}&algorithm=SHA1&digits={CodeDigits}&period={TimeStepSeconds}";
    }

    public static long GetTimeStep(DateTime utcNow)
    {
        var utc = utcNow.Kind == DateTimeKind.Utc ? utcNow : utcNow.ToUniversalTime();
        var unixSeconds = new DateTimeOffset(utc).ToUnixTimeSeconds();
        return Math.DivRem(unixSeconds, TimeStepSeconds, out _);
    }

    /// <summary>Verilen Base32 gizli anahtar ve zaman adımı için 6 haneli TOTP kodunu hesaplar.</summary>
    public static string ComputeCode(string base32Secret, long timeStep)
    {
        var key = FromBase32(base32Secret);
        return ComputeCode(key, timeStep);
    }

    internal static string ComputeCode(ReadOnlySpan<byte> secretKey, long timeStep)
    {
        Span<byte> counter = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(timeStep & 0xFF);
            timeStep >>= 8;
        }

        Span<byte> hash = stackalloc byte[20];
        HMACSHA1.HashData(secretKey, counter, hash);

        var offset = hash[^1] & 0x0F;
        var binary = ((hash[offset] & 0x7F) << 24)
            | ((hash[offset + 1] & 0xFF) << 16)
            | ((hash[offset + 2] & 0xFF) << 8)
            | (hash[offset + 3] & 0xFF);

        var otp = binary % CodeModulo;
        return otp.ToString("D6", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 6 haneli TOTP kodunu ±1 adım (±30 sn) saat kayması toleransı ve tekrar kullanım (replay) korumasıyla doğrular.
    /// </summary>
    public static bool VerifyCode(
        string base32Secret,
        string userCode,
        DateTime utcNow,
        long? lastUsedTimeStep,
        out long matchedTimeStep,
        int allowedDriftSteps = 1)
    {
        matchedTimeStep = 0;
        var cleaned = CleanToken(userCode);
        if (cleaned.Length != CodeDigits)
        {
            return false;
        }

        foreach (var c in cleaned)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }
        }

        byte[] secretBytes;
        try
        {
            secretBytes = FromBase32(base32Secret);
        }
        catch (FormatException)
        {
            return false;
        }

        if (secretBytes.Length == 0)
        {
            return false;
        }

        var currentStep = GetTimeStep(utcNow);
        Span<byte> userBytes = stackalloc byte[CodeDigits];
        Encoding.ASCII.GetBytes(cleaned, userBytes);

        for (var delta = 0; delta <= allowedDriftSteps; delta++)
        {
            if (TryCheckStep(secretBytes, currentStep + delta, lastUsedTimeStep, userBytes))
            {
                matchedTimeStep = currentStep + delta;
                return true;
            }

            if (delta > 0 && TryCheckStep(secretBytes, currentStep - delta, lastUsedTimeStep, userBytes))
            {
                matchedTimeStep = currentStep - delta;
                return true;
            }
        }

        return false;
    }

    private static bool TryCheckStep(
        ReadOnlySpan<byte> secretBytes,
        long candidateStep,
        long? lastUsedTimeStep,
        ReadOnlySpan<byte> userBytes)
    {
        if (lastUsedTimeStep.HasValue && candidateStep <= lastUsedTimeStep.Value)
        {
            return false;
        }

        Span<byte> expectedBytes = stackalloc byte[CodeDigits];
        var expected = ComputeCode(secretBytes, candidateStep);
        Encoding.ASCII.GetBytes(expected, expectedBytes);
        return CryptographicOperations.FixedTimeEquals(expectedBytes, userBytes);
    }

    /// <summary>8 adet okunaklı, karıştırılması zor karakterlerden oluşan tek kullanımlık kurtarma kodu üretir (XXXX-XXXX).</summary>
    public static IReadOnlyList<string> GenerateRecoveryCodes(int count = 8)
    {
        var codes = new List<string>(count);
        var unique = new HashSet<string>(StringComparer.Ordinal);
        Span<char> chars = stackalloc char[9];
        chars[4] = '-';

        while (codes.Count < count)
        {
            for (var i = 0; i < 4; i++)
            {
                chars[i] = RecoveryAlphabet[RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length)];
            }

            for (var i = 5; i < 9; i++)
            {
                chars[i] = RecoveryAlphabet[RandomNumberGenerator.GetInt32(RecoveryAlphabet.Length)];
            }

            var code = new string(chars);
            if (unique.Add(code))
            {
                codes.Add(code);
            }
        }

        return codes;
    }

    /// <summary>Kurtarma kodundaki boşluk ve tireleri kaldırıp büyük harfe çevirir.</summary>
    public static string NormalizeRecoveryCode(string? code) =>
        CleanToken(code).ToUpperInvariant();

    public static string ToBase32(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return string.Empty;
        }

        var output = new StringBuilder((data.Length * 8 + 4) / 5);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                var index = (buffer >> (bitsLeft - 5)) & 0x1F;
                bitsLeft -= 5;
                output.Append(Base32Alphabet[index]);
            }
        }

        if (bitsLeft > 0)
        {
            var index = (buffer << (5 - bitsLeft)) & 0x1F;
            output.Append(Base32Alphabet[index]);
        }

        return output.ToString();
    }

    public static byte[] FromBase32(string base32)
    {
        var cleaned = CleanToken(base32).TrimEnd('=').ToUpperInvariant();
        if (cleaned.Length == 0)
        {
            return [];
        }

        var bytes = new List<byte>(cleaned.Length * 5 / 8);
        var buffer = 0;
        var bitsLeft = 0;

        foreach (var c in cleaned)
        {
            var value = Base32Alphabet.IndexOf(c);
            if (value < 0)
            {
                throw new FormatException($"Geçersiz Base32 karakteri: '{c}'");
            }

            buffer = (buffer << 5) | value;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                bytes.Add((byte)((buffer >> (bitsLeft - 8)) & 0xFF));
                bitsLeft -= 8;
            }
        }

        return [.. bytes];
    }

    private static string CleanToken(string? input)
    {
        if (string.IsNullOrWhiteSpace(input))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (!char.IsWhiteSpace(ch) && ch != '-')
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }
}
