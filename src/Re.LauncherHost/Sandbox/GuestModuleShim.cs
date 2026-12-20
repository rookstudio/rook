using System.Collections.Immutable;
using System.Text.Json;
using Re.Abi;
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
            var proxy = new GuestGameStatusProxy(_session, game.Id, game.DisplayName);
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
/// registration worker. Passive reads never launch a worker.</summary>
internal sealed class GuestGameStatusProxy(
    GuestModuleSession session,
    string id,
    string displayName) : IGameStatus
{
    public string Id { get; } = id;

    public string DisplayName { get; } = displayName;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(session.StatusOrPlaceholder(Id));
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
