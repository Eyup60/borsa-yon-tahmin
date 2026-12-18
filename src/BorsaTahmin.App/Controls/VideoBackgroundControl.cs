using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace BorsaTahmin.App.Controls;

/// <summary>
/// İndeksli MJPEG kare paketini ("BTFV") Skia üzerinde döngüsel oynatan özel arka plan kontrolü.
/// NativeControlHost gerektirmediği için Avalonia katmanları altında sorunsuz çizilir ve durdurulduğunda belleği serbest bırakır.
/// </summary>
public sealed class VideoBackgroundControl : Control
{
    private const string MagicHeader = "BTFV";

    public static readonly StyledProperty<string?> SourceProperty =
        AvaloniaProperty.Register<VideoBackgroundControl, string?>(nameof(Source));

    public static readonly StyledProperty<bool> IsPlayingProperty =
        AvaloniaProperty.Register<VideoBackgroundControl, bool>(nameof(IsPlaying), defaultValue: true);

    private readonly DispatcherTimer _timer;
    private FileStream? _stream;
    private (long Offset, int Length)[] _frames = [];
    private byte[] _frameBuffer = [];
    private Bitmap? _currentFrame;
    private int _fps = 20;
    private bool _isAttached;

    static VideoBackgroundControl()
    {
        AffectsRender<VideoBackgroundControl>(SourceProperty, IsPlayingProperty);
    }

    public VideoBackgroundControl()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(50)
        };
        _timer.Tick += (_, _) => AdvanceFrame();
    }

    /// <summary>
    /// Kare paketinin göreli veya mutlak dosya yolu.
    /// </summary>
    public string? Source
    {
        get => GetValue(SourceProperty);
        set => SetValue(SourceProperty, value);
    }

    /// <summary>
    /// True iken arka plan videosu döngüde oynatılır; false olduğunda zamanlayıcı durur ve kare/akış belleği boşaltılır.
    /// </summary>
    public bool IsPlaying
    {
        get => GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    /// <summary>
    /// Paketteki toplam kare sayısı.
    /// </summary>
    public int FrameCount => _frames.Length;

    /// <summary>
    /// Şu anda çizilmekte olan kare indeksi (0 tabanlı).
    /// </summary>
    public int CurrentFrameIndex { get; private set; }

    /// <summary>
    /// Geçerli bir kare bellekte yüklü mü?
    /// </summary>
    public bool HasFrame => _currentFrame is not null;

    /// <summary>
    /// Video oynatımını bir sonraki kareye ilerletir; son kareden sonra başa sarar.
    /// </summary>
    public void AdvanceFrame()
    {
        if (!IsPlaying || _stream is null || _frames.Length == 0)
            return;

        var nextIndex = (CurrentFrameIndex + 1) % _frames.Length;
        LoadFrame(nextIndex);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        SyncPlaybackState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttached = false;
        StopAndRelease();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SourceProperty)
        {
            StopAndRelease();
            if (_isAttached && IsPlaying)
                SyncPlaybackState();
        }
        else if (change.Property == IsPlayingProperty)
        {
            SyncPlaybackState();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        if (_currentFrame is not { } bitmap)
            return;

        var bounds = Bounds;
        var srcSize = bitmap.Size;
        if (bounds.Width <= 0 || bounds.Height <= 0 || srcSize.Width <= 0 || srcSize.Height <= 0)
            return;

        // UniformToFill: tüm arka planı boşluk bırakmadan doldur, oranları koruyarak ortala.
        var scale = Math.Max(bounds.Width / srcSize.Width, bounds.Height / srcSize.Height);
        var drawW = srcSize.Width * scale;
        var drawH = srcSize.Height * scale;
        var destRect = new Rect(
            (bounds.Width - drawW) / 2.0,
            (bounds.Height - drawH) / 2.0,
            drawW,
            drawH);

        context.DrawImage(bitmap, new Rect(srcSize), destRect);
    }

    private void SyncPlaybackState()
    {
        if (!_isAttached || !IsPlaying)
        {
            StopAndRelease();
            return;
        }

        if (_stream is null && !TryOpenPack())
            return;

        _timer.Interval = TimeSpan.FromMilliseconds(1000.0 / Math.Clamp(_fps, 1, 60));
        if (!_timer.IsEnabled)
            _timer.Start();

        InvalidateVisual();
    }

    private bool TryOpenPack()
    {
        var resolvedPath = ResolveSourcePath(Source);
        if (string.IsNullOrWhiteSpace(resolvedPath) || !File.Exists(resolvedPath))
            return false;

        FileStream? stream = null;
        try
        {
            stream = new FileStream(resolvedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);

            var magic = Encoding.ASCII.GetString(reader.ReadBytes(4));
            if (!string.Equals(magic, MagicHeader, StringComparison.Ordinal))
            {
                stream.Dispose();
                return false;
            }

            var fps = reader.ReadInt32();
            var count = reader.ReadInt32();
            if (count <= 0 || fps <= 0)
            {
                stream.Dispose();
                return false;
            }

            var frames = new (long Offset, int Length)[count];
            var maxLen = 0;
            for (var i = 0; i < count; i++)
            {
                var offset = reader.ReadInt64();
                var length = reader.ReadInt32();
                if (offset < 0 || length <= 0 || offset + length > stream.Length)
                {
                    stream.Dispose();
                    return false;
                }
                frames[i] = (offset, length);
                if (length > maxLen)
                    maxLen = length;
            }

            _stream = stream;
            _frames = frames;
            _fps = fps;
            _frameBuffer = new byte[maxLen];
            LoadFrame(0);
            return true;
        }
        catch
        {
            stream?.Dispose();
            StopAndRelease();
            return false;
        }
    }

    private void LoadFrame(int index)
    {
        if (_stream is null || (uint)index >= (uint)_frames.Length)
            return;

        var (offset, length) = _frames[index];
        _stream.Position = offset;

        var totalRead = 0;
        while (totalRead < length)
        {
            var read = _stream.Read(_frameBuffer, totalRead, length - totalRead);
            if (read == 0)
                return;
            totalRead += read;
        }

        using var ms = new MemoryStream(_frameBuffer, 0, length, writable: false);
        var nextBitmap = new Bitmap(ms);

        _currentFrame?.Dispose();
        _currentFrame = nextBitmap;
        CurrentFrameIndex = index;
    }

    private void StopAndRelease()
    {
        _timer.Stop();

        _currentFrame?.Dispose();
        _currentFrame = null;

        _stream?.Dispose();
        _stream = null;

        _frames = [];
        _frameBuffer = [];
        CurrentFrameIndex = 0;
        InvalidateVisual();
    }

    private static string? ResolveSourcePath(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;

        if (Path.IsPathRooted(source))
            return source;

        var normalized = source.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
        return Path.Combine(AppContext.BaseDirectory, normalized);
    }
}
