using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace Re.Modules.Tests;

/// <summary>Builds a tiny managed assembly whose only interesting fact is its
/// <c>Re.Module.Contracts</c> reference, so ABI admission can be tested without compiling against
/// an older package.</summary>
internal static class TinyAssembly
{
    public static void Write(string path, Version? contractVersion, string name = "TinyModule")
    {
        var metadata = CreateMetadata(path, name);
        if (contractVersion is not null)
        {
            metadata.AddAssemblyReference(
                metadata.GetOrAddString("Re.Module.Contracts"),
                contractVersion,
                default,
                default,
                (AssemblyFlags)0,
                default);
        }
        Serialize(path, metadata);
    }

    private static MetadataBuilder CreateMetadata(string path, string name)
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
        return metadata;
    }

    private static void Serialize(string path, MetadataBuilder metadata)
    {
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

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllBytes(path, image.ToArray());
    }
}
