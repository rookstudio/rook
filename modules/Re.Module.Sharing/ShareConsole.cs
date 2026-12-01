namespace Re.Module.Sharing;

/// <summary>The console seam <c>rl share code</c> uses when the bare transfer code has to own
/// stdout: whether stdout is redirected, and where the process writes each stream. The default
/// writes the process console; a host or test can supply its own implementation through
/// <see cref="Re.Module.Sdk.ModuleServices"/> without the command inventing a second output
/// channel.</summary>
internal interface IShareConsole
{
    /// <summary>True when stdout is a pipe or file rather than a terminal.</summary>
    bool IsStdoutRedirected { get; }

    /// <summary>Writes text to stdout.</summary>
    void WriteStdout(string text);

    /// <summary>Writes text to stderr.</summary>
    void WriteStderr(string text);
}

/// <summary>The process console. Redirected stdout keeps the code machine-copyable; every other
/// mode renders the normal panel through the CLI's own output writer.</summary>
internal sealed class SystemShareConsole : IShareConsole
{
    /// <inheritdoc />
    public bool IsStdoutRedirected => Console.IsOutputRedirected;

    /// <inheritdoc />
    public void WriteStdout(string text) => Console.Out.Write(text);

    /// <inheritdoc />
    public void WriteStderr(string text) => Console.Error.Write(text);
}
