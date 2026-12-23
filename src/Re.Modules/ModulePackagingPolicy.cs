using System;
using System.Collections.Generic;

namespace Re.Modules;

/// <summary>The packaging classifier. It is deliberately separate from
/// <see cref="ModuleAssemblySharing"/>: loader type identity and package provenance are different
/// questions. A module package may carry a module-owned library, but it must not carry a
/// platform contract, a host dependency family or a host native asset.</summary>
internal static class ModulePackagingPolicy
{
    private static readonly HashSet<string> PlatformContracts = new(StringComparer.Ordinal)
    {
        "Avalonia",
        "Re.Abi",
        "Re.Accounts",
        "Re.Application",
        "Re.Cli",
        "Re.Cli.UiKit",
        "Re.Host",
        "Re.Kernel",
        "Re.Kernel.Contracts",
        "Re.Modules",
        "Re.Module.Contracts",
        "Re.Module.Sdk",
        "Re.Platform.Local",
        "Re.Product",
        "Re.Vocab.Core",
    };

    private static readonly string[] PlatformPrefixes =
    [
        "Avalonia.",
        "Rook.Desktop.",
        "Re.Contracts.",
        "Respect.",
        "Spectre.",
        "Microsoft.Extensions.",
        "Microsoft.Data.Sqlite",
        "SQLitePCLRaw.",
    ];

    private static readonly HashSet<string> SharedGameLibraries = new(StringComparer.Ordinal)
    {
        "Re.GameKit",
        "Re.Steam",
    };

    private static readonly HashSet<string> HostProvidedAssemblies = new(StringComparer.Ordinal)
    {
        "BouncyCastle.Cryptography",
        "SharpCompress",
        "System.IO.Hashing",
        "Re.GameKit",
        "Re.Sharing",
    };

    private static readonly string[] HostNativePrefixes =
    [
        "libSkiaSharp",
        "SkiaSharp",
        "libe_sqlite3",
        "e_sqlite3",
        "libAvaloniaNative",
        "av_libglesv2",
        "libHarfBuzzSharp",
        "HarfBuzzSharp",
        "SQLitePCLRaw",
    ];

    /// <summary>The same token the official provenance script writes.</summary>
    public static string Classify(string name)
    {
        if (PlatformContracts.Contains(name)
            || PlatformPrefixes.Any(prefix => name.StartsWith(prefix, StringComparison.Ordinal))
            || name.Equals("SkiaSharp", StringComparison.Ordinal))
        {
            return "platform-contract";
        }

        if (SharedGameLibraries.Contains(name)
            || name.StartsWith("Re.GameFamilies.", StringComparison.Ordinal))
        {
            return "shared-game-library";
        }

        if (name.StartsWith("Re.Module.", StringComparison.Ordinal))
            return "module";

        if (name.StartsWith("Re.Eco.", StringComparison.Ordinal)
            || name.StartsWith("ReLib", StringComparison.Ordinal))
        {
            return "game-library";
        }

        return "dependency";
    }

    /// <summary>True for an assembly the host or guest worker already provides.</summary>
    public static bool IsHostOwned(string name) => Classify(name) == "platform-contract";

    /// <summary>True for a platform contract, a host dependency family or a shared implementation
    /// assembly that the host publish or guest worker already ships.</summary>
    public static bool IsHostProvided(string name) =>
        IsHostOwned(name) || HostProvidedAssemblies.Contains(name);

    /// <summary>True for a native or host-provided implementation asset the host already ships.
    /// The caller decides whether the file sits at the package root or under a runtime alias;
    /// matching is by name so those assets are found recursively.</summary>
    public static bool IsHostNative(string name) =>
        HostNativePrefixes.Any(prefix =>
            name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
}
