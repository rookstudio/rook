using System.Text.RegularExpressions;
using ReLib.Meta.Abstractions;

namespace Re.Eco.Minecraft.Instances;

internal static partial class MinecraftInstanceRules
{
    private const int MaxIdentifierLength = 128;

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9._-]{0,62}[a-z0-9])?$", RegexOptions.CultureInvariant)]
    private static partial Regex SlugPattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9._+~-]{0,127}$", RegexOptions.CultureInvariant)]
    private static partial Regex MetadataIdPattern();

    public static string Slug(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (!SlugPattern().IsMatch(value) || value is "." or "..")
            throw new ArgumentException(
                "Instance ids must be lower-case ASCII slugs without path segments.", parameter);
        return value;
    }

    public static string DisplayName(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (value.Length > MaxIdentifierLength || value.Any(char.IsControl))
            throw new ArgumentException("Display names must be at most 128 printable characters.", parameter);
        return value;
    }

    public static string MetadataId(string value, string parameter)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameter);
        if (!MetadataIdPattern().IsMatch(value) || value is "." or "..")
            throw new ArgumentException(
                "Version ids must be bounded ASCII identifiers without path segments.", parameter);
        return value;
    }

    public static MinecraftLoader? Loader(MinecraftLoader? loader, string parameter)
    {
        if (loader is null)
            return null;
        // The knot loaders install and launch through the loader-agnostic Vanilla tier; Forge and
        // NeoForge are not accepted here yet because their ModLauncher-tier launch is unproven.
        if (!string.Equals(loader.Uid, WellKnownUids.Fabric, StringComparison.Ordinal)
            && !string.Equals(loader.Uid, WellKnownUids.Quilt, StringComparison.Ordinal))
            throw new ArgumentException(
                $"Loader '{loader.Uid}' is unsupported; only Fabric and Quilt may be pinned.",
                parameter);
        MetadataId(loader.Version, parameter);
        return loader;
    }

    public static void Java(MinecraftJavaPolicy policy, string parameter)
    {
        ArgumentNullException.ThrowIfNull(policy, parameter);
        if (policy.RequiredMajor is <= 0)
            throw new ArgumentException("A required Java major must be positive.", parameter);
        if (policy.Mode == MinecraftJavaMode.Explicit
            != !string.IsNullOrWhiteSpace(policy.Target))
            throw new ArgumentException(
                "Only an explicit Java policy may carry a non-empty target.", parameter);
    }

    public static void Launch(MinecraftLaunchSettings settings, string parameter)
    {
        ArgumentNullException.ThrowIfNull(settings, parameter);
        if (settings.MinimumMemoryMiB <= 0
            || settings.MaximumMemoryMiB < settings.MinimumMemoryMiB
            || settings.Width <= 0
            || settings.Height <= 0)
            throw new ArgumentException("Launch memory and dimensions must be positive and ordered.", parameter);
    }
}
