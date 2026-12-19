using System.Globalization;
using Re.Application.Launching;
using Re.GameKit;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Diagnostics;

/// <summary>Projects diagnostic runs and persisted session snapshots into the typed, pathless
/// application API shapes. On-demand queries never persist; only the supervised launch
/// session-stop hook writes one bounded snapshot. The log reader uses only game-declared sources
/// that pass host containment, applies bounded tail reads and redacts before returning text.</summary>
internal sealed class InstanceDiagnosticsService
{
    private const int SessionStopTailLines = 500;
    private const int MaximumFindings = DiagnosticsWorkflow.MaximumFindings;
    private const int MaximumWarnings = 64;
    private const int MaximumLogWarnings = 8;

    private readonly DiagnosticsWorkflow _workflow;
    private readonly DiagnosticPackCatalog? _packs;
    private readonly DiagnosticSessionSnapshotStore _snapshots;
    private readonly ILaunchSessionOutputs? _launchOutputs;
    private readonly string? _launchOutputRoot;
    private readonly TimeProvider _time;

    internal InstanceDiagnosticsService(
        DiagnosticsWorkflow workflow,
        DiagnosticPackCatalog? packs,
        DiagnosticSessionSnapshotStore snapshots,
        ILaunchSessionOutputs? launchOutputs = null,
        string? launchOutputRoot = null,
        TimeProvider? time = null)
    {
        _workflow = workflow ?? throw new ArgumentNullException(nameof(workflow));
        _packs = packs;
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _launchOutputs = launchOutputs;
        _launchOutputRoot = launchOutputRoot;
        _time = time ?? TimeProvider.System;
    }

    internal DiagnosticSessionSnapshotStore Snapshots => _snapshots;

    internal async Task<InstanceDiagnosticsReport> QueryAsync(
        string gameId,
        string instanceId,
        string? sourceId,
        int tailLines,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var run = await _workflow.DiagnoseRunAsync(
                gameId,
                new DiagnosticRequest(instanceId, sourceId, tailLines),
                ct)
            .ConfigureAwait(false);
        return Project(
            run,
            fromLastRun: false,
            stale: false,
            staleReason: null,
            sessionId: null,
            exitCode: null);
    }

    internal InstanceDiagnosticsReport? GetLast(
        string gameId,
        string instanceId,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var snapshot = _snapshots.Read(gameId, instanceId);
        if (snapshot is null)
            return null;
        var currentDigest = LoadCatalogSafe(ct).RuleCatalogDigest;
        var stale = !string.Equals(
            snapshot.RuleCatalogDigest,
            currentDigest,
            StringComparison.Ordinal);
        return ProjectSnapshot(snapshot, stale);
    }

    internal async Task<InstanceLogTail> ReadLogAsync(
        string gameId,
        string instanceId,
        string? sourceId,
        int tailLines,
        string? minimumLevel,
        string? contains,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        var sources = await _workflow
            .ResolveDeclaredSourcesAsync(gameId, instanceId, ct)
            .ConfigureAwait(false);

        var errorGameId = DiagnosticProjection.SanitizeErrorText(gameId, 128);
        var errorInstanceId = DiagnosticProjection.SanitizeErrorText(instanceId, 128);
        var readableSources = sources
            .Where(source => source is not null
                && DiagnosticRulePackVocabulary.SourceKinds.Contains(source.Kind))
            .ToArray();
        DiagnosticSource? selected;
        if (!string.IsNullOrWhiteSpace(sourceId))
        {
            selected = readableSources.FirstOrDefault(source =>
                string.Equals(source.Id, sourceId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (selected is null)
            {
                throw new DiagnosticException(
                    DiagnosticErrorCodes.NoSource,
                    $"Game '{errorGameId}' declares no diagnostic log source "
                    + $"'{DiagnosticProjection.SanitizeErrorText(sourceId, 128)}' for instance "
                    + $"'{errorInstanceId}'.");
            }
        }
        else
        {
            selected = readableSources.FirstOrDefault();
            if (selected is null)
            {
                throw new DiagnosticException(
                    DiagnosticErrorCodes.NoSource,
                    $"Game '{errorGameId}' declares no diagnostic log source for instance "
                    + $"'{errorInstanceId}'.");
            }
        }

        var safeSelectedId = DiagnosticProjection.SanitizeErrorText(selected.Id, 128);

        LogLevel? parsedLevel = null;
        if (!string.IsNullOrWhiteSpace(minimumLevel))
        {
            if (!LogLevelParser.TryParse(minimumLevel, out var level))
            {
                throw new DiagnosticException(
                    DiagnosticErrorCodes.InvalidRequest,
                    $"Unknown minimum log level '{minimumLevel}'.");
            }
            parsedLevel = level;
        }

        LaunchSessionOutput? latestOutput = null;
        var latestRead = false;
        async Task<LaunchSessionOutput?> LatestOutputAsync()
        {
            if (latestRead)
                return latestOutput;
            latestRead = true;
            if (_launchOutputs is null)
                return null;
            try
            {
                latestOutput = await _launchOutputs
                    .LatestAsync(gameId, instanceId, ct)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                latestOutput = null;
            }
            return latestOutput;
        }

        var resolution = await DiagnosticRuleEngine.TryResolveSourceAsync(
                selected,
                gameId,
                instanceId,
                _launchOutputs,
                _launchOutputRoot,
                LatestOutputAsync,
                ct)
            .ConfigureAwait(false);
        if (resolution.Path is null)
        {
            var warning = resolution.Warning is null
                ? null
                : DiagnosticProjection.SanitizeErrorText(resolution.Warning);
            throw new DiagnosticException(
                DiagnosticErrorCodes.SourceUnreadable,
                string.IsNullOrWhiteSpace(warning)
                    ? $"Source '{safeSelectedId}' could not be read."
                    : warning);
        }

        LogTail tail;
        try
        {
            tail = await LogTailReader.ReadAsync(
                    resolution.Path,
                    new LogTailOptions
                    {
                        Lines = tailLines,
                        MaxBytes = DiagnosticRuleEngine.MaximumSourceBytes,
                        MaxDecompressedBytes = DiagnosticRuleEngine.MaximumDecompressedBytes,
                        MaxLineCharacters = DiagnosticRuleEngine.MaximumLineCharacters,
                        Filter = string.IsNullOrEmpty(contains) ? null : contains,
                        MinimumLevel = parsedLevel,
                    },
                    ct)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is LogTailException
            or IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            throw new DiagnosticException(
                DiagnosticErrorCodes.SourceUnreadable,
                $"Source '{safeSelectedId}' could not be read.");
        }

        var lineShortened = false;
        var lines = tail.Records
            .Select((record, index) => new InstanceLogLine(
                tail.StartLine + index + 1,
                DiagnosticProjection.SanitizeLogText(record.Text, ref lineShortened),
                LevelToken(record.Level)))
            .ToArray();
        var byteWindowed = tail.Windowed
            && (!tail.AtEnd
                || tail.ShortenedLines == 0
                || tail.FileBytes > DiagnosticRuleEngine.MaximumSourceBytes);
        var shortened = tail.ShortenedLines > 0 || lineShortened;
        var lineWindowed = tail.StartLine > 0 || lines.Length < tail.TotalLines;
        var warningList = new List<string>(3);
        if (byteWindowed)
            warningList.Add("Log tail is a bounded window of the file.");
        if (lineWindowed)
            warningList.Add("Log tail is bounded to the requested line count.");
        if (shortened)
            warningList.Add("Log lines were shortened to the bounded line length.");
        var warningClipped = false;
        var warnings = DiagnosticProjection.SanitizeWarnings(
            warningList,
            MaximumLogWarnings,
            DiagnosticSessionSnapshotStore.MaximumWarningCharacters,
            ref warningClipped);
        var sourceClipped = false;
        var source = ToSource(selected, ref sourceClipped);
        var windowed = byteWindowed || lineWindowed;
        var truncated = shortened || byteWindowed || warningClipped || sourceClipped;
        var result = new InstanceLogTail(
            gameId,
            instanceId,
            source,
            lines,
            tail.TotalLines,
            tail.StartLine,
            windowed,
            truncated,
            _time.GetUtcNow(),
            warnings);
        return DiagnosticReplyBounds.BoundLogTail(result);
    }

    /// <summary>Runs the shared diagnostic engine with the bounded session-stop tail and writes
    /// one snapshot. Never throws for ordinary failures; the supervised launch result is never
    /// affected by diagnostic capture.</summary>
    internal async Task CaptureSessionStopAsync(
        LaunchSessionStop stop,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(stop);
        if (string.IsNullOrWhiteSpace(stop.GameId) || string.IsNullOrWhiteSpace(stop.InstanceId))
            return;
        var capturedAt = stop.EndedAt == default ? _time.GetUtcNow() : stop.EndedAt;
        try
        {
            var captureOrdinal = stop.CaptureOrdinal;
            var run = await _workflow.DiagnoseRunAsync(
                    stop.GameId,
                    new DiagnosticRequest(stop.InstanceId, SourceId: null, TailLines: SessionStopTailLines),
                    ct)
                .ConfigureAwait(false);
            var report = Project(
                run,
                fromLastRun: true,
                stale: false,
                staleReason: null,
                sessionId: stop.SessionId,
                exitCode: stop.ExitCode);
            var snapshot = new InstanceDiagnosticsSnapshot(
                DiagnosticSessionSnapshotStore.CurrentSchemaVersion,
                report.GameId,
                report.InstanceId,
                report.SessionId,
                report.ExitCode,
                report.GeneratedAt,
                report.RuleCatalogDigest ?? string.Empty,
                report.Sources,
                report.Findings,
                report.Warnings,
                run.Stats.Truncated,
                run.Stats.RulesEvaluated,
                run.Stats.PacksEvaluated,
                run.Stats.SourcesRead)
            {
                CapturedAt = capturedAt,
                CaptureOrdinal = captureOrdinal,
            };
            _snapshots.Write(snapshot);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // Session-stop diagnostics are observability; capture must never alter launch.
        }
    }

    private const string TruncationWarning =
        "Diagnostic results were truncated to host bounds.";

    private InstanceDiagnosticsReport Project(
        DiagnosticRun run,
        bool fromLastRun,
        bool stale,
        string? staleReason,
        string? sessionId,
        int? exitCode)
    {
        var generatedAt = DateTimeOffset.TryParse(
            run.Report.GeneratedUtc,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var parsed)
            ? parsed
            : _time.GetUtcNow();
        var clipped = false;
        var rawSources = (run.Sources ?? [])
            .Where(source => source is not null)
            .Select(source => new InstanceDiagnosticSource(
                source.Id,
                source.Kind,
                string.IsNullOrWhiteSpace(source.DisplayName) ? source.Id : source.DisplayName))
            .ToArray();
        var sources = DiagnosticProjection.SanitizeSources(rawSources, ref clipped);
        var reportFindings = run.Report.Findings ?? [];
        var rawFindings = new List<InstanceDiagnosticFinding>(
            Math.Min(reportFindings.Count, MaximumFindings));
        for (var index = 0; index < reportFindings.Count && index < MaximumFindings; index++)
        {
            var finding = reportFindings[index];
            if (finding is null)
            {
                clipped = true;
                continue;
            }
            var metadata = index < run.Findings.Count
                ? run.Findings[index]
                : new DiagnosticFindingMetadata(finding.Code, null, null, null, null);
            rawFindings.Add(new InstanceDiagnosticFinding(
                finding.Code,
                SeverityOf(finding.Severity),
                finding.Title,
                metadata?.TitleKey,
                finding.Detail,
                metadata?.DetailKey,
                double.IsFinite(finding.Confidence) ? Math.Clamp(finding.Confidence, 0, 1) : 0,
                (finding.Evidence ?? [])
                    .Where(evidence => evidence is not null)
                    .Select(evidence => new InstanceDiagnosticEvidence(
                        evidence.SourceId,
                        evidence.Line,
                        evidence.Excerpt))
                    .ToArray(),
                ActionsOf(metadata?.Next),
                metadata?.PackId));
        }
        if (reportFindings.Count > MaximumFindings)
            clipped = true;
        var findings = DiagnosticProjection.SanitizeFindings(rawFindings, ref clipped);
        var cleanedSessionId = sessionId is null
            ? null
            : DiagnosticProjection.CleanText(
                sessionId,
                DiagnosticSessionSnapshotStore.MaximumIdentifierCharacters,
                ref clipped);
        if (string.IsNullOrEmpty(cleanedSessionId))
            cleanedSessionId = null;
        var digest = DiagnosticProjection.CleanText(
            run.Stats.RuleCatalogDigest,
            DiagnosticSessionSnapshotStore.MaximumIdentifierCharacters,
            ref clipped,
            scrubPaths: false);
        var reportWarnings = run.Report.Warnings ?? [];
        if (reportWarnings.Count > MaximumWarnings)
            clipped = true;
        var rawWarnings = new List<string>(reportWarnings.Count + 1);
        if (run.Stats.Truncated || clipped)
            rawWarnings.Add(TruncationWarning);
        rawWarnings.AddRange(reportWarnings);
        var warnings = DiagnosticProjection.SanitizeWarnings(
            rawWarnings,
            MaximumWarnings,
            DiagnosticSessionSnapshotStore.MaximumWarningCharacters,
            ref clipped);
        if (clipped && !warnings.Contains(TruncationWarning, StringComparer.Ordinal))
        {
            warnings = [
                TruncationWarning,
                .. warnings.Take(MaximumWarnings - 1),
            ];
        }
        var truncated = run.Stats.Truncated || clipped;
        var report = new InstanceDiagnosticsReport(
            run.Report.GameId,
            run.Report.InstanceId,
            generatedAt,
            sources,
            findings,
            warnings,
            truncated,
            fromLastRun,
            stale,
            staleReason,
            digest,
            cleanedSessionId,
            exitCode,
            CatalogGeneration: string.Empty,
            StateRevision: 0,
            DaemonEpoch: string.Empty);
        return DiagnosticReplyBounds.BoundReport(report);
    }

    private static InstanceDiagnosticsReport ProjectSnapshot(
        InstanceDiagnosticsSnapshot snapshot,
        bool stale)
    {
        var clipped = false;
        var rawSources = (snapshot.Sources ?? [])
            .Where(source => source is not null)
            .Select(source => new InstanceDiagnosticSource(
                source.Id,
                source.Kind,
                source.DisplayName ?? source.Id))
            .ToArray();
        var sources = DiagnosticProjection.SanitizeSources(rawSources, ref clipped);
        var rawFindings = new List<InstanceDiagnosticFinding>(
            Math.Min(snapshot.Findings?.Count ?? 0, MaximumFindings));
        foreach (var finding in snapshot.Findings ?? [])
        {
            if (finding is null)
            {
                clipped = true;
                continue;
            }
            var rawEvidence = new List<InstanceDiagnosticEvidence>();
            foreach (var evidence in finding.Evidence ?? [])
            {
                if (evidence is null)
                {
                    clipped = true;
                    continue;
                }
                rawEvidence.Add(new InstanceDiagnosticEvidence(
                    evidence.SourceId,
                    evidence.Line,
                    evidence.Excerpt));
            }
            var rawActions = new List<NextAction>();
            if (finding.Actions is { } actions)
            {
                foreach (var action in actions)
                {
                    if (action is null)
                    {
                        clipped = true;
                        continue;
                    }
                    rawActions.Add(new NextAction(
                        action.Kind,
                        action.Subject,
                        action.OperationId,
                        action.Parameters));
                }
            }
            rawFindings.Add(new InstanceDiagnosticFinding(
                finding.Code ?? string.Empty,
                finding.Severity,
                finding.Title ?? string.Empty,
                finding.TitleKey,
                finding.Detail ?? string.Empty,
                finding.DetailKey,
                finding.Confidence,
                rawEvidence.ToArray(),
                rawActions.Count == 0 ? null : rawActions.ToArray(),
                finding.PackId));
        }
        var findings = DiagnosticProjection.SanitizeFindings(rawFindings, ref clipped);
        var digest = DiagnosticProjection.CleanText(
            snapshot.RuleCatalogDigest,
            DiagnosticSessionSnapshotStore.MaximumIdentifierCharacters,
            ref clipped,
            scrubPaths: false);
        var sessionId = snapshot.SessionId is null
            ? null
            : DiagnosticProjection.CleanText(
                snapshot.SessionId,
                DiagnosticSessionSnapshotStore.MaximumIdentifierCharacters,
                ref clipped);
        if (string.IsNullOrEmpty(sessionId))
            sessionId = null;
        var snapshotWarnings = snapshot.Warnings ?? [];
        if (snapshotWarnings.Count > MaximumWarnings)
            clipped = true;
        var rawWarnings = new List<string>(snapshotWarnings.Count + 1);
        if (snapshot.Truncated || clipped)
            rawWarnings.Add(TruncationWarning);
        rawWarnings.AddRange(snapshotWarnings);
        var warnings = DiagnosticProjection.SanitizeWarnings(
            rawWarnings,
            MaximumWarnings,
            DiagnosticSessionSnapshotStore.MaximumWarningCharacters,
            ref clipped);
        if (clipped && !warnings.Contains(TruncationWarning, StringComparer.Ordinal))
        {
            warnings = [
                TruncationWarning,
                .. warnings.Take(MaximumWarnings - 1),
            ];
        }
        var report = new InstanceDiagnosticsReport(
            snapshot.GameId,
            snapshot.InstanceId,
            snapshot.GeneratedAt,
            sources,
            findings,
            warnings,
            snapshot.Truncated || clipped,
            FromLastRun: true,
            Stale: stale,
            StaleReason: stale ? "rules.changed" : null,
            RuleCatalogDigest: digest,
            SessionId: sessionId,
            ExitCode: snapshot.ExitCode,
            CatalogGeneration: string.Empty,
            StateRevision: 0,
            DaemonEpoch: string.Empty);
        return DiagnosticReplyBounds.BoundReport(report);
    }

    private DiagnosticPackCatalogSnapshot LoadCatalogSafe(CancellationToken ct)
    {
        if (_packs is null)
            return DiagnosticPackCatalogSnapshot.Empty;
        try
        {
            return _packs.Load(ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return DiagnosticPackCatalogSnapshot.Empty;
        }
    }

    private static IReadOnlyList<NextAction>? ActionsOf(DiagnosticRuleNext? next)
    {
        if (next is null)
            return null;
        var actions = new List<NextAction>(1)
        {
            new(next.Kind, next.SourceKind),
        };
        return actions;
    }

    private static ApiSeverity SeverityOf(string? severity) =>
        severity?.ToLowerInvariant() switch
        {
            DiagnosticSeverities.Error => ApiSeverity.Error,
            DiagnosticSeverities.Warning => ApiSeverity.Warning,
            _ => ApiSeverity.Info,
        };

    private static InstanceDiagnosticSource? ToSource(DiagnosticSource source, ref bool clipped) =>
        DiagnosticProjection.SanitizeSource(
            new InstanceDiagnosticSource(
                source.Id,
                source.Kind,
                string.IsNullOrWhiteSpace(source.DisplayName) ? source.Id : source.DisplayName!),
            ref clipped);

    private static string LevelToken(LogLevel level) => level switch
    {
        LogLevel.Trace => "trace",
        LogLevel.Debug => "debug",
        LogLevel.Info => "info",
        LogLevel.Warn => "warn",
        LogLevel.Error => "error",
        LogLevel.Fatal => "fatal",
        _ => "unknown",
    };
}
