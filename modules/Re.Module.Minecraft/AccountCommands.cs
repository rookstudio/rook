using Re.Abi;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Starts an account login flow and presents interactive challenges through <c>IPrompt</c>.</summary>
[Command("re.product/minecraft.account.login", Summary = "Sign in to a Minecraft account",
    Description =
        "Sign in to an account. 'microsoft' and 'elyby' run a device-code flow in your browser; "
        + "'offline' just records a local --name.",
    Examples = new[]
    {
        "rl minecraft account login microsoft",
        "rl minecraft account login elyby",
        "rl minecraft account login offline --name Steve",
    })]
public sealed class AccountLoginCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountLoginInput>(service, "account.login");

/// <summary>Input for account login; credentials are intentionally absent.</summary>
public sealed record AccountLoginInput(
    [property: Argument("provider", help:
        "Account type: 'microsoft' or 'elyby' to sign in to a real account, "
        + "or 'offline' for a local username.")]
    string Provider,
    [property: Option("--name", help:
        "Username for an offline account. Offline accounts only; ignored for online providers.")]
    string? Name = null);

/// <summary>Lists accounts without exposing credential handles or tokens.</summary>
[Command("re.product/minecraft.account.list", Summary = "List Minecraft accounts",
    Examples = new[] { "rl minecraft account list" })]
public sealed class AccountListCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountListInput>(service, "account.list");

/// <summary>Input for account listing.</summary>
public sealed record AccountListInput();

/// <summary>Shows one account without exposing credential handles or tokens.</summary>
[Command("re.product/minecraft.account.show", Summary = "Show a Minecraft account",
    Examples = new[] { "rl minecraft account show Steve" })]
public sealed class AccountShowCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountShowInput>(service, "account.show");

/// <summary>Input for showing an account.</summary>
public sealed record AccountShowInput(
    [property: Argument("account", help: "The account to show (id or username; Tab-completes)."),
        Completer(typeof(AccountCompleter))]
    string Account);

/// <summary>Selects the account used by default.</summary>
[Command("re.product/minecraft.account.use", Summary = "Select the default Minecraft account",
    Examples = new[] { "rl minecraft account use Steve" })]
public sealed class AccountUseCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountUseInput>(service, "account.use");

/// <summary>Input for selecting an account.</summary>
public sealed record AccountUseInput(
    [property: Argument("account", help: "The account to make the default (id or username; Tab-completes)."),
        Completer(typeof(AccountCompleter))]
    string Account);

/// <summary>Refreshes one Microsoft account without exposing provider credentials.</summary>
[Command("re.product/minecraft.account.refresh", Summary = "Refresh a Minecraft account",
    Examples = new[] { "rl minecraft account refresh Steve" })]
public sealed class AccountRefreshCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountRefreshInput>(service, "account.refresh");

/// <summary>Input for explicit account refresh.</summary>
public sealed record AccountRefreshInput(
    [property: Argument("account", help: "The Microsoft account to refresh (id or username; Tab-completes)."),
        Completer(typeof(AccountCompleter))]
    string Account);

/// <summary>Deletes an account and its provider-owned credentials.</summary>
[Command("re.product/minecraft.account.logout", Summary = "Sign out of a Minecraft account",
    Examples = new[] { "rl minecraft account logout Steve" })]
public sealed class AccountLogoutCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountLogoutInput>(service, "account.logout");

/// <summary>Input for account logout.</summary>
public sealed record AccountLogoutInput(
    [property: Argument("account", help: "The account to sign out and remove (id or username; Tab-completes)."),
        Completer(typeof(AccountCompleter))]
    string Account);

/// <summary>Adds all account commands to a plugin.</summary>
public static class AccountCommandRegistration
{
    /// <summary>Registers account commands.</summary>
    public static void AddAccountCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<AccountLoginCommand, AccountLoginInput, ProductCommandResult>();
        builder.AddCommand<AccountListCommand, AccountListInput, ProductCommandResult>();
        builder.AddCommand<AccountShowCommand, AccountShowInput, ProductCommandResult>();
        builder.AddCommand<AccountUseCommand, AccountUseInput, ProductCommandResult>();
        builder.AddCommand<AccountRefreshCommand, AccountRefreshInput, ProductCommandResult>();
        builder.AddCommand<AccountLogoutCommand, AccountLogoutInput, ProductCommandResult>();
    }
}
