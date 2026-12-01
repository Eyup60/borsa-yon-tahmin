using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace BorsaTahmin.App.Controls;

/// <summary>
/// Asistan düğmesinin çevresinden sürekli çıkan küçük mavi parçacıklar (yalnızca görsel süs).
/// Parçacıklar düğmenin kenarından yukarı ve sola doğru süzülür, küçülür ve söner.
/// Kendi çizimini yapar; tıklamaları engellemez. <see cref="IsEmitting"/> false olunca yeni parçacık çıkmaz,
/// var olanlar sönünce kare döngüsü de durur (boşta işlemci harcamaz).
/// </summary>
public sealed class ParticleEmitter : Control
{
    public static readonly StyledProperty<bool> IsEmittingProperty =
        AvaloniaProperty.Register<ParticleEmitter, bool>(nameof(IsEmitting), defaultValue: true);

    /// <summary>Parçacıkların çıktığı çemberin yarıçapı (düğmenin yarıçapı kadar).</summary>
    public static readonly StyledProperty<double> EmitRadiusProperty =
        AvaloniaProperty.Register<ParticleEmitter, double>(nameof(EmitRadius), defaultValue: 28);

    /// <summary>Saniyede çıkan parçacık sayısı.</summary>
    internal const double SpawnPerSecond = 14;

    private static readonly Color[] Palette =
    [
        Color.Parse("#60A5FA"), Color.Parse("#7DD3FC"), Color.Parse("#93C5FD"), Color.Parse("#38BDF8"),
    ];

    private readonly List<Particle> _particles = [];
    private readonly Random _random = new();
    private TopLevel? _topLevel;
    private TimeSpan? _lastFrame;
    private bool _frameRequested;
    private double _spawnDebt;

    static ParticleEmitter() => IsHitTestVisibleProperty.OverrideDefaultValue<ParticleEmitter>(false);

    public bool IsEmitting
    {
        get => GetValue(IsEmittingProperty);
        set => SetValue(IsEmittingProperty, value);
    }

    public double EmitRadius
    {
        get => GetValue(EmitRadiusProperty);
        set => SetValue(EmitRadiusProperty, value);
    }

    internal int ParticleCount => _particles.Count;

    public override void Render(DrawingContext context)
    {
        foreach (var p in _particles)
        {
            var t = p.Age / p.Life;
            var alpha = t < 0.15 ? t / 0.15 : 1 - ((t - 0.15) / 0.85); // hızlı belir, yavaş sön
            var radius = p.Size * (1 - (0.5 * t));                      // giderek küçül
            context.DrawEllipse(new ImmutableSolidColorBrush(p.Color, alpha * 0.22), null, p.Position, radius * 2.4, radius * 2.4); // ışıma
            context.DrawEllipse(new ImmutableSolidColorBrush(p.Color, alpha * 0.9), null, p.Position, radius, radius);
        }
    }

    /// <summary>Parçacıkları <paramref name="seconds"/> kadar ilerletir: yenilerini çıkarır, eskileri siler.</summary>
    internal void Step(double seconds)
    {
        if (IsEmitting)
        {
            _spawnDebt += seconds * SpawnPerSecond;
            while (_spawnDebt >= 1)
            {
                _spawnDebt--;
                Spawn();
            }
        }

        for (var i = _particles.Count - 1; i >= 0; i--)
        {
            var p = _particles[i];
            p.Age += seconds;
            if (p.Age >= p.Life)
            {
                _particles.RemoveAt(i);
                continue;
            }

            // Hafif yukarı kaldırma ve yavaşlama: süzülüyormuş gibi.
            p.Velocity = new Vector(p.Velocity.X * (1 - (0.4 * seconds)), (p.Velocity.Y * (1 - (0.4 * seconds))) - (8 * seconds));
            p.Position += p.Velocity * seconds;
            _particles[i] = p;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        RequestFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _topLevel = null;
        _lastFrame = null;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsEmittingProperty && IsEmitting)
        {
            RequestFrame();
        }
    }

    private void RequestFrame()
    {
        if (_frameRequested || _topLevel is null)
        {
            return;
        }

        _frameRequested = true;
        _topLevel.RequestAnimationFrame(OnFrame);
    }

    private void OnFrame(TimeSpan time)
    {
        _frameRequested = false;
        var seconds = _lastFrame is { } last ? Math.Clamp((time - last).TotalSeconds, 0, 0.05) : 0;
        _lastFrame = time;

        Step(seconds);
        InvalidateVisual();

        if (IsEmitting || _particles.Count > 0)
        {
            RequestFrame();
        }
        else
        {
            _lastFrame = null; // durunca bir sonraki başlangıçta büyük bir zaman sıçraması olmasın
        }
    }

    private void Spawn()
    {
        // Düğme sağ alt köşede: parçacıklar çoğunlukla yukarı ve sola çıkar (ekran açısı 190°–300°; 270° = yukarı).
        var angle = (190 + (_random.NextDouble() * 110)) * Math.PI / 180;
        var direction = new Vector(Math.Cos(angle), Math.Sin(angle));
        var center = new Point(Bounds.Width / 2, Bounds.Height / 2);
        _particles.Add(new Particle
        {
            Position = center + (direction * (EmitRadius + 2)),
            Velocity = direction * (24 + (_random.NextDouble() * 26)),
            Life = 1.4 + (_random.NextDouble() * 1.2),
            Size = 1.4 + (_random.NextDouble() * 1.8),
            Color = Palette[_random.Next(Palette.Length)],
        });
    }

    private struct Particle
    {
        public Point Position;
        public Vector Velocity;
        public double Age;
        public double Life;
        public double Size;
        public Color Color;
    }
}
