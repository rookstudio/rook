using System.Collections.Immutable;
using System.Text.Json;
using Re.Abi;
using Re.Application.Doctor;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.LauncherHost;

/// <summary>Host-side shim for one admitted guest module. It contains no module code: registration
/// contributes only host-owned proxies (game status reads a cached snapshot, plugin metadata and
/// dynamic command sources that dispatch fresh sandboxed workers per invocation).</summary>
internal sealed class GuestModuleShim(
    ModuleManifest manifest,
    GuestModuleSession session,
    GuestRegistrationResult registration) : ILauncherModule
{
    private readonly ModuleManifest _manifest = manifest;
    private readonly GuestModuleSession _session = session;
    private readonly GuestRegistrationResult _registration = registration;

    public string Id => _manifest.Id;

    public IReadOnlyList<ModuleCommandGroup> Groups => _registration.Snapshot.Groups;

    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var snapshot = _registration.Snapshot;
        var pluginIds = snapshot.Plugins
            .Select(plugin => plugin.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var plugin in snapshot.Plugins)
        {
            if (string.IsNullOrWhiteSpace(plugin.Id))
                throw new InvalidOperationException("A guest plugin has an empty identity.");
            builder.AddPlugin(new PluginId(plugin.Id), new GuestPluginProxy());
        }

        foreach (var game in snapshot.Games)
        {
            var proxy = GuestGameStatusProxyFactory.Create(_session, game);
            if (!string.IsNullOrWhiteSpace(game.OwnerPluginId)
                && pluginIds.Contains(game.OwnerPluginId))
            {
                builder.AddGame(proxy, new PluginId(game.OwnerPluginId));
            }
            else
            {
                builder.AddGame(proxy);
            }
        }

        if (snapshot.StatusProviders is { Count: > 0 } statusProviders)
        {
            if (statusProviders.Count > GuestContributionLimits.MaxStatusProviders)
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot declares too many status providers.");
            }
            var registry = builder.Services.Find<IGameStatusRegistry>()
                ?? throw new InvalidOperationException(
                    "The host module service bag has no game status registry for guest status providers.");
            var seenProviderIndexes = new HashSet<int>();
            foreach (var provider in statusProviders)
            {
                if (provider is null
                    || provider.Index < 0
                    || provider.Index >= GuestContributionLimits.MaxStatusProviders
                    || !seenProviderIndexes.Add(provider.Index))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot contains an invalid status provider descriptor.");
                }
                if (provider.TypeName is null
                    || provider.TypeName.Length > 128
                    || provider.TypeName.Any(char.IsControl))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot contains an invalid status provider type name.");
                }
                registry.AddProvider(new GuestGameStatusProviderProxy(_session, provider.Index));
            }
        }

        if (snapshot.DoctorProbes is { Count: > 0 } doctorProbes)
        {
            if (doctorProbes.Count > GuestContributionLimits.MaxDoctorProbes)
            {
                throw new InvalidOperationException(
                    "The guest registration snapshot declares too many doctor probes.");
            }
            var seenProbeIndexes = new HashSet<int>();
            foreach (var probe in doctorProbes)
            {
                if (probe is null
                    || probe.Index < 0
                    || probe.Index >= GuestContributionLimits.MaxDoctorProbes
                    || !seenProbeIndexes.Add(probe.Index))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot contains an invalid doctor probe descriptor.");
                }
                if (string.IsNullOrWhiteSpace(probe.Id)
                    || probe.Id.Length > GuestContributionLimits.MaxIdentityLength
                    || probe.Id.Any(char.IsControl)
                    || !Enum.IsDefined(probe.Area))
                {
                    throw new InvalidOperationException(
                        "The guest registration snapshot contains an invalid doctor probe identity.");
                }
                builder.AddDoctorProbe(new GuestDoctorProbeProxy(_session, probe));
            }
        }

        var dynamicRegistry = builder.Services.Find<DynamicCommandSourceRegistry>()
            ?? throw new InvalidOperationException(
                "The host module service bag has no dynamic command source registry.");
        var declaredRoots = new HashSet<string>(StringComparer.Ordinal);
        if (_manifest.IsGame)
        {
            foreach (var game in _manifest.Contributes?.Games ?? [])
                foreach (var root in game.Roots ?? [])
                    declaredRoots.Add(root);
        }
        foreach (var root in _manifest.Contributes?.CommandRoots ?? [])
            declaredRoots.Add(root);
        var groupNames = snapshot.Groups
            .Select(group => group.Name)
            .ToHashSet(StringComparer.Ordinal);

        var byPrefix = new Dictionary<string, List<(string PluginId, CommandDeclaration Declaration)>>(
            StringComparer.Ordinal);
        var seenCommandIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plugin in snapshot.Plugins)
        {
            foreach (var declaration in plugin.Commands)
            {
                var id = declaration.Id.Value;
                if (!seenCommandIds.Add(id))
                    throw new InvalidOperationException(
                        $"Guest command '{id}' is declared more than once.");
                if (!CommandPath.TryParse(id, out var prefix, out var segments, out var error)
                    || segments.IsDefaultOrEmpty)
                {
                    throw new InvalidOperationException(
                        $"Guest command '{id}' has an invalid id: {error ?? "no route path"}");
                }
                var first = segments[0];
                if (!groupNames.Contains(first))
                {
                    throw new InvalidOperationException(
                        $"Guest command '{id}' is outside its registered command groups.");
                }
                if (declaredRoots.Count > 0 && !declaredRoots.Contains(first))
                {
                    throw new InvalidOperationException(
                        $"Guest command '{id}' is outside the roots the manifest declares.");
                }
                if (!byPrefix.TryGetValue(prefix, out var commands))
                {
                    commands = [];
                    byPrefix[prefix] = commands;
                }
                commands.Add((plugin.Id, declaration));
            }
        }

        foreach (var (prefix, commands) in byPrefix.OrderBy(pair => pair.Key, StringComparer.Ordinal))
        {
            var source = new GuestDynamicCommandSource(
                _session,
                _manifest.Id,
                prefix,
                commands);
            dynamicRegistry.Add(source);
        }
    }
}

/// <summary>Host proxy for one guest-supplied dynamic status provider. Every
/// <see cref="ListAsync"/> dispatches a fresh worker invocation and returns host proxies for the
/// provider's current games, with capability and status metadata from that same read.</summary>
internal sealed class GuestGameStatusProviderProxy(
    GuestModuleSession session,
    int providerIndex) : IGameStatusProvider
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));

    internal int ProviderIndex { get; } = providerIndex;

    public async Task<IReadOnlyList<IGameStatus>> ListAsync(CancellationToken ct = default)
    {
        var entries = await _session.ListStatusProviderAsync(ProviderIndex, ct).ConfigureAwait(false);
        var games = new List<IGameStatus>(entries.Count);
        foreach (var entry in entries)
        {
            games.Add(GuestGameStatusProxyFactory.Create(
                _session,
                entry.Game,
                ProviderIndex,
                entry.Status));
        }
        return games;
    }
}

/// <summary>Host proxy for one guest doctor probe. Metadata comes from the registration snapshot;
/// each <see cref="InspectAsync"/> dispatches a fresh worker invocation.</summary>
internal sealed class GuestDoctorProbeProxy(
    GuestModuleSession session,
    GuestDoctorProbeSummary descriptor) : IDoctorProbe
{
    private readonly GuestModuleSession _session =
        session ?? throw new ArgumentNullException(nameof(session));
    private readonly GuestDoctorProbeSummary _descriptor =
        descriptor ?? throw new ArgumentNullException(nameof(descriptor));

    public string Id => _descriptor.Id;

    public DoctorArea Area => _descriptor.Area;

    public Task<IReadOnlyList<DoctorFinding>> InspectAsync(CancellationToken ct = default) =>
        _session.InspectDoctorProbeAsync(_descriptor.Index, ct);
}

/// <summary>Host proxy for one guest plugin's activation metadata. Commands are served by the
/// guest dynamic command source; this proxy keeps plugin state and origin visible to the host
/// plugin lifecycle.</summary>
internal sealed class GuestPluginProxy : IPlugin
{
    public void Configure(IPluginBuilder builder)
    {
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Host game-status proxy backed by the latest host-owned snapshot from the guest
/// registration worker. Passive status reads never launch a worker; optional capability members
/// dispatch fresh confined workers per call.</summary>
internal class GuestGameStatusProxy(GuestGameCapabilityCore core) : IGameStatus, IGuestCapabilityProxy
{
    public string Id => Core.GameId;

    public string DisplayName => Core.DisplayName;

    public GuestGameCapabilityCore Core { get; } = core;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(Core.InspectCached());
    }
}

/// <summary>Metadata and worker-call core shared by every capability proxy shape. Properties
/// come from the registration snapshot; interface methods start one fresh worker each.</summary>
internal sealed class GuestGameCapabilityCore
{
    private readonly GuestModuleSession _session;
    private readonly string _gameId;
    private readonly int? _providerIndex;
    private readonly GameStatus? _initialStatus;

    internal GuestGameCapabilityCore(
        GuestModuleSession session,
        GuestGameSummary summary,
        int? providerIndex = null,
        GameStatus? initialStatus = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        ArgumentNullException.ThrowIfNull(summary);
        _gameId = summary.Id;
        _providerIndex = providerIndex;
        _initialStatus = initialStatus;
        DisplayName = summary.DisplayName;
        RequiresCurrentVersion = summary.RequiresCurrentVersion;
        ExternalStores = summary.ExternalStores is { Count: > 0 } stores
            ? [.. stores]
            : [];
    }

    internal string GameId => _gameId;

    internal string DisplayName { get; }

    internal bool RequiresCurrentVersion { get; }

    internal IReadOnlyList<string> ExternalStores { get; }

    internal GameStatus InspectCached() =>
        _initialStatus ?? _session.StatusOrPlaceholder(_gameId);

    internal Task<GameUpdateCheck> UpdateCheckAsync(string? instanceId, CancellationToken ct) =>
        InvokeAsync<GameUpdateCheck>(GuestCapabilityNames.Update, "check", ct, instanceId);

    internal Task<GameUpdateResult> UpdateApplyAsync(GameUpdateRequest request, CancellationToken ct) =>
        InvokeAsync<GameUpdateResult>(GuestCapabilityNames.Update, "apply", ct, request);

    internal Task<GameVerifyResult> VerifyAsync(string? instanceId, CancellationToken ct) =>
        InvokeAsync<GameVerifyResult>(GuestCapabilityNames.Verify, "verify", ct, instanceId);

    internal Task<GameVerifyResult> RepairAsync(GameRepairRequest request, CancellationToken ct) =>
        InvokeAsync<GameVerifyResult>(GuestCapabilityNames.Verify, "repair", ct, request);

    internal Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId,
        CancellationToken ct) =>
        InvokeAsync<IReadOnlyList<DiagnosticSource>>(
            GuestCapabilityNames.Diagnostics, "listSources", ct, instanceId);

    internal Task<DiagnosticReport> DiagnoseAsync(DiagnosticRequest request, CancellationToken ct) =>
        InvokeAsync<DiagnosticReport>(GuestCapabilityNames.Diagnostics, "diagnose", ct, request);

    internal Task<IReadOnlyList<CaptureRoot>> ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct) =>
        InvokeAsync<IReadOnlyList<CaptureRoot>>(
            GuestCapabilityNames.Capture, "listRoots", ct, request);

    private async Task<T> InvokeAsync<T>(
        string capability,
        string method,
        CancellationToken ct,
        params object?[] arguments)
        where T : class
    {
        var elements = new JsonElement[arguments.Length];
        for (var index = 0; index < arguments.Length; index++)
        {
            elements[index] = JsonSerializer.SerializeToElement(
                arguments[index],
                arguments[index]?.GetType() ?? typeof(object),
                GuestModuleSession.JsonOptions);
        }

        var reply = await _session.InvokeGameCapabilityAsync(
                _gameId,
                capability,
                method,
                elements,
                ct,
                _providerIndex)
            .ConfigureAwait(false);
        if (!reply.Ok)
            throw MapFailure(reply, capability);
        if (reply.Value is not { } value || value.ValueKind == JsonValueKind.Null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest game capability '{capability}.{method}' returned no result.");
        }

        try
        {
            return value.Deserialize<T>(GuestModuleSession.JsonOptions)
                ?? throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest game capability '{capability}.{method}' returned an empty result.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest game capability '{capability}.{method}' result is invalid: {exception.Message}");
        }
    }

    private static Exception MapFailure(GuestHostCallReply reply, string capability)
    {
        var code = string.IsNullOrWhiteSpace(reply.ErrorCode)
            ? "game.capability-failed"
            : reply.ErrorCode;
        var message = string.IsNullOrWhiteSpace(reply.ErrorMessage)
            ? "The guest game capability failed."
            : reply.ErrorMessage;
        if ((capability is GuestCapabilityNames.Update or GuestCapabilityNames.Verify)
            && code.StartsWith("game-update.", StringComparison.Ordinal))
        {
            return new GameUpdateException(code, message);
        }
        if (string.Equals(capability, GuestCapabilityNames.Diagnostics, StringComparison.Ordinal)
            && code.StartsWith("diagnostics.", StringComparison.Ordinal))
        {
            return new DiagnosticException(code, message);
        }
        if (string.Equals(capability, GuestCapabilityNames.Capture, StringComparison.Ordinal)
            && code.StartsWith("captures.", StringComparison.Ordinal))
        {
            return new CaptureException(code, message);
        }
        return new GuestModuleFailure(code, message);
    }
}

/// <summary>Shared accessor used by the host-only default capability implementations.</summary>
internal interface IGuestCapabilityProxy
{
    GuestGameCapabilityCore Core { get; }
}

internal interface IGuestUpdateProxy : IGameUpdate, IGuestCapabilityProxy
{
    string IGameUpdate.GameId => Core.GameId;

    bool IGameUpdate.RequiresCurrentVersion => Core.RequiresCurrentVersion;

    Task<GameUpdateCheck> IGameUpdate.CheckAsync(string? instanceId, CancellationToken ct) =>
        Core.UpdateCheckAsync(instanceId, ct);

    Task<GameUpdateResult> IGameUpdate.ApplyAsync(
        GameUpdateRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.UpdateApplyAsync(request, ct);
    }
}

internal interface IGuestVerifyProxy : IGameVerify, IGuestCapabilityProxy
{
    string IGameVerify.GameId => Core.GameId;

    Task<GameVerifyResult> IGameVerify.VerifyAsync(string? instanceId, CancellationToken ct) =>
        Core.VerifyAsync(instanceId, ct);

    Task<GameVerifyResult> IGameVerify.RepairAsync(
        GameRepairRequest request,
        IProgress<GameUpdateProgress>? progress,
        CancellationToken ct)
    {
        // Progress updates are not streamed across the worker boundary; the result still returns.
        _ = progress;
        return Core.RepairAsync(request, ct);
    }
}

internal interface IGuestDiagnosticsProxy : IDiagnostics, IGuestCapabilityProxy
{
    string IDiagnostics.GameId => Core.GameId;

    Task<IReadOnlyList<DiagnosticSource>> IDiagnostics.ListSourcesAsync(
        string instanceId,
        CancellationToken ct) =>
        Core.ListSourcesAsync(instanceId, ct);

    Task<DiagnosticReport> IDiagnostics.DiagnoseAsync(
        DiagnosticRequest request,
        CancellationToken ct) =>
        Core.DiagnoseAsync(request, ct);
}

internal interface IGuestCaptureProxy : ICaptureSource, IGuestCapabilityProxy
{
    string ICaptureSource.GameId => Core.GameId;

    Task<IReadOnlyList<CaptureRoot>> ICaptureSource.ListRootsAsync(
        CaptureSourceRequest request,
        CancellationToken ct) =>
        Core.ListRootsAsync(request, ct);
}

internal interface IGuestExternalStoreProxy : IExternalStoreGame, IGuestCapabilityProxy
{
    IReadOnlyList<string> IExternalStoreGame.ExternalStores => Core.ExternalStores;
}

internal sealed class GuestGameStatusProxyU(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy
{
}

internal sealed class GuestGameStatusProxyV(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy
{
}

internal sealed class GuestGameStatusProxyUV(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy
{
}

internal sealed class GuestGameStatusProxyD(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy
{
}

internal sealed class GuestGameStatusProxyUD(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestDiagnosticsProxy
{
}

internal sealed class GuestGameStatusProxyVD(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy
{
}

internal sealed class GuestGameStatusProxyUVD(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy, IGuestDiagnosticsProxy
{
}

internal sealed class GuestGameStatusProxyC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyUC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyVC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyUVC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyDC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyUDC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestDiagnosticsProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyVDC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyUVDC(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestDiagnosticsProxy, IGuestCaptureProxy
{
}

internal sealed class GuestGameStatusProxyE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyVE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUVE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyDE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUDE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestDiagnosticsProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyVDE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUVDE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestDiagnosticsProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyVCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUVCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyDCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestDiagnosticsProxy, IGuestCaptureProxy,
      IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUDCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestDiagnosticsProxy,
      IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyVDCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestVerifyProxy, IGuestDiagnosticsProxy,
      IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

internal sealed class GuestGameStatusProxyUVDCE(GuestGameCapabilityCore core)
    : GuestGameStatusProxy(core), IGuestUpdateProxy, IGuestVerifyProxy,
      IGuestDiagnosticsProxy, IGuestCaptureProxy, IGuestExternalStoreProxy
{
}

/// <summary>Creates the one host proxy shape that implements exactly the guest game's
/// registration-snapshot capabilities.</summary>
internal static class GuestGameStatusProxyFactory
{
    internal static IGameStatus Create(
        GuestModuleSession session,
        GuestGameSummary summary,
        int? providerIndex = null,
        GameStatus? initialStatus = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(summary);
        var mask = 0;
        foreach (var capability in summary.Capabilities ?? [])
        {
            mask |= capability switch
            {
                GuestCapabilityNames.Update => 1,
                GuestCapabilityNames.Verify => 2,
                GuestCapabilityNames.Diagnostics => 4,
                GuestCapabilityNames.Capture => 8,
                GuestCapabilityNames.ExternalStore => 16,
                _ => 0,
            };
        }

        var core = new GuestGameCapabilityCore(session, summary, providerIndex, initialStatus);
        return mask switch
        {
            0 => new GuestGameStatusProxy(core),
            1 => new GuestGameStatusProxyU(core),
            2 => new GuestGameStatusProxyV(core),
            3 => new GuestGameStatusProxyUV(core),
            4 => new GuestGameStatusProxyD(core),
            5 => new GuestGameStatusProxyUD(core),
            6 => new GuestGameStatusProxyVD(core),
            7 => new GuestGameStatusProxyUVD(core),
            8 => new GuestGameStatusProxyC(core),
            9 => new GuestGameStatusProxyUC(core),
            10 => new GuestGameStatusProxyVC(core),
            11 => new GuestGameStatusProxyUVC(core),
            12 => new GuestGameStatusProxyDC(core),
            13 => new GuestGameStatusProxyUDC(core),
            14 => new GuestGameStatusProxyVDC(core),
            15 => new GuestGameStatusProxyUVDC(core),
            16 => new GuestGameStatusProxyE(core),
            17 => new GuestGameStatusProxyUE(core),
            18 => new GuestGameStatusProxyVE(core),
            19 => new GuestGameStatusProxyUVE(core),
            20 => new GuestGameStatusProxyDE(core),
            21 => new GuestGameStatusProxyUDE(core),
            22 => new GuestGameStatusProxyVDE(core),
            23 => new GuestGameStatusProxyUVDE(core),
            24 => new GuestGameStatusProxyCE(core),
            25 => new GuestGameStatusProxyUCE(core),
            26 => new GuestGameStatusProxyVCE(core),
            27 => new GuestGameStatusProxyUVCE(core),
            28 => new GuestGameStatusProxyDCE(core),
            29 => new GuestGameStatusProxyUDCE(core),
            30 => new GuestGameStatusProxyVDCE(core),
            _ => new GuestGameStatusProxyUVDCE(core),
        };
    }
}

/// <summary>Dynamic command source for one guest module command-prefix group. It keeps the
/// guest's original declaration ids and routes so the CLI path and next-action references stay
/// the same as an in-process module, while every execution starts a fresh confined worker.</summary>
internal sealed class GuestDynamicCommandSource : IGuestDynamicCommandSource
{
    private readonly GuestModuleSession _session;
    private readonly string _moduleId;
    private readonly string _prefix;
    private readonly IReadOnlyList<CommandDeclaration> _declarations;
    private readonly Dictionary<string, (string PluginId, CommandDeclaration Declaration)> _byId;

    internal GuestDynamicCommandSource(
        GuestModuleSession session,
        string moduleId,
        string prefix,
        IReadOnlyList<(string PluginId, CommandDeclaration Declaration)> commands)
    {
        _session = session;
        _moduleId = moduleId;
        _prefix = prefix;
        _declarations = [.. commands.Select(command => command.Declaration)];
        _byId = new Dictionary<string, (string, CommandDeclaration)>(StringComparer.Ordinal);
        foreach (var command in commands)
            _byId[command.Declaration.Id.Value] = command;
        Id = $"{moduleId}.guest.{prefix}";
    }

    public string Id { get; }

    public string CommandRoot => _prefix;

    public string ModuleId => _moduleId;

    public ValueTask<IReadOnlyList<CommandDeclaration>> GetCommandsAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return ValueTask.FromResult(_declarations);
    }

    public async ValueTask<object?> ExecuteAsync(
        DynamicCommandInvocation invocation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        if (!_byId.TryGetValue(invocation.CommandId, out var command))
        {
            return ProductCommandResult.Refusal(
                "command.not-found",
                $"Guest command '{invocation.CommandId}' is not available in this generation.");
        }

        try
        {
            var values = JsonSerializer.SerializeToElement(
                invocation.Values,
                GuestModuleSession.JsonOptions);
            var terminal = await _session.InvokeCommandAsync(
                    command.Declaration.Id.Value,
                    command.PluginId,
                    values,
                    invocation.RawTokens,
                    ct)
                .ConfigureAwait(false);
            return GuestCommandProjection.Project(terminal);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (GuestModuleFailure exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return ProductCommandResult.Refusal(
                "guest.failed",
                $"The sandboxed guest command failed: {exception.Message}");
        }
    }

    public ValueTask<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        DynamicCompletionRequest request,
        CancellationToken ct = default) =>
        ValueTask.FromResult<IReadOnlyList<CompletionCandidate>>([]);
}

/// <summary>Projects the guest command output JSON into the existing host result family so the
/// CLI terminal, machine envelope and next-action resolver consume it without knowing it came
/// from a worker.</summary>
internal static class GuestCommandProjection
{
    internal static object Project(string terminalEnvelope)
    {
        GuestHostCallReply reply;
        try
        {
            reply = GuestHostReplyCodec.Parse(terminalEnvelope);
        }
        catch (GuestHostProtocolException exception)
        {
            return ProductCommandResult.Refusal(
                "guest.invalid-result",
                $"The guest command result is invalid: {exception.Message}");
        }

        if (!reply.Ok)
        {
            return ProductCommandResult.Refusal(
                reply.ErrorCode ?? "guest.failed",
                reply.ErrorMessage ?? "The guest command failed.");
        }
        if (reply.Value is not { } value || value.ValueKind != JsonValueKind.Object)
        {
            return ProductCommandResult.Refusal(
                "guest.invalid-result",
                "The guest command returned no result object.");
        }

        GuestCommandOutputDto? output;
        try
        {
            output = value.Deserialize<GuestCommandOutputDto>(GuestModuleSession.JsonOptions);
        }
        catch (JsonException exception)
        {
            return ProductCommandResult.Refusal(
                "guest.invalid-result",
                $"The guest command output is invalid: {exception.Message}");
        }
        if (output is null)
        {
            return ProductCommandResult.Refusal(
                "guest.invalid-result",
                "The guest command output is empty.");
        }

        var fields = output.Fields ?? [];
        object? payload = null;
        if (output.Payload is { } payloadElement
            && payloadElement.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
        {
            payload = payloadElement.Clone();
        }
        var succeeded = output.Succeeded ?? true;
        return output.Kind switch
        {
            "none" => new ProductCommandResult(succeeded, fields, payload)
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            "richProductResult" => new RichProductResult(
                succeeded,
                fields,
                ParsePresentationView(output.Presentation),
                payload)
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            "fetchProductResult" => new FetchProductResult(
                succeeded,
                fields,
                ParseFetchView(output.Presentation),
                payload)
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            "productCommandResult" => new ProductCommandResult(succeeded, fields, payload)
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            "value" => new ProductCommandResult(succeeded, fields, payload ?? output.Value?.Clone())
            {
                SchemaVersion = output.SchemaVersion ?? LauncherContract.Version,
                Error = output.Error,
            },
            _ => ProductCommandResult.Refusal(
                "guest.invalid-result",
                $"The guest command returned unknown result kind '{output.Kind}'."),
        };
    }

    private static PresentationView ParsePresentationView(JsonElement? presentation)
    {
        if (presentation is not { ValueKind: JsonValueKind.Object } envelope
            || !envelope.TryGetProperty("kind", out var kind)
            || kind.ValueKind != JsonValueKind.String
            || !string.Equals(kind.GetString(), "view", StringComparison.Ordinal)
            || !envelope.TryGetProperty("view", out var view)
            || view.ValueKind != JsonValueKind.Object
            || !view.TryGetProperty("sections", out var sections)
            || sections.ValueKind != JsonValueKind.Array)
        {
            return new PresentationView([]);
        }

        var parsed = new List<PresentationSection>();
        foreach (var section in sections.EnumerateArray())
        {
            if (section.ValueKind != JsonValueKind.Object)
                continue;
            var sectionKind = section.TryGetProperty("kind", out var kindElement)
                && kindElement.ValueKind == JsonValueKind.String
                ? kindElement.GetString()
                : null;
            var title = section.TryGetProperty("title", out var titleElement)
                && titleElement.ValueKind == JsonValueKind.String
                ? titleElement.GetString()
                : null;
            PresentationSection? built = sectionKind switch
            {
                "fields" => new FieldsSection(ReadFields(section, "fields")) { Title = title },
                "table" => new TableSection(
                    ReadStrings(section, "tableColumns"),
                    ReadRows(section, "tableRows")) { Title = title },
                "cards" => new CardsSection(ReadCards(section)) { Title = title },
                _ => null,
            };
            if (built is not null)
                parsed.Add(built);
        }
        return new PresentationView(parsed);
    }

    private static FetchView ParseFetchView(JsonElement? presentation)
    {
        if (presentation is not { ValueKind: JsonValueKind.Object } envelope
            || !envelope.TryGetProperty("kind", out var kind)
            || kind.ValueKind != JsonValueKind.String
            || !string.Equals(kind.GetString(), "fetch", StringComparison.Ordinal)
            || !envelope.TryGetProperty("view", out var view))
        {
            throw new JsonException("The guest fetch presentation is malformed.");
        }
        return view.Deserialize<FetchView>(GuestModuleSession.JsonOptions)
            ?? throw new JsonException("The guest fetch presentation is empty.");
    }

    private static IReadOnlyList<PresentedField> ReadFields(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var fields) || fields.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<PresentedField>();
        foreach (var field in fields.EnumerateArray())
        {
            if (field.ValueKind != JsonValueKind.Object)
                continue;
            var label = field.TryGetProperty("label", out var labelElement)
                && labelElement.ValueKind == JsonValueKind.String
                ? labelElement.GetString() ?? string.Empty
                : string.Empty;
            var value = field.TryGetProperty("value", out var valueElement)
                ? ReadPresentedValue(valueElement)
                : new PresentedValue(null);
            result.Add(new PresentedField(label, value));
        }
        return result;
    }

    private static IReadOnlyList<PresentedCard> ReadCards(JsonElement parent)
    {
        if (!parent.TryGetProperty("cards", out var cards) || cards.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<PresentedCard>();
        foreach (var card in cards.EnumerateArray())
        {
            if (card.ValueKind != JsonValueKind.Object)
                continue;
            var title = card.TryGetProperty("title", out var titleElement)
                && titleElement.ValueKind == JsonValueKind.String
                ? titleElement.GetString() ?? string.Empty
                : string.Empty;
            var titleEmphasis = card.TryGetProperty("titleEmphasis", out var emphasisElement)
                ? ReadEmphasis(emphasisElement)
                : Emphasis.Neutral;
            var image = card.TryGetProperty("image", out var imageElement)
                ? ReadImage(imageElement)
                : null;
            result.Add(new PresentedCard(title, image, ReadFields(card, "fields"))
            {
                TitleEmphasis = titleEmphasis,
            });
        }
        return result;
    }

    private static IReadOnlyList<IReadOnlyList<PresentedValue>> ReadRows(
        JsonElement parent,
        string name)
    {
        if (!parent.TryGetProperty(name, out var rows) || rows.ValueKind != JsonValueKind.Array)
            return [];
        var result = new List<IReadOnlyList<PresentedValue>>();
        foreach (var row in rows.EnumerateArray())
        {
            if (row.ValueKind != JsonValueKind.Array)
                continue;
            result.Add([.. row.EnumerateArray().Select(ReadPresentedValue)]);
        }
        return result;
    }

    private static PresentedValue ReadPresentedValue(JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            return new PresentedValue(null);
        var text = element.TryGetProperty("text", out var textElement)
            && textElement.ValueKind == JsonValueKind.String
            ? textElement.GetString()
            : null;
        var emphasis = element.TryGetProperty("emphasis", out var emphasisElement)
            ? ReadEmphasis(emphasisElement)
            : Emphasis.Neutral;
        var image = element.TryGetProperty("image", out var imageElement)
            ? ReadImage(imageElement)
            : null;
        return new PresentedValue(text, emphasis) { Image = image };
    }

    private static Emphasis ReadEmphasis(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.String
            && Enum.TryParse<Emphasis>(element.GetString(), ignoreCase: true, out var emphasis))
        {
            return emphasis;
        }
        return Emphasis.Neutral;
    }

    private static ImageRef? ReadImage(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return null;
        try
        {
            return element.Deserialize<ImageRef>(GuestModuleSession.JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static IReadOnlyList<string> ReadStrings(JsonElement parent, string name)
    {
        if (!parent.TryGetProperty(name, out var values) || values.ValueKind != JsonValueKind.Array)
            return [];
        return
        [
            .. values.EnumerateArray()
                .Where(value => value.ValueKind == JsonValueKind.String)
                .Select(value => value.GetString() ?? string.Empty),
        ];
    }

    private sealed record GuestCommandOutputDto(
        string CommandId,
        string PluginId,
        string Kind,
        bool? Succeeded,
        int? SchemaVersion,
        IReadOnlyList<ResultField>? Fields,
        ProductError? Error,
        JsonElement? Payload,
        JsonElement? Presentation,
        JsonElement? Value);
}
