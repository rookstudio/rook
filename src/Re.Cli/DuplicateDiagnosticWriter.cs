using System.Text;
using System.Text.RegularExpressions;

namespace Re.Cli;

/// <summary>Drops the router's second report of an unknown command. Respect answers one mistyped
/// root with both "Unknown command 'x'." from the route walk and "'x' is not a program command."
/// from the root parse; the user made one mistake and the suggestions are identical, so the
/// second line and its "did you mean" belong to the first. Only that exact duplicate is
/// suppressed; every other diagnostic passes through untouched.</summary>
internal sealed partial class DuplicateDiagnosticWriter(TextWriter inner) : TextWriter
{
    private readonly StringBuilder _pending = new();
    private string? _unknownToken;
    private bool _skipSuggestion;

    public override Encoding Encoding => inner.Encoding;

    public override void Write(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return;
        _pending.Append(value);
        DrainLines();
    }

    public override void Write(char value)
    {
        _pending.Append(value);
        DrainLines();
    }

    public override void WriteLine(string? value) => Write(value + "\n");

    public override void Flush() => inner.Flush();

    protected override void Dispose(bool disposing)
    {
        if (disposing && _pending.Length > 0)
        {
            inner.Write(_pending.ToString());
            _pending.Clear();
        }
        base.Dispose(disposing);
    }

    private void DrainLines()
    {
        while (true)
        {
            var text = _pending.ToString();
            var newline = text.IndexOf('\n');
            if (newline < 0)
            {
                // Anything but the start of a diagnostic is user-facing immediately; a diagnostic
                // is a single Write from the formatter and arrives whole.
                if (!DiagnosticStart().IsMatch(StripAnsi(text)))
                {
                    inner.Write(text);
                    _pending.Clear();
                }
                return;
            }

            var line = text[..newline];
            _pending.Remove(0, newline + 1);
            HandleLine(line);
        }
    }

    private void HandleLine(string line)
    {
        var plain = StripAnsi(line).TrimEnd('\r');
        if (_skipSuggestion && plain.StartsWith("  did you mean:", StringComparison.Ordinal))
        {
            _skipSuggestion = false;
            return;
        }
        _skipSuggestion = false;

        if (UnknownCommand().Match(plain) is { Success: true } unknown)
        {
            _unknownToken = unknown.Groups["token"].Value;
            Emit(line);
            return;
        }

        if (NotACommand().Match(plain) is { Success: true } rejected
            && rejected.Groups["token"].Value == _unknownToken)
        {
            _skipSuggestion = true;
            return;
        }

        // Continuation lines (suggestions) keep the token; anything else ends this diagnostic.
        if (plain.Length > 0 && !plain.StartsWith("  ", StringComparison.Ordinal))
            _unknownToken = null;
        Emit(line);
    }

    private void Emit(string line) => inner.Write(line + "\n");

    private static string StripAnsi(string value) => Ansi().Replace(value, string.Empty);

    [GeneratedRegex(@"^(?:error|warning|note) [A-Z]+\d+: ")]
    private static partial Regex DiagnosticStart();

    [GeneratedRegex(@"^(?:error|warning|note) [A-Z]+\d+: Unknown command '(?<token>.+)'\.$")]
    private static partial Regex UnknownCommand();

    [GeneratedRegex(@"^(?:error|warning|note) [A-Z]+\d+: '(?<token>.+)' is not a .* command\.$")]
    private static partial Regex NotACommand();

    [GeneratedRegex(@"\x1b\[[0-9;]*m")]
    private static partial Regex Ansi();
}
