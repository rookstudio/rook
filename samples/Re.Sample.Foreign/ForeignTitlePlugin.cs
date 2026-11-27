using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Sample.Foreign;

/// <summary>A deliberately hostile sample ecosystem: a foreign-owned, DRM'd title that cannot promise
/// byte rollback or an honest exit code, so the platform serves it only by stating caveats (ADR 0004).</summary>
public sealed class ForeignTitlePlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("sample.foreign-title");

    /// <summary>This ecosystem's own kind name; opaque to the platform.</summary>
    public const string Kind = "eco:sample.foreign/title";

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        // Reconcilable is deliberately not claimed: an unclaimed verb is degradation, not failure.
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                new[]
                {
                    Aspects.Launchable,
                    Aspects.Snapshotable,
                    Aspects.Presentable,
                    Aspects.Enumerable,
                },
                DisplayName: "Foreign title"));

        builder.Export<ISnapshotable>(_ => new ForeignSnapshots());
        builder.Export<ILaunchable>(_ => new ForeignLaunch());
        builder.Export<IPresentable>(_ => new ForeignSettings());
        builder.Export<IEnumerableSubject>(_ => new ForeignTitles());
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Lists the sample's own subjects through the generic enumerable verb.</summary>
internal sealed class ForeignTitles : IEnumerableSubject
{
    public Task<EnumerationPage> EnumerateAsync(EnumerationRequest request, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var entries = new[]
        {
            new EnumerationEntry("foreign-title", "Foreign title", "sample ecosystem"),
        };
        return Task.FromResult(new EnumerationPage(entries));
    }
}

/// <summary>Snapshots the overlay only and states plainly that the payload is excluded.</summary>
internal sealed class ForeignSnapshots : ISnapshotable
{
    public Task<SnapshotPlan> DescribeAsync(EntityRef subject, CancellationToken ct) =>
        Task.FromResult(new SnapshotPlan(
            Targets: new[] { $"{subject.Id}/overlay/config", $"{subject.Id}/overlay/hud" },
            Promises: new Promises(Custody.Owned, Verification.ByteExact),
            Excluded: new[]
            {
                ($"{subject.Id}/payload",
                    "owned by the store and protected: readable, never captured or rewritten"),
            }));
}

/// <summary>Hands control to the foreign owner and admits what that costs.</summary>
internal sealed class ForeignLaunch : ILaunchable
{
    public Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct) =>
        Task.FromResult(new LaunchDescription(
            Executable: $"store://run/{subject.Id}",
            // A placeholder, never a value: substituted at launch so it appears in no plan, log or manifest.
            Arguments: new[] { "--session", "{session-token}" },
            WorkingArea: subject.Id,
            Areas: new Dictionary<string, string>(),
            Secrets: new Dictionary<string, SecretRef>
            {
                ["{session-token}"] = new($"secret://sample.foreign/{subject.Id}/session"),
            },
            Ownership: ProcessOwnership.Handoff,
            Caveat: "the store owns this process: exit code and play time are approximate"));

    public Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct) =>
        throw new NotSupportedException(
            "the foreign store handoff is descriptive until its owner contributes a starter");
}

/// <summary>Settings as fields; the store-owned id is read-only rather than an edit that would fail.</summary>
internal sealed class ForeignSettings : IPresentable
{
    public Task<IReadOnlyList<SettingField>> DescribeAsync(EntityRef subject, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<SettingField>>(new[]
        {
            new SettingField("storeId", "string", "Store id", subject.Id, null, ReadOnly: true),
            new SettingField("overlayEnabled", "bool", "Enable overlay", "true", null, ReadOnly: false),
            new SettingField(
                "language", "enum", "Language", "en",
                new[] { "en", "ru", "de" }, ReadOnly: false),
        });
}
