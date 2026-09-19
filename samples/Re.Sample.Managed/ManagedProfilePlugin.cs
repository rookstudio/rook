using System.Text;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Sample.Managed;

/// <summary>An ecosystem that owns its bytes and so claims <see cref="Aspects.Reconcilable"/> with
/// byte-exact promises — the counterpart to <c>Re.Sample.Foreign</c>.</summary>
public sealed class ManagedProfilePlugin : IPlugin
{
    /// <summary>This ecosystem's identity.</summary>
    public static readonly PluginId Id = new("sample.managed");

    /// <summary>This ecosystem's own name for its kind of subject. Opaque to the platform.</summary>
    public const string Kind = "eco:sample.managed/profile";

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Contribute(
            VocabularyPoints.SubjectKinds,
            new SubjectKindDeclaration(
                Kind,
                new[]
                {
                    Aspects.Reconcilable,
                    Aspects.Launchable,
                    Aspects.Snapshotable,
                    Aspects.Presentable,
                },
                DisplayName: "Managed profile"));

        builder.Export<IReconcilable>(_ => new ManagedPlan());
        builder.Export<IStorageBoundaryProvider>(_ => new ManagedStorageBoundaries());
        builder.Export<ISnapshotable>(_ => new ManagedSnapshots());
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Desired content as steps; the platform is the only thing that touches a disk.</summary>
internal sealed class ManagedPlan : IReconcilable
{
    /// <summary>Desired content; a real ecosystem computes this from a manifest.</summary>
    private static readonly (string Name, string Body, bool Irreversible)[] Desired =
    {
        ("content/alpha.bin", "alpha payload", false),
        ("content/beta.bin", "beta payload", false),
        ("content/gamma.bin", "gamma payload", false),
        // Irreversible, so the platform cuts a consent-gated stage boundary; the conformance suite
        // injects crashes to catch an ecosystem lying about this.
        ("shared/config.cfg", "shared configuration", true),
    };

    public Task<IReadOnlyList<PlannedStep>> PlanAsync(EntityRef subject, CancellationToken ct)
    {
        var steps = new List<PlannedStep>();

        foreach (var (name, body, irreversible) in Desired)
        {
            var target = $"{subject.Id}/{name}";
            var bytes = Encoding.UTF8.GetBytes(body);

            steps.Add(new PlannedStep(
                new StepEnvelope(
                    new StepId($"{subject.Id}:{name}"),
                    new[] { new Effect("fs", target, Write: true) },
                    irreversible ? Reversibility.Irreversible : Reversibility.Compensable,
                    Interruptible: true,
                    new Payload("sample.managed/write@1", bytes)),
                new Dictionary<string, string> { [target] = Promise.Of(bytes) }));
        }

        return Task.FromResult<IReadOnlyList<PlannedStep>>(steps);
    }

}

internal sealed class ManagedStorageBoundaries : IStorageBoundaryProvider
{
    public Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct) =>
        Task.FromResult(new StorageBoundaryDeclaration(
            [new WritableRootDeclaration("fs", subject.Id, Custody.Owned)],
            []));
}

/// <summary>Owns its bytes, so it can promise a full restore.</summary>
internal sealed class ManagedSnapshots : ISnapshotable
{
    public Task<SnapshotPlan> DescribeAsync(EntityRef subject, CancellationToken ct) =>
        Task.FromResult(new SnapshotPlan(
            new[] { $"{subject.Id}/content", $"{subject.Id}/shared" },
            new Promises(Custody.Owned, Verification.ByteExact),
            Array.Empty<(string, string)>()));
}
