using BorsaTahmin.App.Logging;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.Tests.UI;

public sealed class FileLoggerProviderTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 11, 26, 14, 30, 0);
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "borsa-log-tests-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void GunlukDosyayaYazilir_ALT05()
    {
        using var provider = new FileLoggerProvider(_directory, clock: () => Now);
        var logger = provider.CreateLogger("Test.Kategori");

        logger.LogInformation("Veritabanı hazır: {Path}", "borsa.db");
        logger.LogError(new InvalidOperationException("örnek hata"), "Güncelleme başarısız");

        var path = Path.Combine(_directory, "borsatahmin-20261126.log");
        Assert.Equal(path, provider.CurrentFilePath);
        var text = File.ReadAllText(path);
        Assert.Contains("2026-11-26 14:30:00.000 [BLG] Test.Kategori: Veritabanı hazır: borsa.db", text);
        Assert.Contains("[HTA] Test.Kategori: Güncelleme başarısız", text);
        Assert.Contains("örnek hata", text);
    }

    [Fact]
    public void AltSeviyeGunluklerYazilmaz()
    {
        using var provider = new FileLoggerProvider(_directory, LogLevel.Warning, () => Now);
        var logger = provider.CreateLogger("Test");

        logger.LogInformation("yazılmamalı");
        logger.LogWarning("yazılmalı");

        var text = File.ReadAllText(provider.CurrentFilePath);
        Assert.DoesNotContain("yazılmamalı", text);
        Assert.Contains("[UYR] Test: yazılmalı", text);
        Assert.False(logger.IsEnabled(LogLevel.Debug));
    }

    [Fact]
    public void OnDortGundenEskiDosyalarSilinir()
    {
        Directory.CreateDirectory(_directory);
        var old = Path.Combine(_directory, "borsatahmin-20261101.log");
        var recent = Path.Combine(_directory, "borsatahmin-20261120.log");
        File.WriteAllText(old, "eski");
        File.WriteAllText(recent, "yeni");
        File.SetLastWriteTime(old, Now.AddDays(-20));
        File.SetLastWriteTime(recent, Now.AddDays(-6));

        using var provider = new FileLoggerProvider(_directory, clock: () => Now);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }
}
