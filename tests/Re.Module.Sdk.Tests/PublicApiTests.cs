using System.Reflection;
using FluentAssertions;
using Re.Module.Sdk;

namespace Re.Module.Sdk.Tests;

/// <summary>Locks the public surface external modules compile against. A shape change must be
/// accompanied by a deliberate baseline update and a package version bump; this is not a substitute
/// for semantic review or a runtime compatibility guarantee.</summary>
public sealed class PublicApiTests
{
    private const string BaselineFileName = "PublicApi.Re.Module.Contracts.txt";

    [Fact]
    public void ModuleSdkPublicSurfaceMatchesBaseline()
    {
        var actual = Describe(typeof(ILauncherModule).Assembly);
        var path = BaselinePath(BaselineFileName);
        if (Environment.GetEnvironmentVariable("RL_UPDATE_SDK_API_BASELINE") == "1")
        {
            File.WriteAllText(path, actual);
            return;
        }

        File.Exists(path).Should().BeTrue(
            $"the public SDK baseline is missing at {path}; regenerate it deliberately");
        var expected = File.ReadAllText(path).TrimEnd();
        actual.TrimEnd().Should().Be(
            expected,
            "the SDK public surface changed; update the baseline and bump the package version");
    }

    internal static string Describe(Assembly assembly)
    {
        var lines = new List<string>();
        foreach (var type in assembly.GetExportedTypes().OrderBy(TypeName, StringComparer.Ordinal))
        {
            lines.Add("type " + TypeName(type));
            var members = type
                .GetMembers(
                    BindingFlags.Public
                    | BindingFlags.Instance
                    | BindingFlags.Static
                    | BindingFlags.DeclaredOnly)
                .Where(member => member is not MethodBase { IsSpecialName: true }
                    || !IsAccessor(member.Name))
                .Select(Member)
                .OrderBy(line => line, StringComparer.Ordinal);
            lines.AddRange(members);
        }
        return string.Join('\n', lines) + "\n";
    }

    private static bool IsAccessor(string name) =>
        name.StartsWith("get_", StringComparison.Ordinal)
        || name.StartsWith("set_", StringComparison.Ordinal)
        || name.StartsWith("add_", StringComparison.Ordinal)
        || name.StartsWith("remove_", StringComparison.Ordinal);

    private static string Member(MemberInfo member) => member switch
    {
        ConstructorInfo constructor =>
            "  ctor(" + Parameters(constructor.GetParameters()) + ")",
        MethodInfo method =>
            $"  method {TypeName(method.ReturnType)} {method.Name}"
            + Generic(method)
            + "(" + Parameters(method.GetParameters()) + ")",
        PropertyInfo property => Property(property),
        FieldInfo field =>
            $"  field {TypeName(field.FieldType)} {field.Name}"
            + (field.IsLiteral ? " = " + field.GetRawConstantValue() : string.Empty),
        EventInfo @event =>
            $"  event {TypeName(@event.EventHandlerType!)} {@event.Name}",
        _ => "  " + member,
    };

    private static string Property(PropertyInfo property)
    {
        var index = property.GetIndexParameters();
        return $"  property {TypeName(property.PropertyType)} {property.Name}"
            + (index.Length == 0 ? string.Empty : "[" + Parameters(index) + "]");
    }

    private static string Generic(MethodInfo method) =>
        method.IsGenericMethodDefinition
            ? "<" + string.Join(", ", method.GetGenericArguments().Select(argument => argument.Name)) + ">"
            : string.Empty;

    private static string Parameters(IEnumerable<ParameterInfo> parameters) =>
        string.Join(", ", parameters.Select(parameter =>
            (parameter.ParameterType.IsByRef ? "ref " : string.Empty)
            + TypeName(parameter.ParameterType)));

    private static string TypeName(Type type)
    {
        if (type.IsGenericParameter)
            return type.Name;
        if (type.IsArray)
            return TypeName(type.GetElementType()!) + "[]";
        if (type.IsByRef)
            return TypeName(type.GetElementType()!);
        if (!type.IsGenericType)
            return type.FullName ?? type.Name;

        var definition = type.GetGenericTypeDefinition().FullName ?? type.Name;
        var name = definition[..definition.IndexOf('`')];
        return name + "<" + string.Join(", ", type.GetGenericArguments().Select(TypeName)) + ">";
    }

    internal static string BaselinePath(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var testProject = Path.Combine(
                directory.FullName, "tests", "Re.Module.Sdk.Tests");
            if (Directory.Exists(testProject))
                return Path.Combine(testProject, fileName);
            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            "Could not find tests/Re.Module.Sdk.Tests above the test output directory.");
    }
}