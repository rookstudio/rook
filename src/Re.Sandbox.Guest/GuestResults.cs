using System.Text.Json;
using Re.Abi;
using Re.Application.Doctor;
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

    /// <summary><see cref="IBackupGame"/>.</summary>
    public const string Backup = "backup";

    /// <summary><see cref="ISaveGame"/>.</summary>
    public const string Save = "save";

    /// <summary><see cref="IContentGame"/>.</summary>
    public const string Content = "content";

    /// <summary><see cref="IContentApply"/>.</summary>
    public const string ContentApply = "contentApply";

    /// <summary><see cref="IContentEdit"/>.</summary>
    public const string ContentEdit = "contentEdit";

    /// <summary><see cref="IContentConflictKindSource"/>.</summary>
    public const string ContentConflict = "contentConflict";

    /// <summary><see cref="IContentUpdate"/>.</summary>
    public const string ContentUpdate = "contentUpdate";

    /// <summary><see cref="IContentDeployment"/>.</summary>
    public const string ContentDeployment = "contentDeployment";

    /// <summary><see cref="IContentDeploymentIngest"/>.</summary>
    public const string ContentDeploymentIngest = "contentDeploymentIngest";

    /// <summary><see cref="IContentInstaller"/>.</summary>
    public const string ContentInstaller = "contentInstaller";

    /// <summary><see cref="IContentPackLifecycle"/>.</summary>
    public const string ContentPack = "contentPack";

    /// <summary><see cref="IGameTargetSwitch"/>.</summary>
    public const string TargetSwitch = "targetSwitch";

    /// <summary><see cref="IGameTargetLifecycle"/>.</summary>
    public const string TargetLifecycle = "targetLifecycle";

    /// <summary><see cref="IGameVersions"/>.</summary>
    public const string GameVersions = "gameVersions";

    /// <summary>Every stable capability token in registration-summary interface order.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        Update,
        Verify,
        Diagnostics,
        Capture,
        ExternalStore,
        Backup,
        Save,
        Content,
        ContentApply,
        ContentEdit,
        ContentConflict,
        ContentUpdate,
        ContentDeployment,
        ContentDeploymentIngest,
        ContentInstaller,
        ContentPack,
        TargetSwitch,
        TargetLifecycle,
        GameVersions,
    ];

    /// <summary>True when <paramref name="capability"/> is one of the stable capability tokens.</summary>
    public static bool IsKnown(string? capability) => capability is
        Update or Verify or Diagnostics or Capture or ExternalStore
        or Backup or Save or Content or ContentApply or ContentEdit or ContentConflict
        or ContentUpdate or ContentDeployment or ContentDeploymentIngest or ContentInstaller
        or ContentPack or TargetSwitch or TargetLifecycle or GameVersions;
}

/// <summary>One game-code to stable conflict-kind alias reported by
/// <see cref="IContentConflictKindSource"/> in the bounded summary metadata.</summary>
public sealed record ContentConflictAlias(string GameCode, string Kind);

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

    /// <summary>The game's <see cref="IContentEdit.Edits"/> value when it implements
    /// <see cref="IContentEdit"/>; null otherwise.</summary>
    public ContentEditView? ContentEdit { get; init; }

    /// <summary>The game's <see cref="IContentConflictKindSource.ConflictKindMap"/> aliases when
    /// it implements <see cref="IContentConflictKindSource"/>; null otherwise.</summary>
    public IReadOnlyList<ContentConflictAlias>? ConflictKinds { get; init; }
}

/// <summary>Builds bounded game metadata from the actual registered game object.</summary>
internal static class GuestGameSummaryBuilder
{
    internal const int MaxExternalStores = 16;
    internal const int MaxExternalStoreNameLength = 128;

    internal static GuestGameSummary Create(IGameStatus game, string? ownerPluginId)
    {
        ArgumentNullException.ThrowIfNull(game);
        var capabilities = new List<string>(GuestCapabilityNames.All.Count);
        var requiresCurrentVersion = false;
        IReadOnlyList<string> externalStores = [];
        ContentEditView? contentEdit = null;
        IReadOnlyList<ContentConflictAlias>? conflictKinds = null;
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

        if (game is IBackupGame)
            capabilities.Add(GuestCapabilityNames.Backup);
        if (game is ISaveGame)
            capabilities.Add(GuestCapabilityNames.Save);
        if (game is IContentGame)
            capabilities.Add(GuestCapabilityNames.Content);
        if (game is IContentApply)
            capabilities.Add(GuestCapabilityNames.ContentApply);
        if (game is IContentEdit edit)
        {
            capabilities.Add(GuestCapabilityNames.ContentEdit);
            contentEdit = ReadContentEdit(edit, game.Id);
        }

        if (game is IContentConflictKindSource conflictSource)
        {
            capabilities.Add(GuestCapabilityNames.ContentConflict);
            conflictKinds = ReadConflictKinds(conflictSource, game.Id);
        }

        if (game is IContentUpdate)
            capabilities.Add(GuestCapabilityNames.ContentUpdate);
        if (game is IContentDeployment)
            capabilities.Add(GuestCapabilityNames.ContentDeployment);
        if (game is IContentDeploymentIngest)
            capabilities.Add(GuestCapabilityNames.ContentDeploymentIngest);
        if (game is IContentInstaller)
            capabilities.Add(GuestCapabilityNames.ContentInstaller);
        if (game is IContentPackLifecycle)
            capabilities.Add(GuestCapabilityNames.ContentPack);
        if (game is IGameTargetSwitch)
            capabilities.Add(GuestCapabilityNames.TargetSwitch);
        if (game is IGameTargetLifecycle)
            capabilities.Add(GuestCapabilityNames.TargetLifecycle);
        if (game is IGameVersions)
            capabilities.Add(GuestCapabilityNames.GameVersions);

        return new GuestGameSummary(game.Id, game.DisplayName, ownerPluginId)
        {
            Capabilities = capabilities,
            RequiresCurrentVersion = requiresCurrentVersion,
            ExternalStores = externalStores,
            ContentEdit = contentEdit,
            ConflictKinds = conflictKinds,
        };
    }

    private static ContentEditView ReadContentEdit(IContentEdit edit, string gameId)
    {
        ContentEditView? edits;
        try
        {
            edits = edit.Edits;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new GuestModuleLoadException(
                $"Game '{gameId}' content edit metadata is invalid: {exception.Message}",
                exception);
        }

        return edits ?? throw new GuestModuleLoadException(
            $"Game '{gameId}' returned null content edit metadata.");
    }

    private static IReadOnlyList<ContentConflictAlias> ReadConflictKinds(
        IContentConflictKindSource source,
        string gameId)
    {
        ContentConflictKindMap? map;
        try
        {
            map = source.ConflictKindMap;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new GuestModuleLoadException(
                $"Game '{gameId}' conflict kind metadata is invalid: {exception.Message}",
                exception);
        }

        if (map is null)
        {
            throw new GuestModuleLoadException(
                $"Game '{gameId}' returned a null conflict kind map.");
        }

        IReadOnlyDictionary<string, string>? aliases;
        try
        {
            aliases = map.Aliases;
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw new GuestModuleLoadException(
                $"Game '{gameId}' conflict kind aliases are invalid: {exception.Message}",
                exception);
        }

        if (aliases is null)
        {
            throw new GuestModuleLoadException(
                $"Game '{gameId}' returned null conflict kind aliases.");
        }

        if (aliases.Count > GuestContributionLimits.MaxConflictKinds)
        {
            throw new GuestModuleLoadException(
                $"Game '{gameId}' conflict kind map has more than "
                + $"{GuestContributionLimits.MaxConflictKinds} aliases.");
        }

        var bounded = new List<ContentConflictAlias>(aliases.Count);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pair in aliases)
        {
            if (string.IsNullOrWhiteSpace(pair.Key)
                || pair.Key.Length > GuestContributionLimits.MaxConflictKindCodeLength
                || GuestJson.HasControl(pair.Key))
            {
                throw new GuestModuleLoadException(
                    $"Game '{gameId}' conflict kind map has an invalid game code.");
            }

            if (!seen.Add(pair.Key))
            {
                throw new GuestModuleLoadException(
                    $"Game '{gameId}' conflict kind map maps code '{pair.Key}' more than once.");
            }

            if (string.IsNullOrWhiteSpace(pair.Value)
                || pair.Value.Length > GuestContributionLimits.MaxConflictKindLength
                || GuestJson.HasControl(pair.Value)
                || !ContentSortConflictKinds.IsKnown(pair.Value))
            {
                throw new GuestModuleLoadException(
                    $"Game '{gameId}' conflict kind map code '{pair.Key}' maps to an unknown kind.");
            }

            bounded.Add(new ContentConflictAlias(pair.Key, pair.Value));
        }

        return bounded;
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

/// <summary>Bounds shared by the guest registration snapshot and worker invocation results.</summary>
public static class GuestContributionLimits
{
    /// <summary>Maximum status providers described in one registration snapshot.</summary>
    public const int MaxStatusProviders = 16;

    /// <summary>Maximum doctor probes described in one registration snapshot.</summary>
    public const int MaxDoctorProbes = 16;

    /// <summary>Maximum content-sort providers described in one registration snapshot.</summary>
    public const int MaxContentSortProviders = 16;

    /// <summary>Maximum entries one content-sort request may carry.</summary>
    public const int MaxContentSortEntries = 256;

    /// <summary>Maximum ordering references one content-sort entry may carry in a single list.</summary>
    public const int MaxContentSortReferences = 64;

    /// <summary>Maximum conflicts one content-sort plan may report. This covers all conflict
    /// references a bounded request can generate (masters, forced before/after, incompatibilities
    /// and duplicates); the serialized reply bound still caps what can cross the worker seam.</summary>
    public const int MaxContentSortConflicts =
        MaxContentSortEntries * MaxContentSortReferences * 4;

    /// <summary>Maximum warnings one content-sort plan may report. This covers all soft
    /// before/after references a bounded request can generate; the reply bound caps the wire
    /// size.</summary>
    public const int MaxContentSortWarnings =
        MaxContentSortEntries * MaxContentSortReferences * 2;

    /// <summary>Maximum entry ids one content-sort conflict may reference.</summary>
    public const int MaxContentSortConflictEntryIds = 256;

    /// <summary>Maximum content-sort conflict or warning message length. Long cycle summaries from
    /// the canonical planner fit up to the protocol reply bound; the total serialized plan is
    /// bounded by the existing reply-size checks.</summary>
    public const int MaxContentSortMessageLength = GuestHostReplyCodec.MaxReplyBytes;

    /// <summary>Maximum strict content-sort request JSON size in UTF-8 bytes.</summary>
    public const int MaxContentSortRequestBytes = 48 * 1024;

    /// <summary>Maximum games one status provider may return in a single read.</summary>
    public const int MaxStatusProviderGames = 16;

    /// <summary>Maximum raw entries one status provider may return before dedupe.</summary>
    public const int MaxStatusProviderRawGames = 64;

    /// <summary>Maximum doctor findings one probe may return.</summary>
    public const int MaxDoctorFindings = 64;

    /// <summary>Maximum game or doctor-probe identifier length.</summary>
    public const int MaxIdentityLength = 256;

    /// <summary>Maximum display name length.</summary>
    public const int MaxDisplayNameLength = 256;

    /// <summary>Maximum capability tokens reported for one game.</summary>
    public const int MaxCapabilities = 19;

    /// <summary>Maximum capability token length.</summary>
    public const int MaxCapabilityTokenLength = 64;

    /// <summary>Maximum external stores reported for one game.</summary>
    public const int MaxExternalStores = 16;

    /// <summary>Maximum external store name length.</summary>
    public const int MaxExternalStoreNameLength = 128;

    /// <summary>Maximum conflict-kind aliases reported for one game.</summary>
    public const int MaxConflictKinds = 64;

    /// <summary>Maximum conflict-kind game code length.</summary>
    public const int MaxConflictKindCodeLength = 128;

    /// <summary>Maximum stable conflict-kind token length.</summary>
    public const int MaxConflictKindLength = 64;

    /// <summary>Maximum doctor finding code or remediation length.</summary>
    public const int MaxFindingCodeLength = 128;

    /// <summary>Maximum doctor finding message length.</summary>
    public const int MaxFindingMessageLength = 1024;

    /// <summary>Maximum doctor finding detail entries.</summary>
    public const int MaxFindingDetails = 16;

    /// <summary>Maximum doctor finding detail key length.</summary>
    public const int MaxFindingDetailKeyLength = 128;

    /// <summary>Maximum doctor finding detail value length.</summary>
    public const int MaxFindingDetailValueLength = 512;
}

/// <summary>One dynamic status provider descriptor in the registration snapshot. The index is
/// the worker-local provider ordinal used by the <c>status-provider-list</c> invocation.</summary>
public sealed record GuestStatusProviderSummary(
    int Index,
    string TypeName);

/// <summary>One game returned by a status provider read together with its current status.</summary>
public sealed record GuestStatusProviderGame(
    GuestGameSummary Game,
    GameStatus Status);

/// <summary>The <c>status-provider-list</c> result value: the provider ordinal plus the bounded
/// deduplicated games it returned with their current statuses.</summary>
public sealed record GuestStatusProviderListResult(
    int ProviderIndex,
    IReadOnlyList<GuestStatusProviderGame> Games);

/// <summary>One doctor probe descriptor in the registration snapshot. The index is the
/// worker-local probe ordinal used by the <c>doctor</c> invocation.</summary>
public sealed record GuestDoctorProbeSummary(
    int Index,
    string Id,
    DoctorArea Area);

/// <summary>One content-sort provider descriptor in the registration snapshot. The index is the
/// worker-local provider ordinal used by the <c>content-sort-provider-plan</c> invocation.</summary>
public sealed record GuestContentSortProviderSummary(
    int Index,
    string GameId);

/// <summary>One plugin and its active command declarations in the registration snapshot, plus
/// the vocabulary contributions and host-proxied export capabilities it declared.</summary>
public sealed record GuestPluginSnapshot(
    string Id,
    PluginState State,
    TrustLevel Trust,
    IReadOnlyList<CommandDeclaration> Commands)
{
    /// <summary>Subject-kind declarations contributed to
    /// <see cref="Re.Vocab.Core.VocabularyPoints.SubjectKinds"/>.</summary>
    public IReadOnlyList<GuestSubjectKindContribution> SubjectKinds { get; init; } = [];

    /// <summary>Source declarations contributed to
    /// <see cref="Re.Vocab.Core.VocabularyPoints.Sources"/>.</summary>
    public IReadOnlyList<GuestSourceContribution> Sources { get; init; } = [];

    /// <summary>Stable export tokens from <see cref="GuestPluginExportNames"/> the plugin
    /// declared; the host exports matching brokered proxies for these capabilities.</summary>
    public IReadOnlyList<string> Exports { get; init; } = [];
}

/// <summary>The guest module registration snapshot returned to the host.</summary>
public sealed record GuestRegistrationSnapshot(
    string ModuleId,
    IReadOnlyList<ModuleCommandGroup> Groups,
    IReadOnlyList<GuestGameSummary> Games,
    IReadOnlyList<GuestPluginSnapshot> Plugins,
    IReadOnlyList<GuestContributionSummary> RecordedContributions,
    IReadOnlyList<GuestContributionSummary> UnsupportedContributions)
{
    /// <summary>Bounded status provider descriptors in registration order.</summary>
    public IReadOnlyList<GuestStatusProviderSummary> StatusProviders { get; init; } = [];

    /// <summary>Bounded doctor probe descriptors in registration order.</summary>
    public IReadOnlyList<GuestDoctorProbeSummary> DoctorProbes { get; init; } = [];

    /// <summary>Bounded content-sort provider descriptors in registration order.</summary>
    public IReadOnlyList<GuestContentSortProviderSummary> ContentSortProviders { get; init; } = [];
}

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
