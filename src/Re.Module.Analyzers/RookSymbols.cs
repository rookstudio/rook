using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;

namespace Re.Module.Analyzers;

/// <summary>Resolves the handful of contract symbols the analyzer needs by metadata name. The
/// analyzer deliberately takes no reference to a host assembly: the same call is valid whether the
/// consumer referenced <c>Re.Module.Contracts</c> or <c>Re.Module.Sdk</c>, and type forwarding is
/// resolved by Roslyn before these names are compared.</summary>
internal sealed class RookSymbols
{
    private static readonly string[] PluginBuilderNames =
    {
        "Re.Abi.IPluginBuilder",
        "Re.Contracts.Commands.IPluginBuilder",
    };

    private static readonly string[] CommandAttributeNames =
    {
        "Re.Abi.CommandAttribute",
        "Re.Contracts.Commands.CommandAttribute",
    };

    private static readonly string[] LauncherModuleNames =
    {
        "Re.Module.Sdk.ILauncherModule",
    };

    private static readonly HashSet<string> ForbiddenAmbientTypeNames = new(StringComparer.Ordinal)
    {
        "System.IO.File",
        "System.IO.FileStream",
        "System.IO.Directory",
        "System.IO.FileInfo",
        "System.IO.DirectoryInfo",
        "System.IO.FileSystemWatcher",
        "System.Net.Http.HttpClient",
        "System.Net.Http.HttpRequestMessage",
        "System.Net.Http.HttpResponseMessage",
        "System.Net.Sockets.Socket",
        "System.Net.Sockets.TcpClient",
        "System.Net.Sockets.UdpClient",
        "System.Net.Sockets.NetworkStream",
        "System.Diagnostics.Process",
        "System.Diagnostics.Process" + "Start" + "Info",
        "Microsoft.Win32.Registry",
    };

    public RookSymbols(Compilation compilation)
    {
        LauncherModule = Find(compilation, LauncherModuleNames);
        LauncherModuleContractAttribute =
            compilation.GetTypeByMetadataName("Re.Module.Sdk.LauncherModuleContractAttribute");
        ContractVersion = ReadContractVersion(LauncherModule, compilation);
    }

    public INamedTypeSymbol? LauncherModule { get; }

    public INamedTypeSymbol? LauncherModuleContractAttribute { get; }

    public int? ContractVersion { get; }

    public bool IsPluginBuilder(INamedTypeSymbol? type)
    {
        if (type is null)
            return false;
        if (Matches(type, PluginBuilderNames))
            return true;

        foreach (var contract in type.AllInterfaces)
        {
            if (Matches(contract, PluginBuilderNames))
                return true;
        }

        return false;
    }

    public bool IsCommandAttribute(INamedTypeSymbol? type) => Matches(type, CommandAttributeNames);

    public static bool IsForbiddenAmbientType(ITypeSymbol? type)
    {
        if (type is not INamedTypeSymbol named)
            return false;

        return ForbiddenAmbientTypeNames.Contains(QualifiedName(named.OriginalDefinition));
    }

    public bool HasCommandAttribute(ISymbol symbol)
    {
        foreach (var attribute in symbol.GetAttributes())
        {
            if (IsCommandAttribute(attribute.AttributeClass))
                return true;
        }

        return false;
    }

    private static bool Matches(INamedTypeSymbol? type, string[] names)
    {
        if (type is null)
            return false;

        var qualified = QualifiedName(type);
        foreach (var name in names)
        {
            if (string.Equals(qualified, name, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static string QualifiedName(INamedTypeSymbol type)
    {
        var namespaceName = type.ContainingNamespace?.ToDisplayString();
        return string.IsNullOrEmpty(namespaceName) ? type.Name : namespaceName + "." + type.Name;
    }

    private static INamedTypeSymbol? Find(Compilation compilation, string[] names)
    {
        foreach (var name in names)
        {
            var symbol = compilation.GetTypeByMetadataName(name);
            if (symbol is not null)
                return symbol;
        }

        return null;
    }

    private static int? ReadContractVersion(INamedTypeSymbol? launcherModule, Compilation compilation)
    {
        var moduleContract = launcherModule?.ContainingAssembly
                .GetTypeByMetadataName("Re.Module.Sdk.ModuleContract")
            ?? compilation.GetTypeByMetadataName("Re.Module.Sdk.ModuleContract");
        var field = moduleContract?.GetMembers("Version")
            .OfType<IFieldSymbol>()
            .FirstOrDefault(candidate => candidate.IsConst);
        return field?.ConstantValue is int value ? value : null;
    }
}
