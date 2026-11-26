using System.Globalization;
using Avalonia;

namespace BorsaTahmin.App;

internal sealed class Program
{
    // Avalonia başlamadan önce Avalonia API'si ya da SynchronizationContext'e bağlı kod kullanılmamalı.
    [STAThread]
    public static void Main(string[] args)
    {
        // NFR-07: tarih ve sayılar Türkçe biçimde (20.11.2026, 1.234,56).
        var turkish = CultureInfo.GetCultureInfo("tr-TR");
        CultureInfo.DefaultThreadCurrentCulture = turkish;
        CultureInfo.DefaultThreadCurrentUICulture = turkish;
        CultureInfo.CurrentCulture = turkish;
        CultureInfo.CurrentUICulture = turkish;

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    // Avalonia yapılandırması; IDE'nin XAML önizleyicisi de bunu kullanır.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();
}
