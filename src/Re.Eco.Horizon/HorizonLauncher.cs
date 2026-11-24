namespace Re.Eco.Horizon;

/// <summary>The local Horizon state the product commands and the launch path share: instances,
/// installed builds and the selected build. No Horizon launcher process backs it.</summary>
public interface IHorizonLauncher
{
    /// <summary>The installation root this state belongs to.</summary>
    string Executable { get; }

    /// <summary>Reads the complete status a person needs before starting Horizon.</summary>
    Task<HorizonStatus> StatusAsync(CancellationToken ct);

    /// <summary>Reads every local instance.</summary>
    Task<IReadOnlyList<HorizonInstance>> InstancesAsync(CancellationToken ct);

    /// <summary>Reads installed releases, or every published release when asked.</summary>
    Task<HorizonVersions> VersionsAsync(bool includeAvailable, CancellationToken ct);

    /// <summary>Reads the accounts this launcher can use; the product's own account state is
    /// projected separately.</summary>
    Task<HorizonAccounts> AccountsAsync(CancellationToken ct);

    /// <summary>Reads local content installed in one instance.</summary>
    Task<IReadOnlyList<HorizonMod>> ModsAsync(string instanceId, CancellationToken ct);
}

/// <summary>A Horizon operation could not be completed as its contract says.</summary>
public class HorizonLauncherException : InvalidOperationException
{
    /// <summary>Creates a failure with one actionable message.</summary>
    public HorizonLauncherException(string message) : base(message)
    {
    }

    /// <summary>Creates a failure with an inner cause.</summary>
    public HorizonLauncherException(string message, Exception inner) : base(message, inner)
    {
    }
}

/// <summary>No Horizon instance has the requested id or name.</summary>
public sealed class HorizonInstanceNotFoundException : InvalidOperationException
{
    /// <summary>Creates the missing-instance failure.</summary>
    public HorizonInstanceNotFoundException(string idOrName)
        : base($"No Horizon instance '{idOrName}'. Run: rl horizon instances")
    {
    }
}

/// <summary>Several Horizon instances share the requested display name.</summary>
public sealed class HorizonInstanceAmbiguousException : InvalidOperationException
{
    /// <summary>Creates the ambiguity failure, naming every candidate id so the caller can choose.</summary>
    public HorizonInstanceAmbiguousException(string name, IReadOnlyList<string> ids)
        : base($"Horizon instance name '{name}' is ambiguous; use one of: {string.Join(", ", ids)}")
    {
    }
}

/// <summary>Resolves an instance reference against a launcher's local state.</summary>
public static class HorizonResolver
{
    /// <summary>Resolves an id first, then a unique display name.</summary>
    public static async Task<HorizonInstance> ResolveAsync(
        IHorizonLauncher launcher,
        string? idOrName,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        var instances = await launcher.InstancesAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(idOrName))
        {
            return instances.FirstOrDefault(item => item.Selected)
                ?? instances.FirstOrDefault()
                ?? throw new HorizonInstanceNotFoundException("(selected)");
        }

        var reference = idOrName.Trim();
        var byId = instances.FirstOrDefault(item =>
            string.Equals(item.Id, reference, StringComparison.Ordinal));
        if (byId is not null)
            return byId;
        var byName = instances.Where(item =>
            string.Equals(item.Name, reference, StringComparison.OrdinalIgnoreCase)).ToArray();
        return byName.Length switch
        {
            1 => byName[0],
            0 => throw new HorizonInstanceNotFoundException(reference),
            _ => throw new HorizonInstanceAmbiguousException(
                reference, byName.Select(item => item.Id).ToArray()),
        };
    }
}
