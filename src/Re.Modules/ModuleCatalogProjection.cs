using Re.Platform.Local;

namespace Re.Modules;

/// <summary>Projects admitted modules onto the data-only catalog generation. The projection re-reads
/// each admitted module's manifest from the loader's snapshot path; it never loads an assembly or
/// consults live module state. Unreadable manifests and identities that do not match the admitted
/// module are skipped so one damaged snapshot cannot block startup or publication.</summary>
internal static class ModuleCatalogProjection
{
    internal static ModuleDescriptor[] Descriptors(LauncherModuleSet modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var descriptors = new List<ModuleDescriptor>();
        foreach (var loaded in modules.Modules)
        {
            var snapshotPath = loaded.SnapshotPath;
            if (string.IsNullOrWhiteSpace(snapshotPath) || !Directory.Exists(snapshotPath))
                continue;
            if (!ModuleManifestReader.TryRead(snapshotPath, out var manifest, out _))
                continue;
            if (!string.Equals(manifest.Id, loaded.Module.Id, StringComparison.Ordinal))
                continue;
            if (!seen.Add(manifest.Id))
                continue;
            descriptors.Add(ModuleDescriptor.FromManifest(manifest));
        }
        return descriptors
            .OrderBy(descriptor => descriptor.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Publishes the catalog generation derived from the loaded module set when its
    /// descriptor set changed. Publication is an effect outside the command surface, so an
    /// inaccessible store or an unwritable generation is ignored rather than failing startup.</summary>
    internal static ModuleCatalogSnapshot? Publish(ProductPaths paths, LauncherModuleSet modules)
    {
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(modules);
        // A lazy CLI composition knows its dependency closure, not the installed inventory.
        if (modules.IsCommandSubset) return null;
        try
        {
            return ModuleCatalogStore.ForPaths(paths).PublishIfChanged(Descriptors(modules));
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return null;
        }
    }
}
