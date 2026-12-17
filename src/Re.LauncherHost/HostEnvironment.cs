using Re.Abi;
using Re.Application;
using Re.Cli;
using Re.Host;
using Re.Product;

namespace Re.LauncherHost;

/// <summary>Presentation/prompt dependencies the process runtime uses. The daemon environment is
/// host-owned and neutral (non-interactive prompt, no progress stream, no conflict prompt); the
/// active CLI composition supplies its CLI prompt/progress hooks here. This is the explicit
/// transitional seam keeping Re.Cli/Spectre out of the daemon path until S7 removes the last CLI
/// composition hook from the host assembly.</summary>
internal sealed record HostRuntimeEnvironment(
    IPrompt Prompt,
    IConflictDemand? ConflictDemand,
    IProgress<OperationProgress>? OperationProgress,
    bool PromptBridge,
    bool MachineReadable,
    bool ModuleWorker,
    Func<PluginId, TrustLevel, TrustLevel> ClampTrust);

internal static class HostRuntimeEnvironmentFactory
{
    internal static HostRuntimeEnvironment For(string[] args) =>
        DaemonInvocation.IsRun(args) ? Daemon(args) : ActiveCli(args);

    private static HostRuntimeEnvironment Daemon(string[] args)
    {
        var moduleWorker = string.Equals(
            Environment.GetEnvironmentVariable("RL_MODULE_WORKER"), "1", StringComparison.Ordinal);
        return new HostRuntimeEnvironment(
            HeadlessPrompt.Instance,
            ConflictDemand: null,
            OperationProgress: null,
            PromptBridge: false,
            MachineReadable: HasFlag(args, "--json"),
            ModuleWorker: moduleWorker,
            LauncherHostTrust.Clamp);
    }

    private static HostRuntimeEnvironment ActiveCli(string[] args)
    {
        var moduleWorker = string.Equals(
            Environment.GetEnvironmentVariable("RL_MODULE_WORKER"), "1", StringComparison.Ordinal);
        var promptBridge = HasFlag(args, "--json")
            && Environment.GetEnvironmentVariable("RL_PROMPT_STREAM") == "1";
        var prompt = moduleWorker
            ? (IPrompt)new WorkerPrompt(WorkerPromptProtocol.IsInteractiveFromEnvironment())
            : promptBridge
                ? new JsonPrompt(Console.In, Console.Error)
                : TerminalPrompt.OnStandardError(args.TakeWhile(arg => arg != "--").Contains("--no-color"));
        var machineReadable = HasFlag(args, "--json");
        // Machine progress goes to stderr. A pipeline (`rl --json ... | jq`) keeps stderr on the
        // terminal, so silence there is a hang; emit by default when stdout is redirected, let
        // RL_PROGRESS_STREAM choose explicitly in either direction.
        var progressSetting = Environment.GetEnvironmentVariable("RL_PROGRESS_STREAM");
        var progressStream = progressSetting == "1"
            || (progressSetting is null && Console.IsOutputRedirected);
        IProgress<OperationProgress>? operationProgress = machineReadable
            ? progressStream ? new JsonOperationProgress(Console.Error) : null
            : new ConsoleOperationProgress(Console.Error);
        return new HostRuntimeEnvironment(
            prompt,
            new PromptConflictDemand(prompt),
            operationProgress,
            promptBridge,
            machineReadable,
            moduleWorker,
            PlatformTrust.Clamp);
    }

    private static bool HasFlag(string[] arguments, string flag) =>
        arguments.TakeWhile(arg => arg != "--").Contains(flag, StringComparer.Ordinal);
}

/// <summary>Non-interactive prompt for the daemon process. Durable typed prompts travel through
/// the operation coordinator, never through this ambient host prompt; modules that ask an
/// interactive question receive the default/no answer instead of blocking on a console.</summary>
internal sealed class HeadlessPrompt : IPrompt
{
    internal static HeadlessPrompt Instance { get; } = new();

    public bool IsInteractive => false;

    public Task<bool> ConfirmAsync(
        string question, bool defaultValue = false, CancellationToken ct = default) =>
        Task.FromResult(defaultValue);

    public Task<string?> AskAsync(
        string label, string? defaultValue = null, CancellationToken ct = default) =>
        Task.FromResult(defaultValue);

    public Task<string?> AskSecretAsync(
        string label, string? defaultValue = null, CancellationToken ct = default) =>
        Task.FromResult(defaultValue);

    public Task<int?> SelectAsync(
        string label, IReadOnlyList<string> options, CancellationToken ct = default) =>
        Task.FromResult<int?>(null);

    public Task ShowAsync(
        string title, IReadOnlyList<string> lines, CancellationToken ct = default) =>
        Task.CompletedTask;
}

/// <summary>The daemon-neutral trust ceiling for host-owned plugins registered on the process
/// host. Re.Cli's <c>PlatformTrust</c> owns the active CLI plugin list; daemon plugin ids are kept
/// here so the daemon path never consults the CLI assembly.</summary>
internal static class LauncherHostTrust
{
    private static readonly PluginId[] PlatformOwned =
    [
        PlatformVocabularyPlugin.PluginId,
        OperationStoreHostPlugin.Id,
    ];

    internal static bool IsPlatformOwned(PluginId id) => Array.IndexOf(PlatformOwned, id) >= 0;

    internal static TrustLevel Clamp(PluginId id, TrustLevel claimed) =>
        IsPlatformOwned(id) || claimed < TrustLevel.Trusted ? claimed : TrustLevel.Signed;
}
