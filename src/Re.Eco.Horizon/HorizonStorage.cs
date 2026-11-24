using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Horizon;

/// <summary>Describes the files a Sunrise instance owns and the user-owned subtrees an operation
/// must never overwrite. The game writes these files directly; the platform only needs the
/// declaration to grant a launch and to show containment.</summary>
internal sealed class HorizonStorage(IHorizonLauncher launcher) : IStorageBoundaryProvider
{
    public async Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HorizonPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Horizon instance.", nameof(subject));

        var instance = await HorizonResolver.ResolveAsync(launcher, subject.Id, ct)
            .ConfigureAwait(false);
        var root = instance.Home;
        if (string.IsNullOrWhiteSpace(root))
            throw new HorizonLauncherException(
                $"Horizon instance '{instance.Id}' has no game folder in the launcher's answer.");

        return new StorageBoundaryDeclaration(
            [new WritableRootDeclaration("fs", root, Custody.Owned)],
            [
                Protected(root, "saves", "sunrise-user-saves"),
                Protected(root, "screenshots", "sunrise-user-screenshots"),
                Protected(root, "resourcepacks", "sunrise-user-resourcepacks"),
                Protected(root, "shaderpacks", "sunrise-user-shaderpacks"),
                Protected(root, "options.txt", "sunrise-user-options"),
                Protected(root, "sunrise-mods", "sunrise-user-mods"),
                Protected(root, "sunrise-native-mods", "sunrise-user-native-mods"),
            ]);
    }

    private static SealedSubtreeDeclaration Protected(
        string root,
        string subtree,
        string reason) =>
        new("fs", Path.Combine(root, subtree), reason, Custody.Borrowed);
}
