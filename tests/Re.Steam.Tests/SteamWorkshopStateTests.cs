using FluentAssertions;

namespace Re.Steam.Tests;

public sealed class SteamWorkshopStateTests : IDisposable
{
    private const uint RimWorld = 294100;

    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "re-steam-workshop-tests", Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void ReadsEveryRecordedItemWithItsPublicationStamp()
    {
        var primary = Path.Combine(_root, "steam");
        Library(primary);
        WorkshopManifest(primary, """
            "AppWorkshop"
            {
                "appid" "294100"
                "WorkshopItemsInstalled"
                {
                    "2557224146"
                    {
                        "size" "1048576"
                        "timeupdated" "1700000000"
                        "manifest" "111"
                    }
                    "1234567890"
                    {
                        "size" "2048"
                        "timeupdated" "1700000100"
                        "manifest" "222"
                    }
                }
            }
            """);

        var state = Environment(primary).WorkshopState(RimWorld);

        state.AppId.Should().Be(RimWorld);
        state.Items.Should().HaveCount(2);
        state.Find(2557224146)!.TimeUpdated.Should().Be(1700000000);
        state.Find(2557224146)!.Size.Should().Be(1048576);
        state.Find(1234567890)!.ManifestId.Should().Be(222);
        state.Find(42).Should().BeNull();
    }

    [Fact]
    public void PrefersTheSubscribedDetailsBlockWhenBothExist()
    {
        var primary = Path.Combine(_root, "steam");
        Library(primary);
        WorkshopManifest(primary, """
            "AppWorkshop"
            {
                "WorkshopItemsInstalled"
                {
                    "2557224146" { "size" "1" "timeupdated" "100" "manifest" "1" }
                }
                "WorkshopItemDetails"
                {
                    "2557224146" { "size" "2" "timeupdated" "200" "manifest" "2" }
                }
            }
            """);

        var state = Environment(primary).WorkshopState(RimWorld);

        state.Find(2557224146)!.TimeUpdated.Should().Be(200);
        state.Find(2557224146)!.Size.Should().Be(2);
    }

    [Fact]
    public void FindsAnItemInAnyLibraryNotOnlyTheFirst()
    {
        var primary = Path.Combine(_root, "steam");
        var second = Path.Combine(_root, "library");
        Library(primary);
        Directory.CreateDirectory(Path.Combine(primary, "steamapps", "workshop", "content", "294100"));
        var secondItems = Path.Combine(
            second, "steamapps", "workshop", "content", "294100", "2557224146", "About");
        Directory.CreateDirectory(secondItems);
        File.WriteAllText(Path.Combine(secondItems, "About.xml"), "<ModMetaData />");
        var path = Path.Combine(primary, "steamapps", "libraryfolders.vdf");
        File.WriteAllText(path, $$"""
            "libraryfolders"
            {
                "0" { "path" "{{primary.Replace("\\", "\\\\")}}" }
                "1" { "path" "{{second.Replace("\\", "\\\\")}}" }
            }
            """);

        var environment = Environment(primary);

        environment.WorkshopItem(RimWorld, 2557224146).Should().Be(
            Path.Combine(second, "steamapps", "workshop", "content", "294100", "2557224146"));
        environment.WorkshopItem(RimWorld, 999).Should().BeNull();
    }

    [Fact]
    public void AnAppWithoutAManifestIsAnEmptyState()
    {
        var primary = Path.Combine(_root, "steam");
        Library(primary);

        Environment(primary).WorkshopState(RimWorld).Items.Should().BeEmpty();
    }

    [Fact]
    public void AMalformedManifestIsEmptyRatherThanFatal()
    {
        var primary = Path.Combine(_root, "steam");
        Library(primary);
        WorkshopManifest(primary, "\"AppWorkshop\" { \"WorkshopItemsInstalled\" { ");

        var state = Environment(primary).WorkshopState(RimWorld);

        state.Items.Should().BeEmpty();
    }

    private static SteamEnvironment Environment(string primary)
    {
        var environment = SteamEnvironment.Discover(
            [RimWorld], new SteamDiscoveryOptions(Root: primary, Home: primary));
        environment.Should().NotBeNull();
        return environment!;
    }

    private void Library(string primary)
    {
        Directory.CreateDirectory(Path.Combine(primary, "steamapps"));
        var path = Path.Combine(primary, "steamapps", "libraryfolders.vdf");
        File.WriteAllText(path, $$"""
            "libraryfolders"
            {
                "0" { "path" "{{primary.Replace("\\", "\\\\")}}" }
            }
            """);
        File.WriteAllText(
            Path.Combine(primary, "steamapps", "appmanifest_294100.acf"),
            """
            "AppState"
            {
                "appid" "294100"
                "name" "RimWorld"
                "installdir" "RimWorld"
                "StateFlags" "4"
            }
            """);
    }

    private static void WorkshopManifest(string primary, string content)
    {
        var directory = Path.Combine(primary, "steamapps", "workshop");
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "appworkshop_294100.acf"), content);
    }
}
