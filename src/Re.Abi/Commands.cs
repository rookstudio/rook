using Microsoft.Extensions.Logging;

namespace Re.Abi;

/// <summary>A command. <c>TIn</c>/<c>TOut</c> are serializable records; the host generates the CLI
/// surface from them.</summary>
public interface ICommand<TIn, TOut>
{
    /// <summary>Handles <paramref name="input"/> and returns the result.</summary>
    Task<TOut> HandleAsync(TIn input, IExecutionContext context, CancellationToken ct);
}

/// <summary>Declares a command's stable id, summary and stability.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class CommandAttribute : Attribute
{
    /// <summary>Declares a command with <paramref name="id"/>.</summary>
    public CommandAttribute(string id)
    {
        Id = id;
    }

    /// <summary>The command's stable id (e.g. <c>instance.create</c>).</summary>
    public string Id { get; }

    /// <summary>Human-readable one-liner for help surfaces.</summary>
    public string? Summary { get; set; }

    /// <summary>Maturity of the command.</summary>
    public Stability Stability { get; set; } = Stability.Stable;
}

/// <summary>Maturity of a command.</summary>
public enum Stability
{
    /// <summary>May change without notice.</summary>
    Experimental,

    /// <summary>Stable contract.</summary>
    Stable,

    /// <summary>Scheduled for removal.</summary>
    Deprecated
}

/// <summary>Context handed to a command (and to hook invocations).</summary>
public interface IExecutionContext
{
    /// <summary>The plugin that invoked this command/hook.</summary>
    PluginId Caller { get; }

    /// <summary>Logger bound to the caller.</summary>
    ILogger Log { get; }

    /// <summary>The platform background-job runner.</summary>
    IJobs Jobs { get; }

    /// <summary>Prompt intents for interactive input.</summary>
    IPrompt Prompt { get; }

    /// <summary>The caller's private container.</summary>
    IServiceProvider Services { get; }
}

/// <summary>Intents, not rendering: a plugin says WHAT to ask; the host decides HOW.</summary>
public interface IPrompt
{
    /// <summary>Asks a yes/no question.</summary>
    Task<bool> ConfirmAsync(string question, bool defaultValue = false, CancellationToken ct = default);

    /// <summary>Asks for a free-form value.</summary>
    Task<string?> AskAsync(string label, string? defaultValue = null, CancellationToken ct = default);

    /// <summary>Asks to pick one of <paramref name="options"/>; returns its index or null.</summary>
    Task<int?> SelectAsync(string label, IReadOnlyList<string> options, CancellationToken ct = default);

    /// <summary>Shows read-only lines, e.g. a legal notice.</summary>
    Task ShowAsync(string title, IReadOnlyList<string> lines, CancellationToken ct = default);
}