using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace Sample.Controls;

/// <summary>A compact relative count, drawn with the parent's live foreground.</summary>
public sealed class CountStrip(int count, int maximum) : Control
{
    private const int Steps = 16;
    private readonly int _filled = maximum <= 0 ? 0 : (int)Math.Ceiling(Steps * Math.Clamp((double)count / maximum, 0, 1));

    static CountStrip() => AffectsRender<CountStrip>(TextElement.ForegroundProperty);

    /// <inheritdoc />
    public override void Render(DrawingContext context)
    {
        var ink = GetValue(TextElement.ForegroundProperty);
        var pitch = Bounds.Width / Steps;
        for (int i = 0; i < Steps; i++)
        {
            var height = i < _filled ? Bounds.Height : Bounds.Height / 4;
            context.DrawRectangle(ink, null, new Rect(i * pitch, (Bounds.Height - height) / 2,
                pitch * .65, height), 2, 2);
        }
    }
}
