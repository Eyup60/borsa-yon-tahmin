using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.App.Views;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Tests.UI;

public sealed class TwoFactorTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "borsa-2fa-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
        {
            Directory.Delete(_tempDir, recursive: true);
        }
    }

    private AppOptions CreateTempOptions()
    {
        var opt = TestServices.CreateOptions();
        opt.UserDataDirectory = _tempDir;
        return opt;
    }

    [Fact]
    public void TotpHelper_Rfc6238TestVektoruVeReplayKorumasi_Calisir()
    {
        const string rfcSecret = "GEZDGNBVGY3TQOJQGEZDGNBVGY3TQOJQ";
        var at59Seconds = DateTimeOffset.FromUnixTimeSeconds(59).UtcDateTime;

        var codeAtStep1 = TotpHelper.ComputeCode(rfcSecret, TotpHelper.GetTimeStep(at59Seconds));
        Assert.Equal("287082", codeAtStep1);

        Assert.True(TotpHelper.VerifyCode(rfcSecret, "287 082", at59Seconds, null, out var matchedStep));
        Assert.Equal(1L, matchedStep);

        Assert.False(TotpHelper.VerifyCode(rfcSecret, "287082", at59Seconds, lastUsedTimeStep: 1L, out _));

        Assert.True(TotpHelper.VerifyCode(rfcSecret, TotpHelper.ComputeCode(rfcSecret, 2L), at59Seconds, lastUsedTimeStep: 1L, out var nextStep));
        Assert.Equal(2L, nextStep);

        var recoveryCodes = TotpHelper.GenerateRecoveryCodes();
        Assert.Equal(8, recoveryCodes.Count);
        Assert.All(recoveryCodes, code => Assert.Matches("^[2-9A-HJ-NP-Z]{4}-[2-9A-HJ-NP-Z]{4}$", code));
    }

    [AvaloniaFact]
    public void QrCodeGenerator_CesitliBoyutlardaGecerliMatrisVeBitmapUretir()
    {
        var shortMatrix = QrCodeGenerator.Encode("https://borsa.test");
        Assert.True(shortMatrix.GetLength(0) >= 21);

        var otpUri = TotpHelper.BuildOtpAuthUri("eyup.sansar@borsa.com", "JBSWY3DPEHPK3PXPJBSWY3DPEHPK3PXP");
        using var bitmap = QrCodeGenerator.RenderToBitmap(otpUri, pixelsPerModule: 6, quietZoneModules: 4);
        Assert.True(bitmap.PixelSize.Width > 200);
        Assert.Equal(bitmap.PixelSize.Width, bitmap.PixelSize.Height);

        var qrPath = Path.Combine(AppContext.BaseDirectory, "test-totp-qr.png");
        bitmap.Save(qrPath, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(qrPath));

        var longPayload = new string('A', 200);
        var longMatrix = QrCodeGenerator.Encode(longPayload);
        Assert.Equal(57, longMatrix.GetLength(0));
    }

    [AvaloniaFact]
    public async Task ZorunluQrKurulumVe6HaneliGiris_KurtarmaKodlariIleTamAkisCalisir()
    {
        // ─── 1. İlk Kurulum (RequireTwoFactor = true: E-posta/Şifre -> Zorunlu QR Eşleştirme -> 8 Kurtarma Kodu) ───
        var options = CreateTempOptions();
        options.Auth.RequireTwoFactor = true;
        var wrapped = Options.Create(options);
        var settingsStore = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);
        var repo = TestServices.CreateRepository();

        var vm1 = TestServices.CreateMainWindowViewModel(
            repo, options, isAuthenticated: false, settingsStoreOverride: settingsStore);
        var window1 = new MainWindow { DataContext = vm1 };
        window1.Show();
        await vm1.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        vm1.Auth.SelectRegisterModeCommand.Execute(null);
        vm1.Auth.Email = "guvenli@borsa.com";
        vm1.Auth.Password = "Sifre123!";
        vm1.Auth.ConfirmPassword = "Sifre123!";
        await vm1.Auth.SubmitCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm1.Auth.IsAuthenticated);
        Assert.True(vm1.Auth.IsTwoFactorSetupStep);
        Assert.NotNull(vm1.Auth.QrCodeBitmap);
        Assert.Equal(8, vm1.Auth.SetupRecoveryCodes.Count);

        CaptureScreen(window1, "auth-2fa-setup.png");

        // Hatalı 6 haneli kod reddedilmeli
        vm1.Auth.TwoFactorCode = "000000";
        await vm1.Auth.ConfirmTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.True(vm1.Auth.IsError);
        Assert.True(vm1.Auth.IsTwoFactorSetupStep);

        // Geçerli 6 haneli kod kurulumu tamamlamalı
        var secretBase32 = vm1.Auth.PendingSetupSecretBase32!;
        Assert.False(string.IsNullOrWhiteSpace(secretBase32));
        var step0 = TotpHelper.GetTimeStep(DateTime.UtcNow);
        vm1.Auth.TwoFactorCode = TotpHelper.ComputeCode(secretBase32, step0);
        await vm1.Auth.ConfirmTwoFactorSetupCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm1.Auth.IsTwoFactorCompleteStep);
        var recoveryCodes = vm1.Auth.SetupRecoveryCodes.ToList();
        Assert.Equal(8, recoveryCodes.Count);

        CaptureScreen(window1, "auth-2fa-complete.png");

        // users.json içinde düz metin gizli anahtar ve kurtarma kodu saklanmadığını doğrula
        var usersJson = await File.ReadAllTextAsync(Path.Combine(_tempDir, "users.json"), TestContext.Current.CancellationToken);
        Assert.DoesNotContain(secretBase32, usersJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(recoveryCodes[0].Replace("-", "", StringComparison.Ordinal), usersJson, StringComparison.OrdinalIgnoreCase);

        vm1.Auth.FinishTwoFactorSetupCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm1.Auth.IsAuthenticated);
        Assert.Equal("guvenli@borsa.com", vm1.Auth.CurrentUserEmail);

        // ─── 2. Çıkış ve Sonraki Girişlerde QR Yerine Şifre + 6 Haneli Kod İstenir ───
        vm1.Auth.LogoutCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm1.Auth.IsAuthenticated);

        vm1.Auth.Email = "guvenli@borsa.com";
        vm1.Auth.Password = "Sifre123!";
        await vm1.Auth.SubmitCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm1.Auth.IsAuthenticated);
        Assert.True(vm1.Auth.IsTwoFactorChallengeStep);
        Assert.False(vm1.Auth.IsTwoFactorSetupStep);
        CaptureScreen(window1, "auth-2fa-challenge.png");

        // Hatalı kod reddedilmeli
        vm1.Auth.TwoFactorCode = "999999";
        await vm1.Auth.VerifyTwoFactorLoginCommand.ExecuteAsync(null);
        Assert.False(vm1.Auth.IsAuthenticated);
        Assert.True(vm1.Auth.IsError);

        // Geçerli 6 haneli kod ile giriş tamamlanmalı
        vm1.Auth.TwoFactorCode = TotpHelper.ComputeCode(secretBase32, step0 + 1);
        await vm1.Auth.VerifyTwoFactorLoginCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm1.Auth.IsAuthenticated);

        // Çıkış yapıp tek kullanımlık kurtarma koduyla giriş yapalım
        vm1.Auth.LogoutCommand.Execute(null);
        vm1.Auth.Email = "guvenli@borsa.com";
        vm1.Auth.Password = "Sifre123!";
        await vm1.Auth.SubmitCommand.ExecuteAsync(null);
        vm1.Auth.ToggleRecoveryCodeModeCommand.Execute(null);
        Assert.True(vm1.Auth.UseRecoveryCode);

        vm1.Auth.TwoFactorCode = recoveryCodes[0];
        await vm1.Auth.VerifyTwoFactorLoginCommand.ExecuteAsync(null);
        Assert.True(vm1.Auth.IsAuthenticated);
        Assert.Equal(7, vm1.Profile.RemainingRecoveryCodes);

        // Aynı tek kullanımlık kurtarma kodu ikinci kez reddedilmeli
        vm1.Auth.LogoutCommand.Execute(null);
        vm1.Auth.Email = "guvenli@borsa.com";
        vm1.Auth.Password = "Sifre123!";
        await vm1.Auth.SubmitCommand.ExecuteAsync(null);
        vm1.Auth.ToggleRecoveryCodeModeCommand.Execute(null);
        vm1.Auth.TwoFactorCode = recoveryCodes[0];
        await vm1.Auth.VerifyTwoFactorLoginCommand.ExecuteAsync(null);
        Assert.False(vm1.Auth.IsAuthenticated);
        Assert.True(vm1.Auth.IsError);

        // Henüz 2FA kurmamış bir hesap ilk girişte zorunlu QR kurulumuna girmeli, geri dönülürse oturum açılmamalı
        var localAuth = new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance);
        await localAuth.RegisterAsync("ilk2fa@borsa.com", "Sifre123!", TestContext.Current.CancellationToken);
        vm1.Auth.Email = "ilk2fa@borsa.com";
        vm1.Auth.Password = "Sifre123!";
        await vm1.Auth.SubmitCommand.ExecuteAsync(null);
        Assert.False(vm1.Auth.IsAuthenticated);
        Assert.True(vm1.Auth.IsTwoFactorSetupStep);
        await vm1.Auth.CancelTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.False(vm1.Auth.IsAuthenticated);
        Assert.True(vm1.Auth.IsCredentialsStep);

        window1.Close();
    }

    [AvaloniaFact]
    public async Task ProfilEkrani_2FAVeKritikIslemStepUpKorumasi_Calisir()
    {
        var options = CreateTempOptions();
        options.Auth.RequireTwoFactor = true;
        var wrapped = Options.Create(options);
        var settingsStore = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);
        var repo = TestServices.CreateRepository();

        var vm = TestServices.CreateMainWindowViewModel(
            repo, options, isAuthenticated: false, settingsStoreOverride: settingsStore);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        vm.Auth.SelectRegisterModeCommand.Execute(null);
        vm.Auth.Email = "profil2fa@borsa.com";
        vm.Auth.Password = "IlkSifre123";
        vm.Auth.ConfirmPassword = "IlkSifre123";
        await vm.Auth.SubmitCommand.ExecuteAsync(null);
        Assert.True(vm.Auth.IsTwoFactorSetupStep);
        var secret = vm.Auth.PendingSetupSecretBase32!;
        var step = TotpHelper.GetTimeStep(DateTime.UtcNow);
        vm.Auth.TwoFactorCode = TotpHelper.ComputeCode(secret, step);
        await vm.Auth.ConfirmTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.True(vm.Auth.IsTwoFactorCompleteStep);
        var initialRecoveryCodes = vm.Auth.SetupRecoveryCodes.ToList();
        vm.Auth.FinishTwoFactorSetupCommand.Execute(null);

        vm.OpenProfileCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Profile.IsTwoFactorEnabled);
        Assert.Equal(8, vm.Profile.RemainingRecoveryCodes);

        // Kritik işlem 1: Şifre değiştirmede 6 haneli 2FA kodu zorunlu olmalı
        vm.Profile.CurrentPassword = "IlkSifre123";
        vm.Profile.NewPassword = "YeniSifre456";
        vm.Profile.ConfirmNewPassword = "YeniSifre456";
        await vm.Profile.ChangePasswordCommand.ExecuteAsync(null);
        Assert.True(vm.Profile.IsPasswordError);

        // Yanlış mevcut şifreyle deneme geçerli TOTP adımını tüketmemeli
        var sameStepCode = TotpHelper.ComputeCode(secret, step + 1);
        vm.Profile.CurrentPassword = "YanlisMevcutSifre";
        vm.Profile.PasswordChangeTotpCode = sameStepCode;
        await vm.Profile.ChangePasswordCommand.ExecuteAsync(null);
        Assert.True(vm.Profile.IsPasswordError);
        Assert.Contains("Mevcut şifre", vm.Profile.PasswordFeedbackMessage, StringComparison.OrdinalIgnoreCase);

        // Aynı adımın TOTP kodu hemen ardından doğru mevcut şifreyle çalışmalı
        vm.Profile.CurrentPassword = "IlkSifre123";
        vm.Profile.PasswordChangeTotpCode = sameStepCode;
        await vm.Profile.ChangePasswordCommand.ExecuteAsync(null);
        Assert.False(vm.Profile.IsPasswordError);

        // Kritik işlem 2: Kurtarma kodlarını ilk kurtarma koduyla yenileme
        vm.Profile.RequestRegenerateRecoveryCodesCommand.Execute(null);
        vm.Profile.RegeneratePassword = "YeniSifre456";
        vm.Profile.RegenerateTotpCode = initialRecoveryCodes[0];
        await vm.Profile.ConfirmRegenerateRecoveryCodesCommand.ExecuteAsync(null);
        Assert.False(vm.Profile.IsTwoFactorError);
        Assert.Equal(8, vm.Profile.LatestRecoveryCodes.Count);

        CaptureScreen(window, "profile-2fa.png");

        // Kritik işlem 3: 2FA'yı şifre + yeni kurtarma kodu ile kapatıp profil içinden tekrar QR ile etkinleştirme
        vm.Profile.RequestDisableTwoFactorCommand.Execute(null);
        vm.Profile.DisableTwoFactorPassword = "YeniSifre456";
        vm.Profile.DisableTwoFactorCode = vm.Profile.LatestRecoveryCodes[0];
        await vm.Profile.ConfirmDisableTwoFactorCommand.ExecuteAsync(null);
        Assert.False(vm.Profile.IsTwoFactorEnabled);
        Assert.False(vm.Profile.IsDisablingTwoFactor);

        await vm.Profile.BeginTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.True(vm.Profile.IsStartingTwoFactorSetup);
        Assert.NotNull(vm.Profile.SetupQrCodeBitmap);
        var profileSecret = vm.Profile.PendingSetupSecretBase32!;
        vm.Profile.SetupVerificationCode = TotpHelper.ComputeCode(profileSecret, step);
        await vm.Profile.ConfirmTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.True(vm.Profile.IsTwoFactorEnabled);

        window.Close();
    }

    [AvaloniaFact]
    public async Task IstegeBagli2FA_ProfildenAcilincaSonrakiGiristeKodIster()
    {
        var options = CreateTempOptions();
        Assert.False(options.Auth.RequireTwoFactor);

        var vm = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), options, isAuthenticated: false);
        var window = new MainWindow { DataContext = vm };
        window.Show();
        await vm.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        // RequireTwoFactor = false iken kayıt doğrudan uygulamaya girer
        vm.Auth.SelectRegisterModeCommand.Execute(null);
        vm.Auth.Email = "opsiyonel2fa@borsa.com";
        vm.Auth.Password = "Sifre123!";
        vm.Auth.ConfirmPassword = "Sifre123!";
        await vm.Auth.SubmitCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.Auth.IsAuthenticated);
        Assert.False(vm.Auth.IsTwoFactorSetupStep);

        // Profil sayfasından isteğe bağlı 2FA etkinleştirilebilir
        vm.OpenProfileCommand.Execute(null);
        await vm.Profile.BeginTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.True(vm.Profile.IsStartingTwoFactorSetup);
        var secret = vm.Profile.PendingSetupSecretBase32!;
        var step = TotpHelper.GetTimeStep(DateTime.UtcNow);
        vm.Profile.SetupVerificationCode = TotpHelper.ComputeCode(secret, step);
        await vm.Profile.ConfirmTwoFactorSetupCommand.ExecuteAsync(null);
        Assert.True(vm.Profile.IsTwoFactorEnabled);

        // Çıkış yapıp tekrar giriş yapınca 6 haneli kod istenmeye devam etmeli
        vm.Auth.LogoutCommand.Execute(null);
        vm.Auth.Email = "opsiyonel2fa@borsa.com";
        vm.Auth.Password = "Sifre123!";
        await vm.Auth.SubmitCommand.ExecuteAsync(null);
        Assert.False(vm.Auth.IsAuthenticated);
        Assert.True(vm.Auth.IsTwoFactorChallengeStep);

        vm.Auth.TwoFactorCode = TotpHelper.ComputeCode(secret, step + 1);
        await vm.Auth.VerifyTwoFactorLoginCommand.ExecuteAsync(null);
        Assert.True(vm.Auth.IsAuthenticated);

        window.Close();
    }

    private static void CaptureScreen(MainWindow window, string fileName)
    {
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, fileName);
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }
}
