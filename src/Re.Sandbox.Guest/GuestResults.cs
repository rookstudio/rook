using System.Text.Json;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest;

/// <summary>Stable capability tokens a guest game contribution can expose in the registration
/// snapshot.</summary>
public static class GuestCapabilityNames
{
    /// <summary><see cref="IGameUpdate"/>.</summary>
    public const string Update = "update";

    /// <summary><see cref="IGameVerify"/>.</summary>
    public const string Verify = "verify";

    /// <summary><see cref="IDiagnostics"/>.</summary>
    public const string Diagnostics = "diagnostics";

    /// <summary><see cref="ICaptureSource"/>.</summary>
    public const string Capture = "capture";

    /// <summary><see cref="IExternalStoreGame"/>.</summary>
    public const string ExternalStore = "externalStore";
}

/// <summary>Metadata for one game contribution in the registration snapshot. The owner plugin id
/// is the one passed to <c>AddGame(game, owner)</c>, or null for <c>AddGame(game)</c>.</summary>
public sealed record GuestGameSummary(
    string Id,
    string DisplayName,
    string? OwnerPluginId = null)
{
    /// <summary>Capability tokens the actual game object implements, in interface order.</summary>
    public IReadOnlyList<string> Capabilities { get; init; } = [];

    /// <summary>The game's <see cref="IGameUpdate.RequiresCurrentVersion"/> value when it
    /// implements <see cref="IGameUpdate"/>; false otherwise.</summary>
    public bool RequiresCurrentVersion { get; init; }

    /// <summary>The game's <see cref="IExternalStoreGame.ExternalStores"/> value when it
    /// implements <see cref="IExternalStoreGame"/>; empty otherwise.</summary>
    public IReadOnlyList<string> ExternalStores { get; init; } = [];
}

/// <summary>Builds bounded game metadata from the actual registered game object.</summary>
internal static class GuestGameSummaryBuilder
{
    internal const int MaxExternalStores = 16;
    internal const int MaxExternalStoreNameLength = 128;

    internal static GuestGameSummary Create(IGameStatus game, string? ownerPluginId)
    {
        var capabilities = new List<string>(5);
        var requiresCurrentVersion = false;
        IReadOnlyList<string> externalStores = [];
        if (game is IGameUpdate update)
        {
            capabilities.Add(GuestCapabilityNames.Update);
            requiresCurrentVersion = update.RequiresCurrentVersion;
        }

        if (game is IGameVerify)
            capabilities.Add(GuestCapabilityNames.Verify);
        if (game is IDiagnostics)
            capabilities.Add(GuestCapabilityNames.Diagnostics);
        if (game is ICaptureSource)
            capabilities.Add(GuestCapabilityNames.Capture);
        if (game is IExternalStoreGame externalStore)
        {
            capabilities.Add(GuestCapabilityNames.ExternalStore);
            externalStores = BoundStores(externalStore.ExternalStores);
        }

        return new GuestGameSummary(game.Id, game.DisplayName, ownerPluginId)
        {
            Capabilities = capabilities,
            RequiresCurrentVersion = requiresCurrentVersion,
            ExternalStores = externalStores,
        };
    }

    internal static IReadOnlyList<string> BoundStores(IReadOnlyList<string>? stores)
    {
        if (stores is null || stores.Count == 0)
            return [];
        var bounded = new List<string>(Math.Min(stores.Count, MaxExternalStores));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var store in stores)
        {
            if (string.IsNullOrWhiteSpace(store))
                continue;
            var trimmed = store.Trim();
            if (trimmed.Length > MaxExternalStoreNameLength || GuestJson.HasControl(trimmed))
                continue;
            if (seen.Add(trimmed))
                bounded.Add(trimmed);
            if (bounded.Count >= MaxExternalStores)
                break;
        }

        return bounded;
    }
}

/// <summary>One plugin and its active command declarations in the registration snapshot.</summary>
public sealed record GuestPluginSnapshot(
    string Id,
    PluginState State,
    TrustLevel Trust,
    IReadOnlyList<CommandDeclaration> Commands);

/// <summary>The guest module registration snapshot returned to the host.</summary>
public sealed record GuestRegistrationSnapshot(
    string ModuleId,
    IReadOnlyList<ModuleCommandGroup> Groups,
    IReadOnlyList<GuestGameSummary> Games,
    IReadOnlyList<GuestPluginSnapshot> Plugins,
    IReadOnlyList<GuestContributionSummary> RecordedContributions,
    IReadOnlyList<GuestContributionSummary> UnsupportedContributions);

/// <summary>Builds the bounded JSON representation of a command's output.</summary>
internal static class GuestResultJson
{
    internal static JsonElement BuildCommandOutput(
        string commandId,
        string pluginId,
        object? output)
    {
        string kind;
        bool? succeeded = null;
        int? schemaVersion = null;
        IReadOnlyList<ResultField>? fields = null;
        ProductError? error = null;
        JsonElement? payload = null;
        JsonElement? presentation = null;
        JsonElement? value = null;

        if (output is null)
        {
            kind = "none";
        }
        else if (output is ProductCommandResult product)
        {
            succeeded = product.Succeeded;
            schemaVersion = product.SchemaVersion;
            fields = product.Fields;
            error = product.Error;
            payload = product.Payload is null ? null : SerializeRuntime(product.Payload);
            if (product is IRichlyPresentable richlyPresentable)
            {
                kind = "richProductResult";
                presentation = SerializePresentationView(richlyPresentable.Present());
            }
            else if (product is IFetchPresentable fetchPresentable)
            {
                kind = "fetchProductResult";
                presentation = SerializeToElement(
                    new GuestPresentationEnvelope(
                        "fetch",
                        JsonSerializer.SerializeToElement(
                            fetchPresentable.Fetch(), GuestJson.Options)));
            }
            else
            {
                kind = "productCommandResult";
            }
        }
        else
        {
            kind = "value";
            value = SerializeRuntime(output);
        }

        var dto = new GuestCommandOutputDto(
            commandId,
            pluginId,
            kind,
            succeeded,
            schemaVersion,
            fields,
            error,
            payload,
            presentation,
            value);
        return JsonSerializer.SerializeToElement(dto, GuestJson.Options);
    }

    private static JsonElement? SerializePresentationView(PresentationView view)
    {
        var sections = new List<GuestPresentationSectionDto>(view.Sections.Count);
        foreach (var section in view.Sections)
        {
            switch (section)
            {
                case FieldsSection fields:
                    sections.Add(new GuestPresentationSectionDto(
                        "fields",
                        fields.Title,
                        Fields: [.. fields.Fields.Select(FieldDto)],
                        TableColumns: null,
                        TableRows: null,
                        Cards: null));
                    break;
                case TableSection table:
                    sections.Add(new GuestPresentationSectionDto(
                        "table",
                        table.Title,
                        Fields: null,
                        TableColumns: [.. table.Columns],
                        TableRows: [.. table.Rows.Select(row => (IReadOnlyList<GuestPresentedValueDto>)[.. row.Select(ValueDto)])],
                        Cards: null));
                    break;
                case CardsSection cards:
                    sections.Add(new GuestPresentationSectionDto(
                        "cards",
                        cards.Title,
                        Fields: null,
                        TableColumns: null,
                        TableRows: null,
                        Cards:
                        [
                            .. cards.Cards.Select(card => new GuestPresentedCardDto(
                                card.Title,
                                card.TitleEmphasis,
                                card.Image,
                                [.. card.Fields.Select(FieldDto)])),
                        ]));
                    break;
                default:
                    sections.Add(new GuestPresentationSectionDto(
                        "unknown",
                        section.Title,
                        Fields: null,
                        TableColumns: null,
                        TableRows: null,
                        Cards: null));
                    break;
            }
        }

        var envelope = new GuestPresentationEnvelope(
            "view",
            JsonSerializer.SerializeToElement(
                new GuestPresentationViewDto(sections), GuestJson.Options));
        return SerializeToElement(envelope);
    }

    private static GuestPresentedFieldDto FieldDto(PresentedField field) =>
        new(field.Label, ValueDto(field.Value));

    private static GuestPresentedValueDto ValueDto(PresentedValue value) =>
        new(value.Text, value.Emphasis, value.Image);

    private static JsonElement SerializeRuntime(object value) =>
        JsonSerializer.SerializeToElement(value, value.GetType(), GuestJson.Options);

    private static JsonElement SerializeToElement<T>(T value) =>
        JsonSerializer.SerializeToElement(value, GuestJson.Options);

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

    private sealed record GuestPresentationEnvelope(string Kind, JsonElement View);

    private sealed record GuestPresentationViewDto(
        IReadOnlyList<GuestPresentationSectionDto> Sections);

    private sealed record GuestPresentationSectionDto(
        string Kind,
        string? Title,
        IReadOnlyList<GuestPresentedFieldDto>? Fields,
        IReadOnlyList<string>? TableColumns,
        IReadOnlyList<IReadOnlyList<GuestPresentedValueDto>>? TableRows,
        IReadOnlyList<GuestPresentedCardDto>? Cards);

    private sealed record GuestPresentedFieldDto(string Label, GuestPresentedValueDto Value);

    private sealed record GuestPresentedValueDto(
        string? Text,
        Emphasis Emphasis,
        ImageRef? Image);

    private sealed record GuestPresentedCardDto(
        string Title,
        Emphasis TitleEmphasis,
        ImageRef? Image,
        IReadOnlyList<GuestPresentedFieldDto> Fields);
}
