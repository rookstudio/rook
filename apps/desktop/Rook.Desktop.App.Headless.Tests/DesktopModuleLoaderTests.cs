using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using FluentAssertions;
using Re.Product.Api;
using Rook.Desktop.App.Composition;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class DesktopModuleLoaderTests
{
    private const string SurfaceId = "sample.queues";
    private const string EntryAssembly = "Sample.Shelf.Desktop.dll";
    private const string DependencyAssembly = "Sample.Controls.dll";
    private const string EntryType = "Sample.Shelf.Queues";

    [Fact]
    public void Loads_fixture_view_and_private_dependency_from_pinned_bytes()
    {
        using var temp = new TempDirectory();
        var module = CreateModule(temp);

        var surface = DesktopModuleLoader.Load(module);

        surface.SurfaceId.Should().Be(SurfaceId);
        surface.GetType().Assembly.GetName().Name.Should().Be("Sample.Shelf.Desktop");
    }

    [Fact]
    public void Rejects_digest_mismatch_before_loading_code()
    {
        using var temp = new TempDirectory();
        var module = CreateModule(temp, editFiles: files =>
            files[DependencyAssembly] = new string('a', 64));

        Action load = () => DesktopModuleLoader.Load(module);

        load.Should().Throw<InvalidDataException>().WithMessage("*pinned SHA-256*");
    }

    [Fact]
    public void Rejects_missing_private_dependency()
    {
        using var temp = new TempDirectory();
        var module = CreateModule(temp, copy: [EntryAssembly], editFiles: files =>
            files.Remove(DependencyAssembly));

        Action load = () => DesktopModuleLoader.Load(module);

        load.Should().Throw<InvalidDataException>().WithMessage("*Sample.Controls*");
    }

    [Fact]
    public void Rejects_host_assembly_copy_in_pinned_files()
    {
        using var temp = new TempDirectory();
        var module = CreateModule(temp, copy: [EntryAssembly, "Rook.Desktop.Sdk.dll"]);

        Action load = () => DesktopModuleLoader.Load(module);

        load.Should().Throw<InvalidDataException>().WithMessage("*host assembly*");
    }

    [Fact]
    public void Rejects_incompatible_entry_assembly()
    {
        using var temp = new TempDirectory();
        var root = temp.File("modules");
        var directory = Directory.CreateDirectory(Path.Combine(root, "broken")).FullName;
        var bytes = "not a managed assembly"u8.ToArray();
        File.WriteAllBytes(Path.Combine(directory, "Broken.dll"), bytes);
        var files = new Dictionary<string, string>
        {
            ["Broken.dll"] = Convert.ToHexStringLower(SHA256.HashData(bytes)),
        };
        var module = Module(temp.File("modules"), directory, files, entry: "Broken.Page", assembly: "Broken.dll");

        Action load = () => DesktopModuleLoader.Load(module);

        load.Should().Throw<InvalidDataException>().WithMessage("*managed assembly*");
    }

    [Fact]
    public void Rejects_incompatible_host_reference_and_backend_reference()
    {
        using var temp = new TempDirectory();
        var root = temp.File("modules");
        var incompatible = Directory.CreateDirectory(Path.Combine(root, "incompatible")).FullName;
        var incompatiblePath = Path.Combine(incompatible, "Tiny.Desktop.dll");
        WriteTinyAssembly(incompatiblePath, "Tiny.Desktop", new Version(99, 0, 0, 0));
        var incompatibleModule = Module(
            root,
            incompatible,
            new Dictionary<string, string>
            {
                ["Tiny.Desktop.dll"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(incompatiblePath))),
            },
            surfaceId: "tiny.page",
            entry: "Tiny.Page",
            assembly: "Tiny.Desktop.dll",
            id: "tiny");
        Action loadIncompatible = () => DesktopModuleLoader.Load(incompatibleModule);
        loadIncompatible.Should().Throw<InvalidDataException>().WithMessage("*incompatible host assembly*");

        var backend = Directory.CreateDirectory(Path.Combine(root, "backend")).FullName;
        var backendPath = Path.Combine(backend, "Tiny.Desktop.dll");
        WriteTinyAssembly(
            backendPath,
            "Tiny.Desktop",
            typeof(IDesktopSurface).Assembly.GetName().Version!,
            "Re.Modules");
        var backendModule = Module(
            root,
            backend,
            new Dictionary<string, string>
            {
                ["Tiny.Desktop.dll"] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(backendPath))),
            },
            surfaceId: "tiny.page",
            entry: "Tiny.Page",
            assembly: "Tiny.Desktop.dll",
            id: "tiny");
        Action loadBackend = () => DesktopModuleLoader.Load(backendModule);
        loadBackend.Should().Throw<InvalidDataException>().WithMessage("*backend or app assembly*");
    }

    [Fact]
    public void Rejects_entry_that_is_not_a_desktop_surface()
    {
        using var temp = new TempDirectory();
        var module = CreateModule(
            temp,
            copy: [DependencyAssembly],
            assembly: DependencyAssembly,
            entry: "Sample.Controls.CountStrip");

        Action load = () => DesktopModuleLoader.Load(module);

        load.Should().Throw<InvalidDataException>().WithMessage("*IDesktopSurface*");
    }

    [Fact]
    public void Rejects_surface_id_mismatch_and_foreign_owner()
    {
        using var temp = new TempDirectory();
        var mismatch = CreateModule(temp, surfaceId: "sample.other");
        Action loadMismatch = () => DesktopModuleLoader.Load(mismatch);
        loadMismatch.Should().Throw<InvalidDataException>().WithMessage("*owns surface*");

        var foreign = CreateModule(temp, surfaceId: "other.queues");
        Action loadForeign = () => DesktopModuleLoader.Load(foreign);
        loadForeign.Should().Throw<InvalidDataException>().WithMessage("*admitted namespace*");
    }

    [Fact]
    public void Rejects_unsafe_file_names_and_directory_outside_root()
    {
        using var temp = new TempDirectory();
        var traversal = CreateModule(temp, editFiles: files =>
            files["../escape.dll"] = new string('0', 64));
        Action loadTraversal = () => DesktopModuleLoader.Load(traversal);
        loadTraversal.Should().Throw<InvalidDataException>().WithMessage("*unsafe file name*");

        var outside = CreateModule(temp, root: temp.File("modules"), directory: temp.File("outside"));
        Action loadOutside = () => DesktopModuleLoader.Load(outside);
        loadOutside.Should().Throw<InvalidDataException>().WithMessage("*outside the admitted module root*");
    }

    private static ModuleInfo CreateModule(
        TempDirectory temp,
        string[]? copy = null,
        Action<Dictionary<string, string>>? editFiles = null,
        string? surfaceId = null,
        string assembly = EntryAssembly,
        string entry = EntryType,
        string id = "sample",
        string? root = null,
        string? directory = null)
    {
        var moduleRoot = root ?? temp.File("modules");
        var moduleDirectory = directory ?? Path.Combine(moduleRoot, id);
        Directory.CreateDirectory(moduleDirectory);
        var files = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var file in copy ?? [EntryAssembly, DependencyAssembly])
        {
            var source = Path.Combine(AppContext.BaseDirectory, file);
            var target = Path.Combine(moduleDirectory, file);
            File.Copy(source, target, overwrite: true);
            files[file] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(target)));
        }
        editFiles?.Invoke(files);
        return Module(moduleRoot, moduleDirectory, files, surfaceId ?? SurfaceId, entry, assembly, id);
    }

    private static void WriteTinyAssembly(
        string path,
        string name,
        Version sdkVersion,
        string? extraReference = null)
    {
        var metadata = new MetadataBuilder();
        metadata.AddModule(
            0,
            metadata.GetOrAddString(Path.GetFileName(path)),
            default,
            default,
            default);
        metadata.AddAssembly(
            metadata.GetOrAddString(name),
            new Version(1, 0, 0, 0),
            default,
            default,
            (AssemblyFlags)0,
            AssemblyHashAlgorithm.None);
        metadata.AddTypeDefinition(
            TypeAttributes.NotPublic,
            default,
            metadata.GetOrAddString("<Module>"),
            default,
            MetadataTokens.FieldDefinitionHandle(1),
            MetadataTokens.MethodDefinitionHandle(1));
        metadata.AddAssemblyReference(
            metadata.GetOrAddString("Rook.Desktop.Sdk"),
            sdkVersion,
            default,
            default,
            (AssemblyFlags)0,
            default);
        if (extraReference is not null)
        {
            metadata.AddAssemblyReference(
                metadata.GetOrAddString(extraReference),
                new Version(1, 0, 0, 0),
                default,
                default,
                (AssemblyFlags)0,
                default);
        }
        var peBuilder = new ManagedPEBuilder(
            PEHeaderBuilder.CreateLibraryHeader(),
            new MetadataRootBuilder(metadata),
            new BlobBuilder(),
            null,
            null,
            null,
            null,
            0,
            default,
            CorFlags.ILOnly,
            null);
        var image = new BlobBuilder();
        peBuilder.Serialize(image);
        File.WriteAllBytes(path, image.ToArray());
    }

    private static ModuleInfo Module(
        string root,
        string directory,
        IReadOnlyDictionary<string, string> files,
        string surfaceId = SurfaceId,
        string entry = EntryType,
        string assembly = EntryAssembly,
        string id = "sample")
    {
        var offer = new DesktopViewOffer(surfaceId, entry, assembly, files, "publisher");
        return new ModuleInfo(
            id,
            "1.0.0",
            "extension",
            "registry",
            "in-process",
            "user",
            root,
            directory,
            "Sample.Entry",
            "Sample.dll",
            true,
            "verified",
            [],
            [],
            [],
            [])
        {
            DesktopView = offer,
        };
    }
}
