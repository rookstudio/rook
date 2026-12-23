using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Re.Product;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.Play;

/// <summary>Fits the wordmark without scaling the action bar. Only the host owns fonts and effects.</summary>
internal sealed class PlayTitle : Panel
{
    private static readonly FontFamily Serif = new("Georgia, Times New Roman, Liberation Serif, DejaVu Serif");
    private static readonly IBrush Neon = Brush.Parse("#EC3982");
    private static readonly IBrush Violet = Brush.Parse("#292066");
    private static readonly IBrush Stone = Brush.Parse("#827E7D");
    private static readonly IBrush Shadow = Brush.Parse("#211E21");
    private readonly GameArtwork _logo = new() { Slot = ArtworkSlot.Logo, DecodeWidth = 1440, CornerRadius = 0 };
    private readonly Panel _letters = new();
    private readonly Ellipse _sun = new() { Fill = Brush.Parse("#C81C21") };
    private readonly TextBlock _depth = Layer();
    private readonly TextBlock _edge = Layer();
    private readonly TextBlock _face = Layer();
    private readonly TranslateTransform _depthOffset = new();
    private readonly TranslateTransform _edgeOffset = new();
    private readonly SkewTransform _slant = new(-19, 0);
    private ILibraryGame? _game;
    private double _size;

    internal PlayTitle()
    {
        _depth.RenderTransform = _depthOffset;
        _edge.RenderTransform = _edgeOffset;
        _face.Foreground = Brush.Parse("#FFFAF1");
        _letters.Children.AddRange([_sun, _depth, _edge, _face]);
        Children.AddRange([_letters, _logo]);
        _logo.Ready += () => DisplayLogo(_logo.HasImage);
    }

    private static TextBlock Layer() => new()
    {
        TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis,
    };

    private void DisplayLogo(bool show)
    {
        _logo.IsVisible = show;
        _letters.IsVisible = !show;
    }

    internal void Show(ILibraryGame? game)
    {
        if (ReferenceEquals(_game, game)) return;
        _game = game;
        var branding = game?.Card?.Branding;
        var style = branding?.Lettering;
        var ink = style == GameLettering.Ink;
        var speed = style == GameLettering.Speed;
        var relief = speed || style == GameLettering.Block;
        var name = game?.DisplayName;
        if (ink || relief) name = name?.ToUpperInvariant();
        _sun.IsVisible = ink;
        _depth.IsVisible = _edge.IsVisible = relief;
        _letters.RenderTransform = speed ? _slant : null;
        _face.Text = name;
        _face.FontWeight = ink ? FontWeight.Normal : relief ? FontWeight.Black : FontWeight.Bold;
        if (ink) _face.FontFamily = Serif;
        else _face.ClearValue(TextBlock.FontFamilyProperty);
        if (relief)
        {
            _depth.FontWeight = _edge.FontWeight = FontWeight.Black;
            _depth.Text = _edge.Text = name;
            _depth.Foreground = speed ? Violet : Shadow;
            _edge.Foreground = speed ? Neon : Stone;
        }
        SizeLetters();
        DisplayLogo(branding?.Logo is not null);
        _logo.DataContext = branding?.Logo is not null ? game : null;
    }

    internal void Resize(double width, double height)
    {
        _size = Math.Clamp(Math.Min(width * .063, height * .098), 36, 144);
        _logo.Width = Math.Min(width * .39, height * .63);
        _logo.Height = height * .19;
        _letters.MaxWidth = width * .74;
        SizeLetters();
    }

    private void SizeLetters()
    {
        if (_size == 0) return;
        var size = _face.Text?.Length > 18 ? _size * .62 : _size;
        var style = _game?.Card?.Branding?.Lettering;
        var spacing = size * (style switch
        {
            GameLettering.Speed => -.025, GameLettering.Ink => .10, GameLettering.Block => -.015, _ => 0,
        });
        _face.FontSize = _edge.FontSize = _depth.FontSize = size;
        _face.LetterSpacing = _edge.LetterSpacing = _depth.LetterSpacing = spacing;
        _depthOffset.Y = size * .09;
        _edgeOffset.Y = size * (style == GameLettering.Speed ? .045 : .055);
        _letters.Margin = style == GameLettering.Speed ? new Thickness(size * .16, 0) : default;
        _sun.Width = _sun.Height = size * .92;
    }
}
