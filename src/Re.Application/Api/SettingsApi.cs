using Re.Product;
using Re.Product.Api;

namespace Re.Application.Api;

public sealed partial class ApplicationApi
{
    /// <inheritdoc />
    public Task<SettingsSnapshot> GetSettingsAsync(CancellationToken ct = default)
    {
        return GuardAsync(async token =>
        {
            await _trustGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var settings = Require(_deps.Settings, "settings");
                var snapshot = Snapshot();
                var list = await settings.ListAsync(token).ConfigureAwait(false);
                return new SettingsSnapshot(
                    list.Settings.Select(MapSetting).ToArray(),
                    snapshot.CatalogGeneration,
                    snapshot.Revision)
                {
                    DaemonEpoch = snapshot.DaemonEpoch,
                };
            }
            finally
            {
                _trustGate.Release();
            }
        }, ct);
    }

    /// <inheritdoc />
    public Task<SettingView> GetSettingAsync(string key, CancellationToken ct = default)
    {
        var settingKey = RequireText(key, nameof(key));
        return GuardAsync(async token =>
        {
            await _trustGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                var settings = Require(_deps.Settings, "settings");
                return MapSetting(await settings.GetAsync(settingKey, token).ConfigureAwait(false));
            }
            finally
            {
                _trustGate.Release();
            }
        }, ct);
    }

    /// <inheritdoc />
    public Task<SettingView> SetSettingAsync(
        string key,
        string value,
        ConsentGrant consent,
        CancellationToken ct = default)
    {
        var settingKey = RequireText(key, nameof(key));
        ArgumentNullException.ThrowIfNull(value);
        return GuardAsync(async token =>
        {
            EffectPlanner.RequireSingleStep(consent, EffectKind.Write);
            var settings = Require(_deps.Settings, "settings");
            if (!string.Equals(settingKey, ProductSettingKeys.TrustMode, StringComparison.Ordinal))
            {
                var saved = await settings.SetAsync(settingKey, value, token).ConfigureAwait(false);
                PublishSettingChanged(saved);
                return MapSetting(saved);
            }

            await _trustGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                return await SetTrustModeCoreAsync(settings, settingKey, value, token)
                    .ConfigureAwait(false);
            }
            finally
            {
                _trustGate.Release();
            }
        }, ct);
    }

    /// <inheritdoc />
    public Task<LocalIdentity?> GetLocalIdentityAsync(CancellationToken ct = default)
    {
        return GuardAsync(async token =>
        {
            var identities = Require(_deps.LocalIdentities, "local-identity");
            return await identities.CurrentAsync(token).ConfigureAwait(false);
        }, ct);
    }

    /// <inheritdoc />
    public Task<LocalIdentity> RenameLocalIdentityAsync(
        string displayName,
        ConsentGrant consent,
        CancellationToken ct = default)
    {
        var name = RequireText(displayName, nameof(displayName));
        return GuardAsync(async token =>
        {
            EffectPlanner.RequireSingleStep(consent, EffectKind.Write);
            var identities = Require(_deps.LocalIdentities, "local-identity");
            var identity = await identities.RenameAsync(name, token).ConfigureAwait(false);
            _state.PublishDomain("identity");
            return identity;
        }, ct);
    }

    private void PublishSettingChanged(LauncherSettingView saved) =>
        _state.PublishDomain(
            "settings",
            diagnostics:
            [
                new ApiDiagnostic(
                    "settings.changed",
                    ApiSeverity.Info,
                    $"Setting '{saved.Key}' was stored.",
                    Details: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["key"] = saved.Key,
                        ["source"] = saved.Source,
                    }),
            ]);

    private async Task<SettingView> SetTrustModeCoreAsync(
        ISettingsService settings,
        string settingKey,
        string requestedTrustMode,
        CancellationToken token)
    {
        var previous = await settings.GetAsync(settingKey, token).ConfigureAwait(false);
        var (generation, digest, currentTrustMode, contract) = _state.Catalog();
        if (_deps.ReloadCatalog is null && _deps.RequireCatalogReload)
        {
            throw BuildReloadFailure(
                previous?.Value ?? currentTrustMode,
                requestedTrustMode,
                new InvalidOperationException(
                    "The host requires a catalog reload handler, but none is wired."),
                rollbackFailure: null);
        }
        var saved = await settings.SetAsync(settingKey, requestedTrustMode, token)
            .ConfigureAwait(false);
        if (string.Equals(currentTrustMode, saved.Value, StringComparison.Ordinal))
            return MapSetting(saved);

        if (_deps.ReloadCatalog is null)
        {
            // CLI one-shot in-process behavior until its own reload path exists. Host/daemon
            // runtimes set RequireCatalogReload so they can never advertise a synthetic catalog.
            var nextDigest = EffectPlanner.Fingerprint(
                "catalog.trust", generation, digest, saved.Value, contract);
            var generationHash = EffectPlanner.Fingerprint(
                "catalog.generation", generation, nextDigest, saved.Value);
            var nextGeneration = $"gen-{generationHash[..16]}";
            _state.PublishCatalog(nextGeneration, nextDigest, saved.Value, contract);
            return MapSetting(saved);
        }

        var reload = _deps.ReloadCatalog;
        var reloadInvoked = false;
        var forwardResultValidated = false;
        var revisionBeforeReload = Snapshot().Revision;
        try
        {
            reloadInvoked = true;
            var result = await reload(
                new CatalogReloadRequest(saved.Value, currentTrustMode), token)
                .ConfigureAwait(false);
            ValidateReloadResult(result, saved.Value);
            forwardResultValidated = true;
            // Commit point: observe cancellation before advertising. If the host already swapped a
            // generation, the rollback path reloads the previous trust mode and restores both the
            // stored setting and the advertised catalog identity.
            token.ThrowIfCancellationRequested();
            PublishReloadResultIfNeeded(
                result!, revisionBeforeReload, generation, digest, currentTrustMode, saved.Value);
            return MapSetting(saved);
        }
        catch (Exception exception)
        {
            var restoreError = await TryRestoreSettingAsync(
                settings, settingKey, previous, CancellationToken.None).ConfigureAwait(false);
            var identityError = await TryRollbackCatalogAsync(
                reload,
                previous?.Value ?? currentTrustMode,
                saved.Value,
                generation,
                digest,
                currentTrustMode,
                contract,
                reloadInvoked,
                forwardResultValidated,
                CancellationToken.None).ConfigureAwait(false);
            var rollbackFailure = CombineRollbackFailures(restoreError, identityError);
            if (exception is OperationCanceledException && rollbackFailure is null)
                throw;
            throw BuildReloadFailure(
                previous?.Value ?? currentTrustMode,
                saved.Value,
                exception,
                rollbackFailure);
        }
    }

    private void PublishReloadResultIfNeeded(
        CatalogReloadResult result,
        long revisionBeforeReload,
        string originalGeneration,
        string originalDigest,
        string originalTrustMode,
        string requestedTrustMode)
    {
        var current = _state.Catalog();
        if (IdentityMatches(current, result))
            return;
        var revisionNow = Snapshot().Revision;
        if (revisionNow == revisionBeforeReload)
        {
            // No host publication happened during the callback (the in-process fake/test or a
            // legacy local callback): advertise the validated result here.
            if (!string.Equals(current.Generation, originalGeneration, StringComparison.Ordinal)
                || !string.Equals(current.Digest, originalDigest, StringComparison.Ordinal)
                || !string.Equals(current.TrustMode, originalTrustMode, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The catalog state moved while the trust-mode reload callback was running.");
            }
            _state.PublishCatalog(
                result.CatalogGeneration,
                result.CatalogDigest,
                result.TrustMode,
                result.ModuleContractVersion,
                result.ChangedModules);
            return;
        }
        // The host owns generation publication under its switch lock. A newer generation may have
        // been published while this call resumed; never regress it to the older trust result.
        if (string.Equals(current.TrustMode, requestedTrustMode, StringComparison.Ordinal)
            && string.Equals(current.ContractVersion, result.ModuleContractVersion, StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidOperationException(
            "The catalog state changed concurrently during the trust-mode reload.");
    }

    private static void ValidateReloadResult(CatalogReloadResult? result, string expectedTrustMode)
    {
        if (result is null
            || string.IsNullOrWhiteSpace(result.CatalogGeneration)
            || string.IsNullOrWhiteSpace(result.CatalogDigest)
            || string.IsNullOrWhiteSpace(result.ModuleContractVersion)
            || !string.Equals(result.TrustMode, expectedTrustMode, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "The catalog reload returned an incomplete or mismatched identity.");
        }
    }

    private async Task<Exception?> TryRollbackCatalogAsync(
        Func<CatalogReloadRequest, CancellationToken, Task<CatalogReloadResult>> reload,
        string previousTrustMode,
        string requestedTrustMode,
        string originalGeneration,
        string originalDigest,
        string originalTrustMode,
        string originalContractVersion,
        bool reloadInvoked,
        bool forwardResultValidated,
        CancellationToken ct)
    {
        if (!reloadInvoked
            || string.Equals(previousTrustMode, requestedTrustMode, StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            var revisionBeforeRollback = Snapshot().Revision;
            using var scope = CatalogReloadScope.Enter(new CatalogReloadRollbackContext(
                previousTrustMode,
                requestedTrustMode,
                originalGeneration,
                originalDigest,
                originalTrustMode,
                originalContractVersion));
            var result = await reload(
                new CatalogReloadRequest(previousTrustMode, requestedTrustMode), ct)
                .ConfigureAwait(false);
            ValidateReloadResult(result, previousTrustMode);
            var current = _state.Catalog();
            if (!IdentityMatches(current, result!))
            {
                var revisionAfter = Snapshot().Revision;
                var sameOriginalIdentity = string.Equals(
                        result!.CatalogGeneration, originalGeneration, StringComparison.Ordinal)
                    && string.Equals(result.CatalogDigest, originalDigest, StringComparison.Ordinal)
                    && string.Equals(result.TrustMode, originalTrustMode, StringComparison.Ordinal)
                    && string.Equals(
                        result.ModuleContractVersion, originalContractVersion, StringComparison.Ordinal);
                if ((forwardResultValidated || sameOriginalIdentity)
                    && (revisionAfter == revisionBeforeRollback
                        || !string.Equals(current.TrustMode, previousTrustMode, StringComparison.Ordinal)))
                {
                    // The host callback owns publication of its swap; when a standalone callback
                    // does not publish, advertise its authoritative rollback identity here. A
                    // changed generation/digest from a validated host swap is accepted as
                    // authoritative instead of being treated as rollback failure.
                    _state.PublishCatalog(
                        result!.CatalogGeneration,
                        result.CatalogDigest,
                        result.TrustMode,
                        result.ModuleContractVersion,
                        result.ChangedModules);
                }
            }
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static bool IdentityMatches(
        (string Generation, string Digest, string TrustMode, string ContractVersion) current,
        CatalogReloadResult result) =>
        string.Equals(current.Generation, result.CatalogGeneration, StringComparison.Ordinal)
        && string.Equals(current.Digest, result.CatalogDigest, StringComparison.Ordinal)
        && string.Equals(current.TrustMode, result.TrustMode, StringComparison.Ordinal)
        && string.Equals(current.ContractVersion, result.ModuleContractVersion, StringComparison.Ordinal);

    private static async Task<Exception?> TryRestoreSettingAsync(
        ISettingsService settings,
        string settingKey,
        LauncherSettingView? previous,
        CancellationToken ct)
    {
        if (previous is null)
            return null;
        try
        {
            await settings.SetAsync(settingKey, previous.Value, ct).ConfigureAwait(false);
            return null;
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    private static Exception? CombineRollbackFailures(Exception? settingFailure, Exception? identityFailure) =>
        (settingFailure, identityFailure) switch
        {
            (null, null) => null,
            (not null, null) => settingFailure,
            (null, not null) => identityFailure,
            _ => new InvalidOperationException(
                $"{settingFailure.Message} {identityFailure.Message}"),
        };

    private static ApiException BuildReloadFailure(
        string previousTrustMode,
        string requestedTrustMode,
        Exception cause,
        Exception? rollbackFailure)
    {
        var details = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["previousTrustMode"] = previousTrustMode,
            ["requestedTrustMode"] = requestedTrustMode,
            ["reason"] = ApiRedaction.RedactText(cause.Message),
        };
        if (rollbackFailure is not null)
        {
            details["rollbackFailed"] = "true";
            details["rollbackReason"] = ApiRedaction.RedactText(rollbackFailure.Message);
        }
        return new ApiException(new ApiError(
            ApiErrorCodes.CatalogReloadFailed,
            rollbackFailure is null
                ? "The trust mode change could not reload the catalog generation; the setting was rolled back."
                : "The trust mode change failed and its rollback could not be completed consistently.",
            details));
    }

    private static SettingView MapSetting(LauncherSettingView view)
    {
        ArgumentNullException.ThrowIfNull(view);
        return new SettingView(
            view.Key,
            view.Value,
            view.Source,
            view.Default,
            view.Description,
            view.Allowed,
            ValueKind(view.Key, view.Allowed));
    }

    private static string ValueKind(string key, IReadOnlyList<string> allowed)
    {
        if (allowed.Count > 0 && allowed.All(item => bool.TryParse(item, out _)))
            return "bool";
        if (allowed.Count > 0)
            return "enum";
        if (string.Equals(key, ProductSettingKeys.RegistryUrl, StringComparison.Ordinal))
            return "url";
        return "string";
    }
}
