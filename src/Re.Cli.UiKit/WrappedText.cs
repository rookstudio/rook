using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli.UiKit;

/// <summary>Plain text that wraps like a paragraph but yields at a natural boundary before it
/// hard-splits a token. Spectre folds on spaces only, which turns a long path or a dotted type
/// name into two fragments with no visible relationship; a copyable value keeps its separators at
/// the end of the line instead.</summary>
internal sealed class WrappedText(string text, Style style) : IRenderable
{
    /// <summary>Where a wrapped value may break when it is wider than the page. Order does not
    /// matter: the last boundary that fits wins, so a path still breaks at the deepest directory.</summary>
    private static readonly char[] Boundaries = ['/', '\\', '.', '-', '_'];

    public Measurement Measure(RenderOptions options, int maxWidth)
    {
        // A value may carry hard newlines (a multi-line manifest detail); measure each line on
        // its own, or a word spanning a newline reports a minimum no column can satisfy.
        var lines = text.Split('\n');
        var longestLine = lines.Select(line => line.GetCellWidth()).DefaultIfEmpty(0).Max();
        var longestWord = lines
            .SelectMany(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            .Select(word => word.GetCellWidth())
            .DefaultIfEmpty(0)
            .Max();
        var width = Math.Min(longestLine, Math.Max(maxWidth, 0));
        return new Measurement(Math.Min(longestWord, width), width);
    }

    public IEnumerable<Segment> Render(RenderOptions options, int maxWidth)
    {
        var lines = Wrap(text, Math.Max(maxWidth, 1));
        var segments = new List<Segment>();
        for (var i = 0; i < lines.Count; i++)
        {
            segments.Add(new Segment(lines[i], style));
            if (i + 1 < lines.Count)
                segments.Add(Segment.LineBreak);
        }
        return segments;
    }

    private static List<string> Wrap(string value, int width)
    {
        var lines = new List<string>();
        foreach (var paragraph in value.Split('\n'))
            WrapParagraph(paragraph, width, lines);
        return lines.Count == 0 ? [string.Empty] : lines;
    }

    private static void WrapParagraph(string paragraph, int width, List<string> lines)
    {
        var current = new StringBuilder();
        var currentWidth = 0;
        foreach (var word in paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var wordWidth = word.GetCellWidth();
            if (currentWidth > 0 && currentWidth + 1 + wordWidth <= width)
            {
                current.Append(' ').Append(word);
                currentWidth += 1 + wordWidth;
                continue;
            }

            if (currentWidth > 0)
            {
                lines.Add(current.ToString());
                current.Clear();
                currentWidth = 0;
            }

            var remainder = word;
            while (remainder.GetCellWidth() > width)
            {
                var take = CharsWithin(remainder, width);
                var boundary = LastBoundary(remainder, take);
                if (boundary > 0)
                    take = boundary + 1;
                if (take <= 0)
                    take = 1;
                lines.Add(remainder[..take]);
                remainder = remainder[take..];
            }

            current.Append(remainder);
            currentWidth = remainder.GetCellWidth();
        }

        if (currentWidth > 0 || lines.Count == 0)
            lines.Add(current.ToString());
    }

    /// <summary>How many characters of <paramref name="value"/> fit in <paramref name="width"/>
    /// cells; at least one, so a wide glyph still makes progress.</summary>
    private static int CharsWithin(string value, int width)
    {
        var used = 0;
        for (var i = 0; i < value.Length; i++)
        {
            var cells = value[i].GetCellWidth();
            if (used + cells > width)
                return Math.Max(i, 1);
            used += cells;
        }
        return value.Length;
    }

    /// <summary>The index of the last separators-inclusive break at or before
    /// <paramref name="limit"/>, or -1 when the token would have to be split mid-character.</summary>
    private static int LastBoundary(string value, int limit)
    {
        for (var i = Math.Min(limit, value.Length) - 1; i > 0; i--)
        {
            if (Array.IndexOf(Boundaries, value[i]) >= 0)
                return i;
        }
        return -1;
    }
}
