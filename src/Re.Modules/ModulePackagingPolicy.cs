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

    /// <summary>True for an assembly or native asset the host already provides.</summary>
    public static bool IsHostOwned(string name) => Classify(name) == "platform-contract";

    public static bool IsHostNative(string name) =>
        name.StartsWith("libSkiaSharp", StringComparison.Ordinal)
        || name.StartsWith("libe_sqlite3", StringComparison.Ordinal)
        || name.Equals("e_sqlite3.dll", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("SkiaSharp", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("SQLitePCLRaw", StringComparison.OrdinalIgnoreCase);
}
