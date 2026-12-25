using Re.Product;
using Re.Product.Api;
using Rook.Desktop.Core.Consent;

namespace Rook.Desktop.Core.Library;

/// <summary>Adds one existing local executable to the library from an explicit desktop Add
/// gesture through the local library module's typed surface action. It never writes a command
/// string, never shells out, never invokes the CLI and never launches the game. The module
/// generates and validates a unique id and refuses overwrites; the helper submits the exact
/// reviewed Write plan under the ordinary direct-gesture policy.</summary>
public static class LocalGameAdder
{
    /// <summary>Qualified surface id owned by the bundled local library module.</summary>
    public const string SurfaceId = "library.local.games";

    /// <summary>Declared exchange action that adds one recipe and returns its generated id.</summary>
    public const string AddAction = "add";

    private const string NameOption = "name";
    private const string ExecutableOption = "executable";
    private const string RunnerOption = "runner";

    /// <summary>Adds one local game recipe for an executable (or an executable run through an
    /// optional command/path runner) and returns when the host has applied the reviewed write.
    /// Call only from an explicit user gesture; a missing surface-exchange capability, an
    /// inapplicable plan or a consent refusal surfaces as a typed <see cref="ApiException"/>.
    /// </summary>
    /// <param name="api">The application API used by the desktop session.</param>
    /// <param name="name">Non-empty display name; the module derives a valid unique id from it.</param>
    /// <param name="executable">Existing executable path or command name to record.</param>
    /// <param name="runner">Optional runner command or path (for example <c>wine</c>); null or
    /// blank records a direct native start.</param>
    /// <param name="ct">Cancellation token.</param>
    public static async Task AddAsync(
        IApplicationApi api,
        string name,
        string executable,
        string? runner,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(api);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        ct.ThrowIfCancellationRequested();
        if (api is not ISurfaceExchangeApi exchange)
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.CapabilityUnavailable,
                "Surface exchange is not provided by this application API.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["capability"] = "surface.exchange",
                    ["missingApi"] = nameof(ISurfaceExchangeApi),
                }));
        }

        var options = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [NameOption] = name.Trim(),
            [ExecutableOption] = executable.Trim(),
        };
        if (!string.IsNullOrWhiteSpace(runner))
            options[RunnerOption] = runner.Trim();
        var request = new SurfaceExchangeRequest(SurfaceId, AddAction, Options: options);

        var plan = await exchange.PlanSurfaceExchangeAsync(request, ct).ConfigureAwait(false);
        if (plan.RequiredGrants.Count == 0)
        {
            await exchange.ExchangeSurfaceAsync(request, ct).ConfigureAwait(false);
            return;
        }
        if (!plan.CanApply)
        {
            var diagnostic = plan.Diagnostics?.FirstOrDefault(
                item => item.Severity == ApiSeverity.Error);
            throw new ApiException(new ApiError(
                ApiErrorCodes.PlanNotApplicable,
                diagnostic?.Message ?? "The local game cannot be added right now.",
                Diagnostics: plan.Diagnostics));
        }
        if (!SimpleConsentPolicy.CanApplyDirectly(
                plan,
                [EffectKind.Write],
                requiresPlanHashAcknowledgement: false))
        {
            throw new ApiException(new ApiError(
                ApiErrorCodes.ConsentRequired,
                "Adding a local game requires explicit confirmation.",
                Diagnostics: plan.Diagnostics));
        }

        var grant = new ConsentGrant(plan.PlanId, plan.PlanHash, plan.RequiredGrants);
        await exchange.SubmitSurfaceExchangeAsync(request, grant, ct).ConfigureAwait(false);
    }
}
