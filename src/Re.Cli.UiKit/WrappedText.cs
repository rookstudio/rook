using System.Globalization;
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

    internal bool CanFlow => !text.Contains("rl ", StringComparison.Ordinal);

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
        // A run of spaces can be part of a quoted argument. Preserve the literal line
        // and consume only the single space used as a wrap point.
        if (paragraph.GetCellWidth() <= width)
        {
            lines.Add(paragraph);
            return;
        }

        var start = 0;
        while (start < paragraph.Length)
        {
            var end = start;
            var space = -1;
            var boundary = -1;
            var used = 0;
            while (end < paragraph.Length)
            {
                var element = StringInfo.GetNextTextElement(paragraph, end);
                if (element == " " && end > start)
                    space = end;
                used += element.GetCellWidth();
                if (used > width && end > start)
                    break;
                end += element.Length;
                if (element.Length == 1 && Array.IndexOf(Boundaries, element[0]) >= 0)
                    boundary = end;
            }
            if (end == paragraph.Length)
            {
                lines.Add(paragraph[start..]);
                break;
            }
            if (space > start)
            {
                lines.Add(paragraph[start..space]);
                start = space + 1;
            }
            else
            {
                var split = boundary > start + 1 ? boundary : end;
                lines.Add(paragraph[start..split]);
                start = split;
            }
        }
    }
}
