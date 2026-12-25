using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using System.Security.Cryptography;
using Re.Product.Api;

namespace Rook.Desktop.App.Composition;

/// <summary>Loads only the reviewed bytes, not files resolved by probing the module directory.
/// An assembly load context separates type identities; it is not a sandbox.</summary>
internal static class DesktopModuleLoader
{
    internal static IDesktopSurface Load(ModuleInfo module)
    {
        if (!module.Signed || module.DesktopView is not { } offer || string.IsNullOrWhiteSpace(offer.Signer))
            throw new InvalidDataException("This module has no signed desktop view.");
        if (string.IsNullOrWhiteSpace(module.Id) || !offer.SurfaceId.StartsWith(module.Id + ".", StringComparison.Ordinal))
            throw new InvalidDataException($"Surface '{offer.SurfaceId}' is outside the admitted namespace of '{module.Id}'.");
        if (offer.Files.Count is < 1 or > 65 || !offer.Files.ContainsKey(offer.Assembly))
            throw new InvalidDataException("The approved file list must include the entry and up to 64 private assemblies.");

        var directory = PackageDirectory(module);
        var files = new Dictionary<string, ManagedFile>(StringComparer.OrdinalIgnoreCase);
        ManagedFile? entry = null;
        foreach (var (name, digest) in offer.Files)
        {
            var file = ReadFile(directory, name, digest);
            if (!files.TryAdd(file.Name, file))
                throw new InvalidDataException($"Duplicate assembly identity '{file.Name}'.");
            if (name == offer.Assembly) entry = file;
        }
        if (entry is null) throw new InvalidDataException("No exact match for the approved entry file.");
        foreach (var file in files.Values) ValidateReferences(file, files);

        // Load all pinned assemblies before invoking module code. The context's normal assembly
        // cache then owns them; it need not retain the package's byte buffers or any file paths.
        var context = new ViewContext(module.Id);
        Assembly? assembly = null;
        foreach (var file in files.Values)
        {
            using var stream = new MemoryStream(file.Bytes, writable: false);
            var loaded = context.LoadFromStream(stream);
            if (ReferenceEquals(file, entry)) assembly = loaded;
        }
        var type = assembly!.GetType(offer.Entry, throwOnError: false, ignoreCase: false);
        if (type is not { IsClass: true, IsVisible: true, IsAbstract: false, ContainsGenericParameters: false }
            || type.Assembly != assembly || !typeof(IDesktopSurface).IsAssignableFrom(type)
            || type.GetConstructor(Type.EmptyTypes) is not { } constructor)
            throw new InvalidDataException($"'{offer.Entry}' must be a public, constructible {nameof(IDesktopSurface)}.");
        var view = (IDesktopSurface)constructor.Invoke(null);
        if (view.SurfaceId != offer.SurfaceId)
            throw new InvalidDataException($"'{offer.Entry}' owns surface '{view.SurfaceId}', not '{offer.SurfaceId}'.");
        return view;
    }

    private static string PackageDirectory(ModuleInfo module)
    {
        if (!Path.IsPathFullyQualified(module.Root) || !Path.IsPathFullyQualified(module.Directory))
            throw new InvalidDataException("The admitted module root and directory must be absolute.");
        var root = Path.GetFullPath(module.Root);
        var relative = Path.GetRelativePath(root, module.Directory);
        if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidDataException("Module directory is outside the admitted module root.");
        var current = root;
        foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, segment);
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Module directory traverses a link.");
        }
        return current;
    }

    private sealed record ManagedFile(string Name, Version Version, byte[] Bytes, List<(string Name, Version Version)> References);

    private static ManagedFile ReadFile(string directory, string name, string digest)
    {
        if (name.Length is <= 4 or > 255 || !name.EndsWith(".dll", StringComparison.Ordinal)
            || name[0] == '.' || name.Contains("..", StringComparison.Ordinal)
            || name.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-' or '.')))
            throw new InvalidDataException($"Desktop view has an unsafe file name '{name}'.");
        var path = Path.Combine(directory, name);
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidDataException($"Desktop view file '{name}' must be a regular file.");
        var bytes = File.ReadAllBytes(path);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
            throw new InvalidDataException($"'{name}' does not match its pinned SHA-256 digest.");
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata || pe.PEHeaders.CorHeader is not { } header || !header.Flags.HasFlag(CorFlags.ILOnly))
                throw new BadImageFormatException();
            var metadata = pe.GetMetadataReader();
            var definition = metadata.GetAssemblyDefinition();
            var identity = metadata.GetString(definition.Name);
            if (IsReserved(identity) || IsReserved(Path.GetFileNameWithoutExtension(name)))
                throw new InvalidDataException($"The package must not carry host assembly '{name}'.");
            if (!string.Equals(identity + ".dll", name, StringComparison.Ordinal))
                throw new InvalidDataException($"'{name}' does not match its assembly identity '{identity}'.");
            var references = new List<(string, Version)>(metadata.AssemblyReferences.Count);
            foreach (var handle in metadata.AssemblyReferences)
            {
                var reference = metadata.GetAssemblyReference(handle);
                references.Add((metadata.GetString(reference.Name), reference.Version));
            }
            return new ManagedFile(identity, definition.Version, bytes, references);
        }
        catch (BadImageFormatException error)
        {
            throw new InvalidDataException($"'{name}' is not a managed assembly.", error);
        }
    }

    private static void ValidateReferences(ManagedFile file, IReadOnlyDictionary<string, ManagedFile> files)
    {
        foreach (var (name, version) in file.References)
        {
            if (IsFramework(name)) continue;
            if (IsShared(name))
            {
                var host = AssemblyLoadContext.Default.LoadFromAssemblyName(new AssemblyName(name)).GetName().Version;
                if (host != version)
                    throw new InvalidDataException($"'{file.Name}' references incompatible host assembly '{name}' {version}; installed: {host}.");
                continue;
            }
            if (IsReserved(name))
                throw new InvalidDataException($"'{file.Name}' references backend or app assembly '{name}'.");
            if (!files.TryGetValue(name, out var dependency) || dependency.Version != version)
                throw new InvalidDataException($"'{file.Name}' requires an approved copy of '{name}' {version}.");
        }
    }

    private static bool IsFramework(string name) =>
        name is "System" or "mscorlib" or "netstandard" or "Microsoft.CSharp"
        || name.StartsWith("System.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.Win32.", StringComparison.Ordinal);

    private static bool IsShared(string name) =>
        name is "Rook.Desktop.Sdk" or "Rook.Desktop.Core" or "Re.Product" or "Re.Module.Contracts" or "Re.Vocab.Core" or "Respect.Avalonia.UI"
            or "Avalonia" or "SkiaSharp" or "HarfBuzzSharp"
        || name.StartsWith("Avalonia.", StringComparison.Ordinal)
        || name.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal);

    private static bool IsReserved(string name) => IsFramework(name) || IsShared(name)
        || name.StartsWith("Rook.Desktop.", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Respect.", StringComparison.OrdinalIgnoreCase)
        || name.StartsWith("Re.", StringComparison.OrdinalIgnoreCase)
            && !(name.StartsWith("Re.Module.", StringComparison.Ordinal) && name.EndsWith(".Desktop", StringComparison.Ordinal));

    private sealed class ViewContext(string moduleId) : AssemblyLoadContext($"rook.desktop.{moduleId}")
    {
        // Private assemblies are already in this context. Do not fall through to application
        // probing when an undeclared dependency happens to exist in the launcher directory.
        protected override Assembly? Load(AssemblyName assemblyName) =>
            assemblyName.Name is { } name && (IsFramework(name) || IsShared(name))
                ? Default.LoadFromAssemblyName(assemblyName)
                : throw new FileLoadException($"Desktop dependency '{assemblyName}' was not approved.");
    }
}
