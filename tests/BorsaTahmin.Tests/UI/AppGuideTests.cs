using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using BorsaTahmin.App.Services;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.App.Views;
using BorsaTahmin.Core.Options;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BorsaTahmin.Tests.UI;

public sealed class AppGuideTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "borsa-guide-tests-" + Guid.NewGuid().ToString("N"));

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

    [AvaloniaFact]
    public async Task IlkGiristeRehberSorulur_EnterIleTumAdimlarGezilirVeTamamlanir()
    {
        var options = CreateTempOptions();
        var wrapped = Options.Create(options);
        var settingsStore = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);
        Assert.False(settingsStore.Load().HasSeenGuide);

        var vm = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), options, isAuthenticated: false, settingsStoreOverride: settingsStore);
        var window = new MainWindow { DataContext = vm };

        window.Show();
        await vm.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        // Henüz giriş yapılmadığı için rehber görünmemeli
        Assert.False(vm.Guide.IsVisible);

        // Kullanıcı kayıt + zorunlu QR kurulumunu tamamladığında karşılama sorusu açılmalı
        vm.Auth.SelectRegisterModeCommand.Execute(null);
        vm.Auth.Email = "rehber@borsa.com";
        vm.Auth.Password = "Sifre123!";
        vm.Auth.ConfirmPassword = "Sifre123!";
        await vm.Auth.SubmitCommand.ExecuteAsync(null);
        await TestServices.CompleteMandatoryQrSetupAsync(vm.Auth);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.Auth.IsAuthenticated);
        Assert.True(vm.Guide.IsVisible);
        Assert.True(vm.Guide.IsPromptPhase);
        Assert.False(vm.Guide.IsTourPhase);
        CaptureScreen(window, "guide-prompt.png");

        // İlk Enter: "Nasıl çalışır öğrenmek ister misiniz?" -> 1. adım (Genel Bakış / Sol Menü)
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.Guide.IsVisible);
        Assert.False(vm.Guide.IsPromptPhase);
        Assert.True(vm.Guide.IsTourPhase);
        Assert.Equal(0, vm.Guide.CurrentStepIndex);
        Assert.Equal("Adım 1 / 12", vm.Guide.StepCounterText);
        Assert.Equal(0, vm.SelectedPageIndex);

        // Tüm 11 adımı Enter ile gez (Grafik, Portföy ekran görüntülerini de al)
        var visitedPages = new List<int> { vm.SelectedPageIndex };
        for (var step = 1; step < vm.Guide.TotalSteps; step++)
        {
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs();

            Assert.True(vm.Guide.IsTourPhase);
            Assert.Equal(step, vm.Guide.CurrentStepIndex);
            visitedPages.Add(vm.SelectedPageIndex);

            if (step == 2) // Mum Grafiği
            {
                CaptureScreen(window, "guide-step-chart.png");
            }
            else if (step == 7) // Simülasyon Portföyü
            {
                CaptureScreen(window, "guide-step-portfolio.png");
            }
        }

        // Tüm ana sayfaların turda gezildiğini doğrula (0: Genel Bakış, 2: Veri Kaynakları, 1: Model, 4: Portföy, 5: Varlıklarım, 3: Profil)
        Assert.Contains(0, visitedPages);
        Assert.Contains(1, visitedPages);
        Assert.Contains(2, visitedPages);
        Assert.Contains(3, visitedPages);
        Assert.Contains(4, visitedPages);
        Assert.Contains(5, visitedPages);
        Assert.Contains(6, visitedPages);
        Assert.Equal("Bitir (Enter)", vm.Guide.NextButtonText);

        // Son Enter: rehberi kapatır ve HasSeenGuide = true kaydeder
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();

        Assert.False(vm.Guide.IsVisible);
        Assert.True(settingsStore.Load().HasSeenGuide);
        window.Close();

        // Aynı kullanıcı ayarlarıyla tekrar açılışta rehber otomatik çıkmamalı
        var vm2 = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), options, isAuthenticated: true, settingsStoreOverride: settingsStore);
        await vm2.InitializeAsync();
        Assert.False(vm2.Guide.IsVisible);

        // Üst çubuktaki "Rehber" düğmesi istendiğinde rehberi yeniden başlatabilmeli
        vm2.Guide.OpenPromptCommand.Execute(null);
        Assert.True(vm2.Guide.IsVisible);
        Assert.True(vm2.Guide.IsPromptPhase);
    }

    [AvaloniaFact]
    public async Task Rehber_SolOkIleGeriGider_EscIleKapatir()
    {
        var options = CreateTempOptions();
        var wrapped = Options.Create(options);
        var settingsStore = new JsonUserSettingsStore(wrapped, NullLogger<JsonUserSettingsStore>.Instance);

        var vm = TestServices.CreateMainWindowViewModel(
            TestServices.CreateRepository(), options, isAuthenticated: true, settingsStoreOverride: settingsStore);
        var window = new MainWindow { DataContext = vm };

        window.Show();
        await vm.InitializeAsync();
        Dispatcher.UIThread.RunJobs();

        Assert.True(vm.Guide.IsVisible);
        Assert.True(vm.Guide.IsPromptPhase);

        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, vm.Guide.CurrentStepIndex);

        // Sol ok ile 1. adıma geri dönmeli
        window.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(0, vm.Guide.CurrentStepIndex);

        // Esc ile rehber kapanıp görüldü olarak işaretlenmeli
        window.KeyPressQwerty(PhysicalKey.Escape, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.False(vm.Guide.IsVisible);
        Assert.True(settingsStore.Load().HasSeenGuide);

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
