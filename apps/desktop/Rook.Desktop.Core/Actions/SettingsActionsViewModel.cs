using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Operations;

namespace Rook.Desktop.Core.Actions;

/// <summary>Typed effectful settings and local-identity journeys over the application API. Both
/// mutations pass their explicit single-step write grant to the host API, which validates it
/// before mutating durable state.</summary>
public sealed class SettingsActionsViewModel
{
    private readonly IApplicationApi _api;
    private readonly OperationBoard _board;

    /// <summary>Creates the settings action surface over the shared API and operation board.</summary>
    public SettingsActionsViewModel(
        IApplicationApi api,
        OperationBoard board)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentNullException.ThrowIfNull(board);
        _api = api;
        _board = board;
    }

    /// <summary>Creates a single-step setting update action with a write requirement that the host
    /// API validates through <c>SetSettingAsync</c>.</summary>
    public SingleStepValueActionViewModel<SettingView> CreateUpdateSetting(
        string key,
        string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        ArgumentNullException.ThrowIfNull(value);
        return new SingleStepValueActionViewModel<SettingView>(
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, ct) => _api.SetSettingAsync(key, value, grant, ct));
    }

    /// <summary>Creates a single-step local identity rename action with a write requirement that the
    /// host API validates through <c>RenameLocalIdentityAsync</c>.</summary>
    public SingleStepValueActionViewModel<LocalIdentity> CreateRenameIdentity(string displayName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        return new SingleStepValueActionViewModel<LocalIdentity>(
            [EffectKind.Write],
            hostEnforcesConsent: true,
            (grant, ct) => _api.RenameLocalIdentityAsync(displayName, grant, ct));
    }
}
