using Re.Abi;
using Re.Vocab.Core;

namespace Re.Sample.Backup;

/// <summary>A third-party plugin that selects subjects by verb and returns a report a surface renders (ADR 0004).</summary>
public sealed class BackupPlugin : IPlugin
{
    /// <summary>This plugin's identity.</summary>
    public static readonly PluginId Id = new("community.backup");

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        // Bound to a VERB, not a game: works for every conforming ecosystem.
        builder.Export<BackupService>(services => new BackupService(services));
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>What a backup would cover for one subject, and what it would honestly miss; the kind
/// name is carried through uninterpreted and the caveat is shown verbatim by a surface.</summary>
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
    /// <returns>One report per back-up-able subject; an unclaimed verb is skipped in silence, not an error.</returns>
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
