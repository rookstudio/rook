using Microsoft.Extensions.Logging;
using Re.Abi;

namespace Re.Host;

/// <summary>Execution context handed to a dispatched command, closing over the broker and the
/// caller plugin. The prompt surface is a stub until a GUI lands: interactive intents throw
/// <see cref="NotSupportedException"/> rather than silently degrade (see PendingInvariants in
/// Re.Cli.Tests).</summary>
internal sealed class ExecutionContext : IExecutionContext
{
    private readonly PluginHost _host;
    private readonly RegisteredPlugin _plugin;

    public ExecutionContext(PluginHost host, RegisteredPlugin plugin)
    {
        _host = host;
        _plugin = plugin;
    }

    public PluginId Caller => _plugin.Id;

    public ILogger Log => _host.PluginLogger(_plugin.Id);

    public IJobs Jobs => _host.Jobs;

    public IPrompt Prompt => UnavailablePrompt.Instance;

    public IServiceProvider Services => _host.Services(_plugin.Id);
}

/// <summary>Prompt intent stub. No UI layer exists in v0.2, so every intent throws with an explicit
/// message instead of pretending to interact.</summary>
internal sealed class UnavailablePrompt : IPrompt
{
    public static readonly UnavailablePrompt Instance = new();

    private UnavailablePrompt()
    {
    }

    public Task<bool> ConfirmAsync(string question, bool defaultValue = false, CancellationToken ct = default)
        => throw NewUnavailable();

    public Task<string?> AskAsync(string label, string? defaultValue = null, CancellationToken ct = default)
        => throw NewUnavailable();

    public Task<int?> SelectAsync(string label, IReadOnlyList<string> options, CancellationToken ct = default)
        => throw NewUnavailable();

    public Task ShowAsync(string title, IReadOnlyList<string> lines, CancellationToken ct = default)
        => throw NewUnavailable();

    private static NotSupportedException NewUnavailable()
        => new("prompt is not available in v0.2: no interactive UI layer is wired (IPrompt stub, see PendingInvariants).");
}