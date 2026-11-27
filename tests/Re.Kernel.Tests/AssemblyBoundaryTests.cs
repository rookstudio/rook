using FluentAssertions;
using Re.Kernel;

namespace Re.Kernel.Tests;

/// <summary>The kernel owns archives, stores and processes; it must not learn Minecraft, ReLib or
/// native-game schema. Minecraft's native planning stays behind the Re.Eco.Minecraft boundary, and
/// the kernel receives only verified bytes and projected trees. This catches an accidental project
/// reference before it becomes an inverted dependency.</summary>
public sealed class AssemblyBoundaryTests
{
    [Fact]
    public void TheKernelAssemblyDoesNotReferenceGameLibraries()
    {
        var referenced = typeof(KernelSession).Assembly.GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        referenced.Should().NotContain(name =>
            name.StartsWith("ReLib", StringComparison.Ordinal)
            || name.StartsWith("Re.Eco", StringComparison.Ordinal),
            "native and game planning belongs to an ecosystem module, not the kernel");
    }
}
