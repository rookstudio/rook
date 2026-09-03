using Re.Abi;
using Re.Vocab.Core;

namespace Re.Sample.Backup;

/// <summary>A third-party plugin that backs up any subject the platform can snapshot — and that has
/// never heard of a single game.
///
/// <para>Read its code and look for what is missing: no game id, no ecosystem name, no reference to
/// any ecosystem assembly, no <c>switch</c> over kinds. It selects subjects by VERB and gets whatever
/// each ecosystem honestly answers, including a partial answer with reasons. That is the whole
/// cross-game payoff of the platform, and it is mechanical rather than aspirational: this plugin
/// already works for ecosystems that will be published after it.</para>
///
/// <para>It also does not draw anything. It returns a report and a surface renders it (ADR 0004).</para></summary>
public sealed class BackupPlugin : IPlugin
{
    /// <summary>This plugin's identity.</summary>
    public static readonly PluginId Id = new("community.backup");

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        // Bound to a VERB, not to a game: every conforming ecosystem is served, forever.
        builder.Export<BackupService>(services => new BackupService(services));
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>What a backup would cover for one subject, and what it would honestly miss.</summary>
/// <param name="Subject">The subject examined.</param>
/// <param name="Kind">Its ecosystem's own kind name — carried through, never interpreted.</param>
/// <param name="Covered">Targets the backup would capture.</param>
/// <param name="Excluded">Targets it would not, each with the ecosystem's stated reason.</param>
/// <param name="Restorable">Whether the captured bytes can be put back exactly.</param>
/// <param name="Caveat">What cannot be promised, in words a surface shows verbatim.</param>
public sealed record BackupReport(
    EntityRef Subject,
    string Kind,
    IReadOnlyList<string> Covered,
    IReadOnlyList<(string Target, string Reason)> Excluded,
    bool Restorable,
    string? Caveat);

/// <summary>Plans backups for every subject whose kind claims the snapshot verb.</summary>
public sealed class BackupService
{
    private readonly IServiceProvider _services;

    /// <summary>Creates the service over the plugin's own container.</summary>
    /// <param name="services">Container from which aspect implementations are resolved.</param>
    public BackupService(IServiceProvider services) => _services = services;

    /// <summary>Plans a backup for each subject, selecting purely by verb.</summary>
    /// <param name="declaredKinds">Every subject kind the platform knows, with its claimed aspects.</param>
    /// <param name="subjects">Candidate subjects, paired with the kind each belongs to.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>One report per subject that could be backed up. A subject whose kind does not claim the
    /// verb is skipped in silence — not claiming an aspect is degradation, not an error.</returns>
    public async Task<IReadOnlyList<BackupReport>> PlanAsync(
        IReadOnlyList<SubjectKindDeclaration> declaredKinds,
        IReadOnlyList<(EntityRef Subject, string Kind)> subjects,
        CancellationToken ct)
    {
        var snapshotable = declaredKinds
            .Where(k => k.Aspects.Contains(Aspects.Snapshotable))
            .Select(k => k.Kind)
            .ToHashSet(StringComparer.Ordinal);

        var reports = new List<BackupReport>();

        foreach (var (subject, kind) in subjects)
        {
            if (!snapshotable.Contains(kind))
                continue;

            if (_services.GetService(typeof(ISnapshotable)) is not ISnapshotable provider)
                continue;

            var plan = await provider.DescribeAsync(subject, ct);

            reports.Add(new BackupReport(
                subject,
                kind,
                plan.Targets,
                plan.Excluded,
                plan.Promises.ByteRollback,
                plan.Promises.Caveat));
        }

        return reports;
    }
}
