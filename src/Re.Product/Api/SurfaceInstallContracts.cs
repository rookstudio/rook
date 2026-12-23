namespace Re.Product.Api;

/// <summary>Identifies an offer in a surface snapshot, not a client-supplied install recipe.
/// <see cref="Remove"/> selects the distinct removal plan and provider capability.</summary>
public sealed record SurfaceInstallRequest(string SurfaceId, string ItemId, string Revision)
{
    /// <summary>True to plan and apply explicit removal of the installed offer instead of an
    /// installation. The host never interprets removal as an installation.</summary>
    public bool Remove { get; init; }
}

/// <summary>Optional planned installation and removal of packages from module surfaces.</summary>
public interface ISurfaceInstallApi
{
    /// <summary>Resolve the exact offer and describe the effects requiring review. Install and
    /// removal requests produce distinct plan kinds and effect families.</summary>
    Task<EffectPlanView> PlanSurfaceInstallAsync(SurfaceInstallRequest request, CancellationToken ct = default);

    /// <summary>Start a cancellable operation only for the approved plan and revision. The
    /// request's <c>Remove</c> flag applies its reviewed removal plan.</summary>
    Task<OperationHandle<bool>> InstallSurfacePackageAsync(
        SurfaceInstallRequest request,
        ConsentGrant consent,
        string? idempotencyKey = null,
        CancellationToken ct = default);
}
