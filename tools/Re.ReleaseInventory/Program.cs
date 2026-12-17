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
                        + $"({inventory.ReleaseId}/{inventory.Rid}, schema {inventory.SchemaVersion}, "
                        + $"policy {inventory.PolicyVersion}) digest {inventory.Digest} to {output}");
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
                if (!ModuleReleaseAuthority.TryLoad(
                        inventoryPath,
                        modulesRoot,
                        out var authority,
                        out var loadError)
                    || authority is null)
                {
                    Console.Error.WriteLine($"release-inventory: {loadError}");
                    return 1;
                }

                var inventory = authority.Inventory;
                var listed = inventory.Entries
                    .Select(entry => entry.Id)
                    .ToHashSet(StringComparer.Ordinal);
                var found = new HashSet<string>(StringComparer.Ordinal);
                var failed = false;
                foreach (var directory in Directory
                             .EnumerateDirectories(modulesRoot)
                             .OrderBy(path => path, StringComparer.Ordinal))
                {
                    if (!File.Exists(Path.Combine(directory, "module.json")))
                        continue;
                    var match = authority.CheckDirectory(directory);
                    if (!match.IsReleaseMember)
                    {
                        var subject = match.Entry?.Id ?? Path.GetFileName(directory);
                        Console.Error.WriteLine(
                            $"release-inventory: module '{subject}' is not an exact "
                            + $"{inventory.ReleaseId}/{inventory.Rid} release member: "
                            + $"status {match.Status}, reason {match.Reason}"
                            + (match.Error is null ? string.Empty : " — " + match.Error));
                        failed = true;
                        continue;
                    }
                    found.Add(match.Entry!.Id);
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
                        + $"{inventory.ReleaseId}/{inventory.Rid} schema "
                        + $"{inventory.SchemaVersion} policy {inventory.PolicyVersion} "
                        + $"digest {inventory.Digest}");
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
