using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using BorsaTahmin.App.Controls;
using BorsaTahmin.App.Views;

namespace BorsaTahmin.Tests.UI;

/// <summary>Asistan düğmesinin parçacıkları: sürekli çıkar, sayısı sınırlı kalır, durdurulunca söner.</summary>
public sealed class ParticleEmitterTests
{
    [AvaloniaFact]
    public void ParcaciklarSurekliCikar_SayisiSinirliKalir_DurunculaSoner()
    {
        var emitter = new ParticleEmitter();
        emitter.Measure(new Size(236, 236));
        emitter.Arrange(new Rect(0, 0, 236, 236));

        for (var frame = 0; frame < 300; frame++)
        {
            emitter.Step(1 / 60.0); // 5 saniye
        }

        // Saniyede 14 parçacık, ömür 1,4–2,6 sn → aynı anda yaklaşık 28 parçacık; birikip büyümez.
        Assert.InRange(emitter.ParticleCount, 14, 42);

        emitter.IsEmitting = false;
        for (var frame = 0; frame < 180; frame++)
        {
            emitter.Step(1 / 60.0); // 3 saniye: en uzun ömürden (2,6 sn) fazla
        }

        Assert.Equal(0, emitter.ParticleCount);
    }

    [AvaloniaFact]
    public void AsistanAcikkenVeBostaYeniParcacikCikmaz()
    {
        var viewModel = TestServices.CreateMainWindowViewModel(TestServices.CreateRepository(), TestServices.CreateOptions());
        var window = new MainWindow { DataContext = viewModel };
        window.Show();
        var emitter = window.GetVisualDescendants().OfType<ParticleEmitter>().Single();
        Assert.False(emitter.IsEmitting); // Fare üzerinde değilken boşta CPU tüketmez
        Assert.False(emitter.IsHitTestVisible); // düğmeye tıklamayı engellemez

        viewModel.Assistant.IsOpen = true;
        Dispatcher.UIThread.RunJobs();

        Assert.False(emitter.IsEmitting);
        Assert.False(emitter.IsHitTestVisible);
    }
}
