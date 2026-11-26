using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using BorsaTahmin.App.ViewModels;
using BorsaTahmin.App.Views;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App;

public partial class App : Application
{
    private IHost? _host;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // Testlerde (headless) masaüstü yaşam döngüsü yoktur; pencere ve servisleri test kendisi kurar.
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _host = AppHost.Build();
            GlobalExceptionHandler.Register(_host.Services.GetRequiredService<ILogger<App>>());

            var viewModel = _host.Services.GetRequiredService<MainWindowViewModel>();
            var window = new MainWindow { DataContext = viewModel };
            window.Opened += async (_, _) => await viewModel.InitializeAsync();
            desktop.MainWindow = window;
            desktop.ShutdownRequested += (_, _) => _host.Dispose();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
