extern alias cliapp;

using System.Net;
using FluentAssertions;
using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.Host;
using Re.Kernel;
using Re.Testing;
using Re.Vocab.Core;
using CliApp = cliapp::Re.Cli.App;

namespace Re.Acceptance.Tests.Product;

/// <summary>A skin-capable surface draws the account list as a compact, scannable table — a lit dot
/// marks the active account and the face is kept for the show — while the one account of a show is a
/// skin-captioned card; the flat fields stay the machine-readable and plain truth throughout. These
/// lock that an offline listing builds the rich table without ever touching the texture network,
/// orders the active account first then by username, lights the selected account, and that show
/// renders the one account as a captioned card.</summary>
public sealed class AccountSkinPresentationTests
{
    [Fact]
    public async Task ListBuildsASkinTableForOfflineAccountsWithoutTouchingTheNetwork()
    {
        var accounts = new MinecraftAccountRepository(new InMemoryStore());
        var offline = new OfflineAccountOperations(accounts);
        // Two names out of alphabetical order, so the table's own ordering is under test.
        await offline.LoginAsync("offline", "Zed_Player");
        var pickedId = Id(await offline.LoginAsync("offline", "Aardvark"));
        (await offline.UseAsync(pickedId)).Succeeded.Should().BeTrue();

        var network = new CountingHandler();
        var operations = await AccountOperationsAsync(accounts, network);

        var result = await operations.ExecuteAsync(
            "account.list", new AccountListInput(), Context, CancellationToken.None);

        // An offline identity has no Mojang texture, so the listing never reaches the session server.
        network.Sends.Should().Be(0);

        var table = SingleTableSection(result, expectedTitle: "Accounts");
        table.Columns.Should().Equal(" ", "Username", "Provider", "UUID");
        table.Rows.Should().HaveCount(2);
        // The active account leads, the rest follow by username; the face lives in the show, so the
        // list carries no skin column.
        table.Rows.Select(row => row[1].Text).Should().ContainInOrder("Aardvark", "Zed_Player");
        table.Rows.Should().OnlyContain(row => row[2].Text == "offline");

        // A lit dot marks the selected account and lights its name to match; the rest carry a blank
        // marker and a neutral name.
        var picked = table.Rows.Single(row => row[1].Text == "Aardvark");
        picked[0].Text.Should().Be("●");
        picked[0].Emphasis.Should().Be(Emphasis.Positive);
        picked[1].Emphasis.Should().Be(Emphasis.Positive);
        var other = table.Rows.Single(row => row[1].Text == "Zed_Player");
        other[0].Text.Should().Be(" ");
        other[1].Emphasis.Should().Be(Emphasis.Neutral);

        // The rich view is an addition: the flat fields still say exactly what the plain path says.
        result.Fields.Should().Equal((await offline.ListAsync(CancellationToken.None)).Fields);
    }

    [Fact]
    public async Task ShowRendersTheSingleAccountAsASkinCaptionedCard()
    {
        var accounts = new MinecraftAccountRepository(new InMemoryStore());
        var offline = new OfflineAccountOperations(accounts);
        var id = Id(await offline.LoginAsync("offline", "Solo_Player"));
        (await offline.UseAsync(id)).Succeeded.Should().BeTrue();

        var network = new CountingHandler();
        var operations = await AccountOperationsAsync(accounts, network);

        var result = await operations.ExecuteAsync(
            "account.show", new AccountShowInput(id), Context, CancellationToken.None);

        network.Sends.Should().Be(0);
        var cards = SingleCardsSection(result, expectedTitle: null);
        var card = cards.Should().ContainSingle().Subject;
        // The one account reads as two panels: a captioned skin beside an "Account: <name>" detail.
        card.Title.Should().Be("Account: Solo_Player");
        card.TitleEmphasis.Should().Be(Emphasis.Positive);
        card.Image!.FallbackSeed.Should().Be(id);
        card.Image!.Caption.Should().Be("Skin");
        Value(card, "Username").Should().Be("Solo_Player");
        Value(card, "Selected").Should().Be("yes");

        result.Fields.Should().Equal((await offline.ShowAsync(id, CancellationToken.None)).Fields);
    }

    private static async Task<IAccountOperations> AccountOperationsAsync(
        MinecraftAccountRepository accounts, CountingHandler network)
    {
        var host = new PluginHost(
            new InMemoryStore(), new InMemoryEvents(), new NoJobs(), new InMemorySecretVault());
        host.AddPlugin(
            PlatformVocabularyPlugin.PluginId, new PlatformVocabularyPlugin(), TrustLevel.Trusted);
        var skins = new CliApp.MinecraftSkinCache(
            new HttpClient(network),
            Path.Combine(Path.GetTempPath(), $"re-skin-preview-{Guid.NewGuid():N}"));
        host.AddPlugin(
            CliApp.AccountProductPlugin.Id,
            new CliApp.AccountProductPlugin(accounts, skins: skins),
            TrustLevel.Signed);
        await host.BuildAsync();
        return (IAccountOperations)host.Services(CliApp.AccountProductPlugin.Id)
            .GetService(typeof(IAccountOperations))!;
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

    private static string Id(AccountOperationResult login) =>
        login.Fields.Single(field => field.Label == "Account").Value!;

    private static string? Value(PresentedCard card, string label) =>
        card.Fields.Single(field => field.Label == label).Value.Text;

    // account.list and account.show never read the execution context, so a listing needs none.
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

    // Fails the test loudly if a listing ever reaches the network, and counts sends either way.
    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Sends { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Sends++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        }
    }
}
