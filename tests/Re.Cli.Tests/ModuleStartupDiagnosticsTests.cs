using FluentAssertions;
using Re.LauncherHost;
using Re.Modules;

namespace Re.Cli.Tests;

public sealed class ModuleStartupDiagnosticsTests
{
    [Fact]
    public void UserRootReleaseRefusalsAreCollapsedIntoOneActionableNotice()
    {
        using var layout = new Layout();
        var steam = Path.Combine(layout.Root, "steam");
        var discord = Path.Combine(layout.Root, "discord");
        var bundled = Path.Combine(layout.Base, "bundled", "tampered");
        Directory.CreateDirectory(steam);
        Directory.CreateDirectory(discord);
        Directory.CreateDirectory(bundled);
        var set = new LauncherModuleSet();
        foreach (var directory in new[] { steam, discord })
        {
            var error = $"Module directory '{directory}' is outside the verified release image; refused.";
            set.Errors.Add(error);
            set.ReleaseRefusals.Add(new ModuleReleaseRefusal(
                directory,
                Path.GetFileName(directory),
                null,
                ReleaseInventoryStatus.OutsideReleaseRoot,
                ReleaseInventoryReason.OutsideReleaseRoot,
                error));
        }
        var bundledError = $"Module directory '{bundled}' does not match its release inventory entry; refused.";
        set.Errors.Add(bundledError);
        set.ReleaseRefusals.Add(new ModuleReleaseRefusal(
            bundled,
            "tampered",
            null,
            ReleaseInventoryStatus.Mismatch,
            ReleaseInventoryReason.TreeMismatch,
            bundledError));
        set.Errors.Add("Module 'broken' assembly 'Broken.dll' is missing.");
        set.Warnings.Add("Module 'odd' carries an unclassified assembly.");

        var output = new StringWriter();
        HostRuntime.ReportModuleDiagnostics(set, layout.Root, output);
        var text = output.ToString();

        text.Should().Contain(
            "module: warning: 2 module folders in the user module root were ignored because "
            + "they are not part of this release image or are incompatible. Run `rl module cleanup` "
            + "to review them.");
        text.Should().Contain($"module: {bundledError}");
        text.Should().Contain("module: Module 'broken' assembly 'Broken.dll' is missing.");
        text.Should().Contain("module: warning: Module 'odd' carries an unclassified assembly.");
        text.Should().NotContain($"module: Module directory '{steam}'")
            .And.NotContain($"module: Module directory '{discord}'");
    }

    [Fact]
    public void InventoryErrorsCollapseUserRefusalsButKeepTheAuditUnhealthy()
    {
        using var layout = new Layout();
        var first = Path.Combine(layout.Root, "steam");
        var second = Path.Combine(layout.Root, "discord");
        var set = new LauncherModuleSet();
        foreach (var directory in new[] { first, second })
        {
            var error = $"Module directory '{directory}' is outside the verified release image.";
            set.Errors.Add(error);
            set.ReleaseRefusals.Add(new ModuleReleaseRefusal(
                directory,
                Path.GetFileName(directory),
                null,
                ReleaseInventoryStatus.OutsideReleaseRoot,
                ReleaseInventoryReason.OutsideReleaseRoot,
                error));
        }
        set.Errors.Add("Other loader error.");

        var errors = ModuleReleaseRefusalSummary.ErrorsWithoutUserRootRefusals(
            set,
            layout.Root,
            out var ignored);

        ignored.Should().Be(2);
        errors.Should().ContainSingle(message =>
            message.Contains("2 module folders in the user module root were ignored"));
        errors.Should().Contain("Other loader error.");
        errors.Should().HaveCount(2);
    }

    private sealed class Layout : IDisposable
    {
        public Layout()
        {
            Base = Path.Combine(
                Path.GetTempPath(),
                "rook-module-startup-diagnostics",
                Guid.NewGuid().ToString("N"));
            Root = Path.Combine(Base, "modules");
            Directory.CreateDirectory(Base);
        }

        public string Base { get; }

        public string Root { get; }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(Base))
                    Directory.Delete(Base, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
