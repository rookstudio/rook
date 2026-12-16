using Re.Modules;

namespace Re.ReleaseInventory;

internal static class Program
{
    public static int Main(string[] args)
    {
        switch (args)
        {
            case ["build", var modulesRoot, var releaseId, var rid, var output]:
            {
                try
                {
                    var inventory = ModuleReleaseInventory.Generate(
                        modulesRoot,
                        releaseId,
                        rid);
                    inventory.Write(output);
                    Console.WriteLine(
                        $"release-inventory: wrote {inventory.Entries.Count} modules "
                        + $"({inventory.ReleaseId}/{inventory.Rid}) digest {inventory.Digest} to {output}");
                    return 0;
                }
                catch (Exception exception) when (exception is IOException
                    or UnauthorizedAccessException
                    or InvalidDataException
                    or ArgumentException)
                {
                    Console.Error.WriteLine($"release-inventory: {exception.Message}");
                    return 1;
                }
            }
            case ["verify", var inventoryPath, var modulesRoot]:
            {
                if (!ModuleReleaseInventory.TryRead(inventoryPath, out var inventory, out var error))
                {
                    Console.Error.WriteLine($"release-inventory: {error}");
                    return 1;
                }

                if (!Directory.Exists(modulesRoot))
                {
                    Console.Error.WriteLine($"release-inventory: module root '{modulesRoot}' does not exist.");
                    return 1;
                }

                var listed = inventory.Entries.Select(entry => entry.Id).ToHashSet(StringComparer.Ordinal);
                var found = new HashSet<string>(StringComparer.Ordinal);
                var failed = false;
                foreach (var directory in Directory
                             .EnumerateDirectories(modulesRoot)
                             .OrderBy(path => path, StringComparer.Ordinal))
                {
                    if (!File.Exists(Path.Combine(directory, "module.json")))
                        continue;
                    if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
                    {
                        Console.Error.WriteLine($"release-inventory: {manifestError}");
                        failed = true;
                        continue;
                    }
                    found.Add(manifest.Id);
                    var match = inventory.CheckDirectory(directory);
                    if (!match.IsReleaseMember)
                    {
                        Console.Error.WriteLine(
                            $"release-inventory: module '{manifest.Id}' is not an exact "
                            + $"{inventory.ReleaseId}/{inventory.Rid} release member: "
                            + (match.Error ?? match.Status.ToString()));
                        failed = true;
                    }
                }

                foreach (var missing in listed.Except(found, StringComparer.Ordinal))
                {
                    Console.Error.WriteLine(
                        $"release-inventory: listed module '{missing}' is missing from {modulesRoot}.");
                    failed = true;
                }

                if (!failed)
                {
                    Console.WriteLine(
                        $"release-inventory: verified {found.Count} modules against "
                        + $"{inventory.ReleaseId}/{inventory.Rid} digest {inventory.Digest}");
                }
                return failed ? 1 : 0;
            }
            default:
                Console.Error.WriteLine(
                    "usage: Re.ReleaseInventory build <modules-root> <release-id> <rid> <output>\n"
                    + "       Re.ReleaseInventory verify <inventory.json> <modules-root>");
                return 2;
        }
    }
}
