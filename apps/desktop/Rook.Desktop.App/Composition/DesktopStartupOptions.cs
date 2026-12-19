namespace Rook.Desktop.App.Composition;

/// <summary>Explicit startup roots forwarded to the shared daemon endpoint resolver. Only the two
/// documented desktop flags <c>--profile</c> and <c>--root</c> are recognized; no general CLI
/// argument parsing or command model is introduced in the App layer.</summary>
public sealed record DesktopStartupOptions(string? ProfileRoot, string? PortableRoot)
{
    /// <summary>Parses only <c>--profile</c> and <c>--root</c> values from startup arguments.</summary>
    public static DesktopStartupOptions Parse(string[]? args)
    {
        string? profile = null;
        string? portable = null;
        if (args is null)
            return new DesktopStartupOptions(null, null);
        for (var index = 0; index < args.Length; index++)
        {
            var argument = args[index];
            if (TryReadValue(args, ref index, argument, "--profile", out var profileValue))
            {
                profile = profileValue;
                continue;
            }
            if (TryReadValue(args, ref index, argument, "--root", out var rootValue))
                portable = rootValue;
        }
        return new DesktopStartupOptions(profile, portable);
    }

    private static bool TryReadValue(
        string[] args,
        ref int index,
        string argument,
        string name,
        out string? value)
    {
        value = null;
        if (string.Equals(argument, name, StringComparison.Ordinal))
        {
            if (index + 1 >= args.Length)
                throw new ArgumentException($"The {name} option requires a path value.");
            index++;
            value = args[index];
            return true;
        }
        var prefix = name + "=";
        if (argument.StartsWith(prefix, StringComparison.Ordinal))
        {
            value = argument[prefix.Length..];
            if (string.IsNullOrWhiteSpace(value))
                throw new ArgumentException($"The {name} option requires a path value.");
            return true;
        }
        return false;
    }
}
