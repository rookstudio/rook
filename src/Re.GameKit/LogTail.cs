using System.Text;
using System.Text.RegularExpressions;

namespace Re.GameKit;

/// <summary>The severity a log line declares. Unknown covers lines without a recognizable level
/// and is never treated as a minimum filter value.</summary>
public enum LogLevel
{
    Unknown = 0,
    Trace = 1,
    Debug = 2,
    Info = 3,
    Warn = 4,
    Error = 5,
    Fatal = 6,
}

/// <summary>One parsed line: the original text and the severity its prefix declares.</summary>
public sealed record LogRecord(string Text, LogLevel Level);

/// <summary>Recognizes the severity prefixes common to Java and console logs. Parsing stays
/// deliberately conservative: only a level token in the line prefix counts, so a word inside a
/// message never reclassifies the line.</summary>
public static partial class LogLevelParser
{
    private const string Tokens =
        "TRACE|DEBUG|INFO|WARN|WARNING|ERROR|FATAL|SEVERE|FINE|FINER|FINEST";

    private static readonly Regex Slash = new(
        $@"^\s*(?:\[(?!(?:{Tokens})\])[^\]]*\]\s*)*"
        + $@"\[[^\]]*[/\\](?<level>{Tokens})\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Bracketed = new(
        $@"^\s*(?:\[(?!(?:{Tokens})\])[^\]]*\]\s*)*\[(?<level>{Tokens})\]",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex Bare = new(
        $@"^\s*(?<level>{Tokens})\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    /// <summary>Reads the severity from one line, or <see cref="LogLevel.Unknown"/>.</summary>
    public static LogLevel Detect(string? line)
    {
        if (string.IsNullOrWhiteSpace(line))
            return LogLevel.Unknown;
        var prefix = line.Length <= 256 ? line : line[..256];
        var match = Slash.Match(prefix);
        if (!match.Success)
            match = Bracketed.Match(prefix);
        if (!match.Success)
            match = Bare.Match(prefix);
        return match.Success ? FromToken(match.Groups["level"].Value) : LogLevel.Unknown;
    }

    /// <summary>Parses a user-supplied level name. Aliases warning/severe and the Java FINE
    /// family are accepted; unknown text fails.</summary>
    public static bool TryParse(string? value, out LogLevel level)
    {
        level = LogLevel.Unknown;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        switch (value.Trim().ToUpperInvariant())
        {
            case "TRACE":
            case "FINER":
            case "FINEST":
                level = LogLevel.Trace;
                return true;
            case "DEBUG":
            case "FINE":
                level = LogLevel.Debug;
                return true;
            case "INFO":
                level = LogLevel.Info;
                return true;
            case "WARN":
            case "WARNING":
                level = LogLevel.Warn;
                return true;
            case "ERROR":
            case "SEVERE":
                level = LogLevel.Error;
                return true;
            case "FATAL":
                level = LogLevel.Fatal;
                return true;
            default:
                return false;
        }
    }

    private static LogLevel FromToken(string token) =>
        token.ToUpperInvariant() switch
        {
            "TRACE" or "FINER" or "FINEST" => LogLevel.Trace,
            "DEBUG" or "FINE" => LogLevel.Debug,
            "INFO" => LogLevel.Info,
            "WARN" or "WARNING" => LogLevel.Warn,
            "ERROR" or "SEVERE" => LogLevel.Error,
            "FATAL" => LogLevel.Fatal,
            _ => LogLevel.Unknown,
        };
}

/// <summary>One bounded read of a plain-text log. The window is the last
/// <see cref="MaxBytes"/> bytes; filters and skip apply inside that window, never to a rescan of
/// older bytes.</summary>
public sealed record LogTailOptions
{
    /// <summary>How many matching lines to return, after <see cref="Skip"/>.</summary>
    public int Lines { get; init; } = 200;

    /// <summary>The largest tail window read from the end of the file.</summary>
    public long MaxBytes { get; init; } = 256 * 1024;

    /// <summary>The largest number of characters kept from one line.</summary>
    public int MaxLineCharacters { get; init; } = 4000;

    /// <summary>Case-insensitive substring a line must contain; null keeps every line.</summary>
    public string? Filter { get; init; }

    /// <summary>Minimum severity to keep; null or <see cref="LogLevel.Unknown"/> keeps every
    /// level.</summary>
    public LogLevel? MinimumLevel { get; init; }

    /// <summary>Matching lines to omit from the end, for paging backwards.</summary>
    public int Skip { get; init; }
}

/// <summary>A bounded tail plus the facts a surface needs to describe it honestly. Counts and
/// <see cref="StartLine"/> refer to the bounded window, not the whole file.</summary>
public sealed record LogTail(
    IReadOnlyList<LogRecord> Records,
    long FileBytes,
    int TotalLines,
    int StartLine,
    bool Windowed,
    int ShortenedLines,
    IReadOnlyDictionary<LogLevel, int> LevelCounts)
{
    /// <summary>True when older bytes or a per-line cap stopped the read.</summary>
    public bool Truncated => Windowed || ShortenedLines > 0;
}

/// <summary>A log file that cannot be read under the tail policy, including a link that must not
/// be followed. Callers map it to their own diagnostic.</summary>
public sealed class LogTailException(string message) : Exception(message);

/// <summary>Reads the bounded tail of a plain UTF-8 log. It is deliberately small: games own
/// source discovery and redaction, while the byte window, line cap, filtering and paging are one
/// implementation.</summary>
public static class LogTailReader
{
    private const int MaximumLines = 100_000;

    /// <summary>Reads <paramref name="path"/> under <paramref name="options"/>.</summary>
    public static async Task<LogTail> ReadAsync(
        string path,
        LogTailOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        options ??= new LogTailOptions();
        if (options.Lines <= 0 || options.Lines > MaximumLines)
            throw new ArgumentOutOfRangeException(
                nameof(options), $"A log tail must be between 1 and {MaximumLines} lines.");
        if (options.MaxBytes <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(options), "A log tail needs a positive byte window.");
        if (options.MaxLineCharacters < 4)
            throw new ArgumentOutOfRangeException(
                nameof(options), "A log line cap must be at least 4 characters.");
        if (options.Skip < 0)
            throw new ArgumentOutOfRangeException(
                nameof(options), "A log tail skip cannot be negative.");

        var full = Path.GetFullPath(path);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new LogTailException($"Log '{full}' is a link and is never followed.");

        string text;
        long bytes;
        var windowed = false;
        await using (var stream = new FileStream(
            full,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan))
        {
            bytes = stream.Length;
            var start = Math.Max(0, bytes - options.MaxBytes);
            if (start > 0)
            {
                stream.Seek(start, SeekOrigin.Begin);
                windowed = true;
            }

            using var reader = new StreamReader(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true,
                bufferSize: 64 * 1024,
                leaveOpen: true);
            text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        }

        if (windowed)
        {
            // A byte seek can land in the middle of a line; that fragment is not evidence.
            var firstBreak = text.IndexOf('\n');
            text = firstBreak >= 0 ? text[(firstBreak + 1)..] : string.Empty;
        }

        var parsed = new List<string>();
        foreach (var raw in text.Split('\n'))
            parsed.Add(raw.EndsWith('\r') ? raw[..^1] : raw);
        if (parsed.Count > 0 && parsed[^1].Length == 0)
            parsed.RemoveAt(parsed.Count - 1);

        IReadOnlyList<LogRecord> matching = parsed
            .Select(line => new LogRecord(line, LogLevelParser.Detect(line)))
            .ToArray();
        if (!string.IsNullOrWhiteSpace(options.Filter))
        {
            var filter = options.Filter.Trim();
            matching = matching
                .Where(record => record.Text.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .ToArray();
        }

        if (options.MinimumLevel is { } minimum && minimum != LogLevel.Unknown)
        {
            matching = matching
                .Where(record => record.Level >= minimum)
                .ToArray();
        }

        var counts = matching
            .GroupBy(record => record.Level)
            .ToDictionary(group => group.Key, group => group.Count());
        var total = matching.Count;
        var skip = Math.Clamp(options.Skip, 0, total);
        var end = total - skip;
        var startIndex = Math.Max(0, end - options.Lines);
        var selected = new List<LogRecord>(end - startIndex);
        var shortened = 0;
        for (var index = startIndex; index < end; index++)
        {
            var record = matching[index];
            if (record.Text.Length > options.MaxLineCharacters)
            {
                selected.Add(record with
                {
                    Text = record.Text[..(options.MaxLineCharacters - 3)] + "...",
                });
                shortened++;
            }
            else
            {
                selected.Add(record);
            }
        }

        return new LogTail(
            selected,
            bytes,
            total,
            startIndex,
            windowed,
            shortened,
            counts);
    }
}
