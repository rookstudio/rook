using Re.Abi;

namespace Re.Eco.Minecraft.Instances;

/// <summary>A neutral, read-only health projection of one durable Minecraft instance descriptor. It
/// exposes only derived facts a product doctor needs, never the internal descriptor, so the platform
/// stays ignorant of this ecosystem's component shape.</summary>
/// <param name="InstanceId">The instance's stable id.</param>
/// <param name="LayoutOutdated">The stored layout version is older than the current one.</param>
/// <param name="InstallIncomplete">An install seal is pending, so a prior install was interrupted.</param>
/// <param name="ContentPending">The desired mod revision differs from the applied one.</param>
/// <param name="ExplicitJavaTargetMissing">An explicit Java target is set but its file is absent.</param>
internal sealed record MinecraftInstanceHealth(
    string InstanceId,
    bool LayoutOutdated,
    bool InstallIncomplete,
    bool ContentPending,
    bool ExplicitJavaTargetMissing);

/// <summary>Reads durable Minecraft instance descriptors and projects each to a neutral health
/// snapshot. Every read is read-only: it lists descriptors and inspects an explicit Java target's
/// presence on disk, and never opens the network, stages content, or writes durable state.</summary>
internal sealed class MinecraftInstanceHealthInspector
{
    private readonly IStore _store;

    /// <summary>Creates an inspector over an active component store.</summary>
    public MinecraftInstanceHealthInspector(IStore store) =>
        _store = store ?? throw new ArgumentNullException(nameof(store));

    /// <summary>Projects every durable instance descriptor to its neutral health snapshot, ordered
    /// by instance id. An absent or empty store yields an empty list rather than a failure.</summary>
    public async Task<IReadOnlyList<MinecraftInstanceHealth>> ReadAsync(
        CancellationToken ct = default)
    {
        var instances = await new MinecraftInstanceRegistry(_store).ListAsync(ct)
            .ConfigureAwait(false);
        return instances.Select(Project).ToArray();
    }

    private static MinecraftInstanceHealth Project(MinecraftInstance instance) => new(
        instance.Id,
        instance.LayoutVersion < MinecraftInstance.CurrentLayoutVersion,
        instance.Install.PendingSeal is not null,
        instance.DesiredModRevision != instance.Install.AppliedModRevision,
        instance.Java.Mode == MinecraftJavaMode.Explicit
            && !string.IsNullOrWhiteSpace(instance.Java.Target)
            && !File.Exists(instance.Java.Target));
}
