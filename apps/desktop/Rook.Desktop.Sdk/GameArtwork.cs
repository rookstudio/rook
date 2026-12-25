using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Re.Vocab.Core;

namespace Rook.Desktop.Sdk;

/// <summary>Artwork role used when choosing a local image for a card.</summary>
public enum ArtworkSlot { Cover, Scene, Logo, Tile, TileLogo }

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
    private ArtworkCache.Decoded? _bitmap;
    private FormattedText? _initials;
    private ArtworkCache.Entry? _image;
    private bool _fallback;
    private bool _fitTile;
    private bool? _wide;
    private uint _seed;
    private int _version;
    private bool _attached;
    private string? _gameKey;

    /// <summary>Corner radius in logical pixels.</summary>
    public double CornerRadius { get; set; } = 12;

    /// <summary>Whether this visual is displaying decoded artwork rather than its landscape.</summary>
    public bool HasImage => _bitmap is not null;

    /// <summary>Fixed decode width, or 0 to derive it from the control width.</summary>
    public int DecodeWidth { get; init; }

    /// <summary>Artwork role to display from the current game's branding and image.</summary>
    public ArtworkSlot Slot { get; init; }

    /// <summary>Raised after an image or fallback render is prepared.</summary>
    public event Action? Ready;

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

    /// <inheritdoc />
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property != BoundsProperty || Slot != ArtworkSlot.Cover || Bounds.Height <= 0) return;
        var wide = Bounds.Width > Bounds.Height * 1.15;
        if (_wide == wide) return;
        _wide = wide;
        if (_attached && DataContext is ILibraryGame { Card.Branding.Backdrop: not null, Artwork: not null })
            UpdateImage();
    }

    private async void UpdateImage()
    {
        var version = ++_version;
        var game = _attached ? DataContext as ILibraryGame : null;
        // A resize or a new asset for this game must not leave a transparent
        // frame. Never carry another game's image across virtualized cells.
        if (game is null || game.Key != _gameKey)
        {
            _gameKey = game?.Key;
            _image?.Release();
            _image = null;
            _fallback = false;
            _bitmap = null;
            _initials = null;
            InvalidateVisual();
        }
        if (game is null) return;
        _seed = 2166136261;
        foreach (var c in game.Artwork?.FallbackSeed ?? game.Key)
            _seed = unchecked((_seed ^ c) * 16777619);
        var brand = game.Card?.Branding;
        var cover = game.Artwork;
        var icon = cover?.Role == ImageRole.Icon;
        var compose = !icon && brand?.Logo is not null &&
            (brand.Backdrop is not null || cover is null || cover.Source == brand.Logo.Source);
        var wordmark = Slot is ArtworkSlot.Logo or ArtworkSlot.TileLogo;
        _fitTile = Slot == ArtworkSlot.Tile && !compose && cover is not null;
        // Grid and portrait share a template. Wait for its first arrange rather than
        // decoding a poster only to discard it when the wide card gets its bounds.
        if (Slot == ArtworkSlot.Cover && _wide is null && brand?.Backdrop != null && cover != null) return;
        var art = Slot switch
        {
            ArtworkSlot.Logo => brand?.Logo,
            ArtworkSlot.TileLogo => compose ? brand?.Logo : null,
            ArtworkSlot.Tile => compose ? brand?.Backdrop : cover ?? brand?.Backdrop,
            ArtworkSlot.Scene => brand?.Backdrop,
            _ => _wide == true ? brand?.Backdrop ?? cover : cover ?? brand?.Backdrop,
        };
        // A logo-only card may use its mark as a tile, never as a giant duplicate behind it.
        if (Slot == ArtworkSlot.Scene && (icon || cover?.Source == brand?.Logo?.Source)) cover = null;
        var width = DecodeWidth > 0 ? DecodeWidth : Width switch { <= 64 => 128, <= 128 => 256, _ => 640 };
        ArtworkCache.Entry? replacement = null;
        ArtworkCache.Decoded? decoded = null;
        while (true)
        {
            if (art is { Source.Length: > 0 } && Path.IsPathFullyQualified(art.Source))
            {
                var image = ArtworkCache.For(TopLevel.GetTopLevel(this)!).Acquire(art, width, wordmark);
                var bitmap = await image.Image.ConfigureAwait(true);
                if (version == _version && bitmap is not null)
                {
                    replacement = image;
                    decoded = bitmap;
                    break;
                }
                image.Release();
                if (version != _version) return;
            }
            var alternate = Slot switch
            {
                ArtworkSlot.Scene => cover,
                ArtworkSlot.Cover => _wide == true ? cover : brand?.Backdrop,
                _ => null,
            };
            if (alternate is null || alternate.Source == art?.Source) break;
            art = alternate;
        }
        _image?.Release();
        _image = replacement;
        _bitmap = decoded;
        _initials = null;
        _fallback = _bitmap is null && !wordmark;
        if (_fallback && (Slot == ArtworkSlot.Cover || Slot == ArtworkSlot.Tile && !compose))
        {
            var name = game.DisplayName.Trim();
            var initials = string.Concat(name.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Take(2).Select(static word => System.Globalization.StringInfo.GetNextTextElement(word)));
            _initials = new FormattedText(initials.ToUpperInvariant(), System.Globalization.CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight, new Typeface(FontFamily.Default, weight: FontWeight.Bold), 48, Brushes.White);
        }
        InvalidateVisual();
        Ready?.Invoke();
    }

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var rect = new Rect(Bounds.Size);
        if (rect.Width <= 0 || rect.Height <= 0)
            return;
        using var clip = context.PushClip(new RoundedRect(rect, CornerRadius));
        if (_bitmap is { Bitmap: var bitmap, Content: var source })
        {
            var size = source.Size;
            if (Slot is ArtworkSlot.Logo or ArtworkSlot.TileLogo)
            {
                var badge = Slot == ArtworkSlot.TileLogo;
                var fit = size * Math.Min(rect.Width / size.Width, rect.Height / size.Height);
                if (badge) context.FillRectangle(Ridge, rect);
                context.DrawImage(bitmap, source, badge ? rect.CenterRect(new Rect(fit * .83)) :
                    new Rect(0, rect.Height - fit.Height, fit.Width, fit.Height));
                return;
            }
            if ((_fitTile && Math.Abs(size.Width / size.Height - 1) > .24) ||
                (Slot == ArtworkSlot.Cover && _wide == true && size.Width < size.Height))
            {
                var fit = Math.Min(rect.Width / size.Width, rect.Height / size.Height);
                context.FillRectangle(Shade, rect);
                context.DrawImage(bitmap, rect.CenterRect(new Rect(size * fit)));
                return;
            }
            var scale = Math.Max(rect.Width / size.Width, rect.Height / size.Height);
            context.DrawImage(bitmap, rect.CenterRect(new Rect(size * scale)));
            return;
        }
        if (!_fallback) return;
        context.FillRectangle(Skies[_seed % Skies.Length], rect);
        if (_initials is null)
        {
            var x = 0.18 + ((_seed >> 8) % 65) / 100d;
            var radius = rect.Height * (0.12 + ((_seed >> 16) % 10) / 100d);
            context.DrawEllipse(Sun, null, new Point(rect.Width * x, rect.Height * 0.31), radius, radius);
        }
        using (context.PushTransform(Matrix.CreateScale(rect.Width / 100, rect.Height / 100)))
        {
            using (context.PushTransform(Matrix.CreateTranslation((_seed >> 9) % 45 - 22d, 3)))
                context.DrawGeometry(Ridge, null, Far);
            using (context.PushTransform(Matrix.CreateTranslation((_seed >> 20) % 40 - 20d, 0)))
                context.DrawGeometry(Shade, null, Near);
        }
        if (_initials is not null)
        {
            var edge = Math.Min(rect.Width, rect.Height);
            var scale = Math.Min(edge * .7 / Math.Max(1, _initials.Width), edge / 100);
            var y = Slot == ArtworkSlot.Cover && edge > 90 ? rect.Height * .35 : rect.Height / 2;
            using var position = context.PushTransform(Matrix.CreateTranslation(rect.Width / 2, y));
            using var fit = context.PushTransform(Matrix.CreateScale(scale, scale));
            context.DrawText(_initials, new Point(-_initials.Width / 2, -_initials.Height / 2));
        }
    }

    private static LinearGradientBrush Sky(string top, string bottom) => new()
    {
        EndPoint = new RelativePoint(0.25, 1, RelativeUnit.Relative),
        GradientStops = [new GradientStop(Color.Parse(top), 0), new GradientStop(Color.Parse(bottom), 0.8)],
    };
}
