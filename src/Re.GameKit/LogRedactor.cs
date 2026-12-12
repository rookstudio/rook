using System.Text.RegularExpressions;

namespace Re.GameKit;

/// <summary>Removes credential-shaped values from a log line before a product surface returns it.
/// The patterns cover key/value tokens, command-line token options and a bare bearer value; they
/// deliberately redact the value only, so the surrounding evidence stays readable.</summary>
public static class LogRedactor
{
    private static readonly Regex AuthorizationHeader = new(
        @"(?i)\b(Authorization)\b\s*[:=]\s*(?:Bearer\s+)?[^\s,;""']+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex KeyValue = new(
        @"(?i)\b(identity[-_]?token|session[-_]?token|access[-_]?token|refresh[-_]?token|"
            + @"accessToken|clientToken|refreshToken|auth_uuid|clientId|authorization|bearer)"
            + @"\b\s*[:=]\s*(?!Bearer\b)[^\s,;""']+",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Argument = new(
        @"(?i)(--identity-token|--session-token|--access-token|--refresh-token|"
            + @"--accessToken|--clientToken|--refreshToken|--auth_uuid|--clientId|"
            + @"-{0,2}(?:accessToken|clientToken|refreshToken|auth_uuid|clientId))"
            + @"(\s+|=)(?:""[^""]*""|'[^']*'|[^\s,;""']+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex Bearer = new(
        @"(?i)\bBearer\s+[A-Za-z0-9._~+/\-]{8,}=*",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Returns <paramref name="line"/> with credential values replaced by
    /// <c>[redacted]</c>. Null or empty input is returned unchanged.</summary>
    public static string Redact(string? line)
    {
        if (string.IsNullOrEmpty(line))
            return line ?? string.Empty;
        var value = AuthorizationHeader.Replace(line, "$1=[redacted]");
        value = KeyValue.Replace(value, "$1=[redacted]");
        value = Argument.Replace(value, "$1$2[redacted]");
        return Bearer.Replace(value, "Bearer [redacted]");
    }
}
