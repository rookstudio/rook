using System.Reflection;
using System.Runtime.Loader;

namespace Re.Sandbox.Guest;

/// <summary>Collectible load context for one module assembly and its private dependencies.
/// Framework and shared platform assemblies defer to the default context so contract types keep
/// one identity; the module's own assembly and private dependencies load here and unload with the
/// runtime.</summary>
internal sealed class GuestModuleLoadContext : AssemblyLoadContext
{
    private static readonly HashSet<string> SharedAssemblies = new(StringComparer.Ordinal)
    {
        "Re.Abi",
        "Re.Accounts",
        "Re.Application",
        "Re.Cli",
        "Re.Cli.UiKit",
        "Re.Contracts.Commands",
        "Re.Contracts.Games",
        "Re.Host",
        "Re.Kernel",
        "Re.Kernel.Contracts",
        "Re.Module.Contracts",
        "Re.Module.Sdk",
        "Re.Modules",
        "Re.Platform.Local",
        "Re.Product",
        "Re.Sandbox.Guest",
        "Re.Vocab.Core",
        "SkiaSharp",
        "Respect.CommandLine",
        "Respect.CommandLine.Abstractions",
        "Respect.CommandLine.Completion",
        "Respect.CommandLine.Process",
        "Spectre.Console",
        "Spectre.Console.Ansi",
    };

    private readonly AssemblyDependencyResolver _resolver;
    private readonly string _modulePath;
    private readonly string _assemblyPath;

    public GuestModuleLoadContext(string modulePath, string assemblyPath, string moduleId)
        : base($"rook.guest.module.{moduleId}.{Guid.NewGuid():n}", isCollectible: true)
    {
        _modulePath = Path.GetFullPath(modulePath);
        _assemblyPath = Path.GetFullPath(assemblyPath);
        _resolver = new AssemblyDependencyResolver(_assemblyPath);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (string.IsNullOrEmpty(name))
            return null;
        if (SharedAssemblies.Contains(name)
            || name.StartsWith("System.", StringComparison.Ordinal)
            || name.StartsWith("Microsoft.", StringComparison.Ordinal)
            || string.Equals(name, "System", StringComparison.Ordinal)
            || string.Equals(name, "netstandard", StringComparison.Ordinal)
            || string.Equals(name, "mscorlib", StringComparison.Ordinal)
            || name.StartsWith("SQLitePCLRaw.", StringComparison.Ordinal))
        {
            return null;
        }

        if (string.Equals(name, AssemblyNameOf(_assemblyPath), StringComparison.Ordinal))
            return null;

        var resolved = _resolver.ResolveAssemblyToPath(assemblyName);
        if (resolved is not null && IsBelowModulePath(resolved))
            return LoadFromAssemblyPath(resolved);

        // Assemblies packaged beside the module but not named in a deps.json (for example a
        // simple fixture or a copied dependency) resolve within the module directory only.
        var beside = Path.Combine(_modulePath, name + ".dll");
        if (File.Exists(beside))
            return LoadFromAssemblyPath(beside);
        return null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
    {
        var resolved = _resolver.ResolveUnmanagedDllToPath(unmanagedDllName);
        if (resolved is not null && IsBelowModulePath(resolved))
            return LoadUnmanagedDllFromPath(resolved);
        return IntPtr.Zero;
    }

    private bool IsBelowModulePath(string path)
    {
        var full = Path.GetFullPath(path);
        return full.StartsWith(_modulePath + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || string.Equals(full, _modulePath, StringComparison.Ordinal);
    }

    private static string? AssemblyNameOf(string assemblyPath)
    {
        try
        {
            return AssemblyName.GetAssemblyName(assemblyPath).Name;
        }
        catch (Exception exception) when (exception is IOException or BadImageFormatException)
        {
            return null;
        }
    }
}
