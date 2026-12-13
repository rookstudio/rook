using System.Diagnostics.CodeAnalysis;
using Re.Abi;

namespace Re.Module.Sdk;

/// <summary>A plugin-owned slot for a point resolved during activation. The owner binds the live
/// point once and reads it after every reconciliation; a consumer never captures contributions
/// from <c>Configure</c>.</summary>
public sealed class ExtensionPointSlot<TContribution> where TContribution : class
{
    private IExtensionPoint<TContribution>? _point;

    /// <summary>Binds the live point, or clears it when the owner is inactive.</summary>
    public void Bind(IExtensionPoint<TContribution>? point) =>
        Volatile.Write(ref _point, point);

    /// <summary>Clears the slot on deactivation.</summary>
    public void Unbind() => Volatile.Write(ref _point, null);

    /// <summary>Live contributions, already filtered and ordered by the point policy.</summary>
    public IReadOnlyList<Contribution<TContribution>> Contributions =>
        Volatile.Read(ref _point)?.Contributions ?? [];

    /// <summary>The point outcome, or <see cref="ExtensionPointStatus.Ready"/> when the point is
    /// absent. An absent optional point is an empty state, not a conflict.</summary>
    public ExtensionPointStatus Status =>
        Volatile.Read(ref _point)?.Status ?? ExtensionPointStatus.Ready;

    /// <summary>Every recorded verdict for the point in the current resolution.</summary>
    public IReadOnlyList<ContributionStatus> Verdicts =>
        Volatile.Read(ref _point)?.Verdicts ?? [];

    /// <summary>Resolves a single-slot point. False when the point is absent, empty or conflicted.</summary>
    public bool TryGetSingle([NotNullWhen(true)] out TContribution? value)
    {
        value = null;
        var point = Volatile.Read(ref _point);
        if (point is null || !point.TryGetSingle(out var only) || only is null)
            return false;
        value = only.Value;
        return true;
    }

    /// <summary>Resolves the winning contribution on a single-slot point.</summary>
    public bool TryGetSingle([NotNullWhen(true)] out Contribution<TContribution>? only)
    {
        only = null;
        var point = Volatile.Read(ref _point);
        return point is not null && point.TryGetSingle(out only) && only is not null;
    }
}
