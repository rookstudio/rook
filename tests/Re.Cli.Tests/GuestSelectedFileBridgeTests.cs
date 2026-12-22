using System.Security.Cryptography;
using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Platform;
using Re.Platform.Local.Sandbox;
using Re.Sandbox.Guest;

namespace Re.Cli.Tests;

internal sealed record SelectedFileBridgeInput(
    [property: Argument("source", Control = ParamControl.File)] string? Source = null,
    [property: Option("--destination", Control = ParamControl.File, Effect = ParamEffect.Write)]
    string? Destination = null,
    [property: Flag("--allow-launch", Effect = ParamEffect.Process)] bool AllowLaunch = false);

internal sealed record SelectedFilePlainInput(
    [property: Option("--destination", Control = ParamControl.File)] string? Destination = null);

public sealed class GuestSelectedFileBridgeTests
{
    private const string StageOperation = "selected-file.stage-input";
    private const string ExportOperation = "selected-file.export-output";
    private const long MaxFileBytes = 2L * 1024 * 1024 * 1024;

    private static readonly CommandDeclaration Declaration = CommandDeclarationBuilder.Build<
        SelectedFileBridgeInput>(
        new CommandAttribute("test.selected-file-bridge")
        {
            Summary = "Selected-file bridge fixture.",
        });

    private static readonly CommandDeclaration PlainDeclaration = CommandDeclarationBuilder.Build<
        SelectedFilePlainInput>(
        new CommandAttribute("test.selected-file-plain")
        {
            Summary = "Selected-file plain fixture.",
        });

    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task StageInput_ExactConsentCopiesIntoFreshStagedPathWithDigest()
    {
        using var temp = new TempRoot();
        var source = temp.WriteFile("selected/input.bin", "hello selected");
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = DeriveConsent(new Dictionary<string, object?>
        {
            ["source"] = source,
        });

        var outcome = await CallStageAsync(bridge, source, writableRoot, consent);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReplyValue(outcome);
        var stagedPath = value.GetProperty("path").GetString()!;
        stagedPath.Should().NotBe(writableRoot);
        Path.GetFullPath(stagedPath).Should().StartWith(writableRoot + Path.DirectorySeparatorChar);
        File.Exists(stagedPath).Should().BeTrue();
        File.ReadAllText(stagedPath).Should().Be("hello selected");
        File.ReadAllText(source).Should().Be("hello selected");
        value.GetProperty("bytes").GetInt64().Should().Be(14);
        value.GetProperty("sha256").GetString().Should().Be(
            Convert.ToHexStringLower(SHA256.HashData("hello selected"u8)));
        Directory.EnumerateFiles(writableRoot, ".selected-file-export-*").Should().BeEmpty();
    }

    [Fact]
    public async Task StageInput_GrantedReadRootAllowsWithoutConsent()
    {
        using var temp = new TempRoot();
        var readRoot = temp.Dir("read-root");
        var source = temp.WriteFile("read-root/selected/file.txt", "12345");
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(
            readRoot: readRoot,
            writableRoots: new Dictionary<string, string> { ["writes"] = writableRoot });

        var outcome = await CallStageAsync(bridge, source, writableRoot, consent: null);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReplyValue(outcome);
        File.ReadAllText(value.GetProperty("path").GetString()!).Should().Be("12345");
        value.GetProperty("bytes").GetInt64().Should().Be(5);
    }

    [Fact]
    public async Task StageInput_DeniesMissingOrMismatchedConsentAndCleansUp()
    {
        using var temp = new TempRoot();
        var source = temp.WriteFile("selected/file.txt", "data");
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });

        var noConsent = await CallStageAsync(bridge, source, writableRoot, consent: null);
        noConsent.Succeeded.Should().BeFalse();
        noConsent.Code.Should().Be("host.grant-denied");
        Directory.EnumerateFileSystemEntries(writableRoot).Should().BeEmpty();

        var other = temp.WriteFile("other/file.txt", "other");
        var wrongConsent = DeriveConsent(new Dictionary<string, object?>
        {
            ["source"] = other,
        });
        var wrongPath = await CallStageAsync(bridge, source, writableRoot, wrongConsent);
        wrongPath.Succeeded.Should().BeFalse();
        wrongPath.Code.Should().Be("host.grant-denied");
        Directory.EnumerateFileSystemEntries(writableRoot).Should().BeEmpty();
    }

    [Fact]
    public async Task StageInput_DeniesSymlinkSpecialDirectoryAndOversize()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });

        var directory = temp.Dir("selected-directory");
        var directoryConsent = DeriveConsent(new Dictionary<string, object?>
        {
            ["source"] = directory,
        });
        var directoryOutcome = await CallStageAsync(
            bridge,
            directory,
            writableRoot,
            directoryConsent);
        directoryOutcome.Succeeded.Should().BeFalse();
        directoryOutcome.Code.Should().Be("host.invalid-request");
        Directory.EnumerateFileSystemEntries(writableRoot).Should().BeEmpty();

        if (!OperatingSystem.IsWindows())
        {
            var real = temp.WriteFile("real/file.txt", "x");
            var link = temp.PathOf("linked-file.txt");
            File.CreateSymbolicLink(link, real);
            var linkConsent = DeriveConsent(new Dictionary<string, object?>
            {
                ["source"] = link,
            });
            var linkOutcome = await CallStageAsync(bridge, link, writableRoot, linkConsent);
            linkOutcome.Succeeded.Should().BeFalse();
            linkOutcome.Code.Should().Be("host.invalid-request");
            Directory.EnumerateFileSystemEntries(writableRoot).Should().BeEmpty();

            var deviceConsent = DeriveConsent(new Dictionary<string, object?>
            {
                ["source"] = "/dev/null",
            });
            var deviceOutcome = await CallStageAsync(
                bridge,
                "/dev/null",
                writableRoot,
                deviceConsent);
            deviceOutcome.Succeeded.Should().BeFalse();
            Directory.EnumerateFileSystemEntries(writableRoot).Should().BeEmpty();
        }

        var oversized = temp.PathOf("selected", "too-large.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(oversized)!);
        await using (var stream = new FileStream(
                         oversized,
                         FileMode.CreateNew,
                         FileAccess.Write,
                         FileShare.None))
        {
            stream.SetLength(MaxFileBytes + 1);
        }
        var oversizedConsent = DeriveConsent(new Dictionary<string, object?>
        {
            ["source"] = oversized,
        });
        var oversizedOutcome = await CallStageAsync(
            bridge,
            oversized,
            writableRoot,
            oversizedConsent);
        oversizedOutcome.Succeeded.Should().BeFalse();
        oversizedOutcome.Code.Should().Be("host.operation-failed");
        Directory.EnumerateFileSystemEntries(writableRoot).Should().BeEmpty();
    }

    [Fact]
    public async Task StageInput_DeniesDestinationOutsideRootsAndSourceInsideWritableRoots()
    {
        using var temp = new TempRoot();
        var writableA = temp.Dir("writable-a");
        var writableB = temp.Dir("writable-b");
        var source = temp.WriteFile("selected/file.txt", "x");
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["a"] = writableA,
            ["b"] = writableB,
        });
        var consent = DeriveConsent(new Dictionary<string, object?>
        {
            ["source"] = source,
        });

        var outside = temp.Dir("outside-destination");
        var outsideOutcome = await CallStageAsync(bridge, source, outside, consent);
        outsideOutcome.Succeeded.Should().BeFalse();
        outsideOutcome.Code.Should().Be("host.grant-denied");
        Directory.EnumerateFileSystemEntries(outside).Should().BeEmpty();

        var innerSource = temp.WriteFile("writable-a/state/file.txt", "x");
        var innerConsent = DeriveConsent(new Dictionary<string, object?>
        {
            ["source"] = innerSource,
        });
        var innerOutcome = await CallStageAsync(
            bridge,
            innerSource,
            writableB,
            innerConsent);
        innerOutcome.Succeeded.Should().BeFalse();
        innerOutcome.Code.Should().Be("host.grant-denied");
        Directory.EnumerateFileSystemEntries(writableB).Should().BeEmpty();
    }

    [Fact]
    public async Task StageInput_RejectsStrictArgumentsWithUnknownMembers()
    {
        using var temp = new TempRoot();
        var source = temp.WriteFile("selected/file.txt", "x");
        var writableRoot = temp.Dir("module-writable");
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = DeriveConsent(new Dictionary<string, object?>
        {
            ["source"] = source,
        });
        var arguments = JsonSerializer.Serialize(
            new { sourcePath = source, destinationRoot = writableRoot, extra = true },
            WebJson);

        var outcome = await bridge.HandleAsync(
            new SandboxHostCallRequest(StageOperation, null, arguments),
            CancellationToken.None,
            consent);

        outcome.Succeeded.Should().BeFalse();
        outcome.Code.Should().Be("host.invalid-request");
        Directory.EnumerateFileSystemEntries(writableRoot).Should().BeEmpty();
    }

    [Fact]
    public async Task ExportOutput_ExactWriteConsentWritesExactBytesAtomically()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("module-writable");
        var source = temp.WriteFile("module-writable/state/result.bin", "guest result");
        var destination = temp.PathOf("exports", "result.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = DeriveConsent(new Dictionary<string, object?>
        {
            ["destination"] = destination,
        });

        var outcome = await CallExportAsync(
            bridge,
            source,
            destination,
            replace: false,
            consent);

        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var value = ParseReplyValue(outcome);
        value.GetProperty("path").GetString().Should().Be(Path.GetFullPath(destination));
        value.GetProperty("bytes").GetInt64().Should().Be(12);
        File.ReadAllText(destination).Should().Be("guest result");
        File.ReadAllText(source).Should().Be("guest result");
        Directory.EnumerateFiles(
                Path.GetDirectoryName(destination)!,
                ".selected-file-export-*")
            .Should().BeEmpty();
    }

    [Fact]
    public async Task ExportOutput_RequiresExactWriteConsentAndMissingEffectIsDenied()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("module-writable");
        var source = temp.WriteFile("module-writable/state/result.bin", "new");
        var destination = temp.PathOf("exports", "result.bin");
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        File.WriteAllText(destination, "old");
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });

        var noConsent = await CallExportAsync(
            bridge,
            source,
            destination,
            replace: false,
            consent: null);
        noConsent.Succeeded.Should().BeFalse();
        noConsent.Code.Should().Be("host.grant-denied");
        File.ReadAllText(destination).Should().Be("old");

        var wrongConsents = new[]
        {
            DeriveConsent(new Dictionary<string, object?>
            {
                ["destination"] = parent,
            }),
            DeriveConsent(new Dictionary<string, object?>
            {
                ["destination"] = Path.Combine(parent, "child.bin"),
            }),
            DeriveConsent(new Dictionary<string, object?>
            {
                ["destination"] = destination + ".bak",
            }),
            GuestDispatchConsent.Derive(
                PlainDeclaration,
                new Dictionary<string, object?>
                {
                    ["destination"] = destination,
                }),
        };
        foreach (var consent in wrongConsents)
        {
            var outcome = await CallExportAsync(
                bridge,
                source,
                destination,
                replace: true,
                consent);
            outcome.Succeeded.Should().BeFalse();
            outcome.Code.Should().Be("host.grant-denied");
            File.ReadAllText(destination).Should().Be("old");
        }

        Directory.EnumerateFiles(parent, ".selected-file-export-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ExportOutput_RequiresReplaceForExistingDestinationAndReplaces()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("module-writable");
        var source = temp.WriteFile("module-writable/state/result.bin", "replacement");
        var destination = temp.PathOf("exports", "result.bin");
        var parent = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(parent);
        File.WriteAllText(destination, "old");
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = DeriveConsent(new Dictionary<string, object?>
        {
            ["destination"] = destination,
        });

        var refused = await CallExportAsync(
            bridge,
            source,
            destination,
            replace: false,
            consent);
        refused.Succeeded.Should().BeFalse();
        refused.Code.Should().Be("host.destination-exists");
        File.ReadAllText(destination).Should().Be("old");
        Directory.EnumerateFiles(parent, ".selected-file-export-*").Should().BeEmpty();

        var replaced = await CallExportAsync(
            bridge,
            source,
            destination,
            replace: true,
            consent);
        replaced.Succeeded.Should().BeTrue(replaced.Message);
        ParseReplyValue(replaced).GetProperty("bytes").GetInt64().Should().Be(11);
        File.ReadAllText(destination).Should().Be("replacement");
        Directory.EnumerateFiles(parent, ".selected-file-export-*").Should().BeEmpty();
    }

    [Fact]
    public async Task ExportOutput_DeniesOutsideOrSymlinkOrSpecialSource()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("module-writable");
        var outsideSource = temp.WriteFile("outside/source.bin", "outside");
        var destination = temp.PathOf("exports", "result.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = DeriveConsent(new Dictionary<string, object?>
        {
            ["destination"] = destination,
        });

        var outside = await CallExportAsync(
            bridge,
            outsideSource,
            destination,
            replace: false,
            consent);
        outside.Succeeded.Should().BeFalse();
        outside.Code.Should().Be("host.grant-denied");
        File.Exists(destination).Should().BeFalse();

        if (!OperatingSystem.IsWindows())
        {
            var real = temp.WriteFile("outside/real.bin", "real");
            var link = temp.PathOf("module-writable", "state", "link.bin");
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            File.CreateSymbolicLink(link, real);
            var symlink = await CallExportAsync(
                bridge,
                link,
                destination,
                replace: false,
                consent);
            symlink.Succeeded.Should().BeFalse();
            File.Exists(destination).Should().BeFalse();
        }

        var oversized = temp.PathOf("module-writable", "state", "too-large.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(oversized)!);
        await using (var stream = new FileStream(
                         oversized,
                         FileMode.CreateNew,
                         FileAccess.Write,
                         FileShare.None))
        {
            stream.SetLength(MaxFileBytes + 1);
        }
        var tooLarge = await CallExportAsync(
            bridge,
            oversized,
            destination,
            replace: false,
            consent);
        tooLarge.Succeeded.Should().BeFalse();
        tooLarge.Code.Should().Be("host.operation-failed");
        File.Exists(destination).Should().BeFalse();
    }

    [Fact]
    public async Task ExportOutput_RejectsSymlinkDirectoryAndSpecialDestination()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("module-writable");
        var source = temp.WriteFile("module-writable/state/result.bin", "payload");
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });

        var directory = temp.Dir("exports", "directory");
        var directoryConsent = DeriveConsent(new Dictionary<string, object?>
        {
            ["destination"] = directory,
        });
        var directoryOutcome = await CallExportAsync(
            bridge,
            source,
            directory,
            replace: true,
            directoryConsent);
        directoryOutcome.Succeeded.Should().BeFalse();
        directoryOutcome.Code.Should().Be("host.invalid-request");

        if (!OperatingSystem.IsWindows())
        {
            var target = temp.WriteFile("exports/target.bin", "target");
            var link = temp.PathOf("exports", "link.bin");
            File.CreateSymbolicLink(link, target);
            var linkConsent = DeriveConsent(new Dictionary<string, object?>
            {
                ["destination"] = link,
            });
            var linkOutcome = await CallExportAsync(
                bridge,
                source,
                link,
                replace: true,
                linkConsent);
            linkOutcome.Succeeded.Should().BeFalse();
            linkOutcome.Code.Should().Be("host.grant-denied");
            File.ReadAllText(target).Should().Be("target");

            var deviceConsent = DeriveConsent(new Dictionary<string, object?>
            {
                ["destination"] = "/dev/null",
            });
            var deviceOutcome = await CallExportAsync(
                bridge,
                source,
                "/dev/null",
                replace: true,
                deviceConsent);
            deviceOutcome.Succeeded.Should().BeFalse();
        }

        Directory.EnumerateFiles(temp.Dir("exports"), ".selected-file-export-*").Should().BeEmpty();
    }

    [Fact]
    public async Task SelectedFileOperations_DoNotConsumeProcessLaunchOrHandoffConsent()
    {
        using var temp = new TempRoot();
        var writableRoot = temp.Dir("module-writable");
        var source = temp.WriteFile("selected/source.bin", "consent check");
        var destination = temp.PathOf("exports", "result.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var bridge = CreateBridge(writableRoots: new Dictionary<string, string>
        {
            ["writes"] = writableRoot,
        });
        var consent = DeriveConsent(new Dictionary<string, object?>
        {
            ["source"] = source,
            ["destination"] = destination,
            ["allow-launch"] = true,
        });

        var staged = await CallStageAsync(bridge, source, writableRoot, consent);
        staged.Succeeded.Should().BeTrue(staged.Message);
        var stagedPath = ParseReplyValue(staged).GetProperty("path").GetString()!;
        var exported = await CallExportAsync(bridge, stagedPath, destination, false, consent);
        exported.Succeeded.Should().BeTrue(exported.Message);

        consent!.TryConsumeLaunch().Should().BeTrue();
        consent.TryConsumeProcessSession().Should().BeTrue();
        consent.TryConsumeExternalHandoff().Should().BeTrue();
        consent.TryConsumeLaunch().Should().BeFalse();
    }

    private static GuestDispatchConsent? DeriveConsent(IReadOnlyDictionary<string, object?> values) =>
        GuestDispatchConsent.Derive(Declaration, values);

    private static GuestHostServiceBridge CreateBridge(
        string? readRoot = null,
        IReadOnlyDictionary<string, string>? writableRoots = null)
    {
        var grantsJson = readRoot is null
            ? """{"schemaVersion":1}"""
            : """{"schemaVersion":1,"roots":[{"name":"runtime","role":"runtime","access":"read"}]}""";
        ModuleSandboxGrants.TryParse(grantsJson, out var grants, out var error)
            .Should().BeTrue(error);
        var resolvedRoots = readRoot is null
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["runtime"] = readRoot,
            };
        return new GuestHostServiceBridge(
            new ModuleServices(),
            grants!,
            resolvedRoots,
            new HashSet<string>(StringComparer.Ordinal),
            prompt: null,
            promptBridge: false,
            resolvedWritableRoots: writableRoots);
    }

    private static Task<SandboxHostCallOutcome> CallStageAsync(
        GuestHostServiceBridge bridge,
        string sourcePath,
        string destinationRoot,
        GuestDispatchConsent? consent)
    {
        var arguments = JsonSerializer.Serialize(
            new { sourcePath, destinationRoot },
            WebJson);
        return bridge.HandleAsync(
            new SandboxHostCallRequest(StageOperation, null, arguments),
            CancellationToken.None,
            consent);
    }

    private static Task<SandboxHostCallOutcome> CallExportAsync(
        GuestHostServiceBridge bridge,
        string sourcePath,
        string destinationPath,
        bool replace,
        GuestDispatchConsent? consent)
    {
        var arguments = JsonSerializer.Serialize(
            new { sourcePath, destinationPath, replace },
            WebJson);
        return bridge.HandleAsync(
            new SandboxHostCallRequest(ExportOperation, null, arguments),
            CancellationToken.None,
            consent);
    }

    private static JsonElement ParseReplyValue(SandboxHostCallOutcome outcome)
    {
        outcome.Succeeded.Should().BeTrue(outcome.Message);
        var reply = GuestHostReplyCodec.Parse(outcome.Value!);
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value.Should().NotBeNull();
        return reply.Value!.Value;
    }

    private sealed class TempRoot : IDisposable
    {
        public TempRoot()
        {
            Root = Directory.CreateTempSubdirectory("rook-selected-file-bridge-").FullName;
        }

        public string Root { get; }

        public string Dir(params string[] parts)
        {
            var path = Path.Combine([Root, .. parts]);
            Directory.CreateDirectory(path);
            return path;
        }

        public string WriteFile(string relativePath, string content)
        {
            var path = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            return path;
        }

        public string PathOf(params string[] parts) => Path.Combine([Root, .. parts]);

        public void Dispose()
        {
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
