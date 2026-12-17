using Respect.CommandLine;

namespace Re.LauncherHost;

/// <summary>The launcher's bootstrap global options, declared once for the early scan, the
/// application parser, help and completion.</summary>
internal static class CliArguments
{
    internal static readonly OptionDescriptor ProfileOption = new()
    {
        Name = "profile",
        Arity = Arity.ExactlyOne,
        ValueType = ValueTypeRef.String,
        ValueName = "DIR",
        Summary = "Use an isolated developer profile directory.",
    };

    internal static readonly OptionDescriptor RootOption = new()
    {
        Name = "root",
        Arity = Arity.ExactlyOne,
        ValueType = ValueTypeRef.String,
        ValueName = "DIR",
        Summary = "Use a portable launcher root directory.",
    };

    private static readonly ParserOptions BaseOptions = ParserOptions.Default with
    {
        GlobalOptions = [ProfileOption, RootOption],
    };

    /// <summary>The parser options the application and its help/completion use.</summary>
    internal static readonly ParserOptions ApplicationParser = BaseOptions;

    /// <summary>The pre-composition scan. Repeating a bootstrap option is refused before the
    /// store or the module loader opens.</summary>
    internal static readonly ParserOptions BootstrapParser = BaseOptions with
    {
        StrictRepeats = true,
    };

    internal static GlobalOptionParseResult Scan(IReadOnlyList<string> arguments)
        => GlobalOptionParser.Parse(arguments, BootstrapParser);

    internal static string? BootstrapValue(GlobalOptionParseResult scan, string name, out string? error)
    {
        error = null;
        if (!scan.TryGetOption(name, out var option) || option is null)
            return null;

        var values = option.Last.Values;
        var value = values.IsDefaultOrEmpty ? null : values[^1].Text;
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
        {
            error = $"--{name} needs a directory.";
            return null;
        }

        return value;
    }
}
