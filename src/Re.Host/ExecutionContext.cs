using Microsoft.Extensions.Logging;
using Re.Abi;

namespace Re.Host;

/// <summary>Execution context handed to a dispatched command, closing over the broker and the caller
/// plugin.</summary>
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

    public IPrompt Prompt => _host.Prompt;

    public IServiceProvider Services => _host.Services(_plugin.Id);
}

/// <summary>Headless fallback that rejects interaction when no prompt was configured.</summary>
internal sealed class UnavailablePrompt : IPrompt
{
    public static readonly UnavailablePrompt Instance = new();

    private UnavailablePrompt()
    {
    }

    /// <inheritdoc />
    public bool IsInteractive => false;

    public Task<bool> ConfirmAsync(string question, bool defaultValue = false, CancellationToken ct = default)
        => throw NewUnavailable();

    public Task<string?> AskAsync(string label, string? defaultValue = null, CancellationToken ct = default)
        => throw NewUnavailable();

    public Task<string?> AskSecretAsync(
        string label, string? defaultValue = null, CancellationToken ct = default)
        => throw NewUnavailable();

    public Task<int?> SelectAsync(string label, IReadOnlyList<string> options, CancellationToken ct = default)
        => throw NewUnavailable();

    public Task ShowAsync(string title, IReadOnlyList<string> lines, CancellationToken ct = default)
        => throw NewUnavailable();

    private static NotSupportedException NewUnavailable()
        => new("The prompt is not available: this host has no interactive prompt configured.");
}