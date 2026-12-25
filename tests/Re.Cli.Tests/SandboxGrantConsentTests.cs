using FluentAssertions;
using Re.Abi;
using Re.LauncherHost;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;

namespace Re.Cli.Tests;

public sealed class SandboxGrantConsentTests
{
    private static readonly ModuleManifest Manifest = new()
    {
        Id = "fixture",
        Version = "1.0.0",
        Assembly = "Fixture.dll",
    };

    [Fact]
    public void EmptyGrantsNeedNoApproval()
    {
        var root = Directory.CreateTempSubdirectory("rook-grant-consent-").FullName;
        try
        {
            var prompt = new RecordingPrompt(interactive: true, answer: false);
            var consent = new PromptSandboxGrantConsent(
                ProductPaths.FromProfileRoot(root),
                prompt);

            consent.EnsureApproved(
                Manifest,
                Path.Combine(root, "snapshots", "abc"),
                ModuleSandboxGrants.Empty,
                new Dictionary<string, string>(),
                new Dictionary<string, string>());
            prompt.Questions.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void InteractiveApprovalPersistsForSameFingerprintAndRepromptsWhenScopeChanges()
    {
        var root = Directory.CreateTempSubdirectory("rook-grant-consent-").FullName;
        try
        {
            var paths = ProductPaths.FromProfileRoot(root);
            var grants = Parse("""
                {"schemaVersion":1,"state":[{"name":"data","maxBytes":1024}],
                 "roots":[{"name":"game","role":"game","access":"read"}],
                 "origins":[{"name":"api","host":"example.com"}]}
                """);
            var roots = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["game"] = Path.Combine(root, "game-a"),
            };
            var storages = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["data"] = Path.Combine(root, "state"),
            };
            var prompt = new RecordingPrompt(interactive: true, answer: true);
            var consent = new PromptSandboxGrantConsent(paths, prompt);
            var snapshot = Path.Combine(root, "snapshots", "abcdef");

            consent.EnsureApproved(Manifest, snapshot, grants, roots, storages);
            prompt.Questions.Should().ContainSingle();
            prompt.Questions[0].Should().Contain("fixture");
            prompt.Questions[0].Should().Contain("origin api");
            prompt.Questions[0].Should().Contain("root path game");

            var quiet = new RecordingPrompt(interactive: false, answer: false);
            new PromptSandboxGrantConsent(paths, quiet)
                .EnsureApproved(Manifest, snapshot, grants, roots, storages);
            quiet.Questions.Should().BeEmpty();

            var changedRoot = new RecordingPrompt(interactive: true, answer: true);
            consent = new PromptSandboxGrantConsent(paths, changedRoot);
            var movedRoots = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["game"] = Path.Combine(root, "game-b"),
            };
            consent.EnsureApproved(Manifest, snapshot, grants, movedRoots, storages);
            changedRoot.Questions.Should().ContainSingle();

            var changedSnapshot = new RecordingPrompt(interactive: true, answer: false);
            consent = new PromptSandboxGrantConsent(paths, changedSnapshot);
            var declined = () => consent.EnsureApproved(
                Manifest,
                Path.Combine(root, "snapshots", "fedcba"),
                grants,
                movedRoots,
                storages);
            declined.Should().Throw<GuestModuleFailure>()
                .Where(exception => exception.Code == "sandbox.grant-denied");
            changedSnapshot.Questions.Should().ContainSingle();

            File.Exists(Path.Combine(paths.Data, "sandbox", "grant-approvals.json"))
                .Should().BeTrue();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void AdditionalRootsAppearInApprovalQuestionAndChangeFingerprint()
    {
        var root = Directory.CreateTempSubdirectory("rook-grant-consent-").FullName;
        try
        {
            var paths = ProductPaths.FromProfileRoot(root);
            var grants = Parse("""
                {"schemaVersion":1,"roots":[
                  {"name":"kernel-store","role":"content-store","access":"write"}
                ]}
                """);
            var primary = Path.Combine(root, "store-primary");
            var first = Path.Combine(root, "store-first");
            var second = Path.Combine(root, "store-second");
            Directory.CreateDirectory(primary);
            Directory.CreateDirectory(first);
            Directory.CreateDirectory(second);
            var roots = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["kernel-store"] = primary,
            };
            var writable = new Dictionary<string, string>(StringComparer.Ordinal);
            var additional = new Dictionary<string, IReadOnlyList<string>>(
                StringComparer.Ordinal)
            {
                ["kernel-store"] = [first],
            };
            var snapshot = Path.Combine(root, "snapshots", "abc");

            var initialFingerprint = PromptSandboxGrantConsent.Fingerprint(
                Manifest, snapshot, grants, roots, writable, additional);
            var changedFingerprint = PromptSandboxGrantConsent.Fingerprint(
                Manifest,
                snapshot,
                grants,
                roots,
                writable,
                new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                {
                    ["kernel-store"] = [second],
                });
            var removedFingerprint = PromptSandboxGrantConsent.Fingerprint(
                Manifest, snapshot, grants, roots, writable);
            initialFingerprint.Should().NotBe(changedFingerprint);
            initialFingerprint.Should().NotBe(removedFingerprint);

            var prompt = new RecordingPrompt(interactive: true, answer: true);
            new PromptSandboxGrantConsent(paths, prompt)
                .EnsureApproved(Manifest, snapshot, grants, roots, writable, additional);
            prompt.Questions.Should().ContainSingle();
            prompt.Questions[0].Should().Contain($"kernel-store -> {Path.GetFullPath(first)}");

            var quiet = new RecordingPrompt(interactive: false, answer: false);
            new PromptSandboxGrantConsent(paths, quiet)
                .EnsureApproved(Manifest, snapshot, grants, roots, writable, additional);
            quiet.Questions.Should().BeEmpty();

            var changed = new RecordingPrompt(interactive: true, answer: true);
            new PromptSandboxGrantConsent(paths, changed)
                .EnsureApproved(
                    Manifest,
                    snapshot,
                    grants,
                    roots,
                    writable,
                    new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal)
                    {
                        ["kernel-store"] = [second],
                    });
            changed.Questions.Should().ContainSingle();
            changed.Questions[0].Should().Contain($"kernel-store -> {Path.GetFullPath(second)}");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void OperationApprovalIsExplicitAndBoundToTheReviewedPackage()
    {
        var root = Directory.CreateTempSubdirectory("rook-grant-consent-").FullName;
        try
        {
            var paths = ProductPaths.FromProfileRoot(root);
            var grants = Parse("""{"schemaVersion":1,"state":[{"name":"data","maxBytes":1024}]}""");
            var storage = Path.Combine(root, "data");
            var decisions = new Queue<bool>([false, true]);
            var interactive = new PromptSandboxGrantConsent(paths, null, (module, lines) =>
            {
                module.Id.Should().Be(Manifest.Id);
                lines.Should().Contain(line => line.Contains(storage, StringComparison.Ordinal));
                return Task.FromResult(decisions.Dequeue());
            });
            void Load(PromptSandboxGrantConsent gate, string snapshot) => gate.EnsureApproved(
                Manifest, Path.Combine(root, "snapshots", snapshot), grants,
                new Dictionary<string, string>(), new Dictionary<string, string> { ["data"] = storage });

            var quiet = new PromptSandboxGrantConsent(paths, null);
            FluentActions.Invoking(() => Load(interactive, "a")).Should().Throw<GuestModuleFailure>()
                .Where(e => e.Code == "sandbox.grant-denied");
            FluentActions.Invoking(() => Load(quiet, "a")).Should().Throw<GuestModuleFailure>()
                .Where(e => e.Code == "sandbox.grant-consent-required");
            Load(interactive, "a");
            Load(quiet, "a");
            FluentActions.Invoking(() => Load(quiet, "b")).Should().Throw<GuestModuleFailure>()
                .Where(e => e.Code == "sandbox.grant-consent-required");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void NonInteractiveHostFailsClosedWithoutApproval()
    {
        var root = Directory.CreateTempSubdirectory("rook-grant-consent-").FullName;
        try
        {
            var paths = ProductPaths.FromProfileRoot(root);
            var grants = Parse("""{"schemaVersion":1,"state":[{"name":"data","maxBytes":1024}]}""");
            var storages = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["data"] = Path.Combine(root, "state"),
            };

            var missing = () => new PromptSandboxGrantConsent(paths, prompt: null)
                .EnsureApproved(
                    Manifest,
                    Path.Combine(root, "snapshots", "abc"),
                    grants,
                    new Dictionary<string, string>(),
                    storages);
            missing.Should().Throw<GuestModuleFailure>()
                .Where(exception => exception.Code == "sandbox.grant-consent-required");

            var headless = () => new PromptSandboxGrantConsent(
                    paths,
                    new RecordingPrompt(interactive: false, answer: true))
                .EnsureApproved(
                    Manifest,
                    Path.Combine(root, "snapshots", "abc"),
                    grants,
                    new Dictionary<string, string>(),
                    storages);
            headless.Should().Throw<GuestModuleFailure>()
                .Where(exception => exception.Code == "sandbox.grant-consent-required");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CorruptApprovalStoreFailsClosed()
    {
        var root = Directory.CreateTempSubdirectory("rook-grant-consent-").FullName;
        try
        {
            var paths = ProductPaths.FromProfileRoot(root);
            var store = Path.Combine(paths.Data, "sandbox", "grant-approvals.json");
            Directory.CreateDirectory(Path.GetDirectoryName(store)!);
            File.WriteAllText(store, "{not-json");
            var grants = Parse("""{"schemaVersion":1,"state":[{"name":"data","maxBytes":1024}]}""");
            var consent = new PromptSandboxGrantConsent(
                paths,
                new RecordingPrompt(interactive: true, answer: true));

            var act = () => consent.EnsureApproved(
                Manifest,
                Path.Combine(root, "snapshots", "abc"),
                grants,
                new Dictionary<string, string>(),
                new Dictionary<string, string>
                {
                    ["data"] = Path.Combine(root, "state"),
                });
            act.Should().Throw<GuestModuleFailure>()
                .Where(exception => exception.Code == "sandbox.grant-store-invalid");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static ModuleSandboxGrants Parse(string json)
    {
        ModuleSandboxGrants.TryParse(json, out var grants, out var error)
            .Should().BeTrue(error);
        return grants!;
    }

    private sealed class RecordingPrompt(bool interactive, bool answer) : IPrompt
    {
        public List<string> Questions { get; } = [];

        public bool IsInteractive => interactive;

        public Task<bool> ConfirmAsync(
            string question,
            bool defaultValue = false,
            CancellationToken ct = default)
        {
            Questions.Add(question);
            return Task.FromResult(answer);
        }

        public Task<string?> AskAsync(
            string label,
            string? defaultValue = null,
            CancellationToken ct = default) =>
            Task.FromResult(defaultValue);

        public Task<string?> AskSecretAsync(
            string label,
            string? defaultValue = null,
            CancellationToken ct = default) =>
            Task.FromResult(defaultValue);

        public Task<int?> SelectAsync(
            string label,
            IReadOnlyList<string> options,
            CancellationToken ct = default) =>
            Task.FromResult<int?>(null);

        public Task ShowAsync(
            string title,
            IReadOnlyList<string> lines,
            CancellationToken ct = default) =>
            Task.CompletedTask;
    }
}
