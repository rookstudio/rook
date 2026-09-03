using Re.Abi;
using Re.Vocab.Core;

namespace Re.Sample.Foreign;

/// <summary>The deliberately INCONVENIENT first ecosystem: a title installed and owned by someone
/// else, behind DRM, where the payload may not be mutated and launching means handing control to a
/// foreign owner.
///
/// <para>It is first on purpose. A convenient game — our own install, our own layout, byte-exact
/// everything — would confirm the design and teach nothing. This one attacks it: it cannot promise
/// byte rollback, cannot include the payload in a snapshot, and cannot report an exit code honestly.
/// If the platform can serve it without lying, the model holds; where it cannot, the model has to say
/// so out loud, which is what <see cref="Promises.Caveat"/> and <see cref="LaunchDescription.Caveat"/>
/// exist for.</para>
///
/// <para>Note what is absent: no reference to any surface assembly, no renderer, no console. Settings
/// are described as data and a surface draws them (ADR 0004).</para></summary>
public sealed class ForeignTitlePlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("sample.foreign-title");

    /// <summary>This ecosystem's own name for its kind of subject. Opaque to the platform: nothing
    /// outside this assembly knows or needs to know what it means.</summary>
    public const string Kind = "eco:sample.foreign/title";

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        // Four verbs claimed, one deliberately NOT: this title is not reconcilable, because its
        // payload belongs to someone else and there is no desired state the platform may converge.
        // Not claiming a verb is degradation, not failure — the subject is still listed, still
        // launchable, still snapshotable within honest limits.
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
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Captures what this ecosystem actually owns — its overlay — and states plainly that the
/// payload is not included. An honest partial answer beats both a refusal and a false complete one.</summary>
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
    public Task<LaunchDescription> DescribeAsync(EntityRef subject, CancellationToken ct) =>
        Task.FromResult(new LaunchDescription(
            Executable: $"store://run/{subject.Id}",
            // The token is a PLACEHOLDER, never a value: it is substituted at launch, so it appears in
            // no dry-run, no plan, no log and no exported manifest.
            Arguments: new[] { "--session", "{session-token}" },
            Secrets: new Dictionary<string, SecretRef>
            {
                ["{session-token}"] = new($"secret://sample.foreign/{subject.Id}/session"),
            },
            Ownership: ProcessOwnership.Handoff,
            Caveat: "the store owns this process: exit code and play time are approximate"));
}

/// <summary>Describes settings as fields. The identity field is read-only because it belongs to the
/// store, and saying so is more useful than offering an edit that would fail.</summary>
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
