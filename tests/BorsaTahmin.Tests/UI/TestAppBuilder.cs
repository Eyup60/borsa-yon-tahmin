using Avalonia;
using Avalonia.Headless;

[assembly: AvaloniaTestApplication(typeof(BorsaTahmin.Tests.UI.TestAppBuilder))]

namespace BorsaTahmin.Tests.UI;

/// <summary>[AvaloniaFact] testleri için ekransız (headless) Avalonia; Skia ile gerçek çizim yapar.</summary>
public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<global::BorsaTahmin.App.App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
