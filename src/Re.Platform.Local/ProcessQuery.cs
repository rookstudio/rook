using System.ComponentModel;
using System.Diagnostics;
using Re.Platform;

namespace Re.Platform.Local;

/// <summary>Answers process-name queries through <see cref="Process.GetProcessesByName(string)"/>. Any
/// platform refusal to enumerate processes degrades to "not running" rather than surfacing an
/// OS-specific exception to a game.</summary>
public sealed class SystemProcessQuery : IProcessQuery
{
    /// <inheritdoc />
    public ProcessQueryResult Find(string processName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processName);
        Process[] found;
        try
        {
            found = Process.GetProcessesByName(processName);
        }
        catch (Exception exception) when (exception is NotSupportedException
            or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        {
            return new ProcessQueryResult(false, []);
        }

        try
        {
            var ids = found
                .Select(process => process.Id)
                .Distinct()
                .Order()
                .ToArray();
            return new ProcessQueryResult(ids.Length > 0, ids);
        }
        finally
        {
            foreach (var process in found)
                process.Dispose();
        }
    }
}
