using System.Globalization;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    private const int SupportedSurfaceVersion = 1;
    private const int MaximumSurfaceIdLength = 200;
    private const int MaximumTokenLength = 512;
    private const int MaximumTitleLength = 256;
    private const int MaximumSubtitleLength = 512;
    private const int MaximumCollectionNameLength = 128;
    private const int MaximumSurfaceSections = 64;
    private const int MaximumSurfaceItems = 4096;
    private const int MaximumCatalogGames = 20000;
    private const int MaximumCatalogCollections = 2048;
    private const int MaximumCollectionMembers = 20000;
    private const int MaximumSurfaceMounts = 16;
    private const int MaximumGlyphPathLength = 1024;
    private const int MaximumGlyphRotation = 360;
    private const int MaximumGlyphLift = 4;
    private const int MaximumGlyphCoordinate = 24;
    private const int MaximumPackageVersionLength = 128;
    private const int MaximumPackageProviderLength = 128;
    private const int MaximumPackageChannelLength = 64;
    private const int MaximumPackageArchitectureLength = 64;
    private const int MaximumPackageTargetLength = 64;
    private const int MaximumPackageReleaseTagLength = 128;
    private const int MaximumPackageUpdateFromLength = 128;
    private const int PackageRevisionLength = 128;
    private const int MaximumFormFields = 32;
    private const int MaximumFormChoices = 128;
    private const int MaximumFormRevisionLength = 128;

    private readonly record struct SurfaceValidation(string? Code, string? Message)
    {
        internal static SurfaceValidation Valid => new(null, null);

        internal static SurfaceValidation Invalid(string message) =>
            new(SurfaceErrorCodes.SurfaceInvalid, message);

        internal static SurfaceValidation OwnerMismatch(string message) =>
            new(SurfaceErrorCodes.SurfaceOwnerMismatch, message);
    }

    /// <inheritdoc />
    public async Task<ModuleSurface> EditSurfaceAsync(
        SurfaceEdit edit,
        CancellationToken ct = default)
    {
        if (edit is null)
            throw Invalid("A surface edit is required.");
        if (!IsQualifiedSurfaceId(edit.SurfaceId))
            throw Invalid("'SurfaceId' must be a qualified surface id.");
        if (!SurfaceEditKinds.IsKnown(edit.Kind))
            throw Invalid("The surface edit kind is not supported.");
        ValidateEdit(edit);
        var match = await ResolveSurfaceAsync(
            edit.SurfaceId,
            "surface.edit",
            edit.Kind,
            requireCatalogRole: true,
            ct).ConfigureAwait(false);

        ModuleSurface updated;
        try
        {
            updated = await match.Registration.Provider
                .EditAsync(edit, ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (SurfaceEditException exception)
        {
            var code = IsSafeCodeToken(exception.Code)
                ? exception.Code
                : SurfaceErrorCodes.SurfaceEditRejected;
            var message = string.IsNullOrWhiteSpace(exception.Message)
                ? "The surface provider rejected the edit."
                : ApiRedaction.RedactText(exception.Message);
            throw SurfaceError(code, message, edit.SurfaceId, match.Owner, edit.Kind);
        }
        catch (NotSupportedException)
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceEditUnsupported,
                $"Surface '{edit.SurfaceId}' is read-only.",
                edit.SurfaceId,
                match.Owner,
                edit.Kind);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceEditRejected,
                "The surface provider rejected the edit.",
                edit.SurfaceId,
                match.Owner,
                edit.Kind,
                exception.Message);
        }

        // The provider accepted the edit and may have changed durable state; invalidate watchers
        // even if the returned snapshot is later found malformed.
        _state.PublishDomain("surfaces");
        if (updated is null)
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceInvalid,
                "The surface provider returned no updated surface.",
                edit.SurfaceId,
                match.Owner,
                edit.Kind);
        }

        if (!string.Equals(updated.Id, edit.SurfaceId, StringComparison.Ordinal))
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceInvalid,
                "The surface provider returned a different surface id.",
                edit.SurfaceId,
                match.Owner,
                edit.Kind);
        }

        if (updated.Version != SupportedSurfaceVersion)
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceVersionUnsupported,
                $"Surface '{edit.SurfaceId}' declares unsupported version {updated.Version}.",
                edit.SurfaceId,
                match.Owner,
                edit.Kind);
        }

        var updatedValidation = ValidateSurface(
            updated, match.Owner, match.Registration.CanOrganizeCatalog);
        if (updatedValidation.Code is not null)
        {
            throw SurfaceError(
                updatedValidation.Code,
                updatedValidation.Message!,
                edit.SurfaceId,
                match.Owner,
                edit.Kind);
        }

        return ApiRedaction.Redact(updated);
    }

    private sealed record ResolvedSurface(
        ModuleSurfaceRegistration Registration,
        string? Owner,
        ModuleSurface Surface);

    private async Task<ResolvedSurface> ResolveSurfaceAsync(
        string surfaceId,
        string operation,
        string? kind,
        bool requireCatalogRole,
        CancellationToken ct)
    {
        var registry = Require(_deps.Surfaces, "surfaces");
        var matches = new List<ResolvedSurface>();
        var catalogClaims = new HashSet<string>(StringComparer.Ordinal);
        var readErrors = new List<ApiDiagnostic>();
        ApiException? firstRefusal = null;
        foreach (var registration in registry.Snapshot())
        {
            ct.ThrowIfCancellationRequested();
            string? owner;
            try
            {
                owner = AuthorizeSurfaceProvider(registration, operation);
            }
            catch (ApiException exception)
            {
                firstRefusal ??= exception;
                readErrors.Add(RefusalDiagnostic(exception, "A surface provider was refused."));
                continue;
            }

            ModuleSurface? surface;
            try
            {
                surface = await registration.Provider.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                readErrors.Add(SurfaceDiagnostic(
                    SurfaceErrorCodes.SurfaceUnavailable,
                    ApiSeverity.Warning,
                    "A surface provider could not be read; its surface is omitted.",
                    owner: owner,
                    reason: exception.Message));
                continue;
            }

            if (surface is null)
            {
                readErrors.Add(SurfaceDiagnostic(
                    SurfaceErrorCodes.SurfaceInvalid,
                    ApiSeverity.Warning,
                    "A surface provider returned no surface.",
                    owner: owner));
                continue;
            }

            if (surface.Version == SupportedSurfaceVersion
                && surface.Catalog is not null
                && ValidateSurface(surface, owner, registration.CanOrganizeCatalog).Code is null)
            {
                catalogClaims.Add(surface.Id);
            }
            if (string.Equals(surface.Id, surfaceId, StringComparison.Ordinal))
                matches.Add(new ResolvedSurface(registration, owner, surface));
        }

        if (matches.Count == 0)
        {
            if (firstRefusal is not null)
                throw new ApiException(ApiRedaction.Redact(firstRefusal.Error));
            if (readErrors.Count > 0)
            {
                throw SurfaceError(
                    SurfaceErrorCodes.SurfaceUnavailable,
                    "The surface could not be read from its owning provider.",
                    surfaceId,
                    kind: kind);
            }

            throw SurfaceError(
                SurfaceErrorCodes.SurfaceNotFound,
                $"No surface provider owns '{surfaceId}'.",
                surfaceId,
                kind: kind);
        }

        if (matches.Count > 1)
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceAmbiguous,
                $"Multiple surface providers claim '{surfaceId}'.",
                surfaceId,
                kind: kind);
        }

        if (catalogClaims.Count > 1)
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceAmbiguous,
                "Multiple surfaces claim the catalog role; the operation is refused.",
                surfaceId,
                kind: kind);
        }

        var match = matches[0];
        if (match.Surface.Version != SupportedSurfaceVersion)
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceVersionUnsupported,
                $"Surface '{surfaceId}' declares unsupported version {match.Surface.Version}.",
                surfaceId,
                match.Owner,
                kind);
        }

        var validation = ValidateSurface(
            match.Surface, match.Owner, match.Registration.CanOrganizeCatalog);
        if (validation.Code is not null)
        {
            throw SurfaceError(
                validation.Code,
                validation.Message!,
                surfaceId,
                match.Owner,
                kind);
        }

        if (requireCatalogRole && match.Surface.Catalog is null)
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceNotEditable,
                $"Surface '{surfaceId}' has no catalog role and cannot accept catalog edits.",
                surfaceId,
                match.Owner,
                kind);
        }

        return match;
    }

    internal async Task<(IReadOnlyList<ModuleSurface> Surfaces, List<ApiDiagnostic> Diagnostics)>
        ReadSurfacesAsync(CancellationToken ct)
    {
        var surfaces = new List<ModuleSurface>();
        var diagnostics = new List<ApiDiagnostic>();
        var registry = _deps.Surfaces;
        if (registry is null)
            return (surfaces, diagnostics);
        var accepted = new List<ModuleSurface>();
        foreach (var registration in registry.Snapshot())
        {
            ct.ThrowIfCancellationRequested();
            string? owner;
            try
            {
                owner = AuthorizeSurfaceProvider(registration, "overview.surfaces");
            }
            catch (ApiException exception)
            {
                diagnostics.Add(RefusalDiagnostic(exception, "A surface provider was refused."));
                continue;
            }

            ModuleSurface? surface;
            try
            {
                surface = await registration.Provider.ReadAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OutOfMemoryException)
            {
                diagnostics.Add(SurfaceDiagnostic(
                    SurfaceErrorCodes.SurfaceUnavailable,
                    ApiSeverity.Warning,
                    "A surface provider could not be read; its surface is omitted.",
                    owner: owner,
                    reason: exception.Message));
                continue;
            }

            if (surface is null)
            {
                diagnostics.Add(SurfaceDiagnostic(
                    SurfaceErrorCodes.SurfaceInvalid,
                    ApiSeverity.Warning,
                    "A surface provider returned no surface.",
                    owner: owner));
                continue;
            }

            if (surface.Version != SupportedSurfaceVersion)
                continue;

            var validation = ValidateSurface(surface, owner, registration.CanOrganizeCatalog);
            if (validation.Code is not null)
            {
                var safeId = IsQualifiedSurfaceId(surface.Id) ? surface.Id : null;
                diagnostics.Add(SurfaceDiagnostic(
                    validation.Code,
                    ApiSeverity.Warning,
                    validation.Message!,
                    safeId,
                    owner));
                continue;
            }

            accepted.Add(surface);
        }

        var grouped = new Dictionary<string, List<ModuleSurface>>(StringComparer.Ordinal);
        var order = new List<string>();
        foreach (var surface in accepted)
        {
            if (!grouped.TryGetValue(surface.Id, out var list))
            {
                list = [];
                grouped[surface.Id] = list;
                order.Add(surface.Id);
            }
            list.Add(surface);
        }

        var unique = new List<ModuleSurface>(order.Count);
        foreach (var id in order)
        {
            var list = grouped[id];
            if (list.Count != 1)
            {
                diagnostics.Add(SurfaceDiagnostic(
                    SurfaceErrorCodes.SurfaceAmbiguous,
                    ApiSeverity.Warning,
                    "Multiple surface providers claim the same surface id; the surface is omitted.",
                    id));
                continue;
            }
            unique.Add(list[0]);
        }

        var catalogSurfaces = unique.Where(surface => surface.Catalog is not null).ToArray();
        if (catalogSurfaces.Length > 1)
        {
            foreach (var surface in catalogSurfaces)
            {
                diagnostics.Add(SurfaceDiagnostic(
                    SurfaceErrorCodes.SurfaceAmbiguous,
                    ApiSeverity.Warning,
                    "Multiple surfaces claim the catalog role; the catalog surface is omitted.",
                    surface.Id));
            }
        }
        foreach (var surface in unique)
        {
            if (surface.Catalog is not null && catalogSurfaces.Length > 1)
                continue;
            surfaces.Add(ApiRedaction.Redact(surface));
        }
        return (surfaces, diagnostics);
    }

    private string? AuthorizeSurfaceProvider(
        ModuleSurfaceRegistration registration,
        string operation)
    {
        AuthorizeDependency(registration.Provider, operation);
        var dispatcher = _deps.ModuleDispatcher;
        if (dispatcher is null)
            return registration.Owner;
        var admitted = dispatcher.ModuleIdOf(registration.Provider);
        if (!string.Equals(admitted, registration.Owner, StringComparison.Ordinal))
        {
            throw SurfaceError(
                SurfaceErrorCodes.SurfaceOwnerMismatch,
                "The surface provider ownership does not match the admitted module.",
                owner: registration.Owner ?? string.Empty,
                reason: admitted is null ? "host-trusted" : $"admitted '{admitted}'");
        }
        return admitted;
    }

    private static ApiDiagnostic RefusalDiagnostic(ApiException exception, string fallbackMessage)
    {
        var error = ApiRedaction.Redact(exception.Error);
        var message = string.IsNullOrWhiteSpace(error.Message)
            ? fallbackMessage
            : error.Message;
        return new ApiDiagnostic(
            IsSafeCodeToken(error.Code) ? error.Code : SurfaceErrorCodes.SurfaceInvalid,
            ApiSeverity.Warning,
            message,
            Details: error.Details);
    }

    private static ApiDiagnostic SurfaceDiagnostic(
        string code,
        ApiSeverity severity,
        string message,
        string? surfaceId = null,
        string? owner = null,
        string? kind = null,
        string? reason = null)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(surfaceId))
            details["surfaceId"] = surfaceId;
        if (!string.IsNullOrEmpty(owner))
            details["owner"] = owner;
        if (!string.IsNullOrEmpty(kind))
            details["kind"] = kind;
        if (!string.IsNullOrEmpty(reason))
            details["reason"] = ApiRedaction.RedactText(reason);
        return new ApiDiagnostic(
            code,
            severity,
            message,
            Details: details.Count == 0 ? null : details);
    }

    private static ApiException SurfaceError(
        string code,
        string message,
        string? surfaceId = null,
        string? owner = null,
        string? kind = null,
        string? reason = null,
        string? itemId = null)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!string.IsNullOrEmpty(surfaceId))
            details["surfaceId"] = surfaceId;
        if (!string.IsNullOrEmpty(owner))
            details["owner"] = owner;
        if (!string.IsNullOrEmpty(kind))
            details["kind"] = kind;
        if (!string.IsNullOrEmpty(itemId))
            details["itemId"] = itemId;
        if (!string.IsNullOrEmpty(reason))
            details["reason"] = ApiRedaction.RedactText(reason);
        return new ApiException(new ApiError(
            code,
            message,
            details.Count == 0 ? null : details));
    }

    private static void ValidateEdit(SurfaceEdit edit)
    {
        switch (edit.Kind)
        {
            case SurfaceEditKinds.SetFavorite:
                RequireEditToken(edit.ItemId, nameof(edit.ItemId));
                if (edit.Value is null)
                    throw Invalid("'Value' is required for set-favorite.");
                RejectField(edit.Collection, nameof(edit.Collection));
                RejectField(edit.NewName, nameof(edit.NewName));
                RejectField(edit.Favorites, nameof(edit.Favorites));
                RejectField(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.CreateCollection:
                RequireCollectionName(edit.Collection, nameof(edit.Collection));
                RejectField(edit.ItemId, nameof(edit.ItemId));
                RejectField(edit.NewName, nameof(edit.NewName));
                if (edit.Value is not null)
                    throw Invalid("'Value' is not valid for create-collection.");
                RejectField(edit.Favorites, nameof(edit.Favorites));
                RejectField(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.RenameCollection:
                RequireCollectionName(edit.Collection, nameof(edit.Collection));
                RequireCollectionName(edit.NewName, nameof(edit.NewName));
                RejectField(edit.ItemId, nameof(edit.ItemId));
                if (edit.Value is not null)
                    throw Invalid("'Value' is not valid for rename-collection.");
                RejectField(edit.Favorites, nameof(edit.Favorites));
                RejectField(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.DeleteCollection:
                RequireCollectionName(edit.Collection, nameof(edit.Collection));
                RejectField(edit.ItemId, nameof(edit.ItemId));
                RejectField(edit.NewName, nameof(edit.NewName));
                if (edit.Value is not null)
                    throw Invalid("'Value' is not valid for delete-collection.");
                RejectField(edit.Favorites, nameof(edit.Favorites));
                RejectField(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.SetMember:
                RequireCollectionName(edit.Collection, nameof(edit.Collection));
                RequireEditToken(edit.ItemId, nameof(edit.ItemId));
                if (edit.Value is null)
                    throw Invalid("'Value' is required for set-member.");
                RejectField(edit.NewName, nameof(edit.NewName));
                RejectField(edit.Favorites, nameof(edit.Favorites));
                RejectField(edit.Collections, nameof(edit.Collections));
                break;
            case SurfaceEditKinds.Import:
                if (edit.Favorites is null && edit.Collections is null)
                    throw Invalid("An import must supply 'Favorites' and/or 'Collections'.");
                RejectField(edit.ItemId, nameof(edit.ItemId));
                RejectField(edit.Collection, nameof(edit.Collection));
                RejectField(edit.NewName, nameof(edit.NewName));
                if (edit.Value is not null)
                    throw Invalid("'Value' is not valid for import.");
                ValidateFavoriteList(edit.Favorites);
                ValidateEditCollections(edit.Collections);
                break;
            default:
                throw Invalid("The surface edit kind is not supported.");
        }
    }

    private static void ValidateFavoriteList(IReadOnlyList<string>? favorites)
    {
        if (favorites is null)
            return;
        if (favorites.Count > MaximumCatalogGames)
            throw Invalid("'Favorites' contains too many entries.");
        foreach (var favorite in favorites)
        {
            if (!IsCanonicalId(favorite))
                throw Invalid("'Favorites' contains an invalid canonical id.");
        }
    }

    private static void ValidateEditCollections(IReadOnlyList<SurfaceCollection>? collections)
    {
        if (collections is null)
            return;
        if (collections.Count > MaximumCatalogCollections)
            throw Invalid("'Collections' contains too many collections.");
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var collection in collections)
        {
            if (collection is null)
                throw Invalid("'Collections' contains a null collection.");
            if (!IsCollectionName(collection.Name))
                throw Invalid("'Collections' contains an invalid collection name.");
            if (!names.Add(collection.Name))
                throw Invalid("'Collections' contains duplicate collection names.");
            if (collection.Members is null)
                throw Invalid("A collection must carry a member list.");
            if (collection.Members.Count > MaximumCollectionMembers)
                throw Invalid("A collection contains too many members.");
            foreach (var member in collection.Members)
            {
                if (!IsCanonicalId(member))
                    throw Invalid("A collection contains an invalid canonical member id.");
            }
        }
    }

    private static void RequireEditToken(string? value, string name)
    {
        if (!IsCanonicalId(value))
            throw Invalid($"'{name}' must be a safe non-empty id.");
    }

    private static void RequireCollectionName(string? value, string name)
    {
        if (!IsCollectionName(value))
            throw Invalid($"'{name}' must be a safe non-empty collection name.");
    }

    private static void RejectField(string? value, string name)
    {
        if (value is not null)
            throw Invalid($"'{name}' is not valid for this edit kind.");
    }

    private static void RejectField<T>(IReadOnlyList<T>? value, string name)
        where T : class
    {
        if (value is not null)
            throw Invalid($"'{name}' is not valid for this edit kind.");
    }

    private static SurfaceValidation ValidateSurface(
        ModuleSurface? surface,
        string? owner,
        bool canOrganizeCatalog)
    {
        if (surface is null)
            return SurfaceValidation.Invalid("A surface provider returned no surface.");
        if (surface.Version != SupportedSurfaceVersion)
        {
            return new SurfaceValidation(
                SurfaceErrorCodes.SurfaceVersionUnsupported,
                $"The surface declares unsupported version {surface.Version}.");
        }
        if (!IsQualifiedSurfaceId(surface.Id))
            return SurfaceValidation.Invalid("The surface id is not a safe qualified id.");
        if (owner is not null
            && !surface.Id.StartsWith(owner + ".", StringComparison.Ordinal))
        {
            return SurfaceValidation.OwnerMismatch(
                "The surface id is outside the admitted owner namespace.");
        }
        if (!IsDisplayText(surface.Title, MaximumTitleLength, required: true))
            return SurfaceValidation.Invalid("The surface title is invalid.");
        if (surface.Sections is null || surface.Sections.Count > MaximumSurfaceSections)
            return SurfaceValidation.Invalid("The surface section list is invalid.");

        var sectionIds = new HashSet<string>(StringComparer.Ordinal);
        var itemIds = new HashSet<string>(StringComparer.Ordinal);
        var sectionsWithGameItems = new HashSet<string>(StringComparer.Ordinal);
        var totalItems = 0;
        foreach (var section in surface.Sections)
        {
            if (section is null || !IsSafeToken(section.Id))
                return SurfaceValidation.Invalid("A surface section has an invalid id.");
            if (!sectionIds.Add(section.Id))
                return SurfaceValidation.Invalid("A surface section id is duplicated.");
            if (!IsDisplayText(section.Title, MaximumTitleLength, required: true))
                return SurfaceValidation.Invalid("A surface section title is invalid.");
            if (section.Items is null)
                return SurfaceValidation.Invalid("A surface section has no item list.");
            totalItems += section.Items.Count;
            if (totalItems > MaximumSurfaceItems)
                return SurfaceValidation.Invalid("The surface contains too many items.");
            var hasGameItem = false;
            foreach (var item in section.Items)
            {
                if (item is null || !IsSafeToken(item.Id))
                    return SurfaceValidation.Invalid("A surface item has an invalid id.");
                if (!itemIds.Add(item.Id))
                    return SurfaceValidation.Invalid("A surface item id is duplicated.");
                if (!IsDisplayText(item.Title, MaximumTitleLength, required: true))
                    return SurfaceValidation.Invalid("A surface item title is invalid.");
                if (!IsDisplayText(item.Subtitle, MaximumSubtitleLength, required: false))
                    return SurfaceValidation.Invalid("A surface item subtitle is invalid.");
                if (item.GameId is not null && !IsCanonicalId(item.GameId))
                    return SurfaceValidation.Invalid("A surface item has an invalid game id.");
                if (item.TargetId is not null)
                {
                    if (item.GameId is null)
                        return SurfaceValidation.Invalid(
                            "A surface item target id requires a game id.");
                    if (!IsDisplayText(item.TargetId, MaximumTokenLength, required: true))
                        return SurfaceValidation.Invalid("A surface item has an invalid target id.");
                }
                if (item.RelatedItemId is not null && !IsSafeToken(item.RelatedItemId))
                    return SurfaceValidation.Invalid("A surface item has an invalid related item id.");
                if (item.Package is not null && item.Form is not null)
                    return SurfaceValidation.Invalid(
                        "A surface item cannot declare both a package and a form.");
                if (!ValidatePackage(item.Package))
                    return SurfaceValidation.Invalid("A surface item has invalid package metadata.");
                if (!ValidateForm(item.Form))
                    return SurfaceValidation.Invalid("A surface item has an invalid form.");
                if (item.GameId is not null)
                    hasGameItem = true;
            }
            if (hasGameItem)
                sectionsWithGameItems.Add(section.Id);
        }

        if (!ValidateMounts(surface, sectionIds, sectionsWithGameItems))
            return SurfaceValidation.Invalid("The surface mounts are invalid.");

        if (surface.Catalog is not { } catalog)
            return SurfaceValidation.Valid;
        if (owner is not null && !canOrganizeCatalog)
        {
            return SurfaceValidation.OwnerMismatch(
                "The provider's admitted module does not hold the catalog organizer role.");
        }
        if (catalog.Games is null || catalog.Collections is null)
            return SurfaceValidation.Invalid("The surface catalog is missing a list.");
        if (catalog.Games.Count > MaximumCatalogGames
            || catalog.Collections.Count > MaximumCatalogCollections)
        {
            return SurfaceValidation.Invalid("The surface catalog exceeds its bounds.");
        }

        var gameIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var game in catalog.Games)
        {
            if (game is null || !IsCanonicalId(game.Id))
                return SurfaceValidation.Invalid("A catalog entry has an invalid canonical id.");
            if (!gameIds.Add(game.Id))
                return SurfaceValidation.Invalid("A catalog canonical id is duplicated.");
            if (!IsCanonicalId(game.GameId))
                return SurfaceValidation.Invalid("A catalog entry has an invalid game id.");
            if (!IsDisplayText(game.Title, MaximumTitleLength, required: true))
                return SurfaceValidation.Invalid("A catalog entry title is invalid.");
            if (game.Aliases is null)
                return SurfaceValidation.Invalid("A catalog entry has no alias list.");
            foreach (var alias in game.Aliases)
            {
                if (!IsCanonicalId(alias))
                    return SurfaceValidation.Invalid("A catalog entry has an invalid alias.");
            }
            if (!ValidateImage(game.Image) || !ValidateBranding(game.Branding))
                return SurfaceValidation.Invalid("A catalog entry has invalid artwork.");
        }

        var collectionNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var collection in catalog.Collections)
        {
            if (collection is null || !IsCollectionName(collection.Name))
                return SurfaceValidation.Invalid("A catalog collection has an invalid name.");
            if (!collectionNames.Add(collection.Name))
                return SurfaceValidation.Invalid("A catalog collection name is duplicated.");
            if (collection.Members is null || collection.Members.Count > MaximumCollectionMembers)
                return SurfaceValidation.Invalid("A catalog collection has an invalid member list.");
            foreach (var member in collection.Members)
            {
                if (!IsCanonicalId(member))
                    return SurfaceValidation.Invalid("A catalog collection has an invalid member id.");
            }
        }
        return SurfaceValidation.Valid;
    }

    private static bool ValidateMounts(
        ModuleSurface surface,
        HashSet<string> sectionIds,
        HashSet<string> sectionsWithGameItems)
    {
        var mounts = surface.Mounts;
        if (mounts is null)
            return true;
        if (surface.Catalog is not null)
            return false;
        if (mounts.Count > MaximumSurfaceMounts)
            return false;
        var mountIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var mount in mounts)
        {
            if (mount is null || !IsSafeToken(mount.Id) || !mountIds.Add(mount.Id))
                return false;
            if (mount.Title is not null && !IsDisplayText(mount.Title, MaximumTitleLength, required: true))
                return false;
            if (mount.Order is < 0 or > 1000)
                return false;
            if (mount.Slot is not (SurfaceSlots.Sidebar or SurfaceSlots.AppBar
                or SurfaceSlots.Group or SurfaceSlots.Game
                or SurfaceSlots.GameTab or SurfaceSlots.GameMenu))
            {
                return false;
            }
            var requiresSection = mount.Slot is SurfaceSlots.Group or SurfaceSlots.Game
                or SurfaceSlots.GameTab or SurfaceSlots.GameMenu;
            if (mount.SectionId is null)
            {
                if (requiresSection)
                    return false;
            }
            else if (!sectionIds.Contains(mount.SectionId))
            {
                return false;
            }
            if (mount.Slot is SurfaceSlots.GameTab or SurfaceSlots.GameMenu
                && (mount.SectionId is null || !sectionsWithGameItems.Contains(mount.SectionId)))
            {
                return false;
            }
            if (!ValidateGlyph(mount.Glyph))
                return false;
        }
        return true;
    }

    private static bool ValidateForm(SurfaceForm? form)
    {
        if (form is null)
            return true;
        if (form.Fields is null || form.Fields.Count > MaximumFormFields)
            return false;

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in form.Fields)
        {
            if (field is null)
                return false;
            if (!IsDisplayText(field.Name, MaximumTokenLength, required: true))
                return false;
            if (!names.Add(field.Name))
                return false;
            if (field.Type is not ("string" or "int" or "bool" or "enum"))
                return false;
            if (!IsDisplayText(field.Label, MaximumTokenLength, required: true))
                return false;

            HashSet<string>? choices = null;
            if (field.Choices is not null)
            {
                if (field.Choices.Count > MaximumFormChoices)
                    return false;
                choices = new HashSet<string>(StringComparer.Ordinal);
                foreach (var choice in field.Choices)
                {
                    if (!IsDisplayText(choice, MaximumTokenLength, required: true)
                        || !choices.Add(choice))
                    {
                        return false;
                    }
                }
            }
            if (field.Type == "enum" && (choices is null || choices.Count == 0))
                return false;
            if (field.Default is not null && !ValidateFormValue(field, field.Default))
                return false;
        }

        if (form.Submit is null)
            return form.Revision is null && form.Effects is null;
        if (!IsDisplayText(form.Submit, MaximumTokenLength, required: true))
            return false;
        if (!IsFormRevision(form.Revision))
            return false;
        if (form.Effects is null || form.Effects.Count is 0 or > 4)
            return false;
        var effects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var effect in form.Effects)
        {
            if (!SurfaceFormEffects.IsKnown(effect) || !effects.Add(effect))
                return false;
        }
        return true;
    }

    private static bool ValidateFormValue(SettingField field, string value)
    {
        if (!IsDisplayText(value, MaximumTokenLength, required: true))
            return false;
        return field.Type switch
        {
            "string" => true,
            "int" => int.TryParse(
                value,
                NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture,
                out _),
            "bool" => value is "true" or "false",
            "enum" => field.Choices is not null
                && field.Choices.Contains(value, StringComparer.Ordinal),
            _ => false,
        };
    }

    private static bool IsFormRevision(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaximumFormRevisionLength)
            return false;
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character)
                && character is not ('.' or '_' or ':' or '-'))
            {
                return false;
            }
        }
        return true;
    }

    private static bool ValidateGlyph(SurfaceGlyph? glyph)
    {
        if (glyph is null)
            return true;
        if (!IsSafeToken(glyph.Name))
            return false;
        if (glyph.Rotation is < -MaximumGlyphRotation or > MaximumGlyphRotation
            || glyph.DetailRotation is < -MaximumGlyphRotation or > MaximumGlyphRotation
            || glyph.Lift is < -MaximumGlyphLift or > MaximumGlyphLift)
        {
            return false;
        }
        if (glyph.Outline is not null && !ValidateGlyphPath(glyph.Outline))
            return false;
        if (glyph.Detail is not null)
        {
            if (glyph.Outline is null || !ValidateGlyphPath(glyph.Detail))
                return false;
        }
        return true;
    }

    // A small, bounded subset of path data. Validate here, before forwarding to any renderer.
    private static bool ValidateGlyphPath(string path)
    {
        if (path.Length > MaximumGlyphPathLength) return false;
        var i = 0;
        SkipGlyphWhitespace(path, ref i);
        if (i == path.Length || path[i] != 'M') return false;
        while (i < path.Length)
        {
            var arity = path[i++] switch
            {
                'Z' => 0,
                'H' or 'V' => 1,
                'M' or 'L' => 2,
                'Q' => 4,
                'C' => 6,
                _ => -1,
            };
            if (arity < 0) return false;
            SkipGlyphWhitespace(path, ref i);
            if (arity == 0) continue;
            var count = 0;
            do
            {
                if (i == path.Length || !char.IsAsciiDigit(path[i])) return false;
                var value = 0;
                while (i < path.Length && char.IsAsciiDigit(path[i]))
                {
                    value = value * 10 + (path[i++] - '0');
                    if (value > MaximumGlyphCoordinate) return false;
                }
                if (i < path.Length && path[i] == '.')
                {
                    i++;
                    if (i == path.Length || !char.IsAsciiDigit(path[i])) return false;
                    while (i < path.Length && char.IsAsciiDigit(path[i]))
                    {
                        if (value == MaximumGlyphCoordinate && path[i] != '0') return false;
                        i++;
                    }
                }
                count++;
                SkipGlyphWhitespace(path, ref i);
                if (i == path.Length) break;
                if (path[i] == ',')
                {
                    i++;
                    SkipGlyphWhitespace(path, ref i);
                }
                else if (!char.IsAsciiDigit(path[i])) break;
            } while (true);
            if (count % arity != 0) return false;
        }
        return true;
    }

    private static void SkipGlyphWhitespace(string path, ref int index)
    {
        while (index < path.Length && path[index] is ' ' or '\t' or '\r' or '\n')
            index++;
    }

    private static bool ValidateImage(ImageRef? image)
    {
        if (image is null)
            return true;
        if (string.IsNullOrWhiteSpace(image.Source)
            || image.Source.Length > 2048
            || image.Source.Any(char.IsControl))
        {
            return false;
        }
        if (!IsDisplayText(image.Caption, MaximumSubtitleLength, required: false))
            return false;
        return IsDisplayText(image.FallbackSeed, MaximumTitleLength, required: false);
    }

    private static bool ValidateBranding(GameBranding? branding)
    {
        if (branding is null)
            return true;
        if (!ValidateImage(branding.Logo) || !ValidateImage(branding.Backdrop))
            return false;
        return IsDisplayText(branding.Lettering, 64, required: false);
    }

    private static bool IsDisplayText(string? value, int maximumLength, bool required)
    {
        if (value is null)
            return !required;
        if (required && string.IsNullOrWhiteSpace(value))
            return false;
        return value.Length <= maximumLength && !value.Any(char.IsControl);
    }

    private static bool IsCollectionName(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= MaximumCollectionNameLength
        && !value.Any(char.IsControl);

    private static bool ValidatePackage(SurfacePackage? package)
    {
        if (package is null)
            return true;
        if (!IsBoundedSafeToken(package.Version, MaximumPackageVersionLength)
            || !IsBoundedSafeToken(package.Provider, MaximumPackageProviderLength)
            || !IsBoundedSafeToken(package.Channel, MaximumPackageChannelLength)
            || !IsBoundedSafeToken(package.Architecture, MaximumPackageArchitectureLength)
            || package.Bytes < 0
            || !IsPackageRevision(package.Revision)
            || !ValidatePackageTarget(package.Target)
            || !ValidatePackageReleaseTag(package.ReleaseTag)
            || !ValidatePackageUpdateFrom(package.UpdateFrom))
        {
            return false;
        }
        return true;
    }

    private static bool ValidatePackageTarget(string? target) =>
        IsDisplayText(target, MaximumPackageTargetLength, required: false);

    private static bool ValidatePackageUpdateFrom(string? updateFrom) =>
        IsDisplayText(updateFrom, MaximumPackageUpdateFromLength, required: false);

    // Upstream tags are display identity, never URLs or paths.
    private static bool ValidatePackageReleaseTag(string? releaseTag)
    {
        if (releaseTag is null)
            return true;
        if (!IsBoundedSafeToken(releaseTag, MaximumPackageReleaseTagLength))
            return false;
        return !releaseTag.Contains(':')
            && char.IsAsciiLetterOrDigit(releaseTag[0]);
    }

    private static bool IsBoundedSafeToken(string? value, int maximumLength) =>
        value is not null && value.Length <= maximumLength && IsSafeToken(value);

    private static bool IsPackageRevision(string? value)
    {
        if (value is null || value.Length != PackageRevisionLength)
            return false;
        foreach (var character in value)
        {
            if (!((character >= '0' && character <= '9')
                || (character >= 'a' && character <= 'f')))
            {
                return false;
            }
        }
        return true;
    }

    private static bool IsQualifiedSurfaceId(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > MaximumSurfaceIdLength)
            return false;
        var segments = value.Split('.');
        if (segments.Length < 2)
            return false;
        foreach (var segment in segments)
        {
            if (segment.Length == 0 || !char.IsAsciiLetterOrDigit(segment[0]))
                return false;
            foreach (var character in segment)
            {
                if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-'))
                    return false;
            }
        }
        return true;
    }

    private static bool IsCanonicalId(string? value)
    {
        if (!IsSafeToken(value))
            return false;
        return char.IsAsciiLetterOrDigit(value![0]);
    }

    private static bool IsSafeToken(string? value)
    {
        if (string.IsNullOrEmpty(value)
            || value.Length > MaximumTokenLength
            || string.IsNullOrWhiteSpace(value)
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || value.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character)
                && character is not ('_' or '-' or ':' or '.'))
            {
                return false;
            }
        }
        return value[^1] is not (':' or '.');
    }

    private static bool IsSafeCodeToken(string? value)
    {
        if (string.IsNullOrEmpty(value) || value.Length > 64 || !char.IsAsciiLetter(value[0]))
            return false;
        foreach (var character in value)
        {
            if (!char.IsAsciiLetterOrDigit(character) && character is not ('.' or '_' or '-'))
                return false;
        }
        return true;
    }
}
