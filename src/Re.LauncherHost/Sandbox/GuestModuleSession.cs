using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Application.Doctor;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;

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
internal sealed class GuestModuleSession
{
    internal static readonly JsonSerializerOptions JsonOptions = CreateJsonOptions();

    private readonly ISandboxModuleDispatcher _dispatcher;
    private readonly GuestHostServiceBridge _hostServices;
    private readonly ConcurrentDictionary<string, GameStatus> _statuses =
        new(StringComparer.Ordinal);
    private readonly JsonElement _bootstrapElement;
    private readonly string _bootstrapEnvelope;
    private readonly string _trustEvidence;

    internal GuestModuleSession(
        ModuleManifest manifest,
        GuestBootstrapConfig bootstrap,
        SandboxGuestModule launch,
        ISandboxModuleDispatcher dispatcher,
        string trustEvidence,
        GuestHostServiceBridge hostServices)
    {
        Manifest = manifest;
        Bootstrap = bootstrap;
        Launch = launch;
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _hostServices = hostServices ?? throw new ArgumentNullException(nameof(hostServices));
        _trustEvidence = trustEvidence ?? string.Empty;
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
        var terminal = await DispatchAsync(SandboxGuestOperations.Register, invocation, ct)
            .ConfigureAwait(false);
        var reply = ParseReply(terminal, "registration");
        if (reply.Value is not { } value || value.ValueKind != JsonValueKind.Object)
            throw new GuestModuleFailure(
                reply.ErrorCode ?? "registration.failed",
                reply.ErrorMessage ?? "The guest module returned no registration document.");

        GuestRegistrationSnapshot snapshot;
        try
        {
            snapshot = value.TryGetProperty("registration", out var registrationElement)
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

        var statuses = new Dictionary<string, GameStatus>(StringComparer.Ordinal);
        if (value.TryGetProperty("statuses", out var statusList)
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
                statuses[status.Id] = status;
                _statuses[status.Id] = status;
            }
        }

        foreach (var game in snapshot.Games)
        {
            if (!_statuses.ContainsKey(game.Id))
            {
                _statuses[game.Id] = new GameStatus(
                    game.Id,
                    game.DisplayName,
                    Ready: false,
                    Summary: "Status has not been read yet.",
                    Steps: []);
            }
        }

        return new GuestRegistrationResult(snapshot, statuses);
    }

    internal GameStatus StatusOrPlaceholder(string gameId)
    {
        if (_statuses.TryGetValue(gameId, out var status))
            return status;
        return new GameStatus(
            gameId,
            gameId,
            Ready: false,
            Summary: "Status has not been read yet.",
            Steps: []);
    }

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
        _statuses[status.Id] = status;
        return status;
    }

    internal async Task<string> InvokeCommandAsync(
        string commandId,
        string pluginId,
        JsonElement values,
        IReadOnlyList<string> rawTokens,
        CancellationToken ct)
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
        return await DispatchAsync(SandboxGuestOperations.Command, invocation, ct)
            .ConfigureAwait(false);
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

    private static void ValidateSummary(GuestGameSummary summary)
    {
        if (string.IsNullOrWhiteSpace(summary.Id)
            || summary.Id.Length > GuestContributionLimits.MaxIdentityLength
            || HasControl(summary.Id))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest status provider returned a game with an invalid id.");
        }
        if (summary.DisplayName is null
            || summary.DisplayName.Length > GuestContributionLimits.MaxDisplayNameLength
            || HasControl(summary.DisplayName))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest status provider returned game '{summary.Id}' with an invalid display name.");
        }
        if (summary.OwnerPluginId is { Length: > GuestContributionLimits.MaxIdentityLength })
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                $"The guest status provider returned game '{summary.Id}' with an invalid owner.");
        }
        if (summary.Capabilities is { } capabilities)
        {
            if (capabilities.Count > 5)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest status provider returned game '{summary.Id}' with too many capabilities.");
            }
            foreach (var capability in capabilities)
            {
                if (string.IsNullOrWhiteSpace(capability)
                    || capability.Length > 64
                    || HasControl(capability))
                {
                    throw new GuestModuleFailure(
                        "guest.invalid-result",
                        $"The guest status provider returned game '{summary.Id}' with an invalid capability.");
                }
            }
        }
        if (summary.ExternalStores is { } stores)
        {
            if (stores.Count > GuestContributionLimits.MaxExternalStores)
            {
                throw new GuestModuleFailure(
                    "guest.invalid-result",
                    $"The guest status provider returned game '{summary.Id}' with too many external stores.");
            }
            foreach (var store in stores)
            {
                if (string.IsNullOrWhiteSpace(store)
                    || store.Length > GuestContributionLimits.MaxExternalStoreNameLength
                    || HasControl(store))
                {
                    throw new GuestModuleFailure(
                        "guest.invalid-result",
                        $"The guest status provider returned game '{summary.Id}' with an invalid external store.");
                }
            }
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
            || HasControl(finding.Code))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned a finding with an invalid code.");
        }
        if (finding.Remediation is { } remediation
            && (remediation.Length > GuestContributionLimits.MaxFindingCodeLength
                || HasControl(remediation)))
        {
            throw new GuestModuleFailure(
                "guest.invalid-result",
                "The guest doctor probe returned a finding with an invalid remediation.");
        }
        if (finding.Message is { } message
            && (message.Length > GuestContributionLimits.MaxFindingMessageLength
                || HasControl(message)))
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
                    || HasControl(key)
                    || detailValue is null
                    || detailValue.Length > GuestContributionLimits.MaxFindingDetailValueLength
                    || HasControl(detailValue))
                {
                    throw new GuestModuleFailure(
                        "guest.invalid-result",
                        "The guest doctor probe returned a finding with invalid details.");
                }
            }
        }
    }

    private static bool HasControl(string value)
    {
        foreach (var character in value)
        {
            if (character == '\0' || char.IsControl(character))
                return true;
        }
        return false;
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
        CancellationToken ct)
    {
        var hostCalls = new GuestHostCalls(this, invocationSpec);
        var request = new SandboxModuleDispatchRequest(ModuleId, operation)
        {
            Guest = Launch,
            HostCallHandler = hostCalls.HandleAsync,
        };
        SandboxModuleDispatchResult result;
        try
        {
            result = await _dispatcher.DispatchAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new GuestModuleFailure(
                "sandbox.unavailable",
                $"The guest module worker could not be dispatched: {exception.Message}");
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

    private sealed class GuestHostCalls(GuestModuleSession session, JsonElement invocationSpec)
    {
        private readonly string _invocationEnvelope = GuestHostReplyCodec.Serialize(
            new GuestHostCallReply(true, invocationSpec.Clone()));
        private int _bootstrapServed;
        private int _invokeServed;

        internal Task<SandboxHostCallOutcome> HandleAsync(
            SandboxHostCallRequest request,
            CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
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

                default:
                    return session._hostServices.HandleAsync(request, ct);
            }
        }
    }
}

/// <summary>Registration result of one guest module: validated metadata plus the initial host
/// status snapshots read by the registration worker.</summary>
internal sealed record GuestRegistrationResult(
    GuestRegistrationSnapshot Snapshot,
    IReadOnlyDictionary<string, GameStatus> Statuses);
