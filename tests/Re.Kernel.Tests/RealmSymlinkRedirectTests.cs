using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>A link inside a realm must not turn a granted target into a sealed or ungranted one.
/// The raw target passes the broker; the resolved path is the one the filesystem acts on.</summary>
public sealed class RealmSymlinkRedirectTests
{
    [Fact]
    public async Task AnAbsoluteSealPrefixIsEnforcedAgainstARealmRelativeWrite()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            Path.GetTempPath(), "re-realm-absolute-seal-" + Guid.NewGuid().ToString("n"));
        try
        {
            var world = Path.Combine(root, "world");
            var stage = Path.Combine(root, "stage");
            var store = Path.Combine(root, "store");
            Directory.CreateDirectory(Path.Combine(world, "saves"));
            var realm = new LocalRealm(
                world,
                stage,
                store,
                seals: [new Seal("fs", Path.Combine(world, "saves"), "user-owned saves")]);
            var broker = new CapabilityBroker(
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["fs"] = ["saves"],
                });
            var step = new StepEnvelope(
                new StepId("absolute-seal"),
                [new Effect("fs", "saves/world.dat", Write: true)],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload("test/write@1", new byte[] { 1 }));
            using var capability = await broker.IssueAsync(step, CancellationToken.None);

            var write = () => realm.WriteAsync(
                capability, step.Id, "saves/world.dat", new byte[] { 9 }, promised: null,
                CancellationToken.None);

            await write.Should().ThrowAsync<CapabilityRefusedException>()
                .Where(exception => exception.Diagnostic.Code == "realm.sealed");
            File.Exists(Path.Combine(world, "saves", "world.dat")).Should().BeFalse();
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public async Task AGrantedLinkCannotResolveIntoASealedFile()
    {
        if (!OperatingSystem.IsLinux())
            return;
        var root = Path.Combine(
            Path.GetTempPath(), "re-realm-link-" + Guid.NewGuid().ToString("n"));
        try
        {
            var world = Path.Combine(root, "world");
            var stage = Path.Combine(root, "stage");
            var store = Path.Combine(root, "store");
            Directory.CreateDirectory(Path.Combine(world, "mods"));
            Directory.CreateDirectory(Path.Combine(world, "saves"));
            var sealedFile = Path.Combine(world, "saves", "world.dat");
            File.WriteAllText(sealedFile, "sealed");
            File.CreateSymbolicLink(
                Path.Combine(world, "mods", "redirect"), "../saves/world.dat");
            var realm = new LocalRealm(world, stage, store, seals: [new Seal("fs", "saves", "sealed")]);
            var broker = new CapabilityBroker(
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["fs"] = ["mods"],
                },
                [new Seal("fs", "saves", "saves are user-owned")]);
            var step = new StepEnvelope(
                new StepId("redirect"),
                [new Effect("fs", "mods/redirect", Write: true)],
                Reversibility.Compensable,
                Interruptible: true,
                new Payload("test/write@1", new byte[] { 1, 2, 3 }));
            using var capability = await broker.IssueAsync(step, CancellationToken.None);

            var write = () => realm.WriteAsync(
                capability, step.Id, "mods/redirect", new byte[] { 9 }, promised: null,
                CancellationToken.None);

            await write.Should().ThrowAsync<CapabilityRefusedException>()
                .Where(exception => exception.Diagnostic.Code == "realm.sealed");
            File.ReadAllText(sealedFile).Should().Be("sealed");
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
