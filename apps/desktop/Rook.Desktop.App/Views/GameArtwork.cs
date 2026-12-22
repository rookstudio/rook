using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Rook.Desktop.App.ViewModels;

namespace Rook.Desktop.App.Views;

/// <summary>Local card image with a stable landscape when a title has no usable artwork.</summary>
public sealed class GameArtwork : Control
{
    private static readonly LinearGradientBrush[] Skies =
    [
        Sky("#473263", "#fb8864"), Sky("#17334e", "#4bb7aa"), Sky("#3d3274", "#be8de2"),
        Sky("#783842", "#ffb456"), Sky("#203266", "#699fdc"), Sky("#16545a", "#e6cd86"),
    ];
    private static readonly IBrush Sun = new SolidColorBrush(Color.Parse("#B3FFF1CE"));
    private static readonly IBrush Ridge = new SolidColorBrush(Color.Parse("#600F1025"));
    private static readonly IBrush Shade = new SolidColorBrush(Color.Parse("#94090E1B"));
    private static readonly StreamGeometry Far = StreamGeometry.Parse("M-30 65 L9 42 17 45 42 26 59 44 66 40 77 48 94 36 130 60 V110 H-30 Z");
    private static readonly StreamGeometry Near = StreamGeometry.Parse("M-30 52 Q4 40 36 63 Q64 74 87 49 L130 32 V110 H-30 Z");
    private Bitmap? _bitmap;
    private uint _seed;
    private int _version;
    private bool _attached;

    /// <summary>Corner radius in logical pixels.</summary>
    public double CornerRadius { get; set; } = 12;

    /// <summary>Whether this visual is displaying decoded artwork rather than its landscape.</summary>
    public bool HasImage => _bitmap is not null;

    internal int DecodeWidth { get; init; }
    internal event Action? Ready;

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        UpdateImage();
    }

    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _attached = false;
        UpdateImage();
        base.OnDetachedFromVisualTree(e);
    }

    /// <inheritdoc />
    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        UpdateImage();
    }

    private async void UpdateImage()
    {
        var version = ++_version;
        _bitmap?.Dispose();
        _bitmap = null;
        InvalidateVisual();
        if (!_attached || DataContext is not LibraryRowViewModel row)
            return;
        _seed = 2166136261;
        foreach (var c in row.Artwork?.FallbackSeed ?? row.Key)
            _seed = unchecked((_seed ^ c) * 16777619);
        if (row.Artwork is not { Source.Length: > 0 } art || !Path.IsPathFullyQualified(art.Source))
        {
            Ready?.Invoke();
            return;
        }
        var width = Width switch { <= 64 => 128, <= 128 => 256, _ => 640 };
        var bitmap = await Task.Run(() => Decode(art.Source, DecodeWidth > 0 ? DecodeWidth : width)).ConfigureAwait(true);
        if (version != _version)
        {
            bitmap?.Dispose();
            return;
        }
        _bitmap = bitmap;
        InvalidateVisual();
        Ready?.Invoke();
    }

    private static Bitmap? Decode(string path, int width)
    {
        try
        {
            using var file = File.OpenRead(path);
            if (file.Length is <= 0 or > 16 * 1024 * 1024)
                return null;
            return Bitmap.DecodeToWidth(file, width);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException or InvalidOperationException)
        {
            return null;
        }
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        if (rect.Width <= 0 || rect.Height <= 0)
            return;
        using var clip = context.PushClip(new RoundedRect(rect, CornerRadius));
        if (_bitmap is { } bitmap)
        {
            var size = bitmap.Size;
            var scale = Math.Max(rect.Width / size.Width, rect.Height / size.Height);
            context.DrawImage(bitmap, rect.CenterRect(new Rect(size * scale)));
            return;
        }
        context.FillRectangle(Skies[_seed % Skies.Length], rect);
        var x = 0.18 + ((_seed >> 8) % 65) / 100d;
        var radius = rect.Height * (0.12 + ((_seed >> 16) % 10) / 100d);
        context.DrawEllipse(Sun, null, new Point(rect.Width * x, rect.Height * 0.31), radius, radius);
        using var transform = context.PushTransform(Matrix.CreateScale(rect.Width / 100, rect.Height / 100));
        using (context.PushTransform(Matrix.CreateTranslation((_seed >> 9) % 45 - 22d, 3)))
            context.DrawGeometry(Ridge, null, Far);
        using (context.PushTransform(Matrix.CreateTranslation((_seed >> 20) % 40 - 20d, 0)))
            context.DrawGeometry(Shade, null, Near);
    }

    private static LinearGradientBrush Sky(string top, string bottom) => new()
    {
        EndPoint = new RelativePoint(0.25, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse(top), 0), new GradientStop(Color.Parse(bottom), 0.8)],
    };
}
