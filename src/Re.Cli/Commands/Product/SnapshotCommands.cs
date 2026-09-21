using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Captures an instance's user-owned storage into a restorable snapshot.</summary>
[Command("re.product/snapshot.create", Summary = "Snapshot an instance's saves and config")]
public sealed class SnapshotCreateCommand(ISnapshotOperations service)
    : ProductCommand<ISnapshotOperations, SnapshotCreateInput>(service, "snapshot.create");

/// <summary>Input for creating a snapshot.</summary>
public sealed record SnapshotCreateInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string? Instance = null,
    [property: Option("--label")] string? Label = null);

/// <summary>Lists an instance's snapshots, newest first.</summary>
[Command("re.product/snapshot.list", Summary = "List an instance's snapshots")]
public sealed class SnapshotListCommand(ISnapshotOperations service)
    : ProductCommand<ISnapshotOperations, SnapshotListInput>(service, "snapshot.list");

/// <summary>Input for listing snapshots.</summary>
public sealed record SnapshotListInput(
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string? Instance = null);

/// <summary>Restores an instance's user-owned storage from a snapshot.</summary>
[Command("re.product/snapshot.restore", Summary = "Restore an instance from a snapshot")]
public sealed class SnapshotRestoreCommand(ISnapshotOperations service)
    : ProductCommand<ISnapshotOperations, SnapshotRestoreInput>(service, "snapshot.restore");

/// <summary>Input for restoring a snapshot. The snapshot id is the short id a listing shows;
/// restore writes over existing files and is gated by <c>--yes</c>.</summary>
public sealed record SnapshotRestoreInput(
    [property: Argument("snapshot")] string Snapshot,
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string? Instance = null,
    [property: Flag("--yes")] bool Confirmed = false);

/// <summary>Deletes one snapshot's manifest.</summary>
[Command("re.product/snapshot.delete", Summary = "Delete a snapshot")]
public sealed class SnapshotDeleteCommand(ISnapshotOperations service)
    : ProductCommand<ISnapshotOperations, SnapshotDeleteInput>(service, "snapshot.delete");

/// <summary>Input for deleting a snapshot. Deleting a snapshot forgets a restore point, so it is
/// gated by <c>--yes</c>; the captured bytes remain in the content store until 'rl store collect'
/// reclaims those no snapshot or instance still names.</summary>
public sealed record SnapshotDeleteInput(
    [property: Argument("snapshot")] string Snapshot,
    [property: Argument("instance"), Completer(typeof(InstanceCompleter))] string? Instance = null,
    [property: Flag("--yes")] bool Confirmed = false);

/// <summary>Adds snapshot commands to a plugin.</summary>
public static class SnapshotCommandRegistration
{
    /// <summary>Registers the snapshot command group.</summary>
    public static void AddSnapshotCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<SnapshotCreateCommand, SnapshotCreateInput, ProductCommandResult>();
        builder.AddCommand<SnapshotListCommand, SnapshotListInput, ProductCommandResult>();
        builder.AddCommand<SnapshotRestoreCommand, SnapshotRestoreInput, ProductCommandResult>();
        builder.AddCommand<SnapshotDeleteCommand, SnapshotDeleteInput, ProductCommandResult>();
    }
}
