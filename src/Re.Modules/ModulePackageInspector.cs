using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Re.GameKit;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>The bounded, data-only inspection result for one candidate module directory. No
/// assembly from the candidate is loaded into the host; metadata is read with PEReader and module
/// declarations come from the manifest.</summary>
internal sealed record ModulePackageInspection(
    bool Valid,
    string? Error,
    ModulePackageVerification Verification,
    ModuleDescriptor? Descriptor,
    string DescriptorDigest,
    ModuleFileTree? Tree,
    ModuleAbiCheck? EntryAbi,
    IReadOnlyList<(string Path, string Error)> DependencyErrors)
{
    /// <summary>The SHA-256 of the canonical v6 descriptor built from the manifest declarations
    /// and the sealed file tree. It binds every package file size and digest without loading the
    /// assembly. Empty when the package could not be inspected.</summary>
    internal string CanonicalDescriptorDigest { get; init; } = string.Empty;

    /// <summary>The manifest's normalized dependency declarations (required and optional) as
    /// declared, before release-inventory closure expansion.</summary>
    internal IReadOnlyList<ModuleRequirement> Dependencies { get; init; } = [];

    /// <summary>The validated noun-scoped sandbox declaration, or null when the module carries no
    /// <c>sandbox.grants.json</c> file.</summary>
    internal ModuleSandboxGrants? SandboxGrants { get; init; }

    /// <summary>The validated optional package components declared in <c>components.json</c>.
    /// Empty when the package carries no components or the declaration failed validation.</summary>
    internal IReadOnlyList<ModulePackageComponent> Components { get; init; } = [];
}

/// <summary>Admission inspection for a candidate module package. It combines the existing
/// trust-only verifier with PE metadata checks (contract reference, assembly contract stamp,
/// constructible entry type and dependencies) and a sealed file-tree digest. It is the common
/// seam used by install, update, rollback, verify and release inventory generation.</summary>
internal static class ModulePackageInspector
{
    internal const string LauncherModuleType = "Re.Module.Sdk.ILauncherModule";
    internal const string LauncherModuleContractAttribute = "Re.Module.Sdk.LauncherModuleContractAttribute";

    internal static ModulePackageInspection InspectDirectory(
        string directory,
        ModuleTrustPolicy? trustPolicy = null,
        IReadOnlySet<string>? availableModuleIds = null,
        DateTimeOffset? now = null,
        ModuleRevocationList? revocations = null,
        bool verifyTrust = true)
    {
        var policy = trustPolicy ?? ModuleTrustPolicy.Permissive;
        ModulePackageVerification? verification = null;
        var errors = new List<string>();
        if (verifyTrust)
        {
            verification = ModuleTrustAudit.VerifyPackage(
                directory,
                policy,
                availableModuleIds,
                now,
                revocations);
            if (!verification.Valid && verification.Error is not null)
                errors.Add(verification.Error);
        }

        if (!ModuleManifestReader.TryRead(directory, out var manifest, out var manifestError))
        {
            errors.Add(manifestError);
            return Failure(
                verification ?? Placeholder(null),
                errors,
                null,
                string.Empty,
                null,
                null,
                []);
        }

        if (!ModuleSandboxGrantsReader.TryRead(directory, out var sandboxGrants, out var grantsError))
        {
            errors.Add($"Module '{manifest.Id}' sandbox grants invalid: {grantsError}");
            sandboxGrants = null;
        }

        IReadOnlyList<ModulePackageComponent> components = [];
        if (!ModulePackageComponents.ValidateDirectory(
                directory,
                manifest,
                out components,
                out var componentError))
        {
            errors.Add(
                $"Module '{manifest.Id}' package components invalid: {componentError}");
            components = [];
        }

        verification ??= StructuralVerification(
            directory,
            manifest,
            trustPolicy?.Mode.ToString().ToLowerInvariant() ?? "permissive");

        var descriptor = ModuleDescriptor.FromManifest(manifest);
        var descriptorDigest = descriptor.Digest;
        var dependencies = manifest.Requirements();
        ModuleFileTree? tree = null;
        ModuleAbiCheck? entryAbi = null;
        var dependencyErrors = new List<(string Path, string Error)>();
        var assemblyPath = ResolveAssemblyPath(directory, manifest.Assembly);
        if (assemblyPath is null)
        {
            errors.Add(
                $"Module '{manifest.Id}' assembly '{manifest.Assembly}' escapes its module directory.");
            return Failure(
                verification!,
                errors,
                descriptor,
                descriptorDigest,
                tree,
                entryAbi,
                dependencyErrors) with
            {
                SandboxGrants = sandboxGrants,
                Components = components,
            };
        }

        if (!File.Exists(assemblyPath))
        {
            errors.Add($"Module '{manifest.Id}' assembly '{assemblyPath}' is missing.");
        }
        else
        {
            entryAbi = ModuleAbi.Inspect(assemblyPath);
            if (!entryAbi.Admitted)
                errors.Add(entryAbi.Describe(manifest.Id) ?? "ABI check failed.");

            dependencyErrors.AddRange(ModuleAbi.InspectDependencies(directory, assemblyPath));
            errors.AddRange(dependencyErrors.Select(error =>
                $"Dependency ABI check failed ({Path.GetFileName(error.Path)}): {error.Error}"));

            if (MetadataAdmission.Check(assemblyPath, manifest, out var metadataError) is false)
                errors.Add(metadataError!);
        }

        tree = ModuleFileTree.Inspect(directory, out var treeError);
        if (treeError is not null)
            errors.Add(treeError);

        var canonicalDescriptorDigest = string.Empty;
        if (treeError is null && tree is not null && File.Exists(assemblyPath))
        {
            canonicalDescriptorDigest = ComputeCanonicalDescriptorDigest(
                manifest,
                tree,
                errors);
        }

        var valid = errors.Count == 0;
        return new ModulePackageInspection(
            valid,
            valid ? null : string.Join(Environment.NewLine, errors.Distinct(StringComparer.Ordinal)),
            verification!,
            descriptor,
            descriptorDigest,
            tree,
            entryAbi,
            dependencyErrors)
        {
            CanonicalDescriptorDigest = canonicalDescriptorDigest,
            Dependencies = dependencies,
            SandboxGrants = sandboxGrants,
            Components = components,
        };

        static ModulePackageInspection Failure(
            ModulePackageVerification verification,
            List<string> errors,
            ModuleDescriptor? descriptor,
            string descriptorDigest,
            ModuleFileTree? tree,
            ModuleAbiCheck? entryAbi,
            IReadOnlyList<(string Path, string Error)> dependencyErrors)
        {
            var distinct = errors.Distinct(StringComparer.Ordinal).ToArray();
            return new ModulePackageInspection(
                false,
                distinct.Length == 0 ? null : string.Join(Environment.NewLine, distinct),
                verification,
                descriptor,
                descriptorDigest,
                tree,
                entryAbi,
                dependencyErrors);
        }
    }

    /// <summary>Builds the same canonical v6 descriptor the packer signs, from the manifest
    /// declarations and the sealed file tree. No package code runs and the manifest itself is not
    /// part of the signed file list.</summary>
    internal static string ComputeCanonicalDescriptorDigest(
        ModuleManifest manifest,
        ModuleFileTree tree,
        List<string> errors)
    {
        var assembly = tree.Files.FirstOrDefault(file =>
            string.Equals(file.Path, manifest.Assembly, StringComparison.Ordinal));
        if (assembly is null)
        {
            errors.Add(
                $"Module '{manifest.Id}' canonical descriptor is missing its entry assembly "
                + $"'{manifest.Assembly}' in the file tree.");
            return string.Empty;
        }

        var files = tree.Files
            .Where(file => !IsManifestPath(file.Path))
            .Select(file => new ModuleSignedFile(file.Path, file.Sha256, file.Bytes))
            .ToArray();
        try
        {
            var payload = new ModuleSignaturePayload(
                manifest.Id,
                manifest.Version,
                assembly.Sha256,
                manifest.MinHostApi,
                manifest.Permissions ?? [])
            {
                SignatureVersion = ModuleSignaturePayload.JsonDescriptorVersion,
                PackageFormat = manifest.PackageFormat,
                Publisher = string.Empty,
                Files = files,
                Declarations = manifest.SignatureDeclarations(),
            };
            return ModuleDescriptorCanonical.Digest(payload.ToDocument());
        }
        catch (Exception exception) when (exception is InvalidOperationException
            or ArgumentException
            or FormatException)
        {
            errors.Add(
                $"Module '{manifest.Id}' canonical descriptor is invalid: {exception.Message}");
            return string.Empty;
        }
    }

    private static bool IsManifestPath(string path) =>
        string.Equals(path, ModuleManifest.FileName, StringComparison.Ordinal)
        || path.EndsWith("/" + ModuleManifest.FileName, StringComparison.Ordinal);

    internal static string? ResolveAssemblyPath(string directory, string assembly)
    {
        var fullDirectory = Path.GetFullPath(directory);
        var path = Path.GetFullPath(Path.Combine(fullDirectory, assembly));
        var prefix = fullDirectory.EndsWith(Path.DirectorySeparatorChar)
            ? fullDirectory
            : fullDirectory + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.Ordinal) ? path : null;
    }

    private static ModulePackageVerification StructuralVerification(
        string directory,
        ModuleManifest manifest,
        string trustMode)
    {
        var sha = string.Empty;
        var assemblyPath = ResolveAssemblyPath(directory, manifest.Assembly);
        if (assemblyPath is not null && File.Exists(assemblyPath))
        {
            try
            {
                sha = ModuleTrustVerifier.ComputeSha256(assemblyPath);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                sha = string.Empty;
            }
        }

        return new ModulePackageVerification(
            true,
            null,
            manifest.Id,
            manifest.Version,
            manifest.Entry,
            manifest.Assembly,
            directory,
            manifest.Permissions?.ToArray() ?? [],
            manifest.Capabilities?.ToArray() ?? [],
            manifest.Requirements()
                .Where(requirement => !requirement.Optional)
                .Select(requirement => requirement.Id)
                .ToArray(),
            ModuleVerification.Unsigned,
            sha,
            trustMode);
    }

    private static ModulePackageVerification Placeholder(ModuleManifest? manifest) =>
        new(
            false,
            null,
            manifest?.Id ?? string.Empty,
            manifest?.Version ?? string.Empty,
            manifest?.Entry ?? string.Empty,
            manifest?.Assembly ?? string.Empty,
            manifest?.Directory ?? string.Empty,
            manifest?.Permissions?.ToArray() ?? [],
            manifest?.Capabilities?.ToArray() ?? [],
            [],
            ModuleVerification.Unsigned,
            string.Empty,
            "permissive");
}

/// <summary>Reads only metadata from the candidate entry assembly. It proves the assembly contract
/// stamp, the entry type and its constructible <see cref="ILauncherModule"/> shape without
/// constructing any type or running any module initializer.</summary>
internal static class MetadataAdmission
{
    internal static bool Check(string assemblyPath, ModuleManifest manifest, out string? error)
    {
        error = null;
        try
        {
            using var stream = RegularFile.OpenRead(assemblyPath, bufferSize: 4096);
            using var peReader = new PEReader(stream);
            if (!peReader.HasMetadata)
            {
                error = $"Module '{manifest.Id}' entry assembly '{manifest.Assembly}' has no managed metadata.";
                return false;
            }

            var metadata = peReader.GetMetadataReader();
            var contractVersion = ReadContractVersion(metadata);
            if (contractVersion is null
                || contractVersion.Value != ModuleContract.Version)
            {
                error = $"Module '{manifest.Id}' speaks contract "
                    + $"{contractVersion?.ToString() ?? "none"}; this host speaks "
                    + $"{ModuleContract.Version}.";
                return false;
            }

            if (!TryFindEntryType(metadata, manifest.Entry, out var entry))
            {
                error = $"Module '{manifest.Id}' entry '{manifest.Entry}' was not found in "
                    + $"'{manifest.Assembly}'.";
                return false;
            }

            var entryType = metadata.GetTypeDefinition(entry);
            if ((entryType.Attributes & TypeAttributes.Interface) != 0
                || (entryType.Attributes & TypeAttributes.Abstract) != 0
                || (entryType.Attributes & TypeAttributes.VisibilityMask)
                    is not (TypeAttributes.Public or TypeAttributes.NestedPublic)
                || !ImplementsLauncherModule(metadata, entryType)
                || !HasPublicParameterlessConstructor(metadata, entryType))
            {
                error = $"Module '{manifest.Id}' entry '{manifest.Entry}' is not a constructible "
                    + $"{ModulePackageInspector.LauncherModuleType}.";
                return false;
            }

            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or BadImageFormatException
            or ArgumentException
            or InvalidOperationException)
        {
            error = $"Module '{manifest.Id}' entry assembly '{manifest.Assembly}' could not be "
                + $"inspected without loading: {exception.Message}";
            return false;
        }
    }

    private static int? ReadContractVersion(MetadataReader metadata)
    {
        var assembly = metadata.GetAssemblyDefinition();
        foreach (var handle in assembly.GetCustomAttributes())
        {
            var attribute = metadata.GetCustomAttribute(handle);
            if (AttributeTypeName(metadata, attribute.Constructor) != ModulePackageInspector.LauncherModuleContractAttribute)
                continue;
            var blob = metadata.GetBlobReader(attribute.Value);
            if (blob.Length < 6)
                return null;
            if (blob.ReadUInt16() != 1)
                return null;
            return blob.ReadInt32();
        }

        return null;
    }

    private static bool TryFindEntryType(
        MetadataReader metadata,
        string fullName,
        out TypeDefinitionHandle handle)
    {
        foreach (var candidate in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(candidate);
            var name = FullName(metadata, type);
            if (string.Equals(name, fullName, StringComparison.Ordinal))
            {
                handle = candidate;
                return true;
            }
        }

        handle = default;
        return false;
    }

    private static bool ImplementsLauncherModule(MetadataReader metadata, TypeDefinition type)
    {
        foreach (var implementationHandle in type.GetInterfaceImplementations())
        {
            var implementation = metadata.GetInterfaceImplementation(implementationHandle);
            if (string.Equals(
                    EntityTypeName(metadata, implementation.Interface),
                    ModulePackageInspector.LauncherModuleType,
                    StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasPublicParameterlessConstructor(MetadataReader metadata, TypeDefinition type)
    {
        foreach (var methodHandle in type.GetMethods())
        {
            var method = metadata.GetMethodDefinition(methodHandle);
            var name = metadata.GetString(method.Name);
            if (!string.Equals(name, ".ctor", StringComparison.Ordinal))
                continue;
            var visibility = method.Attributes & MethodAttributes.MemberAccessMask;
            if (visibility != MethodAttributes.Public)
                continue;
            if ((method.Attributes & MethodAttributes.Static) != 0)
                continue;
            if (method.GetParameters().Count == 0)
                return true;
        }

        return false;
    }

    private static string FullName(MetadataReader metadata, TypeDefinition type)
    {
        var name = metadata.GetString(type.Name);
        var ns = metadata.GetString(type.Namespace);
        if (string.IsNullOrEmpty(ns))
            return name;
        if (type.IsNested)
        {
            var declaring = type.GetDeclaringType();
            return FullName(metadata, metadata.GetTypeDefinition(declaring)) + "+" + name;
        }
        return ns + "." + name;
    }

    private static string? AttributeTypeName(MetadataReader metadata, EntityHandle constructor)
    {
        if (constructor.IsNil)
            return null;
        if (constructor.Kind == HandleKind.MemberReference)
        {
            var member = metadata.GetMemberReference((MemberReferenceHandle)constructor);
            return EntityTypeName(metadata, member.Parent);
        }

        if (constructor.Kind == HandleKind.MethodDefinition)
        {
            var method = metadata.GetMethodDefinition((MethodDefinitionHandle)constructor);
            return TypeName(metadata, method.GetDeclaringType());
        }

        return null;
    }

    private static string EntityTypeName(MetadataReader metadata, EntityHandle handle) =>
        handle.Kind switch
        {
            HandleKind.TypeReference => TypeReferenceName(metadata, (TypeReferenceHandle)handle),
            HandleKind.TypeDefinition => FullName(metadata, metadata.GetTypeDefinition((TypeDefinitionHandle)handle)),
            _ => string.Empty,
        };

    private static string TypeReferenceName(MetadataReader metadata, TypeReferenceHandle handle)
    {
        var reference = metadata.GetTypeReference(handle);
        var name = metadata.GetString(reference.Name);
        var ns = metadata.GetString(reference.Namespace);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    private static string TypeName(MetadataReader metadata, TypeDefinitionHandle handle) =>
        FullName(metadata, metadata.GetTypeDefinition(handle));
}
