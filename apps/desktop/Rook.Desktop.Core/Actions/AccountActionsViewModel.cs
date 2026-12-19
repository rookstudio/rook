using Re.Accounts;
using Re.Product.Api;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.Core.Actions;

/// <summary>Typed effectful account journeys over the application API: binding selection, provider
/// sign-in with typed prompts, credential refresh and account removal. Account mutations publish
/// account state events consumed by the existing overview and state coordinator.</summary>
public sealed class AccountActionsViewModel
{
    private readonly IApplicationApi _api;
    private readonly OperationBoard _board;

    /// <summary>Creates the account action surface over the shared API and operation board.</summary>
    public AccountActionsViewModel(
        IApplicationApi api,
        OperationBoard board)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(board);
        _api = api;
        _board = board;
    }

    /// <summary>Creates a single-step consumer binding action with a write requirement that the
    /// host API validates through <c>SetAccountBindingAsync</c>.</summary>
    public SingleStepValueActionViewModel<AccountBinding> CreateBind(
        string consumerId,
        string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(consumerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        return new SingleStepValueActionViewModel<AccountBinding>(
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, ct) => _api.SetAccountBindingAsync(consumerId, accountId, grant, ct));
    }

    /// <summary>Creates a single-step provider sign-in action. Sign-in writes account state, may
    /// contact the provider and consumes credentials; its typed prompts flow through the shared
    /// operation board and global prompt queue. The host API validates the write, network and
    /// secret grant through <c>StartLoginAsync</c>.</summary>
    public SingleStepOperationActionViewModel<AccountLoginOutcome> CreateLogin(
        AccountLoginCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return new SingleStepOperationActionViewModel<AccountLoginOutcome>(
            _board,
            [EffectKind.Write, EffectKind.Network, EffectKind.Secret],
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.StartLoginAsync(command, grant, key, ct));
    }

    /// <summary>Creates a single-step credential refresh action. Refresh writes rotated credentials,
    /// may contact the provider and uses secret material. The host API validates the write, network
    /// and secret grant through <c>RefreshAccountAsync</c>.</summary>
    public SingleStepOperationActionViewModel<AccountRefreshOutcome> CreateRefresh(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        return new SingleStepOperationActionViewModel<AccountRefreshOutcome>(
            _board,
            [EffectKind.Write, EffectKind.Network, EffectKind.Secret],
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.RefreshAccountAsync(accountId, grant, key, ct));
    }

    /// <summary>Creates a single-step account removal action with a delete grant that the host API
    /// validates through <c>RemoveAccountAsync</c>.</summary>
    public SingleStepOperationActionViewModel<AccountRemoveOutcome> CreateRemove(string accountId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(accountId);
        return new SingleStepOperationActionViewModel<AccountRemoveOutcome>(
            _board,
            [EffectKind.Delete],
            hostEnforcesConsent: true,
            (grant, key, ct) => _api.RemoveAccountAsync(accountId, grant, key, ct));
    }
}
