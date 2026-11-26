using System.Globalization;
using System.Text.Json;
using Re.Application;

namespace Re.Product;

/// <summary>Writes operation progress as one newline-delimited JSON frame on the error stream. It is
/// the machine-readable counterpart to <see cref="ConsoleOperationProgress"/>: a GUI adapter reads
/// the frames while the command runs instead of parsing terminal redraws. It is attached only when
/// the caller opts in with <c>RL_PROGRESS_STREAM=1</c>, so ordinary <c>--json</c> output is
/// unchanged. Running reports are throttled to a whole percent or a stage change; terminal and
/// first reports always pass through.</summary>
public sealed class JsonOperationProgress(TextWriter writer) : IProgress<OperationProgress>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly object _gate = new();
    private int _lastPercent = -1;
    private string? _lastStage;
    private bool _started;
    private bool _terminated;

    /// <inheritdoc />
    public void Report(OperationProgress value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var terminal = value.Status is not OperationStatus.Running;
        var percent = (int)Math.Round(Math.Clamp(value.Fraction, 0, 1) * 100);
        lock (_gate)
        {
            if (_terminated)
                return;
            if (_started && !terminal && percent == _lastPercent && value.Stage == _lastStage)
                return;

            _started = true;
            _lastPercent = percent;
            _lastStage = value.Stage;
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                type = "progress",
                status = value.Status.ToString(),
                stageKey = value.StageKey,
                stage = value.Stage,
                fraction = Math.Clamp(value.Fraction, 0, 1),
                completedFiles = value.CompletedFiles,
                totalFiles = value.TotalFiles,
                completedBytes = value.CompletedBytes,
                totalBytes = value.TotalBytes,
                currentItem = value.CurrentItem,
                percent = percent.ToString(CultureInfo.InvariantCulture),
            }, Json));
            writer.Flush();
            if (terminal)
                _terminated = true;
        }
    }
}
