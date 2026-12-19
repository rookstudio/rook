namespace Re.Modules;

/// <summary>Summarizes release-authority refusals that live directly below the writable user module
/// root. Old or copied module directories are ignored fail-closed by the loader; reporting one
/// actionable notice instead of one line per directory keeps startup usable after an upgrade.</summary>
internal static class ModuleReleaseRefusalSummary
{
    internal static StringComparer PathComparer =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static StringComparison PathComparison =>
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    internal static IReadOnlyList<ModuleReleaseRefusal> InUserRoot(
        LauncherModuleSet modules,
        string? userRoot) =>
        InUserRoot(modules.ReleaseRefusals, userRoot);

    internal static IReadOnlyList<ModuleReleaseRefusal> InUserRoot(
        IReadOnlyList<ModuleReleaseRefusal> refusals,
        string? userRoot)
    {
        if (refusals.Count == 0 || !TryNormalizeRoot(userRoot, out var root))
            return [];

        var unique = new Dictionary<string, ModuleReleaseRefusal>(PathComparer);
        foreach (var refusal in refusals)
        {
            if (IsDirectChild(root, refusal.Directory) && !unique.ContainsKey(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(refusal.Directory))))
            {
                unique.Add(
                    Path.TrimEndingDirectorySeparator(Path.GetFullPath(refusal.Directory)),
                    refusal);
            }
        }

        return unique.Values.OrderBy(refusal => refusal.Directory, PathComparer).ToArray();
    }

    internal static IReadOnlyList<string> ErrorsWithoutUserRootRefusals(
        LauncherModuleSet modules,
        string? userRoot,
        out int ignoredCount)
    {
        var ignored = InUserRoot(modules, userRoot);
        ignoredCount = ignored.Count;
        if (ignored.Count == 0)
            return modules.Errors.ToArray();

        var refusalErrors = ignored
            .Select(refusal => refusal.Error)
            .ToHashSet(StringComparer.Ordinal);
        var errors = modules.Errors
            .Where(error => !refusalErrors.Contains(error))
            .ToList();
        errors.Add(Warning(ignored.Count));
        return errors;
    }

    internal static string Warning(int count) => count == 1
        ? "1 module folder in the user module root was ignored because it is not part of this "
          + "release image or is incompatible. Run `rl module cleanup` to review it."
        : $"{count} module folders in the user module root were ignored because they are not part "
          + "of this release image or are incompatible. Run `rl module cleanup` to review them.";

    internal static string Reason(ModuleReleaseRefusal refusal) => refusal.Status switch
    {
        ReleaseInventoryStatus.OutsideReleaseRoot => "outside the release image",
        ReleaseInventoryStatus.NotListed => "not listed in this release",
        ReleaseInventoryStatus.Reserved => "reserved by this release",
        ReleaseInventoryStatus.Mismatch => "does not match this release",
        ReleaseInventoryStatus.Invalid => "invalid or incompatible manifest",
        _ => "not admitted by this release",
    };

    internal static bool IsDirectChild(string root, string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory) || !TryNormalizeRoot(root, out var normalizedRoot))
            return false;
        try
        {
            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
            var parent = Path.GetDirectoryName(full);
            return string.Equals(parent, normalizedRoot, PathComparison);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            return false;
        }
    }

    private static bool TryNormalizeRoot(string? root, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(root))
            return false;
        try
        {
            normalized = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or IOException)
        {
            return false;
        }
    }
}
