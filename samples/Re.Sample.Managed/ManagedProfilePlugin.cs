using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Sample.Managed;

/// <summary>An ecosystem that owns everything it manages — the counterpart to
/// <c>Re.Sample.Foreign</c>. Because it owns its bytes it can claim
/// <see cref="Aspects.Reconcilable"/> and promise byte-exact fingerprints, so the platform gives it
/// dry-run, idempotence, resumption and recovery without the ecosystem writing any of them.
///
/// <para>The point of the pair: the platform serves both, and says different things about each.
/// Neither ecosystem knows the other exists.</para></summary>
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
        builder.Export<ISnapshotable>(_ => new ManagedSnapshots());
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Describes the desired content of a profile as steps. Note what is absent: no file API, no
/// path building, no copying. The ecosystem says what should exist; the platform decides how and
/// whether, and is the only thing that touches a disk.</summary>
internal sealed class ManagedPlan : IReconcilable
{
    /// <summary>The content this ecosystem wants present. Real ecosystems compute this from a
    /// manifest; the shape is what matters here.</summary>
    private static readonly (string Name, string Body, bool Irreversible)[] Desired =
    {
        ("content/alpha.bin", "alpha payload", false),
        ("content/beta.bin", "beta payload", false),
        ("content/gamma.bin", "gamma payload", false),
        // Declared irreversible, so the platform cuts a stage boundary here and asks for consent
        // separately. An ecosystem that lied about this would get silent corruption instead of a
        // refusal, which is why the conformance suite injects crashes.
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
                new Dictionary<string, string> { [target] = Digest(bytes) }));
        }

        return Task.FromResult<IReadOnlyList<PlannedStep>>(steps);
    }

    /// <summary>The fingerprint the platform will compare against. The algorithm is the ecosystem's
    /// business; the platform only checks that what it observes equals what was promised.</summary>
    internal static string Digest(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes))[..16];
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
