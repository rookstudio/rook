using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Contracts.Commands;

namespace Re.Surface;

/// <summary>JSON surface strategy: every surface channel renders as machine-consumable JSON.
/// Results serialize camelCase and compact; enum values serialize as strings. This is a render
/// strategy, not a parser branch — <c>--json</c> simply swaps the active renderer.</summary>
public sealed class JsonRenderer : ISurfaceRenderer
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly TextWriter? _stdout;
    private readonly TextWriter? _stderr;

    /// <summary>Creates the renderer over the process's standard streams, read at write time so
    /// console redirects (tests, hosts) are honored.</summary>
    public JsonRenderer()
    {
    }

    /// <summary>Creates the renderer over explicit writers (test seam).</summary>
    public JsonRenderer(TextWriter stdout, TextWriter stderr)
    {
        _stdout = stdout;
        _stderr = stderr;
    }

    private TextWriter Out => _stdout ?? Console.Out;

    private TextWriter Err => _stderr ?? Console.Error;

    /// <inheritdoc />
    public Task RenderHelpAsync(IReadOnlyList<CommandDeclaration> commands, CancellationToken ct)
    {
        Out.WriteLine(JsonSerializer.Serialize(commands, Options));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenderResultAsync(object? result, Type resultType, CancellationToken ct)
    {
        Out.WriteLine(JsonSerializer.Serialize(result, resultType, Options));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenderErrorAsync(Exception error, CancellationToken ct)
    {
        var payload = new
        {
            error = new { code = "COMMAND_FAILED", message = error.Message },
        };
        Err.WriteLine(JsonSerializer.Serialize(payload, Options));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenderCompletionsAsync(IReadOnlyList<string> completions, CancellationToken ct)
    {
        Out.WriteLine(JsonSerializer.Serialize(completions, Options));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenderProgressAsync(Re.Abi.JobProgress progress, CancellationToken ct)
    {
        Out.WriteLine(JsonSerializer.Serialize(progress, Options));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task RenderStatusAsync(string message, CancellationToken ct)
    {
        Out.WriteLine(JsonSerializer.Serialize(new { status = message }, Options));
        return Task.CompletedTask;
    }
}