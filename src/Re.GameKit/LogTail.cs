using System.IO.Compression;
using System.Runtime.CompilerServices;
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

/// <summary>A durable byte position returned by a read and accepted by the next cursor read.
/// Offsets count bytes from the start of the file and always land on a line boundary.</summary>
public sealed record LogCursor(long Offset);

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
/// older bytes. A cursor read starts at <see cref="LogCursor.Offset"/> instead and returns only
/// complete lines.</summary>
public sealed record LogTailOptions
{
    /// <summary>How many matching lines to return, after <see cref="Skip"/>.</summary>
    public int Lines { get; init; } = 200;

    /// <summary>The largest tail window read from the end of the file for a one-shot read, or the
    /// largest gap a cursor read may catch up in bytes.</summary>
    public long MaxBytes { get; init; } = 256 * 1024;

    /// <summary>The largest decompressed byte budget for a gzip log. Gzip cannot seek, so a tail
    /// read decompresses from the start and keeps the last matching lines under this budget.</summary>
    public long MaxDecompressedBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>The largest number of characters kept from one line.</summary>
    public int MaxLineCharacters { get; init; } = 4000;

    /// <summary>Case-insensitive substring a line must contain; null keeps every line.</summary>
    public string? Filter { get; init; }

    /// <summary>Minimum severity to keep; null or <see cref="LogLevel.Unknown"/> keeps every
    /// level.</summary>
    public LogLevel? MinimumLevel { get; init; }

    /// <summary>An exact severity to keep, for callers whose historical filter selects one level
    /// rather than a minimum. Null keeps every level.</summary>
    public LogLevel? ExactLevel { get; init; }

    /// <summary>Matching lines to omit from the end, for paging backwards.</summary>
    public int Skip { get; init; }
}

/// <summary>A bounded tail plus the facts a surface needs to describe it honestly. Counts and
/// <see cref="StartLine"/> refer to the bounded window, not the whole file.
/// <see cref="NextOffset"/> is the byte position for the next cursor read and always lands after a
/// complete line. <see cref="Reset"/> means the cursor was older than the file or a bounded read
/// skipped bytes; a follower must treat the returned lines as a fresh window.</summary>
public sealed record LogTail(
    IReadOnlyList<LogRecord> Records,
    long FileBytes,
    int TotalLines,
    int StartLine,
    bool Windowed,
    int ShortenedLines,
    IReadOnlyDictionary<LogLevel, int> LevelCounts,
    long NextOffset = 0,
    bool Reset = false,
    bool AtEnd = true)
{
    /// <summary>True when older bytes or a per-line cap stopped the read.</summary>
    public bool Truncated => Windowed || ShortenedLines > 0;
}

/// <summary>A log file that cannot be read under the tail policy, including a link that must not
/// be followed. Callers map it to their own diagnostic.</summary>
public sealed class LogTailException(string message) : Exception(message);

/// <summary>Reads bounded plain and gzip UTF-8 logs. It is deliberately small: games own source
/// discovery and redaction, while the byte window, line cap, filtering, paging, cursor and
/// live-follow polling are one implementation.</summary>
public static class LogTailReader
{
    private const int MaximumLines = 100_000;

    /// <summary>Reads <paramref name="path"/> under <paramref name="options"/>. A one-shot read
    /// starts at the newest window; use <see cref="ReadSinceAsync"/> for incremental reads.</summary>
    public static async Task<LogTail> ReadAsync(
        string path,
        LogTailOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        options ??= new LogTailOptions();
        Validate(options);
        var full = ResolvePath(path);
        if (IsGzip(full))
            return await ReadGzipAsync(full, options, ct).ConfigureAwait(false);
        return await ReadPlainAsync(full, cursor: null, options, ct).ConfigureAwait(false);
    }

    /// <summary>Reads complete lines after <paramref name="cursor"/> and returns the next cursor.
    /// A partial trailing line is held until a later read supplies its newline. A cursor past the
    /// end resets to the start, which is how rotation is recovered; a gap larger than
    /// <see cref="LogTailOptions.MaxBytes"/> also marks the result reset. Gzip logs have no stable
    /// byte cursor and are refused here.</summary>
    public static async Task<LogTail> ReadSinceAsync(
        string path,
        LogCursor cursor,
        LogTailOptions? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(cursor);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (cursor.Offset < 0)
            throw new ArgumentOutOfRangeException(nameof(cursor), "A log cursor cannot be negative.");
        options ??= new LogTailOptions();
        Validate(options);
        var full = ResolvePath(path);
        if (IsGzip(full))
            throw new LogTailException(
                $"Log '{full}' is compressed; a byte cursor is only supported for plain logs.");
        return await ReadPlainAsync(full, cursor, options, ct).ConfigureAwait(false);
    }

    /// <summary>Yields one bounded read per poll interval, starting at the end of the file when
    /// <paramref name="cursor"/> is null. Cancellation ends the sequence. A caller can persist
    /// <see cref="LogTail.NextOffset"/> between calls instead of keeping the enumerator alive.</summary>
    public static async IAsyncEnumerable<LogTail> FollowAsync(
        string path,
        LogCursor? cursor = null,
        LogTailOptions? options = null,
        TimeSpan? interval = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var offset = cursor?.Offset;
        if (offset is null)
        {
            var full = ResolvePath(path);
            offset = new FileInfo(full).Length;
        }

        var poll = interval ?? TimeSpan.FromSeconds(1);
        if (poll <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "A follow interval must be positive.");

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var tail = await ReadSinceAsync(path, new LogCursor(offset.Value), options, ct)
                .ConfigureAwait(false);
            offset = tail.NextOffset;
            yield return tail;
            await Task.Delay(poll, ct).ConfigureAwait(false);
        }
    }

    private static async Task<LogTail> ReadPlainAsync(
        string full,
        LogCursor? cursor,
        LogTailOptions options,
        CancellationToken ct)
    {
        await using var stream = new FileStream(
            full,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var bytes = stream.Length;
        var reset = false;
        var windowed = false;
        var start = 0L;
        if (cursor is { } position)
        {
            start = position.Offset;
            if (start > bytes)
            {
                start = 0;
                reset = true;
            }
        }
        else
        {
            start = Math.Max(0, bytes - options.MaxBytes);
            windowed = start > 0;
        }

        if (bytes - start > options.MaxBytes)
        {
            start = bytes - options.MaxBytes;
            windowed = true;
            reset |= cursor is not null;
        }

        var startsOnLineBoundary = true;
        if (start > 0)
        {
            stream.Seek(start - 1, SeekOrigin.Begin);
            startsOnLineBoundary = stream.ReadByte() == '\n';
            stream.Seek(start, SeekOrigin.Begin);
        }
        var length = bytes - start;
        if (length <= 0)
        {
            return Empty(bytes, start, reset, windowed, atEnd: true);
        }
        if (length > int.MaxValue)
            throw new LogTailException("The log window is larger than one in-memory buffer.");
        var buffer = new byte[(int)length];
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer.AsMemory(read), ct).ConfigureAwait(false);
            if (count == 0)
                break;
            read += count;
        }

        if (read < buffer.Length)
            Array.Resize(ref buffer, read);
        var completeEnd = Array.LastIndexOf(buffer, (byte)'\n');
        if (cursor is not null && completeEnd < 0)
        {
            // A growable line is not evidence until its newline arrives. Keep the cursor where it
            // was so the next poll rereads the same bounded window.
            return Empty(bytes, start, reset, windowed || read == 0, atEnd: false);
        }

        if (cursor is not null && completeEnd >= 0 && completeEnd + 1 < buffer.Length)
        {
            Array.Resize(ref buffer, completeEnd + 1);
        }

        var text = Encoding.UTF8.GetString(buffer);
        if (text.Length > 0 && text[0] == '\uFEFF')
            text = text[1..];
        if (windowed && !startsOnLineBoundary)
        {
            var firstBreak = text.IndexOf('\n');
            text = firstBreak >= 0 ? text[(firstBreak + 1)..] : string.Empty;
        }

        var parsed = ParseLines(text, options, out var shortened);
        var selected = Select(parsed, options, out var total, out var startLine, out var counts);
        var next = cursor is null
            ? bytes
            : start + (completeEnd >= 0 ? completeEnd + 1 : 0);
        return new LogTail(
            selected,
            bytes,
            total,
            startLine,
            windowed || shortened > 0,
            shortened,
            counts,
            next,
            reset,
            next >= bytes);
    }

    private static LogTail Empty(
        long bytes,
        long offset,
        bool reset,
        bool windowed,
        bool atEnd) =>
        new(
            [],
            bytes,
            0,
            0,
            windowed,
            0,
            new Dictionary<LogLevel, int>(),
            offset,
            reset,
            atEnd);

    private static async Task<LogTail> ReadGzipAsync(
        string full,
        LogTailOptions options,
        CancellationToken ct)
    {
        await using var stream = new FileStream(
            full,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete,
            64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan);
        var bytes = stream.Length;
        await using var gzip = new GZipStream(stream, CompressionMode.Decompress, leaveOpen: true);
        using var budget = new BudgetStream(gzip, options.MaxDecompressedBytes);
        using var reader = new StreamReader(
            budget,
            Encoding.UTF8,
            detectEncodingFromByteOrderMarks: true,
            bufferSize: 64 * 1024,
            leaveOpen: true);
        var ring = new Queue<LogRecord>();
        var counts = new Dictionary<LogLevel, int>();
        var total = 0;
        var shortened = 0;
        while (await reader.ReadLineAsync(ct).ConfigureAwait(false) is { } raw)
        {
            ct.ThrowIfCancellationRequested();
            var record = ParseLine(raw, options, ref shortened);
            if (record is null)
                continue;
            total++;
            counts[record.Level] = counts.GetValueOrDefault(record.Level) + 1;
            ring.Enqueue(record);
            if (ring.Count > options.Lines + options.Skip)
                ring.Dequeue();
        }

        var matched = ring.ToArray();
        var skip = Math.Clamp(options.Skip, 0, matched.Length);
        var end = matched.Length - skip;
        var start = Math.Max(0, end - options.Lines);
        var selected = matched[start..end];
        return new LogTail(
            selected,
            bytes,
            total,
            Math.Max(0, total - skip - selected.Length),
            budget.Exhausted,
            shortened,
            counts,
            bytes,
            false,
            !budget.Exhausted);
    }

    private static IReadOnlyList<LogRecord> ParseLines(
        string text,
        LogTailOptions options,
        out int shortened)
    {
        var parsed = new List<LogRecord>();
        shortened = 0;
        var parts = text.Split('\n');
        for (var index = 0; index < parts.Length; index++)
        {
            if (index == parts.Length - 1 && parts[index].Length == 0)
                continue;
            var raw = parts[index];
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            var record = ParseLine(line, options, ref shortened);
            if (record is not null)
                parsed.Add(record);
        }

        return parsed;
    }

    private static LogRecord? ParseLine(string raw, LogTailOptions options, ref int shortened)
    {
        var line = raw.EndsWith('\r') ? raw[..^1] : raw;
        if (!string.IsNullOrWhiteSpace(options.Filter)
            && !line.Contains(options.Filter.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var level = LogLevelParser.Detect(line);
        if (options.ExactLevel is { } exact && level != exact)
            return null;
        if (options.MinimumLevel is { } minimum
            && minimum != LogLevel.Unknown
            && level < minimum)
        {
            return null;
        }

        if (line.Length > options.MaxLineCharacters)
        {
            line = line[..(options.MaxLineCharacters - 3)] + "...";
            shortened++;
        }

        return new LogRecord(line, level);
    }

    private static IReadOnlyList<LogRecord> Select(
        IReadOnlyList<LogRecord> matching,
        LogTailOptions options,
        out int total,
        out int startLine,
        out IReadOnlyDictionary<LogLevel, int> counts)
    {
        counts = matching
            .GroupBy(record => record.Level)
            .ToDictionary(group => group.Key, group => group.Count());
        total = matching.Count;
        var skip = Math.Clamp(options.Skip, 0, total);
        var end = total - skip;
        startLine = Math.Max(0, end - options.Lines);
        var selected = new List<LogRecord>(end - startLine);
        for (var index = startLine; index < end; index++)
            selected.Add(matching[index]);
        return selected;
    }

    private static void Validate(LogTailOptions options)
    {
        if (options.Lines <= 0 || options.Lines > MaximumLines)
            throw new ArgumentOutOfRangeException(
                nameof(options), $"A log tail must be between 1 and {MaximumLines} lines.");
        if (options.MaxBytes <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(options), "A log tail needs a positive byte window.");
        if (options.MaxDecompressedBytes <= 0)
            throw new ArgumentOutOfRangeException(
                nameof(options), "A log tail needs a positive decompressed byte budget.");
        if (options.MaxLineCharacters < 4)
            throw new ArgumentOutOfRangeException(
                nameof(options), "A log line cap must be at least 4 characters.");
        if (options.Skip < 0)
            throw new ArgumentOutOfRangeException(
                nameof(options), "A log tail skip cannot be negative.");
    }

    private static string ResolvePath(string path)
    {
        var full = Path.GetFullPath(path);
        if ((File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0)
            throw new LogTailException($"Log '{full}' is a link and is never followed.");
        return full;
    }

    private static bool IsGzip(string path) =>
        path.EndsWith(".gz", StringComparison.OrdinalIgnoreCase);

    /// <summary>A read-only pass-through that stops after a fixed number of bytes. Exhaustion is
    /// sticky and visible to the caller, which reports the read as truncated rather than pretending
    /// the file ended.</summary>
    private sealed class BudgetStream(Stream inner, long budget) : Stream
    {
        private long _remaining = budget;

        public bool Exhausted { get; private set; }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(byte[] buffer, int offset, int count) =>
            Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            if (_remaining <= 0)
            {
                Exhausted = true;
                return 0;
            }
            var allowed = (int)Math.Min(buffer.Length, _remaining);
            var read = inner.Read(buffer[..allowed]);
            _remaining -= read;
            return read;
        }

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken ct) =>
            ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken ct = default)
        {
            if (_remaining <= 0)
            {
                Exhausted = true;
                return 0;
            }
            var allowed = (int)Math.Min(buffer.Length, _remaining);
            var read = await inner.ReadAsync(buffer[..allowed], ct).ConfigureAwait(false);
            _remaining -= read;
            return read;
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
    }
}
