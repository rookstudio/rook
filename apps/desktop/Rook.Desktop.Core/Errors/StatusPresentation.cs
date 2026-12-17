using Re.Accounts;
using Re.Application;
using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Session;

namespace Rook.Desktop.Core.Errors;

/// <summary>Semantic tone consumed by a toolkit theme; Core never carries colors or brushes.</summary>
public enum StatusTone
{
    /// <summary>Neutral/in-progress state without a positive or negative claim.</summary>
    Neutral,

    /// <summary>Healthy, ready or completed state.</summary>
    Positive,

    /// <summary>Degraded, pending or attention-needed state.</summary>
    Warning,

    /// <summary>Failed, unavailable or blocking state.</summary>
    Error,
}

/// <summary>Maps domain status tokens and structured severities to semantic tones.</summary>
public static class StatusPresentation
{
    /// <summary>Maps an API severity token to a status tone.</summary>
    public static StatusTone FromSeverity(ApiSeverity severity) => severity switch
    {
        ApiSeverity.Info => StatusTone.Neutral,
        ApiSeverity.Warning => StatusTone.Warning,
        ApiSeverity.Error => StatusTone.Error,
        _ => StatusTone.Neutral,
    };

    /// <summary>Maps an operation lifecycle status to a status tone.</summary>
    public static StatusTone FromOperationStatus(OperationStatus status) => status switch
    {
        OperationStatus.Pending or OperationStatus.Running => StatusTone.Neutral,
        OperationStatus.Succeeded => StatusTone.Positive,
        OperationStatus.Failed => StatusTone.Error,
        OperationStatus.Canceled or OperationStatus.RecoveryRequired => StatusTone.Warning,
        _ => StatusTone.Neutral,
    };

    /// <summary>Maps a stable game install state token to a status tone.</summary>
    public static StatusTone FromInstallState(string? installState) => installState switch
    {
        LauncherGameInstallState.Installed => StatusTone.Positive,
        LauncherGameInstallState.Queued
            or LauncherGameInstallState.Installing
            or LauncherGameInstallState.UpdatePending => StatusTone.Warning,
        LauncherGameInstallState.Unavailable
            or LauncherGameInstallState.FilesCorrupt => StatusTone.Error,
        LauncherGameInstallState.Unknown or LauncherGameInstallState.NotInstalled => StatusTone.Neutral,
        _ => StatusTone.Neutral,
    };

    /// <summary>Maps readiness to a status tone.</summary>
    public static StatusTone FromReady(bool ready) => ready ? StatusTone.Positive : StatusTone.Warning;

    /// <summary>Maps an account health state token to a status tone.</summary>
    public static StatusTone FromAccountHealth(string? state) => state switch
    {
        AccountHealthStates.Fresh or AccountHealthStates.Offline => StatusTone.Positive,
        AccountHealthStates.Expiring => StatusTone.Warning,
        AccountHealthStates.Expired
            or AccountHealthStates.NeedsSignIn
            or AccountHealthStates.ProviderUnavailable
            or AccountHealthStates.CapabilityUnavailable => StatusTone.Error,
        _ => StatusTone.Neutral,
    };

    /// <summary>Maps a daemon connection state to a status tone.</summary>
    public static StatusTone FromDaemonConnection(DaemonConnectionState state) => state switch
    {
        DaemonConnectionState.Ready => StatusTone.Positive,
        DaemonConnectionState.Connecting => StatusTone.Neutral,
        DaemonConnectionState.Draining or DaemonConnectionState.RestartRequired => StatusTone.Warning,
        DaemonConnectionState.Unavailable => StatusTone.Error,
        _ => StatusTone.Neutral,
    };
}
