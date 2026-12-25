using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Actions;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.App.ViewModels;

public sealed partial class ShellWindowViewModel
{
    internal async Task<AccountsState?> GameAccountsAsync()
    {
        if (!IsGameActive || Workspace.Card is not { } game) return null;
        try
        {
            var state = await _shell.Session.Api.QueryAccountsAsync(new AccountsQuery(ConsumerId: Workspace.AccountConsumer));
            if (_disposed || !IsGameActive || Workspace.GameId != game.GameId) return null;
            if (!game.Facts.ContainsKey("account.session")) return state;
            bool Compatible(string id) => game.Facts.ContainsKey("account.provider." + id);
            return state with
            {
                Accounts = state.Accounts.Where(a => !a.Offline && Compatible(a.Provider)).ToArray(),
                Providers = state.Providers.Where(p => Compatible(p.Id)).ToArray(),
            };
        }
        catch (ApiException error)
        {
            await ReportErrorAsync(error);
            return null;
        }
    }

    internal void BindGameAccount(AccountSummary account)
    {
        if (LaunchBlocked || !IsGameActive || !Workspace.HasAccountPicker) return;
        var gameId = Workspace.GameId;
        var action = _shell.AccountActions.CreateBind(Workspace.AccountConsumer, account.Id);
        var dialog = ConsentDialogViewModel.ForSingleStepValue(action, _gate, CreateError,
            title: $"Use {account.Username}", description: $"Select this account for {Workspace.GameTitle}.");
        dialog.UseDirectAction("Select", EffectKind.Write);
        action.Changed += Changed;
        void Changed()
        {
            if (action.Phase != DesktopActionPhase.Succeeded) return;
            action.Changed -= Changed;
            _gate.Post(() =>
            {
                if (!_disposed && IsGameActive && Workspace.GameId == gameId) _ = Workspace.RefreshAsync();
            });
        }
        ShowConsentDialog(dialog);
    }

    internal void LoginGameAccount(LauncherAccountProvider provider)
    {
        if (LaunchBlocked || !IsGameActive || !Workspace.HasAccountPicker) return;
        var gameId = Workspace.GameId;
        var action = _shell.AccountActions.CreateLogin(new AccountLoginCommand(provider.Id));
        var dialog = ConsentDialogViewModel.ForSingleStepOperation(action, _gate, CreateError,
            title: $"Sign in with {provider.DisplayName}", description: $"Add an account for {Workspace.GameTitle}.");
        dialog.UseDirectAction("Sign in", EffectKind.Write, EffectKind.Network, EffectKind.Secret);
        dialog.OperationStarted += session => _ = OnSignedInAsync(session);
        ShowConsentDialog(dialog);
        async Task OnSignedInAsync(OperationSession session)
        {
            try { await session.WaitForTerminalAsync().ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (session.TypedOutcome is OperationOutcome<AccountLoginOutcome> { Value: { } login })
                _gate.Post(() =>
                {
                    if (Workspace.GameId == gameId) BindGameAccount(login.Account);
                });
        }
    }
}
