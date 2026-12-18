using Re.Cli.UiKit;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Re.Cli;

/// <summary>Renders labelled facts with an optional heading; the shared terminal primitive for
/// simple command presentations and the legacy module adapter.</summary>
internal static class FactsRenderer
{
    internal static void Write(
        IAnsiConsole console,
        IReadOnlyList<(string Label, string? Value)> fields,
        bool succeeded = true,
        string? title = null)
    {
        var width = console.Profile.Width;
        var heading = succeeded ? title : "Error";
        var inset = string.IsNullOrEmpty(heading) ? 0 : PageChrome.Gutter(width);
        var body = ResultLayout.Facts(width - inset, fields.Select(field =>
            (!succeeded && field.Label == "Error" ? "" : field.Label, field.Value, Tone.Neutral)));
        if (!string.IsNullOrEmpty(heading))
            body = new Rows(PageChrome.Heading(console, heading, succeeded ? Tone.Neutral : Tone.Negative),
                PageChrome.Inset(body, inset));
        ResultLayout.Write(console, new Rows(body));
    }
}
