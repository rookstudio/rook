using System.Reflection;
using FluentAssertions;
using Re.Modules;

namespace Re.Module.Sdk.Tests;

/// <summary>Locks the assembly-identity boundary: a type from a module-owned implementation
/// assembly must never appear in a host-facing contract. The compiler cannot catch this because
/// both sides reference the same source; at runtime the host and module would see two distinct
/// types with the same name. A new crossing must either move the DTO into a shared contract or
/// promote the assembly to <see cref="ModuleAssemblySharing.ShouldShare"/> deliberately.</summary>
public sealed class ModuleContractBoundaryTests
{
    private static readonly string[] Contracts =
    [
        "Re.Abi",
        "Re.Application",
        "Re.Contracts.Commands",
        "Re.Contracts.Games",
        "Re.Kernel.Contracts",
        "Re.Module.Contracts",
        "Re.Product",
    ];

    [Fact]
    public void HostFacingContractsDoNotExposeModuleOwnedTypes()
    {
        var violations = new List<string>();
        foreach (var name in Contracts)
        {
            var assembly = Assembly.Load(new AssemblyName(name));
            var exported = assembly.GetExportedTypes();
            if (exported.Length == 0)
                violations.Add($"'{name}' exports no types; the contract guard inspected nothing.");
            foreach (var type in exported)
                Inspect(type, violations);
        }

        violations.Should().BeEmpty(
            "module-owned types must stay behind a host/module boundary; move the DTO into a "
            + "shared contract or promote the assembly deliberately:\n"
            + string.Join("\n", violations));
    }

    private static void Inspect(Type type, List<string> violations)
    {
        var owner = type.FullName ?? type.Name;
        Check(type.BaseType, $"{owner} base type", violations);
        foreach (var contract in type.GetInterfaces())
            Check(contract, $"{owner} interface", violations);
        foreach (var argument in type.GetGenericArguments())
            foreach (var constraint in argument.GetGenericParameterConstraints())
                Check(constraint, $"{owner} generic constraint", violations);

        foreach (var constructor in type.GetConstructors(
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly))
        {
            foreach (var parameter in constructor.GetParameters())
                Check(parameter.ParameterType, $"{owner}..ctor({parameter.Name})", violations);
        }

        foreach (var method in type.GetMethods(
            BindingFlags.Public
            | BindingFlags.Instance
            | BindingFlags.Static
            | BindingFlags.DeclaredOnly))
        {
            if (method.IsSpecialName)
                continue;
            Check(method.ReturnType, $"{owner}.{method.Name} return", violations);
            foreach (var parameter in method.GetParameters())
                Check(parameter.ParameterType, $"{owner}.{method.Name}({parameter.Name})", violations);
            foreach (var argument in method.GetGenericArguments())
                foreach (var constraint in argument.GetGenericParameterConstraints())
                    Check(constraint, $"{owner}.{method.Name} generic constraint", violations);
        }

        foreach (var property in type.GetProperties(
            BindingFlags.Public
            | BindingFlags.Instance
            | BindingFlags.Static
            | BindingFlags.DeclaredOnly))
        {
            Check(property.PropertyType, $"{owner}.{property.Name}", violations);
            foreach (var parameter in property.GetIndexParameters())
                Check(parameter.ParameterType, $"{owner}.{property.Name} index", violations);
        }

        foreach (var field in type.GetFields(
            BindingFlags.Public
            | BindingFlags.Instance
            | BindingFlags.Static
            | BindingFlags.DeclaredOnly))
        {
            Check(field.FieldType, $"{owner}.{field.Name}", violations);
        }

        foreach (var @event in type.GetEvents(
            BindingFlags.Public
            | BindingFlags.Instance
            | BindingFlags.Static
            | BindingFlags.DeclaredOnly))
        {
            Check(@event.EventHandlerType, $"{owner}.{@event.Name}", violations);
        }
    }

    private static void Check(Type? type, string path, List<string> violations)
    {
        if (type is null)
            return;
        foreach (var candidate in Flatten(type))
        {
            var assembly = candidate.Assembly.GetName().Name;
            if (assembly is not null && ModuleAssemblySharing.IsModuleOwned(assembly))
            {
                violations.Add(
                    $"{path} references {candidate.FullName} from module-owned '{assembly}'.");
            }
        }
    }

    private static IEnumerable<Type> Flatten(Type type)
    {
        if (type.IsByRef || type.IsPointer || type.IsArray)
        {
            var element = type.GetElementType();
            if (element is not null)
                type = element;
        }

        if (type.IsGenericParameter)
            yield break;

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
                foreach (var nested in Flatten(argument))
                    yield return nested;
        }

        yield return type;
    }
}
