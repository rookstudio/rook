using System.Text;
using Re.Abi;
using Re.Application.Trust;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Stages the deployment half of an update or revocation anchor rotation: validate two
/// public P-256 keys, write them as deployment anchors, and emit the environment file that opens
/// the current-plus-previous window. The command never touches a private key or a compiled anchor;
/// a release signed with the new key still has to ship the new anchor.</summary>
internal sealed class TrustProductPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.trust");

    public void Configure(IPluginBuilder builder)
    {
        builder.AddCommand<TrustRotateCommand, TrustRotateInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Typed machine payload of <c>trust rotate</c>.</summary>
internal sealed record TrustRotationPayload(
    string Role,
    string CurrentFingerprint,
    string NextFingerprint,
    string? Window = null,
    string? Consent = null,
    string? CurrentAnchor = null,
    string? NextAnchor = null,
    string? Environment = null,
    string? Next = null);

/// <summary>Validates and materializes a rotation-window bundle after a preview.</summary>
[Payload(typeof(TrustRotationPayload))]
[Command("re.product/trust.rotate", Summary = "Stage a trust-anchor rotation window",
    Execution = CommandExecution.Standard,
    Description =
        "Validates a current and replacement public anchor for the update or revocation role, then "
        + "writes both PEMs and a rotation.env file whose variables open the current-plus-previous "
        + "window; the module role stages the ordered RL_MODULE_TRUST_KEYS set. The registry anchor "
        + "has no key set and remains a release-only anchor. Without --yes only the fingerprints "
        + "and variables are printed; --out is the "
        + "destination directory. Private keys are refused and never copied.",
    Examples = new[]
    {
        "rl trust rotate current.pem next.pem --role update --out /etc/rook/rotation",
        "rl trust rotate current.pem next.pem --role update --out /etc/rook/rotation --yes",
        "rl trust rotate current.pem next.pem --role revocation --out ./rotation --yes",
    })]
internal sealed class TrustRotateCommand : ICommand<TrustRotateInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        TrustRotateInput input, IExecutionContext context, CancellationToken ct)
    {
        await Task.CompletedTask.ConfigureAwait(false);
        if (!TryRead(input.Current, "current", out var currentPem, out var error)
            || !TryRead(input.Next, "next", out var nextPem, out error))
        {
            return error!;
        }

        TrustRotationPlan plan;
        try
        {
            plan = TrustRotationPlanner.Plan(input.Role, currentPem, nextPem);
        }
        catch (ArgumentException exception)
        {
            return ProductCommandResult.Refusal("trust.rotation", exception.Message);
        }

        var variables = plan.PreviousVariable is { } previous
            ? new[]
            {
                $"{plan.CurrentVariable}=<out>/next-public.pem",
                $"{previous}=<out>/current-public.pem",
            }
            : new[]
            {
                $"{plan.CurrentVariable}=current=<out>/current-public.pem;"
                + "next=<out>/next-public.pem",
            };
        if (!input.Yes)
        {
            var window = string.Join(Environment.NewLine, variables);
            const string consent = "Re-run with --out DIR --yes to write the anchors and rotation.env.";
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Role", plan.Role),
                    new ResultField("Current fingerprint", plan.CurrentFingerprint),
                    new ResultField("Next fingerprint", plan.NextFingerprint),
                    new ResultField("Window", window),
                    new ResultField("Consent", consent),
                ],
                new TrustRotationPayload(
                    plan.Role,
                    plan.CurrentFingerprint,
                    plan.NextFingerprint,
                    Window: window,
                    Consent: consent));
        }

        if (string.IsNullOrWhiteSpace(input.Out))
        {
            return ProductCommandResult.Refusal(
                "trust.output", "A rotation window writes files; pass --out DIR with --yes.");
        }

        string directory;
        try
        {
            directory = Path.GetFullPath(input.Out);
            if (OutputPathGuard.IsSymbolicDirectory(directory))
            {
                return ProductCommandResult.Refusal(
                    "trust.output",
                    $"The rotation directory '{input.Out}' is a symbolic link; name its real "
                    + "directory instead.");
            }
            Directory.CreateDirectory(directory);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or ArgumentException or NotSupportedException)
        {
            return ProductCommandResult.Refusal(
                "trust.output", $"Could not create rotation directory '{input.Out}': {exception.Message}");
        }

        var currentPath = Path.Combine(directory, "current-public.pem");
        var nextPath = Path.Combine(directory, "next-public.pem");
        var environmentPath = Path.Combine(directory, "rotation.env");
        try
        {
            var environment = plan.PreviousVariable is { } previousVariable
                ? $"{plan.CurrentVariable}={nextPath}{Environment.NewLine}"
                    + $"{previousVariable}={currentPath}{Environment.NewLine}"
                : $"{plan.CurrentVariable}=current={currentPath};next={nextPath}"
                    + Environment.NewLine;
            using var set = new ConfinedFileSet(directory);
            set.Write("current-public.pem", Encoding.UTF8.GetBytes(plan.CurrentKeyPem));
            set.Write("next-public.pem", Encoding.UTF8.GetBytes(plan.NextKeyPem));
            set.Write(
                "rotation.env",
                Encoding.UTF8.GetBytes(
                    $"# staged by rl trust rotate; append to the deployment environment{Environment.NewLine}"
                    + environment));
            await set.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                                              or PathSafetyException)
        {
            return ProductCommandResult.Refusal(
                "trust.write", $"Could not write the rotation window: {exception.Message}");
        }

        const string next =
            "Commit the next anchor to OfficialTrust and scripts/install.sh, "
            + "then publish a transition release with the new key as "
            + "UPDATE_SIGNING_KEY and the old key as UPDATE_PREVIOUS_SIGNING_KEY; remove "
            + "the previous key after the rollout.";
        return new ProductCommandResult(
            true,
            [
                new ResultField("Role", plan.Role),
                new ResultField("Current fingerprint", plan.CurrentFingerprint),
                new ResultField("Next fingerprint", plan.NextFingerprint),
                new ResultField("Current anchor", currentPath),
                new ResultField("Next anchor", nextPath),
                new ResultField("Environment", environmentPath),
                new ResultField("Next", next),
            ],
            new TrustRotationPayload(
                plan.Role,
                plan.CurrentFingerprint,
                plan.NextFingerprint,
                CurrentAnchor: currentPath,
                NextAnchor: nextPath,
                Environment: environmentPath,
                Next: next));
    }

    private static bool TryRead(
        string path,
        string label,
        out string pem,
        out ProductCommandResult? refusal)
    {
        pem = string.Empty;
        refusal = null;
        try
        {
            pem = File.ReadAllText(path);
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            refusal = ProductCommandResult.Refusal(
                "trust.key.unreadable",
                $"The {label} anchor '{path}' could not be read: {exception.Message}");
            return false;
        }
    }
}

internal sealed record TrustRotateInput(
    [property: Argument("current", help: "Public PEM the deployment currently trusts.")]
    string Current,
    [property: Argument("next", help: "Replacement public PEM to trust during the window.")]
    string Next,
    [property: Option("--role", help: "update or revocation; default update.")]
    string Role = "update",
    [property: Option("--out", help: "Directory for the two PEMs and rotation.env.",
        Control = ParamControl.Directory)]
    string? Out = null,
    [property: Flag("--yes", help: "Write the anchors and rotation.env; without it, preview only.",
        Effect = ParamEffect.Write)]
    bool Yes = false);
