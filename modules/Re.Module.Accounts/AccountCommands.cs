using Re.Abi;
using Re.Contracts.Commands;
using Re.Product;

namespace Re.Module.Accounts;

/// <summary>Starts an account login flow and presents interactive challenges through <c>IPrompt</c>.</summary>
[Command("re.accounts/account.login", Summary = "Sign in to an account",
    Execution = CommandExecution.LongRunning,
    Description =
        "Sign in to an account. Installed provider modules supply their own device-code flow; "
        + "'offline' records a local name.",
    Examples = new[]
    {
        "rl account login <provider>",
        "rl account login offline --name Steve",
    })]
public sealed class AccountLoginCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountLoginInput>(service, "account.login");

/// <summary>Input for account login; credentials are intentionally absent.</summary>
public sealed record AccountLoginInput(
    [property: Argument("provider", help:
        "Installed provider id, for example 'offline'.")]
    string Provider,
    [property: Option("--name", help:
        "Display name for an offline account. Offline accounts only.")]
    string? Name = null,
    [property: Option("--username", help:
        "Default username for a provider that asks for one; the prompt still owns the value.")]
    string? Username = null);

/// <summary>Starts a login flow with whichever installed provider advertises a capability.
/// Picks the lowest stable provider id when more than one matches and presents challenges
/// through <c>IPrompt</c> exactly like <see cref="AccountLoginCommand"/>.</summary>
[Command("re.accounts/account.login-capability", Summary = "Sign in with a provider for a capability",
    Execution = CommandExecution.LongRunning,
    Description =
        "Sign in to an account using the lowest-id installed provider that advertises the requested "
        + "capability. Prompts are the same as 'account login'.",
    Examples = new[] { "rl account login-capability <capability>" })]
public sealed class AccountLoginCapabilityCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountLoginCapabilityInput>(
        service, "account.login-capability");

/// <summary>Input for capability-based account login; credentials are intentionally absent.</summary>
public sealed record AccountLoginCapabilityInput(
    [property: Argument("capability", help:
        "Capability to sign in for, for example a game-session capability.")]
    string Capability,
    [property: Option("--username", help:
        "Default username for a provider that asks for one; the prompt still owns the value.")]
    string? Username = null);

/// <summary>Lists accounts without exposing credential handles or tokens.</summary>
[Payload(typeof(AccountListPayload))]
[Command("re.accounts/account.list", Summary = "List accounts",
    Examples = new[] { "rl account list" })]
public sealed class AccountListCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountListInput>(service, "account.list");

/// <summary>Input for account listing.</summary>
public sealed record AccountListInput();

/// <summary>Shows one account without exposing credential handles or tokens.</summary>
[Payload(typeof(AccountDetailPayload))]
[Command("re.accounts/account.show", Summary = "Show an account",
    Examples = new[] { "rl account show Steve" })]
public sealed class AccountShowCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountShowInput>(service, "account.show");

/// <summary>Input for showing an account.</summary>
public sealed record AccountShowInput(
    [property: Argument("account", help: "The account to show (id or display name).")]
    string Account);

/// <summary>Selects an account for the default consumer or one explicit consumer.</summary>
[Command("re.accounts/account.use", Summary = "Select an account",
    Examples = new[] { "rl account use Steve", "rl account use Steve --for game-id" })]
public sealed class AccountUseCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountUseInput>(service, "account.use");

/// <summary>Input for selecting an account.</summary>
public sealed record AccountUseInput(
    [property: Argument("account", help: "The account to select (id or display name).")]
    string Account,
    [property: Option("--for", help:
        "Consumer id to bind, such as a game module id. Defaults to the launcher-wide selection.")]
    string? For = null);

/// <summary>Refreshes one online account without exposing provider credentials.</summary>
[Command("re.accounts/account.refresh", Summary = "Refresh an account",
    Examples = new[] { "rl account refresh Steve" })]
public sealed class AccountRefreshCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountRefreshInput>(service, "account.refresh");

/// <summary>Input for explicit account refresh.</summary>
public sealed record AccountRefreshInput(
    [property: Argument("account", help: "The online account to refresh.")]
    string Account);

/// <summary>Deletes an account and its provider-owned credentials.</summary>
[Command("re.accounts/account.logout", Summary = "Sign out of an account",
    Examples = new[] { "rl account logout Steve" })]
public sealed class AccountLogoutCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountLogoutInput>(service, "account.logout");

/// <summary>Input for account logout.</summary>
public sealed record AccountLogoutInput(
    [property: Argument("account", help: "The account to sign out and remove.")]
    string Account);

/// <summary>Lists explicit per-consumer account bindings.</summary>
[Payload(typeof(LauncherAccountBindingsView))]
[Command("re.accounts/account.bindings", Summary = "Show account bindings per game",
    Examples = new[] { "rl account bindings" })]
public sealed class AccountBindingsCommand(IAccountOperations service)
    : ProductCommand<IAccountOperations, AccountBindingsInput>(service, "account.bindings");

/// <summary>Input for account binding inspection.</summary>
public sealed record AccountBindingsInput();

/// <summary>Adds all account commands to a plugin.</summary>
public static class AccountCommandRegistration
{
    /// <summary>Registers account commands.</summary>
    public static void AddAccountCommands(this IPluginBuilder builder)
    {
        builder.AddCommand<AccountLoginCommand, AccountLoginInput, ProductCommandResult>();
        builder.AddCommand<AccountLoginCapabilityCommand, AccountLoginCapabilityInput, ProductCommandResult>();
        builder.AddCommand<AccountListCommand, AccountListInput, ProductCommandResult>();
        builder.AddCommand<AccountShowCommand, AccountShowInput, ProductCommandResult>();
        builder.AddCommand<AccountUseCommand, AccountUseInput, ProductCommandResult>();
        builder.AddCommand<AccountRefreshCommand, AccountRefreshInput, ProductCommandResult>();
        builder.AddCommand<AccountLogoutCommand, AccountLogoutInput, ProductCommandResult>();
        builder.AddCommand<AccountBindingsCommand, AccountBindingsInput, ProductCommandResult>();
    }
}
