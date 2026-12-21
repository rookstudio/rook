using System.Text.Json;
using Re.Contracts.Commands;

namespace Re.LauncherHost;

/// <summary>Host-derived, per-dispatch consent for irreversible guest actions. It exists only for
/// one command dispatch and each capability is consumed once; guest code cannot create, reuse or
/// mutate it.</summary>
internal sealed class GuestDispatchConsent
{
    private int _launch;
    private int _processSession;

    internal bool TryConsumeLaunch() => Interlocked.Exchange(ref _launch, 1) == 0;

    internal bool TryConsumeProcessSession() => Interlocked.Exchange(ref _processSession, 1) == 0;

    /// <summary>Derives process consent solely from the host command declaration and the values
    /// the host CLI parsed for that invocation. A process-effect flag must be true; a process-effect
    /// option or argument must be present and non-empty. Absent consent means the guest command
    /// cannot authorize a host launch or process session.</summary>
    internal static GuestDispatchConsent? Derive(
        CommandDeclaration declaration,
        IReadOnlyDictionary<string, object?> values)
    {
        ArgumentNullException.ThrowIfNull(declaration);
        ArgumentNullException.ThrowIfNull(values);
        foreach (var parameter in declaration.Params)
        {
            if ((parameter.Effect & ParamEffect.Process) == 0)
                continue;
            if (!values.TryGetValue(parameter.Name, out var value) || value is null)
                continue;
            if (!IsPresent(parameter.Kind, value))
                continue;
            return new GuestDispatchConsent();
        }

        return null;
    }

    private static bool IsPresent(ParamKind kind, object value)
    {
        if (value is JsonElement element)
        {
            return element.ValueKind switch
            {
                JsonValueKind.Null or JsonValueKind.Undefined or JsonValueKind.False => false,
                JsonValueKind.True => true,
                JsonValueKind.String => !string.IsNullOrEmpty(element.GetString()),
                _ => true,
            };
        }

        if (value is bool flag)
            return kind == ParamKind.Flag ? flag : flag;
        if (value is string text)
            return !string.IsNullOrEmpty(text);
        return true;
    }
}
