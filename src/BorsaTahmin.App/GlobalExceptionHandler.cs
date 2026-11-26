using Avalonia.Threading;
using Microsoft.Extensions.Logging;

namespace BorsaTahmin.App;

/// <summary>
/// Merkezi hata yakalama (ALT-04). Beklenmeyen hatalar günlüğe yazılır; arayüz iş parçacığındaki hatalar
/// işlenmiş sayılır, böylece uygulama kapanmaz (NFR-05). Beklenen hatalar ViewModel'lerde try-catch ile ele alınır.
/// </summary>
public static class GlobalExceptionHandler
{
    public static void Register(ILogger logger)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            logger.LogCritical(e.ExceptionObject as Exception, "Yakalanmamış hata");

        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            logger.LogError(e.Exception, "Gözlemlenmemiş görev hatası");
            e.SetObserved();
        };

        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            logger.LogError(e.Exception, "Arayüz hatası");
            e.Handled = true;
        };
    }
}
