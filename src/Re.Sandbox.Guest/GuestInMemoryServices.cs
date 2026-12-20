using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Host;

namespace Re.Sandbox.Guest;

/// <summary>In-memory <see cref="IEvents"/> bounded to one module generation.</summary>
internal sealed class GuestEvents(ILogger? logger = null) : IEvents
{
    private const int MaxSubscriptions = 1024;
    private readonly object _gate = new();
    private readonly List<Subscription> _subscriptions = [];
    private readonly ILogger _logger = logger ?? NullLogger.Instance;

    public IDisposable Subscribe<TEvent>(Func<TEvent, CancellationToken, Task> handler)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(handler);
        Subscription subscription;
        lock (_gate)
        {
            if (_subscriptions.Count >= MaxSubscriptions)
            {
                throw new InvalidOperationException(
                    $"The guest event bus is full ({MaxSubscriptions} subscriptions).");
            }

            subscription = new Subscription(typeof(TEvent), async (value, cancellationToken) =>
            {
                if (value is TEvent typed)
                    await handler(typed, cancellationToken).ConfigureAwait(false);
                else
                    throw new InvalidOperationException("Event subscription type mismatch.");
            });
            _subscriptions.Add(subscription);
        }

        return new UnsubscribeHandle(this, subscription);
    }

    public async Task PublishAsync<TEvent>(TEvent evt, CancellationToken ct = default)
        where TEvent : class
    {
        ArgumentNullException.ThrowIfNull(evt);
        Subscription[] snapshot;
        lock (_gate)
            snapshot = [.. _subscriptions.Where(item => item.EventType == typeof(TEvent))];

        foreach (var subscription in snapshot)
        {
            try
            {
                await subscription.Handler(evt, ct).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogError(exception, "Guest event handler for {Event} threw", typeof(TEvent).Name);
            }
        }
    }

    private void Remove(Subscription subscription)
    {
        lock (_gate)
            _subscriptions.Remove(subscription);
    }

    private sealed record Subscription(
        Type EventType,
        Func<object, CancellationToken, Task> Handler);

    private sealed class UnsubscribeHandle(GuestEvents owner, Subscription subscription) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
                owner.Remove(subscription);
        }
    }
}

/// <summary>Bounded in-memory <see cref="IJobs"/> that runs work inline with validated titles
/// and bounded child depth.</summary>
internal sealed class GuestJobs : IJobs
{
    private const int MaxTitleLength = 256;
    private const int MaxDepth = 8;

    public Task<T> RunAsync<T>(
        string title,
        Func<IJobContext, CancellationToken, Task<T>> work,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title) || title.Length > MaxTitleLength || GuestJson.HasControl(title))
            throw new ArgumentException("Job title is empty, too long or contains control characters.", nameof(title));
        ArgumentNullException.ThrowIfNull(work);
        ct.ThrowIfCancellationRequested();
        return work(new JobContext(title, depth: 0, NullLogger.Instance), ct);
    }

    private sealed class JobContext(string title, int depth, ILogger logger) : IJobContext
    {
        public JobId Id { get; } = new(Guid.NewGuid().ToString("N"));

        public string Title { get; } = title;

        public ILogger Log { get; } = logger;

        public void Report(JobProgress progress)
        {
            ArgumentNullException.ThrowIfNull(progress);
        }

        public IJobContext Child(string title, double weight = 1.0)
        {
            if (depth >= MaxDepth)
                throw new InvalidOperationException("Job child depth limit exceeded.");
            if (string.IsNullOrWhiteSpace(title) || title.Length > MaxTitleLength || GuestJson.HasControl(title))
                throw new ArgumentException("Job title is empty, too long or contains control characters.", nameof(title));
            if (double.IsNaN(weight) || double.IsInfinity(weight) || weight <= 0)
                throw new ArgumentOutOfRangeException(nameof(weight), "Child weight must be a positive finite number.");
            return new JobContext(title, depth + 1, Log);
        }
    }
}

/// <summary>Fail-closed secret vault for the guest: secrets are injected at host process
/// boundaries and never enter the module address space through this seam.</summary>
internal sealed class GuestSecretVault : ISecretVault
{
    private const string Message =
        "Secrets are not available inside the guest sandbox; the host keeps credential material "
        + "and injects it only at managed process boundaries.";

    public Task<SecretRef> StoreAsync(string value, CancellationToken ct = default) =>
        Task.FromException<SecretRef>(Unsupported());

    public Task<T> UseAsync<T>(
        SecretRef reference,
        Func<string, Task<T>> use,
        CancellationToken ct = default) =>
        Task.FromException<T>(Unsupported());

    public Task DeleteAsync(SecretRef reference, CancellationToken ct = default) =>
        Task.FromException(Unsupported());

    private static NotSupportedException Unsupported() => new(Message);
}

/// <summary>Headless or host-bridged prompt for the guest runtime.</summary>
internal sealed class GuestPrompt(GuestHostCaller caller, bool promptBridge) : IPrompt
{
    private const int MaxTextBytes = 4096;
    private const int MaxLines = 256;

    public bool IsInteractive => promptBridge;

    public Task<bool> ConfirmAsync(
        string question,
        bool defaultValue = false,
        CancellationToken ct = default)
    {
        EnsureAvailable();
        ValidateText(question, "question");
        return promptBridge
            ? caller.CallValueAsync<bool>(
                "prompt.confirm", null, new { question, defaultValue }, ct).AsTask()
            : Task.FromException<bool>(Unavailable());
    }

    public Task<string?> AskAsync(
        string label,
        string? defaultValue = null,
        CancellationToken ct = default)
    {
        EnsureAvailable();
        ValidateText(label, "label");
        ValidateOptionalText(defaultValue, "defaultValue");
        return promptBridge
            ? caller.CallOptionalStringAsync(
                "prompt.ask", null, new { label, defaultValue }, ct).AsTask()
            : Task.FromException<string?>(Unavailable());
    }

    public Task<string?> AskSecretAsync(
        string label,
        string? defaultValue = null,
        CancellationToken ct = default)
    {
        EnsureAvailable();
        ValidateText(label, "label");
        ValidateOptionalText(defaultValue, "defaultValue");
        return promptBridge
            ? caller.CallOptionalStringAsync(
                "prompt.secret", null, new { label, defaultValue }, ct).AsTask()
            : Task.FromException<string?>(Unavailable());
    }

    public Task<int?> SelectAsync(
        string label,
        IReadOnlyList<string> options,
        CancellationToken ct = default)
    {
        EnsureAvailable();
        ValidateText(label, "label");
        ArgumentNullException.ThrowIfNull(options);
        if (options.Count == 0 || options.Count > MaxLines || options.Any(option => option is null || option.Length > MaxTextBytes))
            throw new ArgumentException("Prompt options are empty or exceed bounds.", nameof(options));
        return promptBridge
            ? caller.CallOptionalIntAsync("prompt.select", null, new { label, options }, ct).AsTask()
            : Task.FromException<int?>(Unavailable());
    }

    public Task ShowAsync(
        string title,
        IReadOnlyList<string> lines,
        CancellationToken ct = default)
    {
        EnsureAvailable();
        ValidateText(title, "title");
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count > MaxLines || lines.Any(line => line is null || line.Length > MaxTextBytes))
            throw new ArgumentException("Prompt lines exceed bounds.", nameof(lines));
        return promptBridge
            ? caller.CallDiscardAsync("prompt.show", null, new { title, lines }, ct).AsTask()
            : Task.FromException(Unavailable());
    }

    private void EnsureAvailable()
    {
        if (!promptBridge)
            throw Unavailable();
    }

    private static NotSupportedException Unavailable() =>
        new("The prompt is not available: this guest module has no interactive prompt bridge.");

    private static void ValidateText(string value, string label)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > MaxTextBytes || GuestJson.HasControl(value))
            throw new ArgumentException($"Prompt {label} is empty, too long or contains control characters.", label);
    }

    private static void ValidateOptionalText(string? value, string label)
    {
        if (value is not null && (value.Length > MaxTextBytes || GuestJson.HasControl(value)))
            throw new ArgumentException($"Prompt {label} is too long or contains control characters.", label);
    }
}

/// <summary>Headless conflict demand: an AskUser conflict stays unanswered instead of blocking.</summary>
internal sealed class GuestConflictDemand : IConflictDemand
{
    public Task<PluginId?> ChooseAsync(
        ExtensionPointId point,
        IReadOnlyList<ConflictCandidate> candidates,
        CancellationToken ct) =>
        Task.FromResult<PluginId?>(null);
}
