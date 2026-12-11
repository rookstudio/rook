using System.Text;

namespace Re.Kernel;

/// <summary>Masks overlapping literal matches against the original stream, without rescanning
/// replacement text. Retains at most the longest literal minus one character between feeds.</summary>
internal sealed class OutputRedactor
{
    private readonly KeyValuePair<string, string>[] _rules;
    private readonly int _lookahead;
    private string _pending = string.Empty;
    private int _covered;
    private int _bestLength;
    private string _replacement = string.Empty;

    public OutputRedactor(IReadOnlyDictionary<string, string>? censor)
    {
        _rules = censor?.Where(rule => rule.Key.Length != 0)
            .OrderByDescending(rule => rule.Key.Length).ToArray() ?? [];
        _lookahead = _rules.Length == 0 ? 0 : _rules[0].Key.Length - 1;
    }

    public string Feed(string chunk) => Consume(chunk, final: false);

    public string Flush() => Consume(string.Empty, final: true);

    public static string Redact(string value, IReadOnlyDictionary<string, string>? censor) =>
        new OutputRedactor(censor).Consume(value, final: true);

    private string Consume(string chunk, bool final)
    {
        if (_rules.Length == 0)
            return chunk;

        var input = _pending + chunk;
        var count = final ? input.Length : Math.Max(0, input.Length - _lookahead);
        var result = new StringBuilder(count);
        for (var i = 0; i < count; i++)
        {
            if (_covered == 0)
                EmitReplacement(result);

            foreach (var (literal, replacement) in _rules)
            {
                if (!input.AsSpan(i).StartsWith(literal, StringComparison.Ordinal))
                    continue;

                // Shorter matches starting here are wholly contained in this match.
                _covered = Math.Max(_covered, literal.Length);
                if (literal.Length > _bestLength)
                {
                    _bestLength = literal.Length;
                    _replacement = replacement;
                }
                break;
            }

            if (_covered > 0)
                _covered--;
            else
                result.Append(input[i]);
        }

        _pending = input[count..];
        if (final)
            EmitReplacement(result);
        return result.ToString();
    }

    private void EmitReplacement(StringBuilder result)
    {
        if (_bestLength == 0)
            return;
        result.Append(_replacement);
        _bestLength = 0;
        _replacement = string.Empty;
    }
}
