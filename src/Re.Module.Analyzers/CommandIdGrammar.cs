using System;

namespace Re.Module.Analyzers;

/// <summary>A copy of the host's <c>Re.Abi.CommandIdRules</c> grammar, kept here because the
/// analyzer cannot reference a host assembly. The rule is: at most one <c>/</c> separates a
/// namespace from a local path; each part is dot-separated segments; a segment starts with a
/// lower-case ASCII letter or digit and continues with lower-case letters, digits or hyphens.
/// <c>CommandRulesTests</c> locks this copy against the host rule over the same corpus.</summary>
internal static class CommandIdGrammar
{
    public static bool IsValid(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return false;

        var slash = value!.IndexOf('/');
        if (slash >= 0 && value.IndexOf('/', slash + 1) >= 0)
            return false;

        if (slash >= 0)
            return ValidatePart(value.Substring(0, slash)) && ValidatePart(value.Substring(slash + 1));

        return ValidatePart(value);
    }

    private static bool ValidatePart(string part)
    {
        if (part.Length == 0)
            return false;

        var segmentStart = true;
        foreach (var c in part)
        {
            if (c == '.')
            {
                if (segmentStart)
                    return false;

                segmentStart = true;
                continue;
            }

            var valid = segmentStart ? IsLower(c) || IsDigit(c) : IsLower(c) || IsDigit(c) || c == '-';
            if (!valid)
                return false;

            segmentStart = false;
        }

        return !segmentStart;
    }

    private static bool IsLower(char c) => c >= 'a' && c <= 'z';

    private static bool IsDigit(char c) => c >= '0' && c <= '9';
}
