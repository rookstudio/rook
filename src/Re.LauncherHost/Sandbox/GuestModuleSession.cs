using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Application.Doctor;
using Re.Kernel.Contracts;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;
using Re.Vocab.Core;

namespace Re.LauncherHost;

/// <summary>Typed failure from one guest module dispatch. The code is a stable host or sandbox
/// refusal token; the message is bounded and safe to render.</summary>
internal sealed class GuestModuleFailure(string code, string message) : InvalidOperationException(message)
{
    internal string Code { get; } = string.IsNullOrWhiteSpace(code) ? "guest.failed" : code;
}

/// <summary>One admitted guest module's host-side execution session. Each operation launches a
/// fresh confined worker through the supervisor dispatcher; nothing from the guest assembly is
/// loaded into the launcher process.</summary>
internal sealed partial class GuestModuleSession
{
    internal static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private static readonly TimeSpan DefaultStorageBudgetCheckInterval = TimeSpan.FromSeconds(30);

    private readonly ISandboxModuleDispatcher _dispatcher;
    private readonly GuestHostServiceBridge _hostServices;
    private readonly ConcurrentDictionary<string, GameStatus> _statuses =
        new(StringComparer.Ordinal);
    private readonly JsonElement _bootstrapElement;
    private readonly string _bootstrapEnvelope;
    private readonly string _trustEvidence;
    private readonly TimeProvider _time;
    private readonly TimeSpan _storageBudgetCheckInterval;

    internal GuestModuleSession(
        ModuleManifest manifest,
        GuestBootstrapConfig bootstrap,
        SandboxGuestModule launch,
        ISandboxModuleDispatcher dispatcher,
        string trustEvidence,
        GuestHostServiceBridge hostServices,
        TimeProvider? time = null,
        TimeSpan? storageBudgetCheckInterval = null)
    {
        Manifest = manifest;
        Bootstrap = bootstrap;
        Launch = launch;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _hostServices = hostServices ?? throw new ArgumentNullException(nameof(hostServices));
        _trustEvidence = trustEvidence ?? string.Empty;
        _time = time ?? TimeProvider.System;
        var interval = storageBudgetCheckInterval ?? DefaultStorageBudgetCheckInterval;
        if (interval <= TimeSpan.Zero || interval == Timeout.InfiniteTimeSpan)
            throw new ArgumentOutOfRangeException(nameof(storageBudgetCheckInterval));
        _storageBudgetCheckInterval = interval;
        _bootstrapElement = ParseElement(bootstrap.ToJson());
        _bootstrapEnvelope = GuestHostReplyCodec.Serialize(
            new GuestHostCallReply(true, _bootstrapElement));
    }

    internal ModuleManifest Manifest { get; }

    internal string ModuleId => Manifest.Id;

    internal GuestBootstrapConfig Bootstrap { get; }

    internal SandboxGuestModule Launch { get; }

    internal string TrustEvidence => _trustEvidence;

    internal async Task<GuestRegistrationResult> RegisterAsync(CancellationToken ct)
    {
        var invocation = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?> { ["kind"] = "register" },
            JsonOptions);
        using var registrationStaging = new GuestRegistrationStaging();
        var terminal = await DispatchAsync(
                SandboxGuestOperations.Register,
                invocation,
                ct,
                registrationStaging: registrationStaging)
            .ConfigureAwait(false);
        var reply = ParseReply(terminal, "registration");
        if (!reply.Ok)
        {
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "registration.failed",
                reply.ErrorMessage ?? "The guest module returned no registration document.");
        }

        JsonElement? value = null;
        if (GuestRegistrationTransport.TryDecodeInline(
                reply.Value,
                out var inlineValue,
                out var inlineError))
        {
            if (inlineError is not null || inlineValue is null)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    inlineError ?? "The guest registration payload is invalid.");
            }
            value = inlineValue;
        }
        else if (registrationStaging.HasActivity)
        {
            if (!registrationStaging.TryTakeValue(reply.Value, out var stagedValue, out var transferError))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    transferError ?? "The guest registration transfer is invalid.");
            }
            value = stagedValue;
        }
        else
        {
            value = reply.Value;
        }

        if (value is not { } registrationValue
            || registrationValue.ValueKind != JsonValueKind.Object)
        {
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "registration.failed",
                reply.ErrorMessage ?? "The guest module returned no registration document.");
        }

        var registeredValue = registrationValue;

        GuestRegistrationSnapshot snapshot;
        try
        {
            snapshot = registeredValue.TryGetProperty("registration", out var registrationElement)
                ? registrationElement.Deserialize<GuestRegistrationSnapshot>(JsonOptions)
                    ?? throw new JsonException("Registration snapshot was null.")
                : throw new JsonException("Registration snapshot is missing.");
        }
        catch (JsonException exception)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                $"The guest registration snapshot is invalid: {exception.Message}");
        }

        if (snapshot.Games is null
            || snapshot.Groups is null
            || snapshot.Plugins is null
            || snapshot.StatusProviders is null
            || snapshot.DoctorProbes is null
            || snapshot.ContentSortProviders is null
            || snapshot.LaunchExtensions is null
            || snapshot.ShareGames is null
            || snapshot.ServerBrowsers is null
            || snapshot.NetplayGames is null
            || snapshot.Attachments is null
            || snapshot.RecordedContributions is null
            || snapshot.UnsupportedContributions is null)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot is missing a required collection.");
        }
        if (!string.Equals(snapshot.ModuleId, Manifest.Id, StringComparison.Ordinal))
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot module identity does not match the manifest.");
        }

        var declaredGameIds = (Manifest.Contributes?.Games ?? [])
            .Select(game => game.Id)
            .ToHashSet(StringComparer.Ordinal);
        var snapshotGameIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var game in snapshot.Games)
        {
            if (game is null)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest registration snapshot contains a null game.");
            }
            if (!snapshotGameIds.Add(game.Id))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest registration snapshot contains a duplicate game id.");
            }
            ValidateSummary(game);
        }
        if (!snapshotGameIds.SetEquals(declaredGameIds))
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot game list does not match the manifest declarations.");
        }

        var groupNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in snapshot.Groups)
        {
            if (group is null
                || string.IsNullOrWhiteSpace(group.Name)
                || group.Name.Length > 128
                || GuestJson.HasControl(group.Name)
                || !groupNames.Add(group.Name))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid command group.");
            }
        }

        var pluginIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var plugin in snapshot.Plugins)
        {
            if (plugin is null
                || string.IsNullOrWhiteSpace(plugin.Id)
                || plugin.Id.Length > 256
                || GuestJson.HasControl(plugin.Id)
                || !pluginIds.Add(plugin.Id)
                || plugin.Commands is null)
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid plugin descriptor.");
            }
            if (GuestPluginExportValidation.ValidatePluginSnapshot(plugin) is { } pluginError)
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    $"The guest registration snapshot plugin '{plugin.Id}' is invalid: {pluginError}");
            }
            foreach (var command in plugin.Commands)
            {
                if (command is null
                    || string.IsNullOrWhiteSpace(command.Id.Value)
                    || command.Id.Value.Length > 512)
                {
                    throw new GuestModuleFailure(
                        "registration.invalid",
                        "The guest registration snapshot contains an invalid command declaration.");
                }
            }
        }
        if (GuestExtensionPointValidation.ValidateModule(snapshot.Plugins) is { } moduleError)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                $"The guest registration snapshot contract metadata is invalid: {moduleError}");
        }

        var probeIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var probe in snapshot.DoctorProbes)
        {
            if (probe is null
                || string.IsNullOrWhiteSpace(probe.Id)
                || probe.Id.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(probe.Id)
                || !probeIds.Add(probe.Id))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid doctor probe descriptor.");
            }
        }

        if (snapshot.ContentSortProviders.Count > GuestContributionLimits.MaxContentSortProviders)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot declares too many content-sort providers.");
        }
        var contentSortIndexes = new HashSet<int>();
        var contentSortGameIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < snapshot.ContentSortProviders.Count; index++)
        {
            var provider = snapshot.ContentSortProviders[index];
            if (provider is null
                || provider.Index != index
                || provider.Index < 0
                || provider.Index >= GuestContributionLimits.MaxContentSortProviders
                || !contentSortIndexes.Add(provider.Index))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid content-sort provider descriptor.");
            }
            if (string.IsNullOrWhiteSpace(provider.GameId)
                || provider.GameId.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(provider.GameId)
                || !contentSortGameIds.Add(provider.GameId))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid content-sort provider game id.");
            }
        }

        if (snapshot.LaunchExtensions.Count > GuestContributionLimits.MaxLaunchExtensions)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot declares too many launch extensions.");
        }
        var launchExtensionIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < snapshot.LaunchExtensions.Count; index++)
        {
            var extension = snapshot.LaunchExtensions[index];
            if (extension is null
                || extension.Index != index
                || GuestPluginExportValidation.ValidateLaunchExtensionSummary(extension)
                    is { } extensionError
                || !launchExtensionIds.Add(extension.Id))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid launch extension descriptor.");
            }
        }

        var statuses = new Dictionary<string, GameStatus>(StringComparer.Ordinal);

        if (snapshot.ShareGames.Count > GuestContributionLimits.MaxShareGames)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot declares too many share adapters.");
        }
        var shareGameIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < snapshot.ShareGames.Count; index++)
        {
            var game = snapshot.ShareGames[index];
            if (game is null
                || game.Index != index
                || GuestContributionValidation.ValidateShareGameSummary(game) is { } error
                || !shareGameIds.Add(game.GameId))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid share adapter descriptor.");
            }
        }

        if (snapshot.ServerBrowsers.Count > GuestContributionLimits.MaxServerBrowsers)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot declares too many server browsers.");
        }
        var serverBrowserIds = new HashSet<string>(StringComparer.Ordinal);
        for (var index = 0; index < snapshot.ServerBrowsers.Count; index++)
        {
            var browser = snapshot.ServerBrowsers[index];
            if (browser is null
                || browser.Index != index
                || GuestContributionValidation.ValidateServerBrowserSummary(browser)
                    is { } error
                || !serverBrowserIds.Add(browser.GameId))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid server browser descriptor.");
            }
        }

        if (snapshot.NetplayGames.Count > GuestContributionLimits.MaxNetplayGames)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot declares too many netplay adapters.");
        }
        var netplayGameIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < snapshot.NetplayGames.Count; index++)
        {
            var game = snapshot.NetplayGames[index];
            if (game is null
                || game.Index != index
                || GuestContributionValidation.ValidateNetplayGameSummary(game)
                    is { } error
                || !netplayGameIds.Add(game.GameId))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid netplay adapter descriptor.");
            }
        }

        if (snapshot.Attachments.Count > GuestContributionLimits.MaxAttachments)
        {
            throw new GuestModuleFailure(
                "registration.invalid",
                "The guest registration snapshot declares too many plugin attachments.");
        }
        var attachmentIndexes = new HashSet<int>();
        for (var index = 0; index < snapshot.Attachments.Count; index++)
        {
            var attachment = snapshot.Attachments[index];
            if (attachment is null
                || attachment.Index != index
                || !attachmentIndexes.Add(attachment.Index)
                || GuestContributionValidation.ValidateAttachmentSummary(attachment)
                    is { } error
                || !pluginIds.Contains(attachment.PluginId))
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot contains an invalid attachment descriptor.");
            }
            var targetsExist = attachment.Kind switch
            {
                GuestAttachmentKinds.ShareGame => shareGameIds.Contains(attachment.TargetId!),
                GuestAttachmentKinds.ServerBrowser =>
                    serverBrowserIds.Contains(attachment.TargetId!),
                GuestAttachmentKinds.NetplayGame =>
                    netplayGameIds.Contains(attachment.TargetId!),
                GuestAttachmentKinds.Custom => attachment.TargetId is null,
                _ => false,
            };
            if (!targetsExist)
            {
                throw new GuestModuleFailure(
                    "registration.invalid",
                    "The guest registration snapshot attachment targets an undeclared contribution.");
            }
        }

        if (registeredValue.TryGetProperty("statuses", out var statusList)
            && statusList.ValueKind == JsonValueKind.Array)
        {
            foreach (var statusElement in statusList.EnumerateArray())
            {
                GameStatus? status;
                try
                {
                    status = statusElement.Deserialize<GameStatus>(JsonOptions);
                }
                catch (JsonException exception)
                {
                    throw new GuestModuleFailure(
                        "registration.invalid-status",
                        $"The guest game status is invalid: {exception.Message}");
                }
                if (status is null || string.IsNullOrWhiteSpace(status.Id))
                {
                    throw new GuestModuleFailure(
                        "registration.invalid-status",
                        "The guest module returned a game status without an identity.");
                }
                if (!snapshotGameIds.Contains(status.Id))
                {
                    throw new GuestModuleFailure(
                        "registration.invalid-status",
                        "The guest module returned a status for an undeclared game.");
                }
                if (!ValidStatus(status))
                {
                    throw new GuestModuleFailure(
                        "registration.invalid-status",
                        "The guest module returned an oversized or invalid game status.");
                }
                statuses[status.Id] = status;
                _statuses[status.Id] = status;
            }
        }

        return new GuestRegistrationResult(snapshot, statuses);
    }

    internal void EnsureGrantedReadablePath(
        string? path,
        bool directory,
        string label)
    {
        if (string.IsNullOrWhiteSpace(path)
            || path.Length > 4096
            || GuestJson.HasControl(path)
            || !Path.IsPathFullyQualified(path))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {label} path is missing or not absolute.");
        }

        var full = Path.GetFullPath(path);
        if (!GuestSandboxRules.TryResolveNoSymlink(full))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {label} path contains a symbolic link.");
        }
        if (!directory && Directory.Exists(full))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {label} path is a directory, not a file.");
        }
        if (directory && File.Exists(full))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {label} path is a file, not a directory.");
        }

        foreach (var grant in Launch.Grants.Roots)
        {
            if (!string.Equals(grant.Access, "read", StringComparison.Ordinal)
                && !string.Equals(grant.Access, "write", StringComparison.Ordinal))
            {
                continue;
            }
            if (IsUnderResolvedGrantRootPath(grant.Name, full))
                return;
        }

        // State and cache roots are module-owned writable areas, so game diagnostic, capture and
        // save results under them are legitimate results of a read operation. Symlink components
        // and path-type mismatches were already rejected above.
        foreach (var root in Launch.ResolvedWritableRoots.Values
                     .Concat(Launch.HostWritableRoots))
        {
            if (string.IsNullOrWhiteSpace(root) || !GuestSandboxRules.TryResolveNoSymlink(root))
                continue;
            var fullRoot = Path.GetFullPath(root);
            if (Directory.Exists(fullRoot) && IsContainedUnder(fullRoot, full))
                return;
        }

        throw new GuestModuleFailure(
            "guest.invalid-result",
            $"The guest {label} path is outside the module's granted roots.");
    }

    private bool IsUnderResolvedGrantRootPath(string grantName, string full)
    {
        if (Launch.ResolvedRoots.TryGetValue(grantName, out var root)
            && IsUnderResolvedRoot(root, full))
        {
            return true;
        }
        if (Launch.ResolvedAdditionalRoots.TryGetValue(grantName, out var additional)
            && additional is not null)
        {
            foreach (var additionalRoot in additional)
            {
                if (IsUnderResolvedRoot(additionalRoot, full))
                    return true;
            }
        }
        return false;
    }

    private static bool IsUnderResolvedRoot(string? root, string full)
    {
        if (string.IsNullOrWhiteSpace(root) || !GuestSandboxRules.TryResolveNoSymlink(root))
            return false;
        var fullRoot = Path.GetFullPath(root);
        return Directory.Exists(fullRoot) && IsContainedUnder(fullRoot, full);
    }

    internal static bool IsContainedUnder(string root, string path) =>
        GuestSandboxRules.IsContainedUnder(root, path);

    private static bool ValidStatus(GameStatus status) =>
        status.DisplayName is not { Length: > GuestContributionLimits.MaxDisplayNameLength }
        && status.DisplayName?.Any(char.IsControl) != true
        && status.Summary is not { Length: > 1024 }
        && status.Summary?.Any(char.IsControl) != true
        && status.Steps is not { Count: > 64 };

    internal GameStatus? CachedStatus(string gameId) => _statuses.GetValueOrDefault(gameId);

    internal async Task<GameStatus> InspectGameAsync(string gameId, CancellationToken ct)
    {
        var request = new Dictionary<string, object?> { ["gameId"] = gameId };
        var invocation = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = "status",
                ["request"] = request,
            },
            JsonOptions);
        var terminal = await DispatchAsync(SandboxGuestOperations.Status, invocation, ct)
            .ConfigureAwait(false);
        var reply = ParseReply(terminal, "game status");
        if (reply.Value is not { } value)
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "game.inspect-failed",
                reply.ErrorMessage ?? "The guest module returned no game status.");
        GameStatus status;
        try
        {
            status = value.Deserialize<GameStatus>(JsonOptions)
                ?? throw new JsonException("Game status was null.");
        }
        catch (JsonException exception)
        {
            throw new GuestModuleFailure(
                "game.status-invalid",
                $"The guest game status is invalid: {exception.Message}");
        }
        if (!string.Equals(status.Id, gameId, StringComparison.Ordinal))
        {
            throw new GuestModuleFailure(
                "game.status-invalid",
                "The guest game status identity does not match the requested game.");
        }
        if (!ValidStatus(status))
            throw new GuestModuleFailure("game.status-invalid", "The guest returned an invalid game status.");
        _statuses[status.Id] = status;
        return status;
    }

    internal async Task<string> InvokeCommandAsync(
        string commandId,
        string pluginId,
        JsonElement values,
        IReadOnlyList<string> rawTokens,
        CancellationToken ct,
        GuestDispatchConsent? consent = null)
    {
        var request = new Dictionary<string, object?>
        {
            ["commandId"] = commandId,
            ["pluginId"] = pluginId,
            ["values"] = values,
        };
        if (rawTokens.Count > 0)
            request["rawTokens"] = rawTokens;
        var invocation = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = "command",
                ["request"] = request,
            },
            JsonOptions);
        return await DispatchAsync(SandboxGuestOperations.Command, invocation, ct, consent)
            .ConfigureAwait(false);
    }

    internal async Task<StorageBoundaryDeclaration> DescribeStorageBoundaryAsync(
        string pluginId,
        EntityRef subject,
        CancellationToken ct)
    {
        EnsurePluginExportPluginId(pluginId);
        EnsurePluginExportSubject(subject);
        var reply = await InvokePluginExportAsync(
                new GuestPluginExportInvocation(
                    pluginId,
                    GuestPluginExportNames.StorageBoundary,
                    "describe",
                    subject),
                ct)
            .ConfigureAwait(false);
        var declaration = DeserializeStrict<StorageBoundaryDeclaration>(
            reply.Value,
            "storage boundary");
        EnsurePluginExportResult(
            GuestPluginExportValidation.ValidateStorageBoundaryDeclaration(
                declaration, Launch.ResolvedRoots.ContainsKey("kernel-world")));
        if (ValidateStorageBoundaryGrantScope(declaration) is { } scopeError)
            throw new GuestModuleFailure("guest.invalid-result", scopeError);
        return declaration;
    }

    internal async Task<LaunchDescription> DescribeLaunchableAsync(
        string pluginId,
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        EnsurePluginExportPluginId(pluginId);
        EnsurePluginExportSubject(subject);
        if (GuestPluginExportValidation.ValidateLaunchRequest(request) is { } requestError)
            throw new GuestModuleFailure("request.invalid", requestError);
        var reply = await InvokePluginExportAsync(
                new GuestPluginExportInvocation(
                    pluginId,
                    GuestPluginExportNames.Launchable,
                    "describe",
                    subject,
                    Request: request),
                ct)
            .ConfigureAwait(false);
        var description = DeserializeStrict<LaunchDescription>(
            reply.Value,
            "launch description");
        EnsurePluginExportResult(
            GuestPluginExportValidation.ValidateLaunchDescription(description));
        EnsurePluginExportResult(ValidateLaunchGrantScope(description));
        return description;
    }

    internal async Task<ProcessOutcome> StartLaunchableAsync(
        string pluginId,
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        EnsurePluginExportPluginId(pluginId);
        EnsurePluginExportSubject(subject);
        if (GuestPluginExportValidation.ValidateLaunchRequest(request) is { } requestError)
            throw new GuestModuleFailure("request.invalid", requestError);
        if (GuestPluginExportValidation.ValidateLaunchDescription(approved) is { } approvedError)
            throw new GuestModuleFailure("request.invalid", approvedError);
        if (ValidateLaunchGrantScope(approved) is { } approvedScopeError)
            throw new GuestModuleFailure("request.invalid", approvedScopeError);
        ArgumentNullException.ThrowIfNull(starter);

        var tracker = new TrackingProcessStarter(starter);
        var token = _hostServices.RegisterProcessStarter(tracker);
        try
        {
            var reply = await InvokePluginExportAsync(
                    new GuestPluginExportInvocation(
                        pluginId,
                        GuestPluginExportNames.Launchable,
                        "start",
                        subject,
                        Request: request,
                        Approved: approved,
                        StarterToken: token),
                    ct)
                .ConfigureAwait(false);
            var outcome = DeserializeStrict<ProcessOutcome>(
                reply.Value,
                "process outcome");
            EnsurePluginExportResult(
                GuestPluginExportValidation.ValidateProcessOutcome(outcome));
            if (tracker.Outcome is { } actual)
                return actual;
            if (outcome.Started)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest launch reported a started process without reaching the host process boundary.");
            }

            return outcome;
        }
        finally
        {
            _hostServices.UnregisterProcessStarter(token);
        }
    }

    internal async Task<SnapshotPlan> DescribeSnapshotableAsync(
        string pluginId,
        EntityRef subject,
        CancellationToken ct)
    {
        EnsurePluginExportPluginId(pluginId);
        EnsurePluginExportSubject(subject);
        var reply = await InvokePluginExportAsync(
                new GuestPluginExportInvocation(
                    pluginId,
                    GuestPluginExportNames.Snapshotable,
                    "describe",
                    subject),
                ct)
            .ConfigureAwait(false);
        var plan = DeserializeStrict<GuestSnapshotPlanDto>(reply.Value, "snapshot plan");
        EnsurePluginExportResult(GuestPluginExportValidation.ValidateSnapshotPlanDto(plan));
        var snapshot = plan.ToPlan();
        EnsurePluginExportResult(ValidateSnapshotGrantScope(snapshot));
        return snapshot;
    }

    internal async Task<IReadOnlyList<SettingField>> DescribePresentableAsync(
        string pluginId,
        EntityRef subject,
        CancellationToken ct)
    {
        EnsurePluginExportPluginId(pluginId);
        EnsurePluginExportSubject(subject);
        var reply = await InvokePluginExportAsync(
                new GuestPluginExportInvocation(
                    pluginId,
                    GuestPluginExportNames.Presentable,
                    "describe",
                    subject),
                ct)
            .ConfigureAwait(false);
        var fields = DeserializeStrict<List<SettingField>>(reply.Value, "setting fields");
        EnsurePluginExportResult(GuestPluginExportValidation.ValidateSettingFields(fields));
        return fields;
    }

    /// <summary>Dispatches one fresh confined worker invocation of a guest launch extension's
    /// <see cref="ILaunchExtension.ExtendAsync"/> phase and validates the returned description.</summary>
    internal async Task<LaunchDescription> ExtendLaunchExtensionAsync(
        int launchExtensionIndex,
        LaunchExtensionContext context,
        LaunchDescription description,
        CancellationToken ct)
    {
        var reply = await InvokeLaunchExtensionAsync(
                launchExtensionIndex,
                "extend",
                context,
                description,
                ct)
            .ConfigureAwait(false);
        var extended = DeserializeStrict<LaunchDescription>(reply.Value, "launch description");
        EnsurePluginExportResult(
            GuestPluginExportValidation.ValidateLaunchDescription(extended));
        return extended;
    }

    /// <summary>Dispatches one fresh confined worker invocation of a guest launch extension's
    /// effectful <see cref="ILaunchExtension.PrepareAsync"/> phase after explicit approval.</summary>
    internal async Task PrepareLaunchExtensionAsync(
        int launchExtensionIndex,
        LaunchExtensionContext context,
        LaunchDescription approved,
        CancellationToken ct)
    {
        var reply = await InvokeLaunchExtensionAsync(
                launchExtensionIndex,
                "prepare",
                context,
                approved,
                ct)
            .ConfigureAwait(false);
        if (reply.Value is not { } value || value.ValueKind != JsonValueKind.True)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest launch extension prepare result is not true.");
        }
    }

    private async Task<GuestHostCallReply> InvokeLaunchExtensionAsync(
        int launchExtensionIndex,
        string method,
        LaunchExtensionContext context,
        LaunchDescription description,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (launchExtensionIndex < 0
            || launchExtensionIndex >= GuestContributionLimits.MaxLaunchExtensions)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                "Guest launch extension index is out of range.");
        }
        if (method is not ("extend" or "prepare"))
            throw new GuestModuleFailure("request.invalid", "Guest launch extension method is invalid.");
        if (GuestPluginExportValidation.ValidateLaunchExtensionContext(context) is { } contextError)
            throw new GuestModuleFailure("request.invalid", contextError);
        if (GuestPluginExportValidation.ValidateLaunchDescription(description) is { } descriptionError)
            throw new GuestModuleFailure("request.invalid", descriptionError);

        var request = new GuestLaunchExtensionInvocation(
            launchExtensionIndex,
            method,
            context,
            description);
        var requestElement = JsonSerializer.SerializeToElement(request, JsonOptions);
        var spec = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = "launch-extension",
                ["request"] = requestElement,
            },
            JsonOptions);
        try
        {
            _ = GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, spec));
        }
        catch (ArgumentException)
        {
            throw new GuestModuleFailure(
                "request.too-large",
                "The guest launch extension request exceeds the bounded invocation size.");
        }

        var terminal = await DispatchAsync(SandboxGuestOperations.Status, spec, ct)
            .ConfigureAwait(false);
        var reply = ParseReply(terminal, "launch extension");
        if (!reply.Ok)
        {
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "launch-extension.failed",
                reply.ErrorMessage ?? "The guest launch extension failed.");
        }

        return reply;
    }

    private async Task<GuestHostCallReply> InvokePluginExportAsync(
        GuestPluginExportInvocation invocation,
        CancellationToken ct)
    {
        var request = JsonSerializer.SerializeToElement(invocation, JsonOptions);
        var spec = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = "plugin-export",
                ["request"] = request,
            },
            JsonOptions);
        try
        {
            _ = GuestHostReplyCodec.Serialize(new GuestHostCallReply(true, spec));
        }
        catch (ArgumentException)
        {
            throw new GuestModuleFailure(
                "request.too-large",
                "The plugin export request exceeds the bounded invocation size.");
        }

        using var staging = invocation.Capability == GuestPluginExportNames.Reconcilable
            ? new GuestRegistrationStaging(GuestReconciliationPlan.MaxBytes)
            : null;
        var terminal = await DispatchAsync(
                SandboxGuestOperations.Status, spec, ct, registrationStaging: staging,
                waitsForProcess: invocation.StarterToken is not null)
            .ConfigureAwait(false);
        var reply = ParseReply(terminal, "plugin export");
        if (!reply.Ok)
        {
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "plugin-export.failed",
                reply.ErrorMessage ?? "The guest plugin export failed.");
        }

        if (staging is { HasActivity: true })
        {
            if (!staging.TryTakeValue(reply.Value, out var value, out var error))
                throw new GuestModuleFailure("guest.invalid-result", error ?? "Incomplete installation plan.");
            return reply with { Value = value };
        }
        return reply;
    }

    private static void EnsurePluginExportPluginId(string pluginId)
    {
        if (string.IsNullOrWhiteSpace(pluginId)
            || pluginId.Length > GuestContributionLimits.MaxIdentityLength
            || GuestJson.HasControl(pluginId))
        {
            throw new GuestModuleFailure("request.invalid", "Guest plugin id is invalid.");
        }
    }

    private static void EnsurePluginExportSubject(EntityRef subject)
    {
        if (GuestPluginExportValidation.ValidateEntityRef(subject, "subject") is { } error)
            throw new GuestModuleFailure("request.invalid", error);
    }

    private static void EnsurePluginExportResult(string? error)
    {
        if (error is not null)
            throw new GuestModuleFailure("guest.invalid-result", error);
    }

    private static T DeserializeStrict<T>(JsonElement? value, string label)
        where T : class
    {
        if (value is not { } element || element.ValueKind == JsonValueKind.Null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest plugin returned no {label}.");
        }
        try
        {
            return element.Deserialize<T>(GuestJson.StrictOptions)
                ?? throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest plugin returned an empty {label}.");
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest plugin {label} result is invalid: {BoundText(exception.Message)}");
        }
    }

    private string? ValidateStorageBoundaryGrantScope(StorageBoundaryDeclaration declaration)
    {
        var writableRoots = ResolvedGrantRoots(includeRead: false);
        var allRoots = ResolvedGrantRoots(includeRead: true);
        foreach (var root in declaration.WritableRoots)
        {
            if (!string.Equals(root.Kind, "fs", StringComparison.Ordinal))
                continue;
            if (GrantedPath(root.Target, write: true) is not { } target
                || !IsUnderAnyGrantedRoot(target, writableRoots))
            {
                return "The guest storage boundary writable root is outside the module's granted writable roots.";
            }
        }
        foreach (var seal in declaration.SealedSubtrees)
        {
            if (!string.Equals(seal.Kind, "fs", StringComparison.Ordinal))
                continue;
            if (GrantedPath(seal.Prefix) is not { } target
                || !IsUnderAnyGrantedRoot(target, allRoots))
            {
                return "The guest storage boundary sealed subtree is outside the module's granted roots.";
            }
        }
        return null;
    }

    private string? ValidateLaunchGrantScope(LaunchDescription description)
    {
        var allRoots = ResolvedGrantRoots(includeRead: true);
        var executableRoots = ResolvedProcessExecutableRoots();
        var storeHandoff = description.Ownership == ProcessOwnership.Handoff
            && description.Secrets.Count == 0 && description.Environment.Count == 0
            && description.Areas.Count == 0 && description.PreLaunch is not { Count: > 0 }
            && description.PostExit is not { Count: > 0 }
            && _hostServices.IsStoreCommand(description.Executable, description.Arguments, description.WorkingArea);
        if (!storeHandoff && (GrantedPath(description.Executable) is not { } executable
            || !IsUnderAnyGrantedRoot(executable, executableRoots)))
        {
            return "The guest launch executable is outside the module's granted executable roots.";
        }
        if (GrantedPath(description.WorkingArea) is not { } working
            || !IsExistingDirectoryUnderGrantedRoot(working, allRoots))
        {
            return "The guest launch working area is outside the module's granted roots.";
        }
        if (ValidateLaunchAreas(description.Areas, allRoots) is { } areasError)
            return areasError;
        if (description.PreLaunch is not null)
        {
            foreach (var hook in description.PreLaunch)
            {
                if (ValidateLaunchScope(
                        hook.Executable,
                        hook.WorkingArea,
                        hook.Areas,
                        executableRoots,
                        allRoots,
                        "pre-launch") is { } hookError)
                {
                    return hookError;
                }
            }
        }
        if (description.PostExit is not null)
        {
            foreach (var hook in description.PostExit)
            {
                if (ValidateLaunchScope(
                        hook.Executable,
                        hook.WorkingArea,
                        hook.Areas,
                        executableRoots,
                        allRoots,
                        "post-exit") is { } hookError)
                {
                    return hookError;
                }
            }
        }
        return null;
    }

    private string? ValidateLaunchScope(
        string executable,
        string workingArea,
        IReadOnlyDictionary<string, string> areas,
        IReadOnlyList<string> executableRoots,
        IReadOnlyList<string> allRoots,
        string label)
    {
        if (!Path.IsPathFullyQualified(executable)
            || !IsUnderAnyGrantedRoot(executable, executableRoots))
        {
            return $"The guest {label} hook executable is outside the module's granted executable roots.";
        }
        if (!IsExistingDirectoryUnderGrantedRoot(workingArea, allRoots))
        {
            return $"The guest {label} hook working area is outside the module's granted roots.";
        }
        return ValidateLaunchAreas(areas, allRoots, label);
    }

    private string? ValidateLaunchAreas(
        IReadOnlyDictionary<string, string> areas,
        IReadOnlyList<string> allRoots,
        string label = "launch")
    {
        foreach (var (name, target) in areas)
        {
            if (GrantedPath(target) is not { } path || !IsUnderAnyGrantedRoot(path, allRoots))
            {
                return $"The guest {label} area '{name}' is outside the module's granted roots.";
            }
        }
        return null;
    }

    private string? ValidateSnapshotGrantScope(SnapshotPlan plan)
    {
        var allRoots = ResolvedGrantRoots(includeRead: true);
        foreach (var target in plan.Targets.Concat(plan.Excluded.Select(entry => entry.Target)))
        {
            if (!IsSafeSnapshotTarget(target, allRoots))
                return "The guest snapshot plan target is outside the module's granted roots.";
        }
        return null;
    }

    private static bool IsSafeSnapshotTarget(string target, IReadOnlyList<string> roots) =>
        Path.IsPathFullyQualified(target) && IsUnderAnyGrantedRoot(target, roots);

    private static bool IsExistingDirectoryUnderGrantedRoot(
        string path,
        IReadOnlyList<string> roots)
    {
        if (!GuestSandboxRules.TryResolveNoSymlink(path, out var full) || !Directory.Exists(full))
            return false;
        return IsUnderAnyGrantedRoot(full, roots);
    }

    private IReadOnlyList<string> ResolvedProcessExecutableRoots()
    {
        var roots = new List<string>();
        foreach (var root in Launch.ResolvedWritableRoots.Values)
            roots.Add(root);
        foreach (var root in Launch.HostWritableRoots)
            roots.Add(root);
        foreach (var (name, root) in Launch.ResolvedRoots)
        {
            var grant = FindLaunchGrant(name);
            if (grant is null
                || grant.Role is not ("game" or "runtime")
                || grant.Access is not ("read" or "write"))
            {
                continue;
            }
            roots.Add(root);
        }
        foreach (var (name, paths) in Launch.ResolvedAdditionalRoots)
        {
            if (paths is null)
                continue;
            var grant = FindLaunchGrant(name);
            if (grant is null
                || grant.Role is not ("game" or "runtime")
                || grant.Access is not ("read" or "write"))
            {
                continue;
            }
            foreach (var root in paths)
                roots.Add(root);
        }
        return roots;
    }

    private List<string> ResolvedGrantRoots(bool includeRead)
    {
        var roots = new List<string>();
        foreach (var root in Launch.ResolvedWritableRoots.Values)
            roots.Add(root);
        foreach (var root in Launch.HostWritableRoots)
            roots.Add(root);
        foreach (var (name, root) in Launch.ResolvedRoots)
        {
            var grant = FindLaunchGrant(name);
            if (grant is null)
                continue;
            if (string.Equals(grant.Access, "write", StringComparison.Ordinal)
                || (includeRead && string.Equals(grant.Access, "read", StringComparison.Ordinal)))
            {
                roots.Add(root);
            }
        }
        foreach (var (name, paths) in Launch.ResolvedAdditionalRoots)
        {
            if (paths is null)
                continue;
            var grant = FindLaunchGrant(name);
            if (grant is null)
                continue;
            if (!string.Equals(grant.Access, "write", StringComparison.Ordinal)
                && !(includeRead
                    && string.Equals(grant.Access, "read", StringComparison.Ordinal)))
            {
                continue;
            }
            foreach (var root in paths)
                roots.Add(root);
        }
        return roots;
    }

    private SandboxRootGrant? FindLaunchGrant(string name)
    {
        foreach (var grant in Launch.Grants.Roots)
        {
            if (string.Equals(grant.Name, name, StringComparison.Ordinal))
                return grant;
        }
        return null;
    }

    private static bool IsUnderAnyGrantedRoot(string path, IReadOnlyList<string> roots)
    {
        if (!GuestSandboxRules.TryResolveNoSymlink(path, out var full))
            return false;
        foreach (var root in roots)
        {
            if (!GuestSandboxRules.TryResolveNoSymlink(root, out var fullRoot)
                || !Directory.Exists(fullRoot))
            {
                continue;
            }
            if (IsContainedUnder(fullRoot, full))
                return true;
        }
        return false;
    }

    /// <summary>Dispatches one fresh worker invocation of a game capability method. The worker's
    /// closed transport catalog has no separate capability token, so the game-status operation
    /// carries the <c>game-capability</c> invocation kind.</summary>
    internal async Task<GuestHostCallReply> InvokeGameCapabilityAsync(
        string gameId,
        string capability,
        string method,
        IReadOnlyList<JsonElement> arguments,
        CancellationToken ct,
        int? providerIndex = null)
    {
        var request = new Dictionary<string, object?>
        {
            ["gameId"] = gameId,
            ["capability"] = capability,
            ["method"] = method,
            ["arguments"] = arguments,
        };
        if (providerIndex is { } provider)
            request["providerIndex"] = provider;
        var invocation = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = "game-capability",
                ["request"] = request,
            },
            JsonOptions);
        var terminal = await DispatchAsync(SandboxGuestOperations.Status, invocation, ct)
            .ConfigureAwait(false);
        return ParseReply(terminal, "game capability");
    }

    /// <summary>Dispatches one fresh worker invocation of the
    /// <c>{"kind":"status-provider-list","request":{"providerIndex":n}}</c> spec and validates
    /// the returned provider games, statuses and capability summaries.</summary>
    internal async Task<IReadOnlyList<GuestStatusProviderGame>> ListStatusProviderAsync(
        int providerIndex,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (providerIndex < 0 || providerIndex >= GuestContributionLimits.MaxStatusProviders)
            throw new GuestModuleFailure(
                "request.invalid",
                "Guest status provider index is out of range.");
        var invocation = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = "status-provider-list",
                ["request"] = new Dictionary<string, object?> { ["providerIndex"] = providerIndex },
            },
            JsonOptions);
        var terminal = await DispatchAsync(SandboxGuestOperations.Status, invocation, ct)
            .ConfigureAwait(false);
        var reply = ParseReply(terminal, "status provider");
        if (!reply.Ok)
        {
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "status-provider.failed",
                reply.ErrorMessage ?? "The guest status provider failed.");
        }
        if (reply.Value is not { } value || value.ValueKind != JsonValueKind.Object)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest status provider returned no result object.");
        }

        GuestStatusProviderListResult? result;
        try
        {
            result = value.Deserialize<GuestStatusProviderListResult>(JsonOptions);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest status provider result is invalid: {BoundText(exception.Message)}");
        }

        if (result is null || result.ProviderIndex != providerIndex)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest status provider result does not match the requested provider.");
        }
        if (result.Games is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest status provider returned no games collection.");
        }
        if (result.Games.Count > GuestContributionLimits.MaxStatusProviderGames)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest status provider returned more than "
                + $"{GuestContributionLimits.MaxStatusProviderGames} games.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var games = new List<GuestStatusProviderGame>(result.Games.Count);
        foreach (var entry in result.Games)
        {
            if (entry is null || entry.Game is null || entry.Status is null)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest status provider returned an incomplete game entry.");
            }
            ValidateSummary(entry.Game);
            if (!string.Equals(entry.Game.Id, entry.Status.Id, StringComparison.Ordinal))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest status provider returned a game status with a mismatched identity.");
            }
            if (!seen.Add(entry.Game.Id))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest status provider returned duplicate game id '{entry.Game.Id}'.");
            }
            games.Add(entry);
        }

        return games;
    }

    /// <summary>Dispatches one fresh worker invocation of the
    /// <c>{"kind":"doctor","request":{"probeIndex":n}}</c> spec and validates the returned
    /// <see cref="DoctorFinding"/> array.</summary>
    internal async Task<IReadOnlyList<DoctorFinding>> InspectDoctorProbeAsync(
        int probeIndex,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (probeIndex < 0 || probeIndex >= GuestContributionLimits.MaxDoctorProbes)
            throw new GuestModuleFailure(
                "request.invalid",
                "Guest doctor probe index is out of range.");
        var invocation = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = "doctor",
                ["request"] = new Dictionary<string, object?> { ["probeIndex"] = probeIndex },
            },
            JsonOptions);
        var terminal = await DispatchAsync(SandboxGuestOperations.Status, invocation, ct)
            .ConfigureAwait(false);
        var reply = ParseReply(terminal, "doctor probe");
        if (!reply.Ok)
        {
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "doctor.failed",
                reply.ErrorMessage ?? "The guest doctor probe failed.");
        }
        if (reply.Value is not { } value || value.ValueKind != JsonValueKind.Array)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned no findings array.");
        }
        if (value.GetArrayLength() > GuestContributionLimits.MaxDoctorFindings)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest doctor probe returned more than "
                + $"{GuestContributionLimits.MaxDoctorFindings} findings.");
        }

        List<DoctorFinding>? findings;
        try
        {
            findings = value.Deserialize<List<DoctorFinding>>(JsonOptions);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest doctor probe result is invalid: {BoundText(exception.Message)}");
        }

        if (findings is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned no findings.");
        }

        foreach (var finding in findings)
            ValidateFinding(finding);
        return findings;
    }

    /// <summary>Dispatches one fresh worker invocation of the
    /// <c>{"kind":"content-sort-provider-plan","request":{"providerIndex":n,"request":{...}}}</c>
    /// spec and validates the returned neutral <see cref="ContentSortPlan"/>.</summary>
    internal async Task<ContentSortPlan> PlanContentSortAsync(
        int providerIndex,
        ContentSortProviderRequest request,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (providerIndex < 0 || providerIndex >= GuestContributionLimits.MaxContentSortProviders)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                "Guest content-sort provider index is out of range.");
        }
        ValidateContentSortRequest(request);

        var requestElement = JsonSerializer.SerializeToElement(request, JsonOptions);
        var innerRequest = new Dictionary<string, object?>
        {
            ["providerIndex"] = providerIndex,
            ["request"] = requestElement,
        };
        var innerBytes = JsonSerializer.SerializeToUtf8Bytes(innerRequest, JsonOptions);
        if (innerBytes.Length > GuestContributionLimits.MaxContentSortRequestBytes)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                "The guest content-sort request exceeds the bounded size.");
        }

        var invocation = JsonSerializer.SerializeToElement(
            new Dictionary<string, object?>
            {
                ["kind"] = "content-sort-provider-plan",
                ["request"] = innerRequest,
            },
            JsonOptions);
        var terminal = await DispatchAsync(SandboxGuestOperations.Status, invocation, ct)
            .ConfigureAwait(false);
        var reply = ParseReply(terminal, "content-sort plan");
        if (!reply.Ok)
        {
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "content-sort.failed",
                reply.ErrorMessage ?? "The guest content-sort provider failed.");
        }
        if (reply.Value is not { } value || value.ValueKind != JsonValueKind.Object)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort provider returned no plan object.");
        }
        if (GuestJson.FindDuplicateProperty(value) is not null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort plan contains duplicate fields.");
        }

        ContentSortPlan? plan;
        try
        {
            plan = value.Deserialize<ContentSortPlan>(JsonOptions);
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest content-sort plan is invalid: {BoundText(exception.Message)}");
        }

        ValidateContentSortPlan(plan, request);
        return plan!;
    }

    internal static void ValidateSummary(GuestGameSummary summary)
    {
        if (string.IsNullOrWhiteSpace(summary.Id)
            || summary.Id.Length > GuestContributionLimits.MaxIdentityLength
            || GuestJson.HasControl(summary.Id))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest game summary has an invalid id.");
        }
        if (summary.DisplayName is null
            || summary.DisplayName.Length > GuestContributionLimits.MaxDisplayNameLength
            || GuestJson.HasControl(summary.DisplayName))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' has an invalid display name.");
        }
        if (summary.OwnerPluginId is { Length: > GuestContributionLimits.MaxIdentityLength })
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' has an invalid owner.");
        }
        if (summary.Capabilities is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' has no capabilities collection.");
        }
        if (summary.Capabilities.Count > GuestContributionLimits.MaxCapabilities)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' declares more than "
                + $"{GuestContributionLimits.MaxCapabilities} capabilities.");
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var capability in summary.Capabilities)
        {
            if (string.IsNullOrWhiteSpace(capability)
                || capability.Length > GuestContributionLimits.MaxCapabilityTokenLength
                || GuestJson.HasControl(capability)
                || !GuestCapabilityNames.IsKnown(capability))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"Guest game '{summary.Id}' declares an invalid capability.");
            }
            if (!seen.Add(capability))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"Guest game '{summary.Id}' declares capability '{capability}' more than once.");
            }
        }

        var hasContentEdit = seen.Contains(GuestCapabilityNames.ContentEdit);
        if (hasContentEdit != (summary.ContentEdit is not null))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' has inconsistent content edit metadata.");
        }
        var hasConflictKinds = seen.Contains(GuestCapabilityNames.ContentConflict);
        if (hasConflictKinds && summary.ConflictKinds is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' has no conflict-kind metadata.");
        }
        if (!hasConflictKinds && summary.ConflictKinds is not null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' has conflict-kind metadata without the capability.");
        }
        if (summary.ConflictKinds is { } conflictKinds)
        {
            if (conflictKinds.Count > GuestContributionLimits.MaxConflictKinds)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"Guest game '{summary.Id}' declares more than "
                    + $"{GuestContributionLimits.MaxConflictKinds} conflict-kind aliases.");
            }
            var codes = new HashSet<string>(StringComparer.Ordinal);
            foreach (var alias in conflictKinds)
            {
                if (alias is null
                    || string.IsNullOrWhiteSpace(alias.GameCode)
                    || alias.GameCode.Length > GuestContributionLimits.MaxConflictKindCodeLength
                    || GuestJson.HasControl(alias.GameCode)
                    || !codes.Add(alias.GameCode))
                {
                    throw new GuestModuleFailure(
                        "guest.invalid-result",
                        $"Guest game '{summary.Id}' declares an invalid conflict-kind game code.");
                }
                if (string.IsNullOrWhiteSpace(alias.Kind)
                    || alias.Kind.Length > GuestContributionLimits.MaxConflictKindLength
                    || GuestJson.HasControl(alias.Kind)
                    || !ContentSortConflictKinds.IsKnown(alias.Kind))
                {
                    throw new GuestModuleFailure(
                        "guest.invalid-result",
                        $"Guest game '{summary.Id}' declares an invalid conflict kind.");
                }
            }
        }

        if (summary.ExternalStores is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' has no external stores collection.");
        }
        if (summary.ExternalStores.Count > GuestContributionLimits.MaxExternalStores)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"Guest game '{summary.Id}' declares too many external stores.");
        }
        foreach (var store in summary.ExternalStores)
        {
            if (string.IsNullOrWhiteSpace(store)
                || store.Length > GuestContributionLimits.MaxExternalStoreNameLength
                || GuestJson.HasControl(store))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"Guest game '{summary.Id}' declares an invalid external store.");
            }
        }
    }

    private static void ValidateContentSortRequest(ContentSortProviderRequest request)
    {
        if (string.IsNullOrWhiteSpace(request.InstanceId)
            || request.InstanceId.Length > GuestContributionLimits.MaxIdentityLength
            || GuestJson.HasControl(request.InstanceId))
        {
            throw new GuestModuleFailure(
                "request.invalid",
                "The content-sort request instance id is empty, too long or contains control characters.");
        }
        if (request.Entries is null)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                "The content-sort request has no entries collection.");
        }
        if (request.Entries.Count > GuestContributionLimits.MaxContentSortEntries)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                "The content-sort request carries too many entries.");
        }
        foreach (var entry in request.Entries)
        {
            if (entry is null)
                throw new GuestModuleFailure(
                    "request.invalid",
                    "The content-sort request contains a null entry.");
            if (entry.Id is null
                || entry.Id.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(entry.Id))
            {
                throw new GuestModuleFailure(
                    "request.invalid",
                    "The content-sort request contains an invalid entry id.");
            }
            ValidateContentSortReferences(entry.Masters, "masters");
            ValidateContentSortReferences(entry.After, "after");
            ValidateContentSortReferences(entry.Before, "before");
            ValidateContentSortReferences(entry.ForceAfter, "forceAfter");
            ValidateContentSortReferences(entry.ForceBefore, "forceBefore");
            ValidateContentSortReferences(entry.IncompatibleWith, "incompatibleWith");
        }
    }

    private static void ValidateContentSortReferences(
        IReadOnlyList<string>? references,
        string name)
    {
        if (references is null)
            return;
        if (references.Count > GuestContributionLimits.MaxContentSortReferences)
        {
            throw new GuestModuleFailure(
                "request.invalid",
                $"The content-sort entry '{name}' carries too many references.");
        }
        foreach (var reference in references)
        {
            if (reference is null
                || reference.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(reference))
            {
                throw new GuestModuleFailure(
                    "request.invalid",
                    $"The content-sort entry '{name}' contains an invalid reference.");
            }
        }
    }

    private static void ValidateContentSortPlan(
        ContentSortPlan? plan,
        ContentSortProviderRequest request)
    {
        if (plan is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort provider returned a null plan.");
        }
        if (!string.Equals(plan.InstanceId, request.InstanceId, StringComparison.Ordinal))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort plan instance id does not match the request.");
        }

        var expected = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in request.Entries)
        {
            if (entry.Enabled && !string.IsNullOrWhiteSpace(entry.Id))
                expected.Add(entry.Id);
        }
        if (plan.Order is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort plan has no order collection.");
        }
        if (plan.Order.Count != expected.Count)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort plan order does not account for the active request entries.");
        }
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var id in plan.Order)
        {
            if (id is null
                || id.Length > GuestContributionLimits.MaxIdentityLength
                || GuestJson.HasControl(id)
                || !seen.Add(id)
                || !expected.Contains(id))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest content-sort plan order contains a duplicate, invalid or unknown entry id.");
            }
        }

        if (plan.Conflicts is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort plan has no conflicts collection.");
        }
        if (plan.Conflicts.Count > GuestContributionLimits.MaxContentSortConflicts)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort plan reports too many conflicts.");
        }
        foreach (var conflict in plan.Conflicts)
        {
            if (conflict is null)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest content-sort plan contains a null conflict.");
            }
            var kind = conflict.Kind;
            if (string.IsNullOrWhiteSpace(kind)
                || kind.Length > GuestContributionLimits.MaxConflictKindLength
                || GuestJson.HasControl(kind)
                || !ContentSortConflictKinds.IsKnown(kind))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest content-sort plan contains an invalid conflict kind.");
            }
            if (conflict.EntryIds is null)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "A guest content-sort conflict has no entry ids collection.");
            }
            if (conflict.EntryIds.Count > GuestContributionLimits.MaxContentSortConflictEntryIds)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "A guest content-sort conflict references too many entries.");
            }
            foreach (var entryId in conflict.EntryIds)
            {
                if (entryId is null
                    || entryId.Length > GuestContributionLimits.MaxIdentityLength
                    || GuestJson.HasControl(entryId))
                {
                    throw new GuestModuleFailure(
                        "guest.invalid-result",
                        "The guest content-sort plan contains an invalid conflict entry id.");
                }
            }
            var message = conflict.Message;
            if (message is null
                || message.Length > GuestContributionLimits.MaxContentSortMessageLength
                || GuestJson.HasControl(message))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "A guest content-sort conflict message is missing or invalid.");
            }
        }

        if (plan.Warnings is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort plan has no warnings collection.");
        }
        if (plan.Warnings.Count > GuestContributionLimits.MaxContentSortWarnings)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest content-sort plan reports too many warnings.");
        }
        foreach (var warning in plan.Warnings)
        {
            if (warning is null
                || warning.Length > GuestContributionLimits.MaxContentSortMessageLength
                || GuestJson.HasControl(warning))
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest content-sort plan contains an invalid warning.");
            }
        }

        if (GuestContentSortPlanVerifier.FindViolation(request, plan) is { } violation)
        {
            throw new GuestModuleFailure("guest.invalid-result", violation);
        }
    }

    private static void ValidateFinding(DoctorFinding? finding)
    {
        if (finding is null)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned a null finding.");
        }
        if (string.IsNullOrWhiteSpace(finding.Code)
            || finding.Code.Length > GuestContributionLimits.MaxFindingCodeLength
            || GuestJson.HasControl(finding.Code))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned a finding with an invalid code.");
        }
        if (finding.Remediation is { } remediation
            && (remediation.Length > GuestContributionLimits.MaxFindingCodeLength
                || GuestJson.HasControl(remediation)))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned a finding with an invalid remediation.");
        }
        if (finding.Message is { } message
            && (message.Length > GuestContributionLimits.MaxFindingMessageLength
                || GuestJson.HasControl(message)))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned a finding with an invalid message.");
        }
        if (!Enum.IsDefined(finding.Severity)
            || !Enum.IsDefined(finding.RepairDisposition))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned a finding with an invalid classification.");
        }
        if (finding.Details is { Count: > 0 } details)
        {
            if (details.Count > GuestContributionLimits.MaxFindingDetails)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    "The guest doctor probe returned a finding with too many details.");
            }
            foreach (var pair in details)
            {
                var key = pair.Key;
                var detailValue = pair.Value;
                if (string.IsNullOrWhiteSpace(key)
                    || key.Length > GuestContributionLimits.MaxFindingDetailKeyLength
                    || GuestJson.HasControl(key)
                    || detailValue is null
                    || detailValue.Length > GuestContributionLimits.MaxFindingDetailValueLength
                    || GuestJson.HasControl(detailValue))
                {
                    throw new GuestModuleFailure(
                        "guest.invalid-result",
                        "The guest doctor probe returned a finding with invalid details.");
                }
            }
        }
    }

    private static string BoundText(string? value)
    {
        const int max = 512;
        if (string.IsNullOrEmpty(value))
            return string.Empty;
        return value.Length <= max ? value : value[..max];
    }

    private async Task<string> DispatchAsync(
        string operation,
        JsonElement invocationSpec,
        CancellationToken ct,
        GuestDispatchConsent? consent = null,
        GuestShareStaging? shareStaging = null,
        GuestRegistrationStaging? registrationStaging = null,
        bool waitsForProcess = false)
    {
        EnsureStorageBudget();
        using var dispatchCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var budgetWatch = new StorageBudgetWatch();
        var hostCalls = new GuestHostCalls(
            this,
            invocationSpec,
            consent,
            shareStaging,
            registrationStaging,
            budgetWatch,
            dispatchCts);
        var request = new SandboxModuleDispatchRequest(ModuleId, operation)
        {
            Guest = Launch,
            StagedResponseBytes = registrationStaging?.MaxBytes ?? 0,
            WaitForSession = operation == SandboxGuestOperations.Command || waitsForProcess,
            HostCallHandler = hostCalls.HandleAsync,
        };
        // The host-side watchdog and host-call boundary rechecks observe declared state/cache
        // budgets during a dispatch. They are accounting checks, not an OS filesystem quota.
        using var watchdogStop = new CancellationTokenSource();
        Task? watchdog = null;
        if (Launch.Grants.State.Count > 0 || Launch.Grants.Cache.Count > 0)
            watchdog = WatchStorageBudgetAsync(budgetWatch, dispatchCts, watchdogStop.Token);

        SandboxModuleDispatchResult? result = null;
        GuestModuleFailure? dispatchFailure = null;
        try
        {
            try
            {
                result = await _dispatcher.DispatchAsync(request, dispatchCts.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                dispatchFailure = new GuestModuleFailure(
                    "sandbox.unavailable",
                    $"The guest module worker could not be dispatched: {exception.Message}");
            }
        }
        finally
        {
            watchdogStop.Cancel();
            if (watchdog is not null)
            {
                try
                {
                    await watchdog.ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }
            }
            // Each dispatch is a fresh confined worker; any response streams it abandoned must
            // be closed before the worker's host-call scope goes away.
            _hostServices.CloseHttpContinuations();
        }
        EnsureStorageBudget();
        if (budgetWatch.Failure is { } budgetFailure)
            throw budgetFailure;
        if (dispatchFailure is not null)
            throw dispatchFailure;
        if (result is null)
        {
            throw new GuestModuleFailure(
                "sandbox.unavailable",
                "The guest module worker returned no dispatch result.");
        }
        if (!result.Succeeded)
        {
            throw new GuestModuleFailure(
                result.Code ?? "sandbox.unavailable",
                result.Message ?? "The sandbox refused the guest module operation.");
        }
        return result.Value
            ?? throw new GuestModuleFailure(
                "sandbox.invalid-result",
                "The sandboxed guest module returned no result value.");
    }

    private async Task WatchStorageBudgetAsync(
        StorageBudgetWatch watch,
        CancellationTokenSource dispatchCts,
        CancellationToken stopToken)
    {
        try
        {
            using var timer = new PeriodicTimer(_storageBudgetCheckInterval, _time);
            while (await timer.WaitForNextTickAsync(stopToken).ConfigureAwait(false))
            {
                if (watch.Failure is not null)
                    return;
                try
                {
                    EnsureStorageBudget();
                }
                catch (GuestModuleFailure failure)
                {
                    watch.RecordFailure(failure);
                    dispatchCts.Cancel();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
        }
    }

    private void RecheckStorageBudget(
        StorageBudgetWatch watch,
        CancellationTokenSource dispatchCts,
        CancellationToken ct)
    {
        try
        {
            EnsureStorageBudget();
        }
        catch (GuestModuleFailure failure)
        {
            watch.RecordFailure(failure);
            dispatchCts.Cancel();
            ct.ThrowIfCancellationRequested();
            throw;
        }
    }

    private void EnsureStorageBudget()
    {
        CheckBudget(Bootstrap.StateRoot, Launch.Grants.State, "state");
        CheckBudget(Bootstrap.CacheRoot, Launch.Grants.Cache, "cache");
    }

    private static void CheckBudget(
        string root,
        IReadOnlyList<Re.Module.Sdk.SandboxStorageGrant> grants,
        string noun)
    {
        if (grants.Count == 0 || !Directory.Exists(root))
            return;
        long limit = 0;
        try
        {
            foreach (var grant in grants)
                limit = checked(limit + grant.MaxBytes);
        }
        catch (OverflowException)
        {
            throw new GuestModuleFailure(
                "sandbox.storage-limit",
                $"The {noun} storage budget declaration overflows.");
        }

        long total = 0;
        var files = 0;
        try
        {
            var stack = new Stack<string>();
            stack.Push(root);
            while (stack.Count > 0)
            {
                var directory = stack.Pop();
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    var info = new FileInfo(entry);
                    if (info.LinkTarget is not null)
                        continue;
                    if ((info.Attributes & FileAttributes.Directory) != 0)
                    {
                        stack.Push(entry);
                        continue;
                    }
                    if (++files > 100_000)
                    {
                        throw new GuestModuleFailure(
                            "sandbox.storage-limit",
                            $"The {noun} storage contains too many files.");
                    }
                    total = checked(total + info.Length);
                    if (total > limit)
                    {
                        throw new GuestModuleFailure(
                            "sandbox.storage-limit",
                            $"The {noun} storage exceeds its declared {limit}-byte budget.");
                    }
                }
            }
        }
        catch (GuestModuleFailure)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or OverflowException)
        {
            throw new GuestModuleFailure(
                "sandbox.storage-limit",
                $"The {noun} storage budget could not be verified: {exception.Message}");
        }
    }

    private static GuestHostCallReply ParseReply(string terminal, string subject)
    {
        try
        {
            return GuestHostReplyCodec.Parse(terminal);
        }
        catch (GuestHostProtocolException exception)
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest {subject} result is invalid: {exception.Message}");
        }
    }

    private static JsonElement ParseElement(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 64,
            WriteIndented = false,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class TrackingProcessStarter(IProcessStarter inner) : IProcessStarter
    {
        private int _calls;
        private ProcessOutcome? _outcome;

        internal ProcessOutcome? Outcome => Volatile.Read(ref _outcome);

        public async Task<ProcessOutcome> StartAsync(ProcessSpec spec, CancellationToken ct)
        {
            if (Interlocked.Exchange(ref _calls, 1) != 0)
            {
                throw new InvalidOperationException(
                    "The launch process boundary was already used.");
            }
            var outcome = await inner.StartAsync(spec, ct).ConfigureAwait(false);
            Volatile.Write(ref _outcome, outcome);
            return outcome;
        }
    }

    private sealed class StorageBudgetWatch
    {
        private GuestModuleFailure? _failure;

        internal GuestModuleFailure? Failure => Volatile.Read(ref _failure);

        internal void RecordFailure(GuestModuleFailure failure) =>
            Interlocked.CompareExchange(ref _failure, failure, null);
    }

    private sealed class GuestHostCalls(
        GuestModuleSession session,
        JsonElement invocationSpec,
        GuestDispatchConsent? consent,
        GuestShareStaging? shareStaging,
        GuestRegistrationStaging? registrationStaging,
        StorageBudgetWatch budgetWatch,
        CancellationTokenSource dispatchCts)
    {
        private readonly string _invocationEnvelope = GuestHostReplyCodec.Serialize(
            new GuestHostCallReply(true, invocationSpec.Clone()));
        private int _bootstrapServed;
        private int _invokeServed;

        internal async Task<SandboxHostCallOutcome> HandleAsync(
            SandboxHostCallRequest request,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            session.RecheckStorageBudget(budgetWatch, dispatchCts, ct);
            ct.ThrowIfCancellationRequested();
            var outcome = await HandleCoreAsync(request, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            session.RecheckStorageBudget(budgetWatch, dispatchCts, ct);
            return outcome;
        }

        private Task<SandboxHostCallOutcome> HandleCoreAsync(
            SandboxHostCallRequest request,
            CancellationToken ct)
        {
            switch (request.Operation)
            {
                case "guest.bootstrap":
                    if (Interlocked.Exchange(ref _bootstrapServed, 1) != 0)
                        return Task.FromResult(SandboxHostCallOutcome.Failure(
                            "host.replayed",
                            "The guest bootstrap was already served for this dispatch."));
                    return Task.FromResult(SandboxHostCallOutcome.Success(session._bootstrapEnvelope));

                case "guest.invoke":
                    if (Interlocked.Exchange(ref _invokeServed, 1) != 0)
                        return Task.FromResult(SandboxHostCallOutcome.Failure(
                            "host.replayed",
                            "The guest invocation was already served for this dispatch."));
                    return Task.FromResult(SandboxHostCallOutcome.Success(_invocationEnvelope));

                case "extension.resolve":
                    return session.HandleExtensionResolveAsync(request.Arguments, ct);

                case "extension.invoke":
                    return session.HandleExtensionInvokeAsync(request.Arguments, consent, ct);

                case GuestShareStagingProtocol.ReadOperation:
                case GuestShareStagingProtocol.BeginOperation:
                case GuestShareStagingProtocol.ChunkOperation:
                case GuestShareStagingProtocol.CommitOperation:
                    if (shareStaging is null)
                    {
                        return Task.FromResult(SandboxHostCallOutcome.Failure(
                            "share.stage-inactive",
                            "Share staging is not active for this dispatch."));
                    }
                    return shareStaging.HandleCallAsync(request.Operation, request.Arguments, ct);

                case GuestRegistrationTransport.BeginOperation:
                case GuestRegistrationTransport.ChunkOperation:
                case GuestRegistrationTransport.CommitOperation:
                    if (registrationStaging is null)
                    {
                        return Task.FromResult(SandboxHostCallOutcome.Failure(
                            "registration.inactive",
                            "Registration transfer is not active for this dispatch."));
                    }
                    return registrationStaging.HandleCallAsync(
                        request.Operation,
                        request.Arguments,
                        ct);

                case "external.handoff":
                    if (consent is { IsShareApplyScoped: true }
                        && consent.ValidateScopedExternalHandoff(request.Arguments) is { } refusal)
                    {
                        return Task.FromResult(SandboxHostCallOutcome.Failure(
                            refusal.Code,
                            refusal.Message));
                    }
                    return session._hostServices.HandleAsync(request, ct, consent);

                default:
                    return session._hostServices.HandleAsync(request, ct, consent);
            }
        }
    }
}

/// <summary>Registration result of one guest module: validated metadata plus the initial host
/// status snapshots read by the registration worker.</summary>
internal sealed record GuestRegistrationResult(
    GuestRegistrationSnapshot Snapshot,
    IReadOnlyDictionary<string, GameStatus> Statuses);
