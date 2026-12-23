using System.Security.Cryptography;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.VisualTree;
using FluentAssertions;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.App.Headless.Tests;

public sealed class DesktopModuleReviewTests
{
    [AvaloniaFact]
    public async Task Consent_is_bound_to_the_reviewed_private_library_and_expires_with_the_window()
    {
        using var temp = new TempDirectory();
        var root = temp.File("modules");
        var directory = Directory.CreateDirectory(Path.Combine(root, "sample")).FullName;
        var files = new Dictionary<string, string>();
        foreach (var file in new[] { "Sample.Shelf.Desktop.dll", "Sample.Controls.dll" })
        {
            var path = Path.Combine(directory, file);
            File.Copy(Path.Combine(AppContext.BaseDirectory, file), path);
            files[file] = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));
        }
        var page = new ModuleSurface("sample.queues", "Queues",
            [new SurfaceSection("sample.today", "Today", [new SurfaceItem("sample.item", "Artwork")])]);
        var offer = new DesktopViewOffer(page.Id, "Sample.Shelf.Queues", "Sample.Shelf.Desktop.dll", files, "publisher");
        var module = new ModuleInfo("sample", "1.0.0", "extension", "registry", "in-process", "user", root,
            directory, "Sample.Entry", "Sample.dll", true, "verified", [], [], [], [],
            new ModuleHealthState("sample", "loaded", [], new Dictionary<string,string>())) { DesktopView = offer };
        var audit = new ModuleAuditSummary(true, [], [], "none", "test", "", 0);
        var current = module;
        ScriptedApplicationApi Api() => new()
        {
            GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot([], surfaces: [page])),
            QueryModules = (_, _) => Task.FromResult(new ModulesPage([module], null, "gen-1", 0, "epoch-1",
                "strict", root, [], audit, [], [], true, WorkspaceTestData.At)),
            GetModule = (_, _) => Task.FromResult(new ModuleDetail(current, "strict", audit, [], true, "gen-1", 0)
            {
                DaemonEpoch = "epoch-1",
            }),
        };

        await using (var host = await UiTestHost.CreateAsync(Api(), temp: temp))
        {
            var window = host.Window!;
            var vm = host.ViewModel;
            await host.PumpUntilAsync(() => vm.SurfaceScreens.Count == 1);
            vm.SurfaceScreens.Single().Open.Execute(null);
            await host.PumpUntilAsync(() => vm.IsSurfaceActive);
            vm.HasNativeSurface.Should().BeFalse();
            vm.NavigateModulesCommand.Execute(null);
            await host.PumpUntilAsync(() => vm.Modules.HasLoadedInstalled);
            await vm.Modules.SelectModuleAsync("sample");
            var review = vm.DesktopViews;
            await host.PumpUntilAsync(() => review.IsOffered);
            var confirm = window.GetVisualDescendants().OfType<Button>().Single(b => b.Content as string == "Run view until exit");
            confirm.IsEffectivelyEnabled.Should().BeFalse();
            review.Identity.Should().Contain(files["Sample.Controls.dll"]);
            var changed = new Dictionary<string, string>(files) { ["Sample.Controls.dll"] = new string('a', 64) };
            current = module with { DesktopView = offer with { Files = changed } };
            review.Accepted = true;
            await review.Enable.ExecuteAsync();
            review.Status.Should().Contain("changed");
            review.Accepted.Should().BeFalse();
            vm.HasNativeSurface.Should().BeFalse();

            current = module;
            review.Accepted = true;
            confirm.IsEffectivelyEnabled.Should().BeTrue();
            await review.Enable.ExecuteAsync();
            review.Status.Should().NotContain("Could not");
            await host.PumpUntilAsync(() => vm.HasNativeSurface);
            var native = vm.NativeSurfaceView!;
            var buttons = native.GetVisualDescendants().OfType<Button>().ToArray();
            buttons.First().Focus(NavigationMethod.Directional);
            window.HandlePad(PadKey.Down);
            window.HandlePad(PadKey.Accept);
            await host.PumpAsync();
            var row = native.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Text == "Artwork");
            row.IsEffectivelyVisible.Should().BeTrue();
            window.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
            await host.PumpAsync();
            row.IsEffectivelyVisible.Should().BeFalse();
            var target = buttons.Last();
            var point = target.TranslatePoint(new Rect(target.Bounds.Size).Center, window)!.Value;
            window.MouseMove(point);
            window.MouseDown(point, MouseButton.Left);
            window.MouseUp(point, MouseButton.Left);
            await host.PumpAsync();
            row.IsEffectivelyVisible.Should().BeTrue();
        }
        await using var restarted = await UiTestHost.CreateAsync(Api(), temp: temp);
        await restarted.PumpUntilAsync(() => restarted.ViewModel.SurfaceScreens.Count == 1);
        restarted.ViewModel.SurfaceScreens.Single().Open.Execute(null);
        await restarted.PumpUntilAsync(() => restarted.ViewModel.IsSurfaceActive);
        restarted.ViewModel.HasNativeSurface.Should().BeFalse();
    }
}
