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

public sealed class AuthTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "borsa-auth-tests-" + Guid.NewGuid().ToString("N"));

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
    public async Task LocalAuthService_KayitVeGirisBasarili_SifreDuzMetinSaklanmaz()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalAuthService(Options.Create(CreateTempOptions()), NullLogger<LocalAuthService>.Instance);

        var reg = await service.RegisterAsync("  Kullanici@Ornek.COM ", "gizli123", ct);
        Assert.True(reg.Success);
        Assert.Equal("kullanici@ornek.com", reg.Email);

        var usersJson = await File.ReadAllTextAsync(Path.Combine(_tempDir, "users.json"), ct);
        Assert.DoesNotContain("gizli123", usersJson, StringComparison.Ordinal);

        var login = await service.LoginAsync("KULLANICI@ornek.com", "gizli123", ct);
        Assert.True(login.Success);
        Assert.Equal("kullanici@ornek.com", login.Email);
    }

    [Fact]
    public async Task LocalAuthService_AyniEpostaIkinciKezKayitOlamaz()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalAuthService(Options.Create(CreateTempOptions()), NullLogger<LocalAuthService>.Instance);

        var first = await service.RegisterAsync("uye@borsa.com", "sifre123", ct);
        var second = await service.RegisterAsync("UYE@BORSA.COM", "baskasifre123", ct);

        Assert.True(first.Success);
        Assert.False(second.Success);
        Assert.Contains("zaten", second.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("", "123456")]
    [InlineData("gecersiz-mail", "123456")]
    [InlineData("kullanici@alan", "123456")]
    [InlineData("kullanici@alan.com", "12345")]
    public async Task LocalAuthService_GecersizEpostaVeyaKisaSifreReddedilir(string email, string password)
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalAuthService(Options.Create(CreateTempOptions()), NullLogger<LocalAuthService>.Instance);

        var result = await service.RegisterAsync(email, password, ct);

        Assert.False(result.Success);
        Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
    }

    [Fact]
    public async Task LocalAuthService_YanlisSifreIleGirisBasarisizOlur()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalAuthService(Options.Create(CreateTempOptions()), NullLogger<LocalAuthService>.Instance);

        await service.RegisterAsync("deneme@borsa.com", "dogru123", ct);
        var login = await service.LoginAsync("deneme@borsa.com", "yanlis123", ct);

        Assert.False(login.Success);
        Assert.Contains("hatalı", login.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AuthViewModel_KayitSifreEslesmezseHataVerir_EslesinceOturumAcar()
    {
        var wrapped = Options.Create(CreateTempOptions());
        var service = new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance);
        var settings = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);
        var vm = new AuthViewModel(service, settings, NullLogger<AuthViewModel>.Instance);

        vm.SelectRegisterModeCommand.Execute(null);
        Assert.True(vm.IsRegisterMode);

        vm.Email = "yeni@borsa.com";
        vm.Password = "sifre123";
        vm.ConfirmPassword = "farkli123";

        await vm.SubmitCommand.ExecuteAsync(null);
        Assert.False(vm.IsAuthenticated);
        Assert.True(vm.IsError);
        Assert.Contains("eşleşmiyor", vm.FeedbackMessage, StringComparison.OrdinalIgnoreCase);

        vm.ConfirmPassword = "sifre123";
        await vm.SubmitCommand.ExecuteAsync(null);

        Assert.True(vm.IsAuthenticated);
        Assert.Equal("yeni@borsa.com", vm.CurrentUserEmail);
        Assert.Equal(string.Empty, vm.Password);
        Assert.Equal(string.Empty, vm.ConfirmPassword);
    }

    [Fact]
    public async Task AuthViewModel_OturumuAcikTutVeCikis_Calisir()
    {
        var ct = TestContext.Current.CancellationToken;
        var wrapped = Options.Create(CreateTempOptions());
        var service = new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance);
        var settings = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);

        await service.RegisterAsync("hatirla@borsa.com", "parola123", ct);

        var vm1 = new AuthViewModel(service, settings, NullLogger<AuthViewModel>.Instance)
        {
            Email = "hatirla@borsa.com",
            Password = "parola123",
            RememberMe = true,
        };

        await vm1.SubmitCommand.ExecuteAsync(null);
        Assert.True(vm1.IsAuthenticated);
        Assert.Equal("hatirla@borsa.com", settings.Load().RememberedEmail);

        // Yeni AuthViewModel açılışta oturumu otomatik geri yüklemeli
        var vm2 = new AuthViewModel(service, settings, NullLogger<AuthViewModel>.Instance);
        Assert.True(vm2.IsAuthenticated);
        Assert.Equal("hatirla@borsa.com", vm2.CurrentUserEmail);

        vm2.LogoutCommand.Execute(null);
        Assert.False(vm2.IsAuthenticated);
        Assert.Null(vm2.CurrentUserEmail);
        Assert.Null(settings.Load().RememberedEmail);
        Assert.False(vm2.IsError);
    }

    [AvaloniaFact]
    public async Task GirisEkrani_MevcutTemaylaCizilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), CreateTempOptions(), isAuthenticated: false);
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.False(viewModel.Auth.IsAuthenticated);
        Assert.True(viewModel.Auth.IsLoginMode);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "auth-login.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task KayitEkrani_MevcutTemaylaCizilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), CreateTempOptions(), isAuthenticated: false);
        viewModel.Auth.SelectRegisterModeCommand.Execute(null);
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.False(viewModel.Auth.IsAuthenticated);
        Assert.True(viewModel.Auth.IsRegisterMode);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "auth-register.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }

    [AvaloniaFact]
    public async Task GirisYapilinca_AnaPencereAcilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), CreateTempOptions(), isAuthenticated: false);
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        viewModel.Auth.SelectRegisterModeCommand.Execute(null);
        viewModel.Auth.Email = "yatirimci@borsa.com";
        viewModel.Auth.Password = "sifre123";
        viewModel.Auth.ConfirmPassword = "sifre123";

        await viewModel.Auth.SubmitCommand.ExecuteAsync(null);
        Dispatcher.UIThread.RunJobs();

        Assert.True(viewModel.Auth.IsAuthenticated);
        Assert.Equal("yatirimci@borsa.com", viewModel.Auth.CurrentUserEmail);
        Assert.True(viewModel.Chart.HasData);
    }

    [Fact]
    public async Task LocalAuthService_ProfilGuncelleVeSifreDegistir_Calisir()
    {
        var ct = TestContext.Current.CancellationToken;
        var service = new LocalAuthService(Options.Create(CreateTempOptions()), NullLogger<LocalAuthService>.Instance);

        await service.RegisterAsync("profil@borsa.com", "eski123", ct);

        var update = await service.UpdateProfileAsync("profil@borsa.com", "  Eyüp Sansar ", "BIST 30 takibi", "thyao", ct);
        Assert.True(update.Success);

        var profile = service.GetProfile("profil@borsa.com");
        Assert.NotNull(profile);
        Assert.Equal("Eyüp Sansar", profile.DisplayName);
        Assert.Equal("BIST 30 takibi", profile.Note);
        Assert.Equal("THYAO", profile.FavoriteSymbol);
        Assert.NotNull(profile.LastLoginAtUtc);

        var wrongCurrent = await service.ChangePasswordAsync("profil@borsa.com", "yanlis123", "yeni123", ct);
        Assert.False(wrongCurrent.Success);
        Assert.Contains("hatalı", wrongCurrent.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var changed = await service.ChangePasswordAsync("profil@borsa.com", "eski123", "yeni123", ct);
        Assert.True(changed.Success);

        Assert.False((await service.LoginAsync("profil@borsa.com", "eski123", ct)).Success);
        Assert.True((await service.LoginAsync("profil@borsa.com", "yeni123", ct)).Success);

        var deleted = await service.DeleteAccountAsync("profil@borsa.com", ct);
        Assert.True(deleted.Success);
        Assert.False(service.UserExists("profil@borsa.com"));
        Assert.Null(service.GetProfile("profil@borsa.com"));
    }

    [Fact]
    public async Task ProfileViewModel_BilgileriYuklerGuncellerVeHesabiSiler()
    {
        var wrapped = Options.Create(CreateTempOptions());
        var service = new LocalAuthService(wrapped, NullLogger<LocalAuthService>.Instance);
        var settings = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);
        var auth = new AuthViewModel(service, settings, NullLogger<AuthViewModel>.Instance);
        var profile = new ProfileViewModel(auth, service, settings, wrapped, NullLogger<ProfileViewModel>.Instance);

        auth.SelectRegisterModeCommand.Execute(null);
        auth.Email = "yatirim@borsa.com";
        auth.Password = "sifre123";
        auth.ConfirmPassword = "sifre123";
        await auth.SubmitCommand.ExecuteAsync(null);

        Assert.Equal("yatirim@borsa.com", profile.Email);
        Assert.Equal("yatirim", profile.HeaderName);

        profile.DisplayName = "Ali Yılmaz";
        profile.Note = "Bankacılık ve havacılık hisseleri";
        profile.FavoriteSymbol = "GARAN";
        profile.RememberMe = true;
        await profile.SaveProfileCommand.ExecuteAsync(null);

        Assert.False(profile.IsProfileError);
        Assert.Equal("Ali Yılmaz", auth.CurrentUserDisplayName);
        Assert.Equal("AY", auth.AvatarInitials);
        Assert.Equal("GARAN", settings.Load().LastSymbol);
        Assert.Equal("yatirim@borsa.com", settings.Load().RememberedEmail);

        profile.CurrentPassword = "sifre123";
        profile.NewPassword = "yeni1234";
        profile.ConfirmNewPassword = "farkli";
        await profile.ChangePasswordCommand.ExecuteAsync(null);
        Assert.True(profile.IsPasswordError);

        profile.ConfirmNewPassword = "yeni1234";
        await profile.ChangePasswordCommand.ExecuteAsync(null);
        Assert.False(profile.IsPasswordError);
        Assert.Equal(string.Empty, profile.CurrentPassword);

        profile.RequestDeleteAccountCommand.Execute(null);
        Assert.True(profile.IsDeleteConfirming);
        await profile.ConfirmDeleteAccountCommand.ExecuteAsync(null);

        Assert.False(auth.IsAuthenticated);
        Assert.False(service.UserExists("yatirim@borsa.com"));
        Assert.Contains("silindi", auth.FeedbackMessage, StringComparison.OrdinalIgnoreCase);
    }

    [AvaloniaFact]
    public async Task ProfilEkrani_GirisSonrasiCizilir()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), CreateTempOptions(), isAuthenticated: false);
        var window = new MainWindow { DataContext = viewModel };

        window.Show();
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        viewModel.Auth.SelectRegisterModeCommand.Execute(null);
        viewModel.Auth.Email = "eyup.sansar@borsa.com";
        viewModel.Auth.Password = "sifre123";
        viewModel.Auth.ConfirmPassword = "sifre123";
        await viewModel.Auth.SubmitCommand.ExecuteAsync(null);

        viewModel.Profile.DisplayName = "Eyüp Sansar";
        viewModel.Profile.Note = "THYAO, ASELS ve BIST 100 günlük yön takibi";
        viewModel.Profile.FavoriteSymbol = "THYAO";
        viewModel.Profile.RememberMe = true;
        await viewModel.Profile.SaveProfileCommand.ExecuteAsync(null);

        viewModel.OpenProfileCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(3, viewModel.SelectedPageIndex);
        Assert.Equal("Profil", viewModel.PageTitle);
        Assert.Equal("ES", viewModel.Auth.AvatarInitials);

        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        var path = Path.Combine(AppContext.BaseDirectory, "profile-page.png");
        frame.Save(path, new PngBitmapEncoderOptions());
        Assert.True(File.Exists(path));
    }
}
