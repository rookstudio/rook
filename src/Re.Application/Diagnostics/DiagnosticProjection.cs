using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Re.GameKit;
using Re.Product;
using Re.Product.Api;

namespace Re.Application.Diagnostics;

/// <summary>Shared redaction, clipping and closed-set normalization for every diagnostics value
/// that reaches a typed API response or persisted snapshot. Paths, argv, unbounded legacy game
/// text and unknown source/action kinds never leave the host through the diagnostics surface.</summary>
internal static class DiagnosticProjection
{
    internal const int MaximumDisplayNameCharacters = 160;
    internal const int MaximumSourceKindCharacters = 64;
    internal const int MaximumCodeCharacters = 128;
    internal const int MaximumKeyCharacters = 256;
    internal const int MaximumPackIdCharacters = 64;
    internal const int MaximumActionParameters = 8;
    internal const int MaximumParameterKeyCharacters = 64;
    internal const int MaximumParameterValueCharacters = 128;
    internal const int MaximumLogLineCharacters = 2000;

    internal const string BudgetBoundedReportWarning =
        "Diagnostics were bounded to fit the reply budget.";
    internal const string BudgetBoundedLogWarning =
        "Log tail was bounded to fit the reply budget.";

    private static readonly IReadOnlySet<string> ClosedSourceKinds = new HashSet<string>(
        StringComparer.Ordinal)
    {
        DiagnosticSourceKinds.SessionLog,
        DiagnosticSourceKinds.GameLog,
        DiagnosticSourceKinds.CrashReport,
        DiagnosticSourceKinds.System,
        DiagnosticSourceKinds.Config,
        DiagnosticSourceKinds.SessionOutput,
    };

    private static readonly IReadOnlySet<string> ClosedActionKinds =
        DiagnosticRuleNext.Kinds;

    private static readonly Regex LocalPath = new(
        @"(?<![\w:/\\)])(?:[A-Za-z]:\\|/)(?:[^\s""'<>|,;:()\[\]{}]+)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static string SanitizeErrorText(
        string? value,
        int maximum = DiagnosticSessionSnapshotStore.MaximumWarningCharacters)
    {
        var clipped = false;
        return CleanText(value, maximum, ref clipped);
    }

    internal static bool IsKnownSourceKind(string? kind) =>
        kind is not null && ClosedSourceKinds.Contains(kind);

    internal static bool TryNormalizeSourceKind(
        string? kind,
        bool includeConfig,
        out string normalized)
    {
        normalized = kind?.Trim().ToLowerInvariant() switch
        {
            DiagnosticSourceKinds.SessionLog => DiagnosticSourceKinds.SessionLog,
            DiagnosticSourceKinds.GameLog => DiagnosticSourceKinds.GameLog,
            DiagnosticSourceKinds.CrashReport => DiagnosticSourceKinds.CrashReport,
            DiagnosticSourceKinds.System => DiagnosticSourceKinds.System,
            DiagnosticSourceKinds.SessionOutput => DiagnosticSourceKinds.SessionOutput,
            DiagnosticSourceKinds.Config when includeConfig => DiagnosticSourceKinds.Config,
            _ => string.Empty,
        };
        return normalized.Length > 0;
    }

    internal static string CleanText(
        string? value,
        int maximum,
        ref bool clipped,
        bool scrubPaths = true)
    {
        var text = value ?? string.Empty;
        if (text.Length == 0)
            return text;
        text = ApiRedaction.RedactText(text).ReplaceLineEndings(" ");
        if (scrubPaths)
            text = LocalPath.Replace(text, "[path]");
        if (text.Any(char.IsControl))
        {
            var builder = new StringBuilder(text.Length);
            foreach (var character in text)
                builder.Append(char.IsControl(character) ? ' ' : character);
            text = builder.ToString();
        }
        text = text.Trim();
        if (text.Length <= maximum)
            return text;
        clipped = true;
        return text[..maximum];
    }

    internal static InstanceDiagnosticSource? SanitizeSource(
        InstanceDiagnosticSource? source,
        ref bool clipped,
        bool includeConfig = true)
    {
        if (source is null)
        {
            clipped = true;
            return null;
        }
        var id = CleanText(
            source.Id,
            DiagnosticSessionSnapshotStore.MaximumIdentifierCharacters,
            ref clipped);
        if (id.Length == 0)
        {
            clipped = true;
            return null;
        }
        if (!TryNormalizeSourceKind(source.Kind, includeConfig, out var kind))
        {
            clipped = true;
            return null;
        }
        var displayName = CleanText(source.DisplayName, MaximumDisplayNameCharacters, ref clipped);
        if (displayName.Length == 0)
            displayName = id;
        return new InstanceDiagnosticSource(id, kind, displayName);
    }

    internal static InstanceDiagnosticSource[] SanitizeSources(
        IReadOnlyList<InstanceDiagnosticSource>? sources,
        ref bool clipped,
        bool includeConfig = true)
    {
        if (sources is null)
        {
            clipped = true;
            return [];
        }
        if (sources.Count > DiagnosticSessionSnapshotStore.MaximumSourceViews)
            clipped = true;
        var result = new List<InstanceDiagnosticSource>(
            Math.Min(sources.Count, DiagnosticSessionSnapshotStore.MaximumSourceViews));
        foreach (var source in sources.Take(DiagnosticSessionSnapshotStore.MaximumSourceViews))
        {
            var sanitized = SanitizeSource(source, ref clipped, includeConfig);
            if (sanitized is not null)
                result.Add(sanitized);
        }
        return result.ToArray();
    }

    internal static InstanceDiagnosticEvidence? SanitizeEvidence(
        InstanceDiagnosticEvidence? evidence,
        ref bool clipped)
    {
        if (evidence is null)
        {
            clipped = true;
            return null;
        }
        var sourceId = CleanText(
            evidence.SourceId,
            DiagnosticSessionSnapshotStore.MaximumIdentifierCharacters,
            ref clipped);
        if (sourceId.Length == 0)
        {
            clipped = true;
            return null;
        }
        var excerpt = CleanText(
            evidence.Excerpt,
            DiagnosticSessionSnapshotStore.MaximumExcerptCharacters,
            ref clipped);
        var line = evidence.Line is < 0 ? null : evidence.Line;
        if (evidence.Line is < 0)
            clipped = true;
        return new InstanceDiagnosticEvidence(sourceId, line, excerpt);
    }

    internal static NextAction? SanitizeAction(NextAction? action, ref bool clipped)
    {
        if (action is null)
        {
            clipped = true;
            return null;
        }
        var kind = action.Kind?.Trim().ToLowerInvariant();
        if (kind is null || !ClosedActionKinds.Contains(kind))
        {
            clipped = true;
            return null;
        }
        string? subject = null;
        if (string.Equals(kind, DiagnosticRuleNext.ViewSource, StringComparison.Ordinal))
        {
            if (!TryNormalizeSourceKind(action.Subject, includeConfig: false, out var sourceKind))
            {
                clipped = true;
                return null;
            }
            subject = sourceKind;
        }
        else if (action.Subject is not null)
        {
            clipped = true;
        }
        var operationId = action.OperationId is null
            ? null
            : CleanText(
                action.OperationId,
                DiagnosticSessionSnapshotStore.MaximumActionCharacters,
                ref clipped);
        if (string.IsNullOrEmpty(operationId))
            operationId = null;

        IReadOnlyDictionary<string, string>? parameters = null;
        if (action.Parameters is { Count: > 0 } rawParameters)
        {
            if (rawParameters.Count > MaximumActionParameters)
                clipped = true;
            var copied = new Dictionary<string, string>(
                Math.Min(rawParameters.Count, MaximumActionParameters),
                StringComparer.Ordinal);
            foreach (var pair in rawParameters.Take(MaximumActionParameters))
            {
                var key = CleanText(pair.Key, MaximumParameterKeyCharacters, ref clipped);
                if (key.Length == 0)
                {
                    clipped = true;
                    continue;
                }
                var value = CleanText(
                    pair.Value,
                    MaximumParameterValueCharacters,
                    ref clipped);
                if (!copied.TryAdd(key, value))
                    clipped = true;
            }
            parameters = copied.Count == 0 ? null : copied;
        }
        return new NextAction(kind, subject, operationId, parameters);
    }

    internal static InstanceDiagnosticFinding SanitizeFinding(
        InstanceDiagnosticFinding finding,
        ref bool clipped)
    {
        ArgumentNullException.ThrowIfNull(finding);
        var evidence = new List<InstanceDiagnosticEvidence>(
            Math.Min(
                finding.Evidence?.Count ?? 0,
                DiagnosticSessionSnapshotStore.MaximumEvidencePerFinding));
        if (finding.Evidence is { Count: > DiagnosticSessionSnapshotStore.MaximumEvidencePerFinding })
            clipped = true;
        foreach (var item in (finding.Evidence ?? [])
                     .Take(DiagnosticSessionSnapshotStore.MaximumEvidencePerFinding))
        {
            var sanitized = SanitizeEvidence(item, ref clipped);
            if (sanitized is not null)
                evidence.Add(sanitized);
        }

        IReadOnlyList<NextAction>? actions = null;
        if (finding.Actions is { Count: > 0 } rawActions)
        {
            if (rawActions.Count > DiagnosticSessionSnapshotStore.MaximumActionsPerFinding)
                clipped = true;
            var copied = new List<NextAction>(
                Math.Min(rawActions.Count, DiagnosticSessionSnapshotStore.MaximumActionsPerFinding));
            foreach (var action in rawActions.Take(DiagnosticSessionSnapshotStore.MaximumActionsPerFinding))
            {
                var sanitized = SanitizeAction(action, ref clipped);
                if (sanitized is not null)
                    copied.Add(sanitized);
            }
            actions = copied.Count == 0 ? null : copied.ToArray();
        }

        var code = CleanText(finding.Code, MaximumCodeCharacters, ref clipped);
        if (code.Length == 0)
        {
            clipped = true;
            code = "diagnostics.unknown";
        }
        var title = CleanText(
            finding.Title,
            DiagnosticSessionSnapshotStore.MaximumTitleCharacters,
            ref clipped);
        var detail = CleanText(
            finding.Detail,
            DiagnosticSessionSnapshotStore.MaximumDetailCharacters,
            ref clipped);
        var titleKey = finding.TitleKey is null
            ? null
            : CleanText(finding.TitleKey, MaximumKeyCharacters, ref clipped);
        if (string.IsNullOrEmpty(titleKey))
            titleKey = null;
        var detailKey = finding.DetailKey is null
            ? null
            : CleanText(finding.DetailKey, MaximumKeyCharacters, ref clipped);
        if (string.IsNullOrEmpty(detailKey))
            detailKey = null;
        var packId = finding.PackId is null
            ? null
            : CleanText(finding.PackId, MaximumPackIdCharacters, ref clipped);
        if (string.IsNullOrEmpty(packId))
            packId = null;
        var confidence = double.IsFinite(finding.Confidence)
            ? Math.Clamp(finding.Confidence, 0, 1)
            : 0;
        if (!double.IsFinite(finding.Confidence))
            clipped = true;
        var severity = Enum.IsDefined(finding.Severity)
            ? finding.Severity
            : ApiSeverity.Info;
        if (!Enum.IsDefined(finding.Severity))
            clipped = true;
        return new InstanceDiagnosticFinding(
            code,
            severity,
            title,
            titleKey,
            detail,
            detailKey,
            confidence,
            evidence.ToArray(),
            actions,
            packId);
    }

    internal static InstanceDiagnosticFinding[] SanitizeFindings(
        IReadOnlyList<InstanceDiagnosticFinding>? findings,
        ref bool clipped)
    {
        if (findings is null)
        {
            clipped = true;
            return [];
        }
        if (findings.Count > DiagnosticSessionSnapshotStore.MaximumFindings)
            clipped = true;
        var result = new List<InstanceDiagnosticFinding>(
            Math.Min(findings.Count, DiagnosticSessionSnapshotStore.MaximumFindings));
        foreach (var finding in findings.Take(DiagnosticSessionSnapshotStore.MaximumFindings))
        {
            if (finding is null)
            {
                clipped = true;
                continue;
            }
            result.Add(SanitizeFinding(finding, ref clipped));
        }
        return result.ToArray();
    }

    internal static string[] SanitizeWarnings(
        IReadOnlyList<string>? warnings,
        int maximum,
        int maximumCharacters,
        ref bool clipped)
    {
        if (warnings is null)
        {
            clipped = true;
            return [];
        }
        var result = new List<string>(Math.Min(warnings.Count, maximum));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var warning in warnings)
        {
            if (string.IsNullOrWhiteSpace(warning))
                continue;
            var cleaned = CleanText(warning, maximumCharacters, ref clipped);
            if (cleaned.Length == 0 || !seen.Add(cleaned))
                continue;
            if (result.Count >= maximum)
            {
                clipped = true;
                break;
            }
            result.Add(cleaned);
        }
        return result.ToArray();
    }

    internal static string SanitizeLogText(string? text, ref bool shortened)
    {
        var redacted = LogRedactor.Redact(text ?? string.Empty);
        var clipped = false;
        var clean = CleanText(redacted, MaximumLogLineCharacters, ref clipped);
        if (clipped)
            shortened = true;
        return clean;
    }

    internal static InstanceDiagnosticsSnapshot PrepareSnapshot(InstanceDiagnosticsSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var clipped = false;
        var sources = SanitizeSources(snapshot.Sources, ref clipped, includeConfig: true);
        var findings = SanitizeFindings(snapshot.Findings, ref clipped);
        var warnings = SanitizeWarnings(
            snapshot.Warnings,
            DiagnosticSessionSnapshotStore.MaximumWarnings,
            DiagnosticSessionSnapshotStore.MaximumWarningCharacters,
            ref clipped);
        var sessionId = snapshot.SessionId is null
            ? null
            : CleanText(
                snapshot.SessionId,
                DiagnosticSessionSnapshotStore.MaximumIdentifierCharacters,
                ref clipped);
        if (string.IsNullOrEmpty(sessionId))
            sessionId = null;
        var digest = CleanText(
            snapshot.RuleCatalogDigest,
            DiagnosticSessionSnapshotStore.MaximumIdentifierCharacters,
            ref clipped,
            scrubPaths: false);
        return snapshot with
        {
            SchemaVersion = DiagnosticSessionSnapshotStore.CurrentSchemaVersion,
            SessionId = sessionId,
            Sources = sources,
            Findings = findings,
            Warnings = warnings,
            RuleCatalogDigest = digest,
            Truncated = snapshot.Truncated || clipped,
            RulesEvaluated = Math.Max(0, snapshot.RulesEvaluated),
            PacksEvaluated = Math.Max(0, snapshot.PacksEvaluated),
            SourcesRead = Math.Max(0, snapshot.SourcesRead),
        };
    }

    internal static bool IsValidAction(NextAction? action)
    {
        if (action is null
            || action.Kind is not { Length: > 0 and <= DiagnosticSessionSnapshotStore.MaximumActionCharacters }
            || !ClosedActionKinds.Contains(action.Kind))
        {
            return false;
        }
        if (string.Equals(action.Kind, DiagnosticRuleNext.ViewSource, StringComparison.Ordinal))
        {
            if (!TryNormalizeSourceKind(action.Subject, includeConfig: false, out var normalized)
                || !string.Equals(normalized, action.Subject, StringComparison.Ordinal))
            {
                return false;
            }
        }
        else if (action.Subject is not null)
        {
            return false;
        }
        if (action.OperationId is not null
            && (action.OperationId.Length is 0 or > DiagnosticSessionSnapshotStore.MaximumActionCharacters
                || action.OperationId.Any(char.IsControl)))
        {
            return false;
        }
        if (action.Parameters is { } parameters)
        {
            if (parameters.Count > MaximumActionParameters)
                return false;
            foreach (var pair in parameters)
            {
                if (pair.Key is not { Length: > 0 and <= MaximumParameterKeyCharacters }
                    || pair.Value is not { Length: <= MaximumParameterValueCharacters }
                    || pair.Key.Any(char.IsControl)
                    || pair.Value.Any(char.IsControl))
                {
                    return false;
                }
            }
        }
        return true;
    }
}

/// <summary>Bounds every diagnostics/log reply payload below the ordinary daemon reply frame
/// limit with enough headroom for the typed reply envelope and stamped catalog fields. Trims
/// from the end deterministically and marks truncation with a bounded warning.</summary>
internal static class DiagnosticReplyBounds
{
    internal const int MaximumReplyBytes = 1024 * 1024;
    internal const int EnvelopeReserveBytes = 8 * 1024;
    internal const int MaximumPayloadBytes = MaximumReplyBytes - EnvelopeReserveBytes;

    internal static InstanceDiagnosticsReport BoundReport(InstanceDiagnosticsReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (FitsReport(report))
            return report;
        var warning = DiagnosticProjection.BudgetBoundedReportWarning;
        var bounded = report with
        {
            Truncated = true,
            Warnings = AddWarning(
                report.Warnings,
                warning,
                DiagnosticSessionSnapshotStore.MaximumWarnings),
        };
        if (FitsReport(bounded))
            return bounded;
        var findings = bounded.Findings;
        var low = 0;
        var high = findings.Count;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            var candidate = bounded with
            {
                Findings = findings.Take(middle).ToArray(),
            };
            if (FitsReport(candidate))
                low = middle;
            else
                high = middle - 1;
        }
        var kept = bounded with
        {
            Findings = findings.Take(low).ToArray(),
        };
        if (FitsReport(kept))
            return kept;
        var minimal = kept with
        {
            Sources = [],
            Warnings = [warning],
        };
        return minimal;
    }

    internal static InstanceLogTail BoundLogTail(InstanceLogTail tail)
    {
        ArgumentNullException.ThrowIfNull(tail);
        if (FitsLog(tail))
            return tail;
        var warning = DiagnosticProjection.BudgetBoundedLogWarning;
        var warnings = AddWarning(tail.Warnings, warning, 8);
        var bounded = tail with
        {
            Warnings = warnings,
            Truncated = true,
        };
        if (FitsLog(bounded))
            return bounded;
        var lines = bounded.Lines;
        var low = 0;
        var high = lines.Count;
        while (low < high)
        {
            var middle = (low + high + 1) / 2;
            var candidate = WithSuffix(bounded, middle);
            if (FitsLog(candidate))
                low = middle;
            else
                high = middle - 1;
        }
        var result = WithSuffix(bounded, low);
        if (FitsLog(result))
            return result;
        return result with
        {
            Lines = [],
            Warnings = [warning],
            Truncated = true,
            Windowed = true,
        };
    }

    private static InstanceLogTail WithSuffix(InstanceLogTail tail, int keep)
    {
        var lines = tail.Lines;
        if (keep >= lines.Count)
            return tail;
        var dropped = lines.Count - keep;
        return tail with
        {
            Lines = keep <= 0 ? [] : lines.Skip(dropped).ToArray(),
            StartLine = tail.StartLine + dropped,
            Windowed = true,
            Truncated = true,
        };
    }

    private static IReadOnlyList<string> AddWarning(
        IReadOnlyList<string> warnings,
        string warning,
        int maximum)
    {
        if (warnings.Contains(warning, StringComparer.Ordinal))
            return warnings;
        var result = new List<string>(Math.Min(warnings.Count + 1, maximum)) { warning };
        foreach (var existing in warnings)
        {
            if (result.Count >= maximum)
                break;
            if (!string.Equals(existing, warning, StringComparison.Ordinal))
                result.Add(existing);
        }
        return result.ToArray();
    }

    private static bool FitsReport(InstanceDiagnosticsReport report) =>
        JsonSerializer.SerializeToUtf8Bytes(
                report,
                ApplicationApiJsonContext.Default.InstanceDiagnosticsReport)
            .Length <= MaximumPayloadBytes;

    private static bool FitsLog(InstanceLogTail tail) =>
        JsonSerializer.SerializeToUtf8Bytes(
                tail,
                ApplicationApiJsonContext.Default.InstanceLogTail)
            .Length <= MaximumPayloadBytes;
}
