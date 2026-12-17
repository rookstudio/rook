using Re.Cli;
using Re.Cli.Commands;
using Respect.CommandLine;

namespace Re.LauncherHost;

/// <summary>The one Respect application options shape the active and passive launcher surfaces
/// use: program identity, bootstrap parser and the launcher help renderer.</summary>
internal static class LauncherApplicationOptions
{
    internal static ApplicationOptions Create(
        string version,
        IReadOnlySet<string>? gameRoots = null,
        int? loadedModules = null) =>
        new()
        {
            Name = "rl",
            Version = version,
            Summary = PlatformStatusCommand.ApplicationSummary,
            Description = PlatformStatusCommand.ApplicationDescription,
            Parser = CliArguments.ApplicationParser,
            Help = HelpOptions.Compact with
            {
                Theme = new HelpTheme
                {
                    Heading = "\u001b[1m",
                    Term = "\u001b[1;34m",
                    ShortForm = "\u001b[34m",
                },
                Renderer = LauncherGuide.CreateRenderer(
                    gameRoots ?? new HashSet<string>(StringComparer.Ordinal),
                    loadedModules),
            },
        };
}
