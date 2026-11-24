using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Horizon;

/// <summary>Describes the files a Horizon instance owns and the user-owned subtrees an operation
/// must never overwrite. Horizon's own launcher writes these files; the platform only needs the
/// declaration to grant a launch and to show containment.</summary>
internal sealed class HorizonStorage(IHorizonLauncher launcher) : IStorageBoundaryProvider
{
    public async Task<StorageBoundaryDeclaration> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HorizonPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Horizon instance.", nameof(subject));

        var instance = await HorizonLauncherClient.ResolveAsync(launcher, subject.Id, ct)
            .ConfigureAwait(false);
        var root = instance.Home;
        if (string.IsNullOrWhiteSpace(root))
            throw new HorizonLauncherException(
                $"Horizon instance '{instance.Id}' has no game folder in the launcher's answer.");

        return new StorageBoundaryDeclaration(
            [new WritableRootDeclaration("fs", root, Custody.Owned)],
            [
                Protected(root, "saves", "horizon-user-saves"),
                Protected(root, "screenshots", "horizon-user-screenshots"),
                Protected(root, "resourcepacks", "horizon-user-resourcepacks"),
                Protected(root, "shaderpacks", "horizon-user-shaderpacks"),
                Protected(root, "options.txt", "horizon-user-options"),
                Protected(root, "horizon-mods", "horizon-user-mods"),
                Protected(root, "horizon-native-mods", "horizon-user-native-mods"),
            ]);
    }

    private static SealedSubtreeDeclaration Protected(
        string root,
        string subtree,
        string reason) =>
        new("fs", Path.Combine(root, subtree), reason, Custody.Borrowed);
}
