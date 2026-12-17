using Re.LauncherHost;
using FluentAssertions;
using Re.Cli.App;
using Re.Platform.Local;
using Respect.CommandLine;

namespace Re.Cli.Tests;

public sealed class CompletionQueryTests : IDisposable
{
    private readonly string? _previousSnapshot;
    private readonly string _root = Directory.CreateTempSubdirectory("rook-completion-query-").FullName;

    public CompletionQueryTests()
    {
        _previousSnapshot = Environment.GetEnvironmentVariable(
            CompletionProfilePaths.ExplicitVariable);
        Environment.SetEnvironmentVariable(CompletionProfilePaths.ExplicitVariable, null);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(
            CompletionProfilePaths.ExplicitVariable, _previousSnapshot);
        try
        {
            TestDirectory.Delete(_root);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void ParserRecognizesDirectCompletionQueriesAndExtractsTheLine()
    {
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--", "rl "], out var line).Should().BeTrue();
        line.Should().Be("rl ");

        CompletionReadModel.TryParseQuery(
            ["--json", "--no-color", "completion", "complete", "--", "rl mod "],
            out line).Should().BeTrue();
        line.Should().Be("rl mod ");

        CompletionReadModel.TryParseQuery(
            ["--profile", "dev", "completion", "complete", "--", "rl "],
            out line).Should().BeTrue();
        line.Should().Be("rl ");

        CompletionReadModel.TryParseQuery(
            ["--root=/tmp/rook", "--json", "completion", "complete", "--", "rl "],
            out line).Should().BeTrue();
        line.Should().Be("rl ");

        CompletionReadModel.TryParseQuery(
            ["completion", "--no-color", "complete", "--json", "--", "rl "],
            out line).Should().BeTrue();
        line.Should().Be("rl ");

        // The protocol command also binds a positional line without the explicit terminator.
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "rl "], out line).Should().BeTrue();
        line.Should().Be("rl ");

        // Everything after `--` is the literal line, including option-looking text.
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--", "--profile"], out line).Should().BeTrue();
        line.Should().Be("--profile");

        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--", "--help"], out line).Should().BeTrue();
        line.Should().Be("--help");

        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--", ""], out line).Should().BeTrue();
        line.Should().BeEmpty();
    }

    [Fact]
    public void ParserRejectsHelpVersionScriptsAndMalformedForms()
    {
        CompletionReadModel.TryParseQuery([], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(["completion"], out _).Should().BeFalse();
        foreach (var shell in new[] { "bash", "zsh", "fish", "powershell" })
        {
            CompletionReadModel.TryParseQuery(["completion", shell], out _).Should().BeFalse();
            CompletionReadModel.TryParseQuery(
                ["--json", "completion", shell], out _).Should().BeFalse();
        }

        CompletionReadModel.TryParseQuery(["completion", "complete"], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(["completion", "complete", "--"], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--", "rl ", "extra"], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "rl ", "--", "extra"], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--help"], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "-h"], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--version"], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--position", "12", "--", "rl "], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--position=12", "--", "rl "], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["completion", "complete", "--unknown", "--", "rl "], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["--help", "completion", "complete", "--", "rl "], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["--version", "completion", "complete", "--", "rl "], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["--", "completion", "complete", "--", "rl "], out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(["module", "list"], out _).Should().BeFalse();

        CompletionReadModel.TryParseQuery(
            ["--root", "one", "--root", "two", "completion", "complete", "--", "rl "],
            out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["--profile", "dev", "--root", "portable", "completion", "complete", "--", "rl "],
            out _).Should().BeFalse();
        CompletionReadModel.TryParseQuery(
            ["--profile=", "completion", "complete", "--", "rl "], out _).Should().BeFalse();
    }

    [Fact]
    public async Task FreshSnapshotAnswersDirectQueryWithExactProtocolResponseAndNoWrites()
    {
        var paths = Paths();
        await WriteSnapshotAsync(paths);
        var snapshotPath = CompletionProfilePaths.ForProductPaths(paths);
        CompletionSnapshot.TryComplete(snapshotPath, "rl", "rl ech", out var expected)
            .Should().BeTrue();
        expected.Should().NotBeNullOrEmpty();

        var bytesBefore = File.ReadAllBytes(snapshotPath);
        var stampBefore = File.GetLastWriteTimeUtc(snapshotPath);
        var entriesBefore = Directory.GetFileSystemEntries(paths.Cache)
            .OrderBy(entry => entry, StringComparer.Ordinal)
            .ToArray();

        using var output = new StringWriter();
        var handled = CompletionReadModel.TryWriteQuery(
            ["--json", "--no-color", "completion", "complete", "--", "rl ech"],
            paths,
            output);

        handled.Should().BeTrue();
        output.ToString().Should().Be(expected);
        output.ToString().Should().Contain("echo");
        File.Exists(paths.Store).Should().BeFalse("the fast path must not create product.db");
        Directory.Exists(paths.Data).Should().BeFalse();
        Directory.Exists(paths.Config).Should().BeFalse();
        File.ReadAllBytes(snapshotPath).Should().Equal(bytesBefore);
        File.GetLastWriteTimeUtc(snapshotPath).Should().Be(stampBefore);
        Directory.GetFileSystemEntries(paths.Cache)
            .OrderBy(entry => entry, StringComparer.Ordinal)
            .Should().Equal(entriesBefore);
    }

    [Fact]
    public async Task ProfileAndRootBootstrapFlagsUseTheirProfileSnapshot()
    {
        var profileRoot = Path.Combine(_root, "profile-root");
        var portableRoot = Path.Combine(_root, "portable-root");
        var cases = new[]
        {
            (new[] { "--profile", profileRoot }, ProductPaths.FromProfileRoot(profileRoot)),
            (new[] { "--root", portableRoot }, ProductPaths.FromPortableRoot(portableRoot)),
        };

        foreach (var (bootstrapArgs, paths) in cases)
        {
            await WriteSnapshotAsync(paths);
            var snapshotPath = CompletionProfilePaths.ForProductPaths(paths);
            CompletionSnapshot.TryComplete(snapshotPath, "rl", "rl ech", out var expected)
                .Should().BeTrue();
            string[] args = [.. bootstrapArgs, "completion", "complete", "--", "rl ech"];

            using var output = new StringWriter();
            CompletionReadModel.TryWriteQuery(args, paths, output).Should().BeTrue();
            output.ToString().Should().Be(expected);
            File.Exists(paths.Store).Should().BeFalse();
        }
    }

    [Fact]
    public async Task MissingCorruptOrStaleSnapshotsFallThroughWithoutOutputOrWrites()
    {
        var missingPaths = Paths("missing");
        using (var output = new StringWriter())
        {
            CompletionReadModel.TryWriteQuery(
                ["completion", "complete", "--", "rl "], missingPaths, output)
                .Should().BeFalse();
            output.ToString().Should().BeEmpty();
        }
        File.Exists(missingPaths.Store).Should().BeFalse();
        Directory.Exists(missingPaths.Data).Should().BeFalse();
        Directory.Exists(missingPaths.Cache).Should().BeFalse(
            "a snapshot miss must not create the profile cache");

        var corruptPaths = Paths("corrupt");
        var corruptSnapshot = CompletionProfilePaths.ForProductPaths(corruptPaths);
        Directory.CreateDirectory(Path.GetDirectoryName(corruptSnapshot)!);
        File.WriteAllText(corruptSnapshot, "{ not a completion snapshot");
        var corruptBefore = File.ReadAllBytes(corruptSnapshot);
        using (var output = new StringWriter())
        {
            CompletionReadModel.TryWriteQuery(
                ["completion", "complete", "--", "rl "], corruptPaths, output)
                .Should().BeFalse();
            output.ToString().Should().BeEmpty();
        }
        File.ReadAllBytes(corruptSnapshot).Should().Equal(corruptBefore);

        var stalePaths = Paths("stale");
        var input = Path.Combine(_root, "snapshot-input.txt");
        File.WriteAllText(input, "one");
        await WriteSnapshotAsync(
            stalePaths,
            new CompletionSnapshotInputs
            {
                Files = [input],
                Directories = [],
                EnvironmentVariables = [],
            });
        var staleSnapshot = CompletionProfilePaths.ForProductPaths(stalePaths);
        CompletionSnapshot.TryComplete(staleSnapshot, "rl", "rl ech", out _)
            .Should().BeTrue("the snapshot is fresh before its declared input changes");
        File.AppendAllText(input, "two");
        var staleBefore = File.ReadAllBytes(staleSnapshot);
        using (var output = new StringWriter())
        {
            CompletionReadModel.TryWriteQuery(
                ["completion", "complete", "--", "rl ech"], stalePaths, output)
                .Should().BeFalse();
            output.ToString().Should().BeEmpty();
        }
        File.ReadAllBytes(staleSnapshot).Should().Equal(staleBefore);
        File.Exists(stalePaths.Store).Should().BeFalse();
        Directory.Exists(stalePaths.Data).Should().BeFalse();
    }

    [Fact]
    public async Task HelpScriptsAndMalformedFormsAreNotInterceptedEvenWithFreshSnapshot()
    {
        var paths = Paths("forms");
        await WriteSnapshotAsync(paths);
        string[][] cases =
        [
            ["completion", "bash"],
            ["completion", "zsh"],
            ["completion", "fish"],
            ["completion", "powershell"],
            ["completion", "complete"],
            ["completion", "complete", "--help"],
            ["completion", "complete", "-h"],
            ["completion", "complete", "--version"],
            ["completion", "complete", "--position", "4", "--", "rl ech"],
            ["completion", "complete", "--", "rl ech", "extra"],
            ["--help", "completion", "complete", "--", "rl ech"],
            ["--", "completion", "complete", "--", "rl ech"],
        ];

        foreach (var args in cases)
        {
            using var output = new StringWriter();
            CompletionReadModel.TryWriteQuery(args, paths, output)
                .Should().BeFalse(string.Join(" ", args));
            output.ToString().Should().BeEmpty();
        }
        File.Exists(paths.Store).Should().BeFalse();
        Directory.Exists(paths.Data).Should().BeFalse();
    }

    private ProductPaths Paths(string name = "profile")
    {
        var root = Path.Combine(_root, name);
        return new ProductPaths(
            Path.Combine(root, "data"),
            Path.Combine(root, "config"),
            Path.Combine(root, "cache"),
            Path.Combine(root, "run"));
    }

    private static CommandLineApplication SnapshotApplication()
    {
        var registry = new CommandRegistry();
        registry.Register(new CommandContribution
        {
            SourceId = "tests",
            Descriptor = CommandBuilder.Create("tests.echo", "echo")
                .Summary("Echo the message.")
                .Build(),
        });
        return new CommandLineApplication(registry, new ApplicationOptions
        {
            Name = "rl",
            Version = "test-version",
            StandardOutput = TextWriter.Null,
            StandardError = TextWriter.Null,
            HandleConsoleCancellation = false,
        }).AddCompletion();
    }

    private static async Task WriteSnapshotAsync(
        ProductPaths paths,
        CompletionSnapshotInputs? inputs = null)
    {
        var snapshotPath = CompletionProfilePaths.ForProductPaths(paths);
        Directory.CreateDirectory(Path.GetDirectoryName(snapshotPath)!);
        (await CompletionSnapshot.TryWriteAsync(
            SnapshotApplication(), snapshotPath, inputs, CancellationToken.None)).Should().BeTrue();
    }
}
