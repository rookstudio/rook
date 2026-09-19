using System.Reflection;
using FluentAssertions;
using Re.Sample.Mods;

namespace Re.Cli.Tests;

/// <summary>ADR 0004, enforced by reference list: a plugin that reaches a surface assembly is bound
/// to that surface, and a feature can then exist in one GUI and nowhere else.</summary>
public class ContributedCodeIsSurfaceAgnosticTests
{
    /// <summary>Assemblies only a surface may reference.</summary>
    private static readonly string[] SurfaceAssemblies =
    {
        "Re.Cli.UiKit",
        "Re.Cli",
        "Re.Cli.App",
        "Spectre.Console",
        "Re.Host",
    };

    [Fact]
    public void Inv08b_ASamplePluginReferencesNoSurfaceAssembly()
    {
        var plugin = typeof(ModsPlugin).Assembly;

        var offenders = plugin.GetReferencedAssemblies()
            .Select(a => a.Name)
            .Where(name => name is not null && SurfaceAssemblies.Contains(name, StringComparer.Ordinal))
            .ToArray();

        offenders.Should().BeEmpty(
            $"{plugin.GetName().Name} must describe and never draw (ADR 0004); it references " +
            $"{string.Join(", ", offenders)}, which ties it to one surface");
    }

    [Fact]
    public void Inv08b_ThePluginStillPresentsItsResultRichly()
    {
        // Dropping the renderer must not drop output quality; the same fields drive any surface.
        var output = new EnableModOutput("sodium", "performance", Enabled: true);

        var fields = output.Describe();

        fields.Should().HaveCount(3);
        fields.Select(f => f.Label).Should().ContainInOrder("Mod", "State", "Category");
        fields.Should().Contain(f => f.Value == "enabled",
            "a boolean is presented in the ecosystem's own words, not as 'True'");
    }

    [Fact]
    public void Inv08b_EveryPluginFacingAssemblyIsItselfSurfaceAgnostic()
    {
        // The rule has to hold transitively, or a plugin could reach a surface through the vocabulary.
        foreach (var name in new[] { "Re.Abi", "Re.Kernel.Contracts", "Re.Vocab.Core", "Re.Contracts.Commands" })
        {
            var assembly = Assembly.Load(new AssemblyName(name));

            var leaked = assembly.GetReferencedAssemblies()
                .Select(a => a.Name)
                .Where(n => n != null && SurfaceAssemblies.Contains(n, StringComparer.Ordinal))
                .ToArray();

            leaked.Should().BeEmpty(
                $"{name} is plugin-facing, so it must not drag a surface in behind it");
        }
    }
}
