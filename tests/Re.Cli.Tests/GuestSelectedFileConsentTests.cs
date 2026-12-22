using System.Text.Json;
using FluentAssertions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Host;
using Re.LauncherHost;

namespace Re.Cli.Tests;

internal sealed record SelectedFileConsentInput(
    [property: Argument("input", Control = ParamControl.File)] string? Input = null,
    [property: Option("--output", Control = ParamControl.File, Effect = ParamEffect.Write)]
    string? Output = null,
    [property: Option("--delete", Control = ParamControl.Directory, Effect = ParamEffect.Delete)]
    string? Delete = null,
    [property: Option("--plain", Control = ParamControl.File)] string? Plain = null,
    [property: Flag("--allow-launch", Effect = ParamEffect.Process)] bool AllowLaunch = false);

public sealed class GuestSelectedFileConsentTests
{
    private static readonly CommandDeclaration Declaration = CommandDeclarationBuilder.Build<
        SelectedFileConsentInput>(
        new CommandAttribute("test.selected-file-consent")
        {
            Summary = "Selected-file consent fixture.",
        });

    private static GuestDispatchConsent? Derive(Dictionary<string, object?> values) =>
        GuestDispatchConsent.Derive(Declaration, values);

    [Fact]
    public void Derive_TracksExactWritePathsOnlyForWriteOrDeleteEffects()
    {
        var root = Path.Combine(Path.GetTempPath(), "rook-selected-file-consent");
        var input = Path.Combine(root, "input.txt");
        var output = Path.Combine(root, "output", "result.bin");
        var deleted = Path.Combine(root, "captures");
        var plain = Path.Combine(root, "plain.txt");
        var consent = Derive(new Dictionary<string, object?>
        {
            ["input"] = input,
            ["output"] = output,
            ["delete"] = JsonSerializer.SerializeToElement(deleted),
            ["plain"] = plain,
        });

        consent.Should().NotBeNull();
        consent!.AllowsWritePath(output).Should().BeTrue();
        consent.AllowsWritePath(deleted).Should().BeTrue();
        consent.AllowsWritePath(input).Should().BeFalse();
        consent.AllowsWritePath(plain).Should().BeFalse();
        consent.AllowsReadPath(input).Should().BeTrue();
        consent.AllowsReadPath(output).Should().BeTrue();
        consent.AllowsReadPath(deleted).Should().BeTrue();

        // Exact normalized matching only: no parent, child or string-prefix widening.
        consent.AllowsWritePath(Path.GetDirectoryName(output)!).Should().BeFalse();
        consent.AllowsWritePath(Path.Combine(output, "child")).Should().BeFalse();
        consent.AllowsWritePath(output + ".bak").Should().BeFalse();
        consent.AllowsWritePath(Path.Combine(root, "output", ".", "result.bin")).Should().BeTrue();
        consent.AllowsWritePath("relative/output.bin").Should().BeFalse();
        consent.AllowsWritePath(string.Empty).Should().BeFalse();
        consent.AllowsWritePath(output + "\u0001").Should().BeFalse();
    }

    [Fact]
    public void Derive_HandlesJsonStringArraysConsistentlyForReadAndWritePaths()
    {
        var first = Path.Combine(Path.GetTempPath(), "rook-array-a", "first.bin");
        var second = Path.Combine(Path.GetTempPath(), "rook-array-a", "second.bin");
        var inputFirst = Path.Combine(Path.GetTempPath(), "rook-array-b", "first.txt");
        var inputSecond = Path.Combine(Path.GetTempPath(), "rook-array-b", "second.txt");
        var consent = Derive(new Dictionary<string, object?>
        {
            ["input"] = JsonSerializer.SerializeToElement(
                new object?[] { inputFirst, null, inputSecond }),
            ["output"] = JsonSerializer.SerializeToElement(new[] { first, second }),
        });

        consent.Should().NotBeNull();
        consent!.AllowsReadPath(inputFirst).Should().BeTrue();
        consent.AllowsReadPath(inputSecond).Should().BeTrue();
        consent.AllowsWritePath(inputFirst).Should().BeFalse();
        consent.AllowsWritePath(inputSecond).Should().BeFalse();
        consent.AllowsWritePath(first).Should().BeTrue();
        consent.AllowsWritePath(second).Should().BeTrue();
        consent.AllowsWritePath(first + ".extra").Should().BeFalse();
    }

    [Fact]
    public void Derive_WriteOnlyConsentKeepsProcessAndHandoffOneShotSemantics()
    {
        var destination = Path.Combine(Path.GetTempPath(), "rook-write-only", "out.bin");
        var consent = Derive(new Dictionary<string, object?>
        {
            ["output"] = destination,
        });

        consent.Should().NotBeNull();
        consent!.AllowsWritePath(destination).Should().BeTrue();
        consent.TryConsumeLaunch().Should().BeFalse();
        consent.TryConsumeProcessSession().Should().BeFalse();
        consent.TryConsumeExternalHandoff().Should().BeFalse();
    }

    [Fact]
    public void Derive_ProcessFlagRemainsConsumableOnceAlongsideWriteConsent()
    {
        var destination = Path.Combine(Path.GetTempPath(), "rook-process-write", "out.bin");
        var consent = Derive(new Dictionary<string, object?>
        {
            ["output"] = destination,
            ["allow-launch"] = true,
        });

        consent.Should().NotBeNull();
        consent!.AllowsWritePath(destination).Should().BeTrue();
        consent.TryConsumeLaunch().Should().BeTrue();
        consent.TryConsumeLaunch().Should().BeFalse();
        consent.TryConsumeProcessSession().Should().BeTrue();
        consent.TryConsumeProcessSession().Should().BeFalse();
        consent.TryConsumeExternalHandoff().Should().BeTrue();
        consent.TryConsumeExternalHandoff().Should().BeFalse();
    }

    [Fact]
    public void Derive_WithoutProcessEffectOrAbsoluteSelectedPathReturnsNull()
    {
        Derive(new Dictionary<string, object?>()).Should().BeNull();
        Derive(new Dictionary<string, object?>
        {
            ["output"] = "relative/output.bin",
        }).Should().BeNull();
        Derive(new Dictionary<string, object?>
        {
            ["output"] = "/tmp/selected\u0001output.bin",
        }).Should().BeNull();
    }
}
