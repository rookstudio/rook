using System.Text;

namespace Re.Steam;

/// <summary>Splits the quoted argument string a person types after <c>--args</c>. Steam receives
/// the resulting values as separate process arguments, so quotes and backslashes never reach the
/// client as shell syntax.</summary>
public static class SteamCommandLine
{
    /// <summary>Splits a shell-like fragment. Quotes group whitespace; outside single quotes a
    /// backslash escapes quotes, a backslash or whitespace. A Windows path's ordinary backslashes
    /// stay intact.</summary>
    public static IReadOnlyList<string> Split(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return [];

        var arguments = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';
        var escaped = false;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (escaped)
            {
                current.Append(character);
                escaped = false;
                continue;
            }

            if (character == '\\' && quote != '\''
                && index + 1 < text.Length
                && (text[index + 1] is '"' or '\'' or '\\'
                    || char.IsWhiteSpace(text[index + 1])))
            {
                escaped = true;
                continue;
            }

            if (quote != '\0')
            {
                if (character == quote)
                    quote = '\0';
                else
                    current.Append(character);
                continue;
            }

            if (character is '"' or '\'')
            {
                quote = character;
                continue;
            }

            if (char.IsWhiteSpace(character))
            {
                if (current.Length > 0)
                {
                    arguments.Add(current.ToString());
                    current.Clear();
                }
                continue;
            }

            current.Append(character);
        }

        if (escaped)
            current.Append('\\');
        if (current.Length > 0)
            arguments.Add(current.ToString());
        return arguments;
    }
}
