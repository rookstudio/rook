using System.Globalization;
using Re.Application;
using Spectre.Console;

namespace Re.Cli;

/// <summary>Draws a live one-line operation progress view — stage, percentage, bytes, speed and ETA —
/// onto a text writer, redrawing in place as reports arrive. It is the CLI's progress adapter: it
/// consumes the same surface-neutral <see cref="OperationProgress"/> a future GUI would, derives
/// speed and ETA with a <see cref="ThroughputEstimator"/>, and writes only to the error stream so it
/// never contaminates a machine-readable result on standard output. In <c>--json</c> mode it is
/// simply not attached, so nothing is drawn.</summary>
public sealed class ConsoleOperationProgress : IProgress<OperationProgress>
{
    private readonly TextWriter _writer;
    private readonly Func<DateTimeOffset> _clock;
    private readonly ThroughputEstimator _throughput;
    private readonly object _gate = new();
    private readonly bool _live;
    private int _lastWidth;
    private bool _terminated;

    /// <summary>Creates a progress view writing to <paramref name="writer"/>.</summary>
    /// <param name="writer">Where the live line is drawn; the error stream in production.</param>
    /// <param name="clock">Supplies the observation time for each report; defaults to the wall
    /// clock, injected so throughput is deterministic under test.</param>
    /// <param name="live">Whether to redraw in place. Defaults to true for a terminal stderr and
    /// false when stderr is a pipe or file, where carriage-return redraws would concatenate into
    /// one enormous line; a non-live view prints only the terminal status.</param>
    public ConsoleOperationProgress(
        TextWriter writer, Func<DateTimeOffset>? clock = null, bool? live = null)
        : this(writer, clock, live, TerminalWidth) { }

    private readonly Func<int> _width;

    internal ConsoleOperationProgress(TextWriter writer, Func<DateTimeOffset>? clock, bool? live, Func<int> width)
    {
        _width = width;
        _writer = writer ?? throw new ArgumentNullException(nameof(writer));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _throughput = new ThroughputEstimator();
        _live = live ?? (!Console.IsErrorRedirected
            && !string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase));
    }

    /// <inheritdoc />
    public void Report(OperationProgress value)
    {
        if (value is null)
            return;

        lock (_gate)
        {
            if (_terminated)
                return;

            var throughput = _throughput.Observe(_clock(), value.CompletedBytes, value.TotalBytes);
            var finished = value.Status is not (OperationStatus.Pending or OperationStatus.Running);
            if (_live)
            {
                var width = Math.Max(1, _width() - 1); // Never trigger autowrap on the last cell.
                var line = Format(value, throughput, showBar: width >= 44, width);
                Draw(Fit(line, width), width);
                if (finished)
                {
                    _writer.WriteLine();
                    _terminated = true;
                }
                return;
            }

            // A redirected stderr is not a terminal: print one settled summary rather than thousands
            // of redraws collapsed onto a single line.
            if (finished)
            {
                _writer.WriteLine(Format(value, throughput));
                _terminated = true;
            }
        }
    }

    private static int TerminalWidth()
    {
        if (int.TryParse(Environment.GetEnvironmentVariable("COLUMNS"), out var width) && width > 0)
            return width;
        try { return Console.WindowWidth > 0 ? Console.WindowWidth : 80; }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException) { return 80; }
    }

    // Truncate by display cells, never between a surrogate pair or a base letter and its marks.
    private static string Fit(string line, int width)
    {
        if (line.GetCellWidth() <= width)
            return line;
        var elements = StringInfo.GetTextElementEnumerator(line);
        var used = 0;
        var length = 0;
        while (elements.MoveNext())
        {
            var text = elements.GetTextElement();
            used += text.GetCellWidth();
            if (used >= width)
                break;
            length += text.Length;
        }
        return line[..length] + "…";
    }

    private void Draw(string line, int width)
    {
        // Overwrite the previous line in place: carriage return, the new text, then pad out any tail
        // the last, longer line left behind so a shrinking line never shows stale characters.
        _writer.Write('\r');
        _writer.Write(line);
        var cells = line.GetCellWidth();
        var tail = Math.Min(_lastWidth, width) - cells;
        if (tail > 0)
            _writer.Write(new string(' ', tail));
        _lastWidth = cells;
        _writer.Flush();
    }

    /// <summary>Renders one progress line from a snapshot and its derived throughput. Pure and
    /// surface-agnostic so it can be asserted without a terminal: the live draw only positions
    /// whatever this returns.</summary>
    /// <param name="progress">The immutable progress snapshot to render.</param>
    /// <param name="throughput">The speed and ETA derived for this snapshot.</param>
    public static string Format(OperationProgress progress, OperationThroughput throughput) =>
        Format(progress, throughput, showBar: true);

    private static string Format(OperationProgress progress, OperationThroughput throughput, bool showBar,
        int? width = null)
    {
        ArgumentNullException.ThrowIfNull(progress);
        ArgumentNullException.ThrowIfNull(throughput);

        var stage = progress.Stage ?? progress.StageKey ?? "working";
        var fraction = double.IsFinite(progress.Fraction) ? Math.Clamp(progress.Fraction, 0, 1) : 0;
        var percent = ((int)Math.Round(fraction * 100)).ToString(CultureInfo.InvariantCulture);
        const int barWidth = 8;
        var filled = (int)Math.Floor(fraction * barWidth);
        var indicator = progress.Status switch
        {
            OperationStatus.Pending => "Queued",
            OperationStatus.Running when !showBar => string.Empty,
            OperationStatus.Running => new string('━', filled) + new string('─', barWidth - filled),
            OperationStatus.Succeeded => "✓ Done",
            OperationStatus.Failed => "× Failed",
            OperationStatus.Canceled => "Canceled",
            OperationStatus.RecoveryRequired => "Recovery required",
            _ => progress.Status.ToString(),
        };
        var parts = new List<string>();
        if (indicator.Length > 0)
            parts.Add(indicator);
        parts.Add($"{percent}%");
        parts.Add(OneLine(stage));

        if (progress.TotalBytes > 0)
            parts.Add($"{Bytes(progress.CompletedBytes)}/{Bytes(progress.TotalBytes)}");
        else if (progress.TotalFiles > 0)
            parts.Add($"{progress.CompletedFiles}/{progress.TotalFiles} files");

        if (progress.Status == OperationStatus.Running && throughput.BytesPerSecond > 0)
            parts.Add($"{Bytes((long)Math.Round(throughput.BytesPerSecond))}/s");

        if (progress.Status == OperationStatus.Running && throughput.Remaining is { } remaining)
            parts.Add($"ETA {Duration(remaining)}");

        // Preserve transfer totals and ETA ahead of a long stage or file name.
        if (showBar && width is { } cells && progress.Status == OperationStatus.Running)
        {
            const int stageIndex = 2;
            var stageWidth = cells - 2 * (parts.Count - 1)
                - parts.Where((_, i) => i != stageIndex).Sum(part => part.GetCellWidth());
            if (stageWidth >= 12)
                parts[stageIndex] = Fit(parts[stageIndex], stageWidth);
        }

        var item = progress.CurrentItem;
        if (!string.IsNullOrWhiteSpace(item) && progress.Status == OperationStatus.Running
            && (width is null || parts.Sum(part => part.GetCellWidth() + 2) + 6 <= width))
            parts.Add(OneLine(item));

        return string.Join("  ", parts);
    }

    private static string OneLine(string value) => value.Any(char.IsControl)
        ? string.Concat(value.Select(c => char.IsControl(c) ? ' ' : c)) : value;

    /// <summary>A compact binary byte size (KiB/MiB/GiB), so a live line stays short.</summary>
    private static string Bytes(long value)
    {
        if (value < 1024)
            return $"{value} B";
        double size = value;
        string[] units = ["KiB", "MiB", "GiB", "TiB"];
        var unit = -1;
        do
        {
            size /= 1024;
            unit++;
        }
        while (size >= 1024 && unit < units.Length - 1);
        return string.Create(CultureInfo.InvariantCulture, $"{size:0.0} {units[unit]}");
    }

    /// <summary>A short H:MM:SS or M:SS duration for an ETA.</summary>
    private static string Duration(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
            value = TimeSpan.Zero;
        return value.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture,
                $"{(int)value.TotalHours}:{value.Minutes:00}:{value.Seconds:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{value.Minutes}:{value.Seconds:00}");
    }
}
