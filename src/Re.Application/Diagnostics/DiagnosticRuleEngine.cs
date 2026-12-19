using System.Runtime.InteropServices;
using Re.GameKit;
using Re.Product;

namespace Re.Application.Diagnostics;

/// <summary>One rule selected by the pack catalog together with its owning pack.</summary>
internal sealed record DiagnosticPackRule(DiagnosticRulePack Pack, DiagnosticRule Rule);

/// <summary>Host-computed filter context. Missing facts stay null and fail closed rather than being
/// guessed from a display string or a path.</summary>
internal sealed record DiagnosticEvaluationContext(
    string GameId,
    string InstanceId,
    string? GameVersion,
    string? Loader,
    string? Side,
    string Os,
    string? Arch)
{
    internal static DiagnosticEvaluationContext Create(
        string gameId,
        string instanceId,
        LauncherInstanceView? instance,
        string? fallbackGameVersion = null,
        IReadOnlyDictionary<string, string>? gameFacts = null)
    {
        string? loader = Fact(instance?.Facts, "loader") ?? Fact(gameFacts, "loader");
        string? side = Fact(instance?.Facts, "side") ?? Fact(gameFacts, "side");
        var gameVersion = string.IsNullOrWhiteSpace(instance?.GameVersion)
            ? fallbackGameVersion ?? Fact(gameFacts, "version")
            : instance!.GameVersion!.Trim();
        return new DiagnosticEvaluationContext(
            gameId,
            instanceId,
            gameVersion,
            loader,
            side,
            HostOs(),
            HostArch());
    }

    private static string? Fact(IReadOnlyDictionary<string, string>? facts, string key) =>
        facts is not null
        && facts.TryGetValue(key, out var value)
        && !string.IsNullOrWhiteSpace(value)
            ? value.Trim()
            : null;

    private static string HostOs()
    {
        if (OperatingSystem.IsAndroid())
            return "android";
        if (OperatingSystem.IsIOS())
            return "ios";
        if (OperatingSystem.IsWindows())
            return "windows";
        if (OperatingSystem.IsMacOS())
            return "macos";
        if (OperatingSystem.IsFreeBSD())
            return "freebsd";
        return OperatingSystem.IsLinux() ? "linux" : string.Empty;
    }

    private static string? HostArch() => RuntimeInformation.OSArchitecture switch
    {
        Architecture.X64 => "x64",
        Architecture.Arm64 => "arm64",
        Architecture.X86 => "x86",
        Architecture.Arm => "arm",
        _ => null,
    };
}

internal sealed record DiagnosticEngineFinding(
    DiagnosticRulePack Pack,
    DiagnosticRule Rule,
    IReadOnlyList<DiagnosticEvidence> Evidence);

internal sealed record DiagnosticEngineResult(
    IReadOnlyList<DiagnosticEngineFinding> Findings,
    int RulesEvaluated,
    int PacksEvaluated,
    int SourcesRead,
    bool Truncated,
    IReadOnlyList<string> Warnings);

/// <summary>The one bounded literal matcher for diagnostics rule packs. It reads only declared
/// sources that pass host containment, refuses links, redacts before matching, enforces source,
/// line, byte, rule and probe budgets, and emits at most one finding per rule with at most three
/// evidence lines. There is no regex, script, expression or cross-source correlation.</summary>
internal sealed class DiagnosticRuleEngine
{
    internal const int MaximumSources = 8;
    internal const int MaximumTailLines = 2_000;
    internal const long MaximumSourceBytes = 512L * 1024;
    internal const long MaximumDecompressedBytes = 16L * 1024 * 1024;
    internal const int MaximumLineCharacters = 2_000;
    internal const int MaximumRules = 256;
    internal const long MaximumLiteralProbes = 2_000_000;
    internal const int MaximumEvidencePerFinding = 3;
    internal const int MaximumExcerptCharacters = 300;

    internal const string BudgetExhaustedWarning = "rule evaluation budget exhausted";

    internal async Task<DiagnosticEngineResult> EvaluateAsync(
        IReadOnlyList<DiagnosticPackRule> packRules,
        IReadOnlyList<DiagnosticSource> sources,
        DiagnosticEvaluationContext context,
        string? requestedSourceId,
        int requestedTailLines,
        ILaunchSessionOutputs? launchOutputs,
        string? launchOutputRoot,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(packRules);
        ArgumentNullException.ThrowIfNull(sources);
        ArgumentNullException.ThrowIfNull(context);

        var warnings = new List<string>();
        var truncated = false;

        var tailLines = Math.Clamp(requestedTailLines, 1, 5_000);
        if (tailLines > MaximumTailLines)
        {
            tailLines = MaximumTailLines;
            truncated = true;
            warnings.Add(
                $"Rule evaluation tail was clamped to {MaximumTailLines} lines per source.");
        }

        // Select declared sources by id in declaration order, accept only bounded text sources.
        var candidates = new List<DiagnosticSource>();
        foreach (var source in sources)
        {
            if (source is null)
                continue;
            if (!string.IsNullOrWhiteSpace(requestedSourceId)
                && !string.Equals(source.Id, requestedSourceId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (!DiagnosticRulePackVocabulary.SourceKinds.Contains(source.Kind))
            {
                // Config and unknown kinds are never evaluated by pack rules.
                continue;
            }
            candidates.Add(source);
        }

        if (candidates.Count > MaximumSources)
        {
            candidates.RemoveRange(MaximumSources, candidates.Count - MaximumSources);
            truncated = true;
            warnings.Add(BudgetExhaustedWarning);
        }

        var readable = new List<ReadSource>(candidates.Count);
        LaunchSessionOutput? latestOutput = null;
        var latestOutputRead = false;
        async Task<LaunchSessionOutput?> ReadLatestOutputAsync()
        {
            if (latestOutputRead)
                return latestOutput;
            latestOutputRead = true;
            if (launchOutputs is null)
                return null;
            try
            {
                latestOutput = await launchOutputs
                    .LatestAsync(context.GameId, context.InstanceId, ct)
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

        foreach (var source in candidates)
        {
            ct.ThrowIfCancellationRequested();
            var target = await ResolveSourceAsync(
                    source,
                    context,
                    launchOutputs,
                    launchOutputRoot,
                    ReadLatestOutputAsync,
                    warnings,
                    ct)
                .ConfigureAwait(false);
            if (target is null)
                continue;

            LogTail tail;
            try
            {
                tail = await LogTailReader.ReadAsync(
                        target,
                        new LogTailOptions
                        {
                            Lines = tailLines,
                            MaxBytes = MaximumSourceBytes,
                            MaxDecompressedBytes = MaximumDecompressedBytes,
                            MaxLineCharacters = MaximumLineCharacters,
                        },
                        ct)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is LogTailException
                or IOException
                or UnauthorizedAccessException
                or ArgumentException)
            {
                warnings.Add($"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' could not be read for rule evaluation.");
                continue;
            }

            if (tail.Truncated)
            {
                truncated = true;
                warnings.Add($"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' was truncated to the bounded tail window.");
            }
            var lines = new List<RedactedLine>(tail.Records.Count);
            for (var index = 0; index < tail.Records.Count; index++)
            {
                var record = tail.Records[index];
                lines.Add(new RedactedLine(
                    index + 1,
                    LogRedactor.Redact(record.Text),
                    record.Level));
            }
            readable.Add(new ReadSource(source, lines));
        }

        // Cap applicable rules deterministically by document/precedence order.
        var rules = packRules.Count <= MaximumRules
            ? packRules
            : packRules.Take(MaximumRules).ToArray();
        if (packRules.Count > MaximumRules)
        {
            truncated = true;
            warnings.Add(BudgetExhaustedWarning);
        }

        var findings = new List<DiagnosticEngineFinding>();
        var probesRemaining = MaximumLiteralProbes;
        var budgetExhausted = false;
        var rulesEvaluated = 0;
        var packsSeen = new HashSet<string>(StringComparer.Ordinal);
        var rulesSeen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var packRule in rules)
        {
            ct.ThrowIfCancellationRequested();
            if (!MatchesContext(packRule.Rule, context, out var allowedLevels))
                continue;

            IReadOnlyList<ReadSource> ruleSources = packRule.Rule.Filters?.SourceKinds is { } sourceKinds
                ? readable.Where(item => sourceKinds.Contains(item.Source.Kind, StringComparer.Ordinal))
                    .ToArray()
                : readable;
            if (ruleSources.Count == 0)
                continue;

            if (rulesSeen.Add(packRule.Rule.Code))
                rulesEvaluated++;
            if (packsSeen.Add(packRule.Pack.Id))
            {
                // A pack only counts as evaluated when at least one of its rules reaches a source.
            }

            var matched = false;
            foreach (var source in ruleSources)
            {
                foreach (var clause in packRule.Rule.Match)
                {
                    var matchedIndices = new List<int>(clause.All.Count);
                    var clauseMatched = true;
                    var cursor = 0;
                    foreach (var atom in clause.All)
                    {
                        var found = false;
                        for (var index = cursor; index < source.Lines.Count; index++)
                        {
                            var line = source.Lines[index];
                            if (allowedLevels is not null
                                && (!TryLevelToken(line.Level, out var token)
                                    || !allowedLevels.Contains(token, StringComparer.Ordinal)))
                            {
                                continue;
                            }

                            if (probesRemaining <= 0)
                            {
                                budgetExhausted = true;
                                clauseMatched = false;
                                break;
                            }
                            probesRemaining--;
                            if (!line.Text.Contains(
                                    atom.Literal,
                                    atom.IgnoreCase
                                        ? StringComparison.OrdinalIgnoreCase
                                        : StringComparison.Ordinal))
                            {
                                continue;
                            }

                            cursor = index;
                            if (!matchedIndices.Contains(index))
                                matchedIndices.Add(index);
                            found = true;
                            break;
                        }

                        if (!found)
                        {
                            clauseMatched = false;
                            break;
                        }
                    }

                    if (budgetExhausted)
                        break;

                    if (!clauseMatched)
                        continue;

                    var evidence = new List<DiagnosticEvidence>(MaximumEvidencePerFinding);
                    foreach (var index in matchedIndices.Take(MaximumEvidencePerFinding))
                    {
                        var line = source.Lines[index];
                        evidence.Add(new DiagnosticEvidence(
                            source.Source.Id,
                            line.Number,
                            Excerpt(line.Text, packRule.Pack.Redact)));
                    }
                    findings.Add(new DiagnosticEngineFinding(
                        packRule.Pack,
                        packRule.Rule,
                        evidence));
                    matched = true;
                    break;
                }

                if (budgetExhausted || matched)
                    break;
            }

            if (budgetExhausted)
                break;
        }

        var packsEvaluated = findings.Count == 0 && rulesEvaluated == 0
            ? 0
            : rules
                .Where(rule => rulesSeen.Contains(rule.Rule.Code))
                .Select(rule => rule.Pack.Id)
                .Distinct(StringComparer.Ordinal)
                .Count();

        if (budgetExhausted)
        {
            truncated = true;
            warnings.Add(BudgetExhaustedWarning);
        }

        return new DiagnosticEngineResult(
            findings,
            rulesEvaluated,
            packsEvaluated,
            readable.Count,
            truncated,
            BoundedWarnings(warnings));
    }

    private static async Task<string?> ResolveSourceAsync(
        DiagnosticSource source,
        DiagnosticEvaluationContext context,
        ILaunchSessionOutputs? launchOutputs,
        string? launchOutputRoot,
        Func<Task<LaunchSessionOutput?>> latestOutput,
        List<string> warnings,
        CancellationToken ct)
    {
        var resolution = await TryResolveSourceAsync(
                source,
                context.GameId,
                context.InstanceId,
                launchOutputs,
                launchOutputRoot,
                latestOutput,
                ct)
            .ConfigureAwait(false);
        if (resolution.Warning is not null)
            warnings.Add(resolution.Warning);
        return resolution.Path;
    }

    /// <summary>Applies the host containment, link and regular-file rules for one declared source.
    /// Returns the readable absolute path or the bounded warning that explains the skip; callers
    /// never receive a path outside its declared root and never throw for a skipped source.</summary>
    internal static async Task<(string? Path, string? Warning)> TryResolveSourceAsync(
        DiagnosticSource source,
        string gameId,
        string instanceId,
        ILaunchSessionOutputs? launchOutputs,
        string? launchOutputRoot,
        Func<Task<LaunchSessionOutput?>> latestOutput,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrWhiteSpace(gameId);
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(latestOutput);
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(source.Path))
        {
            return (null, $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' has no absolute declared path and was skipped.");
        }

        string candidate;
        try
        {
            candidate = Path.GetFullPath(source.Path);
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return (null, $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' has an unusable declared path and was skipped.");
        }

        string root;
        if (!string.IsNullOrWhiteSpace(source.Root))
        {
            if (!Path.IsPathFullyQualified(source.Root))
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' has a non-absolute containment root and was skipped.");
            }
            try
            {
                root = NormalizeRoot(source.Root);
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' has an unusable containment root and was skipped.");
            }
            if (!IsStrictlyUnder(candidate, root, PathComparison))
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' is outside its declared containment root and was skipped.");
            }
            if (HasReparsePoint(candidate, root))
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' contains a link in its path and was skipped.");
            }
        }
        else if (string.Equals(
                     source.Kind,
                     DiagnosticSourceKinds.SessionOutput,
                     StringComparison.Ordinal))
        {
            if (launchOutputs is null || string.IsNullOrWhiteSpace(launchOutputRoot)
                || !Path.IsPathFullyQualified(launchOutputRoot))
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' is a session output without a verified launch-output root and was skipped.");
            }
            try
            {
                root = NormalizeRoot(launchOutputRoot);
            }
            catch (Exception exception) when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' has an unusable launch-output root and was skipped.");
            }
            var latest = await latestOutput().ConfigureAwait(false);
            string? latestPath = null;
            if (latest is not null && !string.IsNullOrWhiteSpace(latest.Path))
            {
                try
                {
                    latestPath = Path.GetFullPath(latest.Path);
                }
                catch (Exception exception) when (exception is ArgumentException
                    or NotSupportedException
                    or PathTooLongException)
                {
                    latestPath = null;
                }
            }
            if (latest is null
                || latestPath is null
                || !string.Equals(candidate, latestPath, PathComparison))
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' does not match the verified latest launch output and was skipped.");
            }
            if (!IsStrictlyUnder(candidate, root, PathComparison))
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' is outside the runtime launch-output root and was skipped.");
            }
            if (HasReparsePoint(candidate, root))
            {
                return (null,
                    $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' contains a link in its path and was skipped.");
            }
        }
        else
        {
            return (null,
                $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' has no containment root and was skipped for rule evaluation.");
        }

        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(candidate);
        }
        catch (Exception exception) when (exception is FileNotFoundException
            or DirectoryNotFoundException)
        {
            return (null, $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' does not exist and was skipped.");
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return (null, $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' could not be inspected and was skipped.");
        }

        if ((attributes & (FileAttributes.Directory | FileAttributes.Device
            | FileAttributes.ReparsePoint)) != 0)
        {
            return (null, $"Source '{DiagnosticProjection.SanitizeErrorText(source.Id, 128)}' is not a regular file and was skipped.");
        }

        return (candidate, null);
    }

    private static bool MatchesContext(
        DiagnosticRule rule,
        DiagnosticEvaluationContext context,
        out IReadOnlyList<string>? allowedLevels)
    {
        allowedLevels = rule.Filters?.Levels;
        if (rule.Filters is not { } filters)
            return true;
        if (filters.Loaders is { } loaders
            && (context.Loader is null
                || !loaders.Contains(context.Loader, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }
        if (filters.Sides is { } sides
            && (context.Side is null
                || !sides.Contains(context.Side, StringComparer.OrdinalIgnoreCase)))
        {
            return false;
        }
        if (filters.Os is { } os
            && (context.Os.Length == 0 || !os.Contains(context.Os, StringComparer.Ordinal)))
        {
            return false;
        }
        if (filters.Arch is { } arch
            && (context.Arch is null || !arch.Contains(context.Arch, StringComparer.Ordinal)))
        {
            return false;
        }
        if (filters.GameVersions is { } versions
            && (context.GameVersion is null
                || !versions.Any(token => MatchesVersion(context.GameVersion, token))))
        {
            return false;
        }
        return true;
    }

    private static bool MatchesVersion(string gameVersion, string token)
    {
        if (token.EndsWith('*'))
        {
            var prefix = token[..^1];
            return gameVersion.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }
        return string.Equals(gameVersion, token, StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryLevelToken(LogLevel level, out string token)
    {
        token = level switch
        {
            LogLevel.Trace => "trace",
            LogLevel.Debug => "debug",
            LogLevel.Info => "info",
            LogLevel.Warn => "warn",
            LogLevel.Error => "error",
            LogLevel.Fatal => "fatal",
            _ => string.Empty,
        };
        return token.Length > 0;
    }

    private static string Excerpt(string redactedLine, IReadOnlyList<string> redactTokens)
    {
        var text = redactedLine.ReplaceLineEndings(" ").Trim();
        foreach (var token in redactTokens)
        {
            if (text.Length == 0)
                break;
            text = text.Replace(token, "[redacted]", StringComparison.Ordinal);
        }
        text = text.Trim();
        return text.Length <= MaximumExcerptCharacters
            ? text
            : text[..(MaximumExcerptCharacters - 1)] + "…";
    }

    private static IReadOnlyList<string> BoundedWarnings(List<string> warnings) =>
        warnings
            .Where(warning => !string.IsNullOrWhiteSpace(warning))
            .Distinct(StringComparer.Ordinal)
            .Take(32)
            .ToArray();

    private static string NormalizeRoot(string root)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        return full.Length == 0 ? Path.DirectorySeparatorChar.ToString() : full;
    }

    private static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static bool IsStrictlyUnder(string candidate, string root, StringComparison comparison)
    {
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return candidate.Length > prefix.Length
            && candidate.StartsWith(prefix, comparison);
    }

    private static bool HasReparsePoint(string candidate, string root)
    {
        var comparison = PathComparison;
        var current = candidate;
        while (true)
        {
            try
            {
                var fileInfo = new FileInfo(current);
                if (fileInfo.LinkTarget is not null
                    || (fileInfo.Exists
                        && (fileInfo.Attributes & FileAttributes.ReparsePoint) != 0))
                {
                    return true;
                }
                var directoryInfo = new DirectoryInfo(current);
                if (directoryInfo.LinkTarget is not null
                    || (directoryInfo.Exists
                        && (directoryInfo.Attributes & FileAttributes.ReparsePoint) != 0))
                {
                    return true;
                }
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or ArgumentException)
            {
                return true;
            }

            if (string.Equals(current, root, comparison))
                return false;
            var parent = Path.GetDirectoryName(current);
            if (parent is null
                || string.Equals(parent, current, comparison)
                || !string.Equals(parent, root, comparison)
                && !IsStrictlyUnder(parent, root, comparison))
            {
                return true;
            }
            current = parent;
        }
    }

    private sealed record ReadSource(DiagnosticSource Source, IReadOnlyList<RedactedLine> Lines);

    private sealed record RedactedLine(int Number, string Text, LogLevel Level);
}
