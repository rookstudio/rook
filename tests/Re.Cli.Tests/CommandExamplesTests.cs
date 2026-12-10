using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using FluentAssertions;
using Re.Abi;
using Re.Application.GameUpdates;
using Re.Application.Operations;
using Re.Cli.App;
using Re.Cli.Commands;
using Re.Module.Sdk;
using Re.Module.Sharing;
using Re.Modules;
using Re.Modules.Management;
using Re.Product;
using Respect.CommandLine;

namespace Re.Cli.Tests;

/// <summary>Every example a command declaration shows is a promise the parser can route and read
/// it. Help and docs are rendered from the same declarations, so an example that names an option
/// the command does not declare is a lie printed on the user's terminal.
///
/// <para>The test proves syntax only. It never invokes a handler: an example that parses and then
/// fails because a file, daemon or installed module is missing is still a valid example. It cannot
/// prove that the named values are semantically right, nor that the command succeeds at run time;
/// those need per-command tests with real fixtures. Placeholder tokens (<c>SUBJECT</c>,
/// <c>&lt;ID&gt;</c>) are replaced with one safe literal, so the test proves the shape of the line,
/// not that any particular id exists.</para></summary>
public sealed class CommandExamplesTests
{
    private static readonly Regex Placeholder = new(
        @"<[A-Za-z][A-Za-z0-9_-]*>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex BarePlaceholder = new(
        @"^[A-Z][A-Z0-9_]*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex EnvironmentAssignment = new(
        @"^[A-Za-z_][A-Za-z0-9_]*=.*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    [Fact]
    public async Task EveryDeclaredExampleRoutesAndParses()
    {
        var harness = await SurfaceHarnessAsync();
        var catalog = await harness.App.Registry.GetCatalogAsync();
        var parser = EffectiveParser(harness.App);

        var declarations = harness.Host.InstalledPlugins
            .SelectMany(plugin => harness.Host.Declarations(plugin.Id))
            .Where(declaration => declaration.Examples is { Count: > 0 })
            .SelectMany(declaration => declaration.Examples!
                .Where(example => !string.IsNullOrWhiteSpace(example))
                .Select(example => new DeclaredExample(declaration.Id.Value, example)))
            .ToArray();

        var failures = new List<string>();
        var evaluated = 0;
        foreach (var group in declarations.GroupBy(item => item.Example, StringComparer.Ordinal))
        {
            var owners = group.Select(item => item.DeclarationId).Distinct(StringComparer.Ordinal).ToArray();
            var example = group.Key;

            if (IsIncomplete(example))
                continue;

            var words = Tokenize(example);
            if (IsProse(words) || IsShellComposition(words))
                continue;

            evaluated++;
            var arguments = SubstitutePlaceholders(words);
            var route = CommandRouter.Route(catalog, arguments, parser);
            var diagnostics = route.Diagnostics.ToList();

            if (!route.IsResolved)
            {
                diagnostics.Add(Diagnostic.Error(
                    DiagnosticCodes.UnknownCommand,
                    $"The example did not resolve to a command: '{example}'.",
                    "example"));
            }
            else
            {
                var syntax = CommandSyntax.Create(route.Command!.ToDescriptor(), parser);
                diagnostics.AddRange(ArgumentParser.Parse(syntax, route.Remaining, parser).Diagnostics);
            }

            // Every parse error is a broken example, not only the three familiar ones: too many
            // operands, an ambiguous abbreviation and a missing option value lie just as plainly.
            // Binding and execution are deliberately outside this test, so a value that needs a
            // server or an installed game never reaches it.
            var problems = diagnostics
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                .Select(diagnostic => $"{diagnostic.Code}: {diagnostic.Message}")
                .Distinct(StringComparer.Ordinal)
                .ToArray();

            if (problems.Length > 0)
            {
                failures.Add(
                    $"{string.Join(", ", owners)} — `{example}`{Environment.NewLine}"
                    + string.Join(Environment.NewLine, problems.Select(problem => "    " + problem)));
            }
        }

        evaluated.Should().BePositive("the fixture must load the base command declarations");
        failures.Should().BeEmpty(
            "every example the help prints must route and parse against the catalog it is printed from");
    }

    /// <summary>The application's parser as it actually runs: the private field is where the
    /// constructor folds the injected global options (<c>--json</c>, <c>--help</c>, and so on)
    /// into <see cref="ApplicationOptions.Parser"/>. Building a second parser here would stop this
    /// test from proving what the application does.</summary>
    private static ParserOptions EffectiveParser(CommandLineApplication app) =>
        (ParserOptions)typeof(CommandLineApplication)
            .GetField("_parser", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(app)!;

    /// <summary>An ellipsis marks a deliberately abbreviated value, never a runnable line.</summary>
    private static bool IsIncomplete(string example) =>
        example.Contains("...", StringComparison.Ordinal);

    /// <summary>Prose has no executable head; shell environment prefixes are still a command.</summary>
    private static bool IsProse(IReadOnlyList<string> words)
    {
        var index = 0;
        while (index < words.Count && EnvironmentAssignment.IsMatch(words[index]))
            index++;

        return index >= words.Count
            || (words[index] != "rl" && words[index] != "rl-test");
    }

    /// <summary>A pipeline or redirection is documentation of a shell snippet, not one argv; the
    /// parser never sees the shell operators, so there is nothing honest to parse.</summary>
    private static bool IsShellComposition(IReadOnlyList<string> words) =>
        words.Any(word => word is "|" or "||" or ">" or ">>" or "<" or "<<" or "&&" or ";"
            || word.StartsWith('>') || word.StartsWith('<'));

    /// <summary>Rewrites the argv after the program name. A leading environment assignment is
    /// shell syntax, not an argument the parser should see, so it is dropped with the program
    /// name.</summary>
    private static IReadOnlyList<string> SubstitutePlaceholders(IReadOnlyList<string> words)
    {
        var rewritten = new List<string>(words.Count);
        var index = 0;
        while (index < words.Count && EnvironmentAssignment.IsMatch(words[index]))
            index++;

        // The executable itself is not an argument; examples always spell it from the composed
        // application's name.
        index++;

        for (; index < words.Count; index++)
        {
            var word = words[index];
            if (word.StartsWith('-'))
            {
                rewritten.Add(word);
                continue;
            }

            rewritten.Add(BarePlaceholder.IsMatch(word)
                ? "sample"
                : Placeholder.Replace(word, "sample"));
        }

        return rewritten;
    }

    /// <summary>Splits a shell-shaped example into argv words, keeping quoted values as one word
    /// and dropping the quotes the way a shell would. The first word is the program name; the
    /// parser receives the words after it.</summary>
    private static List<string> Tokenize(string example)
    {
        var words = new List<string>();
        var current = new StringBuilder();
        var hasCurrent = false;
        var quote = '\0';

        for (var index = 0; index < example.Length; index++)
        {
            var character = example[index];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                    hasCurrent = true;
                }
                else if (character == '\\' && quote == '"' && index + 1 < example.Length)
                {
                    current.Append(example[++index]);
                    hasCurrent = true;
                }
                else
                {
                    current.Append(character);
                    hasCurrent = true;
                }

                continue;
            }

            switch (character)
            {
                case '\'' or '"':
                    quote = character;
                    hasCurrent = true;
                    break;
                case ' ' or '\t' or '\r' or '\n':
                    if (hasCurrent)
                    {
                        words.Add(current.ToString());
                        current.Clear();
                        hasCurrent = false;
                    }

                    break;
                default:
                    current.Append(character);
                    hasCurrent = true;
                    break;
            }
        }

        if (hasCurrent)
            words.Add(current.ToString());

        return words;
    }

    /// <summary>The command surface this repository owns: the built-in CLI plugin, the product
    /// plugins the launcher always installs, and the sharing module's command group. Game modules
    /// live outside this repository and would make the test depend on a particular game
    /// installation.</summary>
    private static async Task<SurfaceFixture.CliHarness> SurfaceHarnessAsync()
    {
        var host = SurfaceFixture.NewHost();
        host.AddPlugin(ReCliPlugin.PluginId, new ReCliPlugin(host), TrustLevel.Trusted);

        host.AddPlugin(
            PlatformStatusPlugin.Id,
            new PlatformStatusPlugin(new GameStatusRegistry()),
            TrustLevel.Signed);
        host.AddPlugin(
            OverviewProductPlugin.Id,
            new OverviewProductPlugin(new GameStatusRegistry(), null),
            TrustLevel.Signed);

        var gateway = new DaemonGateway(
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "daemon.sock"),
            Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "daemon.pid"),
            new NoopLauncher());
        host.AddPlugin(
            DaemonProductPlugin.Id,
            new DaemonProductPlugin(gateway, machineReadable: false),
            TrustLevel.Signed);
        host.AddPlugin(
            CommandCatalogPlugin.Id,
            new CommandCatalogPlugin(host),
            TrustLevel.Signed);
        host.AddPlugin(
            GameUpdateProductPlugin.Id,
            new GameUpdateProductPlugin(new GameUpdateWorkflow(new GameStatusRegistry())),
            TrustLevel.Signed);
        host.AddPlugin(
            ModuleManagementPlugin.Id,
            new ModuleManagementPlugin(
                new ModuleDeployment(
                    Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "modules"),
                    ModuleTrustPolicy.Permissive),
                new ModuleServices()),
            TrustLevel.Trusted);

        // Sharing is loaded from the module root rather than composed in Program. Registering the
        // same command group here keeps its examples — including `share publish --to` — under the
        // same check without starting a share manager or a server.
        host.AddPlugin(
            ShareCommandsPlugin.Id,
            new ShareCommandsPlugin(),
            TrustLevel.Trusted);

        await host.BuildAsync();

        var output = new StringWriter();
        var error = new StringWriter();
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl",
            Summary = PlatformStatusCommand.ApplicationSummary,
            Description = PlatformStatusCommand.ApplicationDescription,
            StandardOutput = output,
            StandardError = error,
            Terminal = TerminalCapabilities.Plain,
        });

        return new SurfaceFixture.CliHarness(app, host, output, error);
    }

    private sealed record DeclaredExample(string DeclarationId, string Example);

    private sealed class NoopLauncher : IDaemonLauncher
    {
        public Task<int?> StartAsync(CancellationToken ct) => Task.FromResult<int?>(null);
    }

    /// <summary>Exposes the sharing command declarations without a manager: registration derives
    /// the declarations, and no handler is run.</summary>
    private sealed class ShareCommandsPlugin : IPlugin
    {
        public static readonly PluginId Id = new("tests.share.commands");

        public void Configure(IPluginBuilder builder)
        {
            builder.Export<IShareOperations>(_ => new UnusedShareOperations());
            builder.AddShareCommands();
        }

        public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
            Task.CompletedTask;

        public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
    }

    private sealed class UnusedShareOperations : IShareOperations
    {
        public Task<ProductCommandResult> ExecuteAsync(
            string operation, object input, IExecutionContext context, CancellationToken ct) =>
            throw new InvalidOperationException("the example test never runs a handler");
    }
}
