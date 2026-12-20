using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local.Sandbox;
using Re.Product;
using Re.Sandbox.Guest;

namespace Re.LauncherHost;

/// <summary>Typed failure from one guest module dispatch. The code is a stable host or sandbox
/// refusal token; the message is bounded and safe to render.</summary>
internal sealed class GuestModuleFailure(string code, string message) : Exception(message)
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
        CancellationToken ct)
    {
        var request = new Dictionary<string, object?>
        {
            ["gameId"] = gameId,
            ["capability"] = capability,
            ["method"] = method,
            ["arguments"] = arguments,
        };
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
