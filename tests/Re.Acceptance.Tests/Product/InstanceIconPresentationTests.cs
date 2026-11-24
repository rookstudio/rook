
using System.IO.Compression;
using FluentAssertions;
using Re.Abi;
using Re.Accounts;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.Host;
using Re.Testing;
using Re.Vocab.Core;
using CliApp = Re.Cli.App;

namespace Re.Acceptance.Tests.Product;

/// <summary>An icon-capable surface draws the instance list as a compact, scannable table — a lit
/// dot marks the selected instance and the icon is kept for the show, which renders the one instance
/// as an icon-beside-detail card — while the flat fields stay the machine-readable and plain truth.
/// These lock that an offline listing builds the rich table, colours the selected instance, keeps
/// flat-field parity with a machine-readable build, that show synthesizes a real icon on disk, and
/// that a pack import adopts the modpack's own bundled icon from a hand-built archive without a byte
/// of network.</summary>
public sealed class InstanceIconPresentationTests
{
    [Fact]
    public async Task ListBuildsAScannableTableOfInstances()
    {
        var store = new InMemoryStore();
        var iconDir = TempDir();
        var operations = await InstanceOperationsAsync(store, new CliApp.InstanceIconStore(iconDir));

        // Two names out of alphabetical order, so the table's own ordering is under test.
        var bravo = Id(await Create(operations, "Bravo", "1.20.1"));
        var alpha = Id(await Create(
            operations, "Alpha", "1.21.1", loader: LoaderKind.Fabric, loaderVersion: "0.15.11"));
        (await operations.ExecuteAsync("instance.use", new InstanceUseInput(alpha), Context, default))
            .Succeeded.Should().BeTrue();

        var result = await operations.ExecuteAsync(
            "instance.list", new InstanceListInput(), Context, default);

        var table = SingleTableSection(result, expectedTitle: "Instances");
        table.Columns.Should().Equal(" ", "Name", "Minecraft", "Loader", "Id");
        table.Rows.Should().HaveCount(2);
        // The selected instance leads, the rest follow by name; the icon lives in the show, so the
        // list carries no icon column.
        table.Rows.Select(row => row[1].Text).Should().ContainInOrder("Alpha", "Bravo");

        // A lit dot marks the selected instance and lights its name to match; the rest carry a blank
        // marker and a neutral name. The loader cell reads the pinned family, vanilla stays muted.
        var picked = table.Rows.Single(row => row[1].Text == "Alpha");
        picked[0].Text.Should().Be("●");
        picked[0].Emphasis.Should().Be(Emphasis.Positive);
        picked[1].Emphasis.Should().Be(Emphasis.Positive);
        picked[3].Text.Should().Be("Fabric 0.15.11");
        var other = table.Rows.Single(row => row[1].Text == "Bravo");
        other[0].Text.Should().Be(" ");
        other[1].Emphasis.Should().Be(Emphasis.Neutral);
        other[3].Text.Should().Be("vanilla");

        // A machine-readable build wires no icons: the result stays a plain one and its flat fields
        // are exactly the rich result's fields.
        var plain = await InstanceOperationsAsync(store, icons: null);
        var plainResult = await plain.ExecuteAsync(
            "instance.list", new InstanceListInput(), Context, default);
        plainResult.Should().NotBeAssignableTo<IRichlyPresentable>();
        result.Fields.Should().Equal(plainResult.Fields);

        // The list draws no icons, so the store may never have touched its directory offline.
        if (Directory.Exists(iconDir))
            Directory.Delete(iconDir, recursive: true);
    }

    [Fact]
    public async Task ShowRendersTheSingleInstanceAsACard()
    {
        var store = new InMemoryStore();
        var iconDir = TempDir();
        var operations = await InstanceOperationsAsync(store, new CliApp.InstanceIconStore(iconDir));
        var id = Id(await Create(operations, "Solo", "1.21.1"));
        (await operations.ExecuteAsync("instance.use", new InstanceUseInput(id), Context, default))
            .Succeeded.Should().BeTrue();

        var result = await operations.ExecuteAsync(
            "instance.show", new InstanceShowInput(id), Context, default);

        var cards = SingleCardsSection(result, expectedTitle: null);
        var card = cards.Should().ContainSingle().Subject;
        card.Title.Should().Be("Solo");
        card.TitleEmphasis.Should().Be(Emphasis.Positive);
        card.Image!.Role.Should().Be(ImageRole.Icon);
        card.Image.FallbackSeed.Should().Be(id);
        File.Exists(card.Image.Source).Should().BeTrue();
        Value(card, "Selected").Should().Be("yes");

        Directory.Delete(iconDir, recursive: true);
    }

    [Fact]
    public void ImportAdoptsTheBundledPackIconIntoTheInstanceSlot()
    {
        var iconDir = TempDir();
        var icons = new CliApp.InstanceIconStore(iconDir);
        var bundled = new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G', 1, 2, 3, 4, 5 };
        var archive = BuildArchive(("overrides/icon.png", bundled));
        try
        {
            icons.ExtractFromArchive("adopted", archive);

            var path = icons.PathFor("adopted");
            File.Exists(path).Should().BeTrue();
            // Byte-for-byte the archive's own icon, not a synthesized tile.
            File.ReadAllBytes(path).Should().Equal(bundled);

            icons.Remove("adopted");
            File.Exists(path).Should().BeFalse();
        }
        finally
        {
            File.Delete(archive);
            Directory.Delete(iconDir, recursive: true);
        }
    }

    [Fact]
    public void ImportWithoutABundledIconLeavesTheSlotForAFallback()
    {
        var iconDir = TempDir();
        var icons = new CliApp.InstanceIconStore(iconDir);
        var archive = BuildArchive(("modrinth.index.json", "{}"u8.ToArray()));
        try
        {
            icons.ExtractFromArchive("iconless", archive);

            // No bundled icon means nothing is written; a later read synthesizes a procedural one.
            File.Exists(icons.PathFor("iconless")).Should().BeFalse();
        }
        finally
        {
            File.Delete(archive);
            if (Directory.Exists(iconDir))
                Directory.Delete(iconDir, recursive: true);
        }
    }

    private static Task<ProductCommandResult> Create(
        IInstanceOperations operations,
        string name,
        string version,
        LoaderKind? loader = null,
        string? loaderVersion = null) =>
        operations.ExecuteAsync(
            "instance.create",
            new InstanceCreateInput(name, version, loader, loaderVersion),
            Context,
            default);

    private static async Task<IInstanceOperations> InstanceOperationsAsync(
        InMemoryStore store, CliApp.InstanceIconStore? icons)
    {
        var vault = new InMemorySecretVault();
        var host = new PluginHost(store, new InMemoryEvents(), new NoJobs(), vault);
        var accounts = TestAccounts.Attach(host, store, vault);
        host.AddPlugin(
            PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
        host.AddPlugin(
            CliApp.MinecraftProductPlugin.Id,
            new CliApp.MinecraftProductPlugin(
                accounts.Repository,
                accounts.Service,
                icons: icons),
            TrustLevel.Signed);
        await host.BuildAsync();
        return (IInstanceOperations)host.Services(CliApp.MinecraftProductPlugin.Id)
            .GetService(typeof(IInstanceOperations))!;
    }

    private static string BuildArchive(params (string Name, byte[] Bytes)[] entries)
    {
        var path = Path.Combine(Path.GetTempPath(), $"re-pack-{Guid.NewGuid():N}.mrpack");
        using var stream = File.Create(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
        foreach (var (name, bytes) in entries)
        {
            var entry = zip.CreateEntry(name);
            using var writer = entry.Open();
            writer.Write(bytes, 0, bytes.Length);
        }

        return path;
    }

    private static IReadOnlyList<PresentedCard> SingleCardsSection(
        ProductCommandResult result, string? expectedTitle)
    {
        var view = result.Should().BeAssignableTo<IRichlyPresentable>().Subject.Present();
        var section = view.Sections.Should().ContainSingle().Subject
            .Should().BeOfType<CardsSection>().Subject;
        section.Title.Should().Be(expectedTitle);
        return section.Cards;
    }

    private static TableSection SingleTableSection(
        ProductCommandResult result, string? expectedTitle)
    {
        var view = result.Should().BeAssignableTo<IRichlyPresentable>().Subject.Present();
        var section = view.Sections.Should().ContainSingle().Subject
            .Should().BeOfType<TableSection>().Subject;
        section.Title.Should().Be(expectedTitle);
        return section;
    }

    private static string Id(ProductCommandResult result) =>
        result.Fields.Single(field => field.Label == "Instance").Value!;

    private static string? Value(PresentedCard card, string label) =>
        card.Fields.Single(field => field.Label == label).Value.Text;

    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), $"re-icon-preview-{Guid.NewGuid():N}");

    // instance create/use/list/show never read the execution context, so a listing needs none.
    private static readonly IExecutionContext Context = new UnusedContext();

    private sealed class UnusedContext : IExecutionContext
    {
        public PluginId Caller => throw new NotSupportedException();
        public Microsoft.Extensions.Logging.ILogger Log => throw new NotSupportedException();
        public IJobs Jobs => throw new NotSupportedException();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services => throw new NotSupportedException();
    }

    private sealed class NoJobs : IJobs
    {
        public Task<T> RunAsync<T>(
            string title,
            Func<IJobContext, CancellationToken, Task<T>> work,
            CancellationToken ct = default) =>
            throw new NotSupportedException();
    }
}
