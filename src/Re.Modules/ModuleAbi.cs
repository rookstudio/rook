using System.Reflection.Metadata;
using Re.GameKit;
using System.Reflection.PortableExecutable;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>The pre-load contract admission for one module assembly. It is read from the PE
/// metadata, never from the manifest, so a module cannot claim a compatible ABI it was not built
/// against. <see cref="Error"/> is null exactly when the assembly references the contract major the
/// host implements.</summary>
public sealed record ModuleAbiCheck(
    int RequiredMajor,
    Version? ActualVersion,
    string? Code,
    string? DiagnosticCode,
    string? Error)
{
    /// <summary>True when the assembly may be loaded into this host.</summary>
    public bool Admitted => Error is null;

    /// <summary>The referenced version rendered for diagnostics, or <c>none</c> when the module
    /// does not reference the contract assembly at all.</summary>
    public string ActualText => ActualVersion?.ToString() ?? "none";

    /// <summary>The named diagnostic the loader reports. Null when admitted.</summary>
    public string? Describe(string moduleId)
    {
        if (Admitted)
            return null;

        if (!string.Equals(Code, ModuleAbi.MismatchCode, StringComparison.Ordinal))
            return $"Module '{moduleId}' {Error}";

        var host = ModuleAbi.HostAssemblyVersion;
        var actual = ActualVersion is null
            ? "none (no " + ModuleAbi.ContractAssembly + " reference)"
            : ActualText;
        return $"Module '{moduleId}' ABI mismatch ({ModuleAbi.MismatchCode}/"
            + $"{ModuleAbi.MismatchDiagnosticCode}): required {ModuleAbi.ContractAssembly} {host} "
            + $"(major {RequiredMajor}); actual {actual}. Rebuild the module against "
            + $"{ModuleAbi.ContractAssembly} {host}.";
    }
}

/// <summary>Reads a module assembly's <c>Re.Module.Contracts</c> reference without loading it. The
/// loader runs this before <c>AssemblyLoadContext.LoadFromAssemblyPath</c>, so an assembly built
/// against another contract never enters the process; the post-load attribute stamp stays as a
/// second check for assemblies that lie about or omit the reference.</summary>
public static class ModuleAbi
{
    /// <summary>The stable code for a contract-version refusal.</summary>
    public const string MismatchCode = "MODULE_ABI_MISMATCH";

    /// <summary>The machine-readable diagnostic id that pairs with <see cref="MismatchCode"/>.</summary>
    public const string MismatchDiagnosticCode = "module.abi-mismatch";

    /// <summary>The one assembly that carries the module compile surface.</summary>
    public const string ContractAssembly = "Re.Module.Contracts";

    /// <summary>The host's contract assembly version, derived from the single contract constant.</summary>
    public static string HostAssemblyVersion => $"{ModuleContract.Version}.0.0";

    /// <summary>Reads <paramref name="assemblyPath"/> and admits it only when it references the
    /// contract assembly with the host's major version.</summary>
    public static ModuleAbiCheck Inspect(string assemblyPath, bool requireReference = true)
    {
        var required = ModuleContract.Version;
        try
        {
            using var stream = RegularFile.OpenRead(assemblyPath, bufferSize: 4096);
            return Inspect(stream, assemblyPath, requireReference);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or BadImageFormatException
            or ArgumentException)
        {
            return new ModuleAbiCheck(
                required,
                null,
                null,
                null,
                $"assembly '{assemblyPath}' could not be read for its contract reference: "
                + exception.Message);
        }
    }

    private static ModuleAbiCheck Inspect(
        Stream stream,
        string assemblyPath,
        bool requireReference)
    {
        using var peReader = new PEReader(stream);
        return Inspect(peReader, assemblyPath, requireReference);
    }

    private static ModuleAbiCheck Inspect(
        PEReader peReader,
        string assemblyPath,
        bool requireReference)
    {
        var required = ModuleContract.Version;
        if (!peReader.HasMetadata)
        {
            return new ModuleAbiCheck(
                required,
                null,
                MismatchCode,
                MismatchDiagnosticCode,
                "has no managed metadata");
        }

        var metadata = peReader.GetMetadataReader();
        Version? referenced = null;
        foreach (var handle in metadata.AssemblyReferences)
        {
            var reference = metadata.GetAssemblyReference(handle);
            if (!metadata.StringComparer.Equals(reference.Name, ContractAssembly))
                continue;

            referenced = reference.Version;
            break;
        }

        if (referenced is null)
        {
            return requireReference
                ? new ModuleAbiCheck(
                    required,
                    null,
                    MismatchCode,
                    MismatchDiagnosticCode,
                    $"references no {ContractAssembly} assembly")
                : new ModuleAbiCheck(required, null, null, null, null);
        }

        return referenced.Major == required
            ? new ModuleAbiCheck(required, referenced, null, null, null)
            : new ModuleAbiCheck(
                required,
                referenced,
                MismatchCode,
                MismatchDiagnosticCode,
                $"references {ContractAssembly} {referenced}");
    }

    /// <summary>Checks every managed DLL a module directory can resolve, not just its entry
    /// assembly. A dependency that references another contract major would otherwise reach type
    /// load through the module's resolver after the entry passed admission.</summary>
    public static IReadOnlyList<(string Path, string Error)> InspectDependencies(
        string moduleDirectory,
        string entryAssembly)
    {
        var errors = new List<(string Path, string Error)>();
        string[] files;
        try
        {
            files = Directory
                .EnumerateFiles(moduleDirectory, "*.dll", SearchOption.AllDirectories)
                .Order(StringComparer.Ordinal)
                .ToArray();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            errors.Add((moduleDirectory, $"dependencies could not be enumerated: {exception.Message}"));
            return errors;
        }

        foreach (var file in files)
        {
            if (string.Equals(Path.GetFullPath(file), Path.GetFullPath(entryAssembly), StringComparison.Ordinal))
                continue;
            try
            {
                using var stream = RegularFile.OpenRead(file, bufferSize: 4096);
                using var peReader = new PEReader(stream);
                if (!peReader.HasMetadata)
                    continue;

                try
                {
                    var check = Inspect(peReader, file, requireReference: false);
                    if (!check.Admitted)
                        errors.Add((file, check.Error ?? "references an incompatible module contract"));
                }
                catch (BadImageFormatException exception)
                {
                    // A managed PE that passed the metadata check but cannot be read is a broken
                    // dependency, not a native DLL to ignore.
                    errors.Add((file, $"dependency could not be read: {exception.Message}"));
                }
            }
            catch (BadImageFormatException)
            {
                // Not a PE image: a native or data DLL the module may legitimately carry.
                continue;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException)
            {
                errors.Add((file, $"dependency could not be read: {exception.Message}"));
                continue;
            }
        }
        return errors;
    }
}
