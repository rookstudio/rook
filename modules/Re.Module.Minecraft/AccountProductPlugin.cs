using Re.Abi;
using Re.Accounts.Minecraft;
using Re.Application;
using Re.Application.Execution;
using Re.Application.Launching;
using Re.Application.Operations;
using Re.Application.Reconciliation;
using Re.Cli;
using Re.Cli.Commands.Product;
using Re.Eco.Minecraft;
using Re.Eco.Minecraft.Instances;
using Re.Eco.Minecraft.Java;
using Re.Host;
using ReLib.Meta.Abstractions;
using Re.Vocab.Core;

namespace Re.Cli.App;

internal sealed class AccountProductPlugin(
    MinecraftAccountRepository accounts,
    ReconciliationWorkflow? reconciliation = null,
    LaunchWorkflow? launch = null,
    MicrosoftAccountLoginProvider? microsoft = null,
    IMinecraftAccountProviderAdapter? microsoftRefresh = null,
    ElyByAccountLoginProvider? elyby = null,
    IMinecraftAccountProviderAdapter? elyByRefresh = null,
    Func<IStore, MinecraftJavaRuntimeFacade>? java = null,
    IProgress<OperationProgress>? progress = null,
    MinecraftSkinCache? skins = null,
    InstanceIconStore? icons = null,
    DaemonGateway? daemon = null,
    bool machineReadable = false,
    Func<MinecraftInstance, CancellationToken, Task>? deleteStorage = null) : IPlugin
{
    private IStore? _store;
    private ISecretVault? _secrets;
    private IJobs? _jobs;

    internal static readonly PluginId Id = Re.Modules.ModulePluginIds.Accounts;

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IAccountOperations>(_ => new AccountOperationsAdapter(
            accounts,
            _secrets ?? throw new InvalidOperationException(
                "The product account credential store is not active."),
            microsoft,
            microsoftRefresh,
            elyby,
            elyByRefresh,
            skins));
        builder.Export<IInstanceOperations>(_ =>
            new InstanceOperationsAdapter(
                new MinecraftInstanceRegistry(_store ?? throw new InvalidOperationException(
                    "The product instance registry is not active.")),
                accounts,
                _secrets ?? throw new InvalidOperationException(
                    "The product account credential store is not active."),
                reconciliation,
                reconciliation is null || _jobs is null
                    ? null
                    : new ReconciliationOperationWorkflow(
                        new OperationOrchestrator(_jobs, progress: progress), reconciliation),
                launch is null || _jobs is null
                    ? null
                    : new LaunchOperationWorkflow(
                        new OperationOrchestrator(_jobs, progress: progress), launch),
                icons,
                daemon,
                microsoftRefresh,
                elyByRefresh,
                machineReadable,
                deleteStorage));
        builder.Export<Re.Cli.Commands.Product.IInstanceListing>(_ =>
            new MinecraftInstanceListing(new MinecraftInstanceRegistry(
                _store ?? throw new InvalidOperationException(
                    "The product instance registry is not active."))));
        builder.Export<Re.Cli.Commands.Product.IAccountListing>(_ =>
            new MinecraftAccountListing(accounts));
        builder.Export<IJavaOperations>(_ => new JavaOperationsAdapter(
            java?.Invoke(_store ?? throw new InvalidOperationException(
                "The product instance registry is not active."))
                ?? throw new InvalidOperationException(
                    "Java operations require the Minecraft runtime facade."),
            new MinecraftInstanceRegistry(_store ?? throw new InvalidOperationException(
                "The product instance registry is not active.")),
            reconciliation,
            reconciliation is null || _jobs is null
                ? null
                : new ReconciliationOperationWorkflow(
                    new OperationOrchestrator(_jobs, progress: progress), reconciliation),
            daemon,
            machineReadable));
        // Managed Java installation needs a reconciliation workflow to materialize the runtime tree;
        // list and install join select and doctor only when this build wired one.
        if (reconciliation is null)
            builder.AddAvailableJavaCommands();
        else
            builder.AddJavaCommands();
        builder.AddAccountCommands();
        builder.AddInstanceCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        _store = context.Store;
        _secrets = context.Secrets;
        _jobs = context.Jobs;
        return Task.CompletedTask;
    }

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class JavaOperationsAdapter(
    MinecraftJavaRuntimeFacade java,
    MinecraftInstanceRegistry instances,
    ReconciliationWorkflow? reconciliation = null,
    ReconciliationOperationWorkflow? operations = null,
    DaemonGateway? daemon = null,
    bool machineReadable = false) : IJavaOperations
{
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            if ((operation, input) is ("java.install", JavaInstallInput install))
                return await InstallAsync(install, ct);
            if ((operation, input) is ("java.list", JavaListInput))
                return await ListAsync(ct);

            var inspection = (operation, input) switch
            {
                ("java.select", JavaSelectInput value) =>
                    await SelectAsync(value, ct),
                ("java.doctor", JavaDoctorInput value) =>
                    await java.InspectAsync(await InstanceIdAsync(value.Instance, ct), ct),
                _ => throw new InvalidOperationException(
                    $"Java operation '{operation}' is not available in this build."),
            };
            return Inspected(inspection);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(ex.Message);
        }
    }

    private Task<MinecraftJavaInspection> SelectAsync(JavaSelectInput input, CancellationToken ct)
    {
        if (string.Equals(input.Runtime, "automatic", StringComparison.OrdinalIgnoreCase))
            return java.SetAsync(input.Instance, target: null, ct);
        if (string.Equals(input.Runtime, "managed", StringComparison.OrdinalIgnoreCase))
            return java.SetManagedAsync(input.Instance, ct);
        if (!Path.IsPathFullyQualified(input.Runtime))
            throw new ArgumentException(
                "Java runtime must be an absolute path, 'automatic', or 'managed'.");
        return java.SetAsync(input.Instance, input.Runtime, ct);
    }

    /// <summary>Installs a managed Java runtime for the selected instance: it selects the managed
    /// policy (resolving a pending generation over the network), applies the reconciliation that
    /// fetches and projects the runtime tree, and only on a full success promotes that exact
    /// pending generation to active. A refused, partial, or unsatisfied apply leaves the generation
    /// pending, so a launch still refuses rather than trusting an unmaterialized runtime.</summary>
    private async Task<ProductCommandResult> InstallAsync(
        JavaInstallInput input,
        CancellationToken ct)
    {
        if (reconciliation is null)
            return ProductCommandResult.Failure(
                "Managed Java installation is not available in this build.");
        if (input.Major <= 0)
            return ProductCommandResult.Failure("A Java major version must be positive.");
        // Refuse a background submit before SetManagedAsync resolves and records a pending generation
        // that would otherwise linger unapplied when no daemon is running to materialize it.
        if (input.Background
            && await DaemonBackground.UnavailableAsync(daemon, ct).ConfigureAwait(false)
                is { } unavailable)
            return unavailable;

        var instanceId = await InstanceIdAsync(requested: null, ct);
        var selected = await java.SetManagedAsync(instanceId, ct);
        if (selected.RequiredMajor is { } required && required != input.Major)
        {
            return ProductCommandResult.Failure(
                $"Instance '{instanceId}' requires Java {required}, not {input.Major}.");
        }

        var pending = await java.PendingManagedAsync(instanceId, ct)
            ?? throw new InvalidOperationException(
                "No pending managed Java generation was prepared.");

        // The pending generation is durable, so a background submit hands the multi-minute JRE fetch
        // and the confirm to the daemon: it reconciles the runtime tree and promotes this exact
        // revision on success, exactly as the inline path below does in-process.
        if (input.Background)
        {
            var submit = new DaemonRequest(
                DaemonProtocol.Submit,
                Kind: "java",
                Target: instanceId,
                // The inline path reconciles with the caller's --allow-sources; carry the same across
                // the socket so the daemon's runtime fetch honours the same consent.
                AllowSources: input.AllowSources,
                Revision: pending.State.Revision,
                Generation: pending.Generation.Generation);
            return await DaemonBackground.SubmitAsync(daemon!, machineReadable, submit, ct)
                .ConfigureAwait(false);
        }

        var request = new ReconciliationApplyRequest(
            new ReconciliationTarget(instanceId, MinecraftPlugin.Kind),
            SourceConsent(input.AllowSources),
            []);
        // Fetching a JRE is a multi-minute download; route it through the operation workflow so its
        // speed and ETA draw live on stderr, exactly as instance install does. Fall back to the plain
        // workflow only in a build that wired no jobs service to carry the operation.
        ReconciliationApplyResult applied;
        if (operations is not null)
        {
            var outcome = await operations.InstallAsync(
                $"java:install:{instanceId}", request, ct);
            if (outcome.Value is not { } value)
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instanceId),
                    new ResultField("Status", outcome.Status.ToString()),
                ]);
            applied = value;
        }
        else
        {
            applied = await reconciliation.InstallAsync(request, ct);
        }
        if (!applied.Succeeded)
        {
            return new ProductCommandResult(false,
            [
                new ResultField("Instance", instanceId),
                new ResultField("Status", applied.Status.ToString()),
                new ResultField("Outcome", applied.Outcome.ToString()),
                new ResultField("Applied", applied.Applied.ToString()),
                new ResultField("Failed", applied.Failed.Count == 0
                    ? "none"
                    : string.Join("; ", applied.Failed.Select(failure =>
                        $"{failure.Step.Value}: {failure.Code}"))),
            ]);
        }

        var confirmed = await java.ConfirmManagedAsync(
            instanceId, pending.State.Revision, pending.Generation.Generation, ct);
        var installed = new[]
        {
            new ResultField("Instance", confirmed.InstanceId),
            new ResultField("Mode", confirmed.Mode.ToString()),
            new ResultField("Executable", confirmed.SelectedJavaPath),
            new ResultField("Required major", confirmed.RequiredMajor?.ToString() ?? "unknown"),
            new ResultField("Applied", applied.Applied.ToString()),
        };
        return new RichProductResult(
            true, installed, ProductPresentation.Panel("Java installed", installed));
    }

    /// <summary>Lists the Java runtime each instance resolves to — one row per instance, so a
    /// person can see at a glance what every game will run on without selecting one first. A single
    /// instance that cannot be inspected reports its error in its own row rather than failing the
    /// whole listing.</summary>
    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        var selected = await instances.SelectedAsync(ct);
        var all = await instances.ListAsync(ct);
        if (all.Count == 0)
            return ProductCommandResult.Success("Java", "no instances");

        var fields = new List<ResultField>(all.Count);
        var rows = new List<IReadOnlyList<PresentedValue>>(all.Count);
        foreach (var instance in all)
        {
            var isSelected = instance.Id == selected?.Id;
            var marker = isSelected ? " (selected)" : string.Empty;
            var name = ProductPresentation.Cell(
                instance.Id, isSelected ? Emphasis.Positive : Emphasis.Neutral);
            try
            {
                var inspection = await java.InspectAsync(instance.Id, ct);
                var major = inspection.RequiredMajor is { } required ? $" (Java {required})" : string.Empty;
                fields.Add(new ResultField(
                    instance.Id,
                    $"{inspection.Mode} \u2192 {inspection.SelectedJavaPath}{major}{marker}"));
                rows.Add([
                    name,
                    ProductPresentation.Cell(inspection.Mode.ToString()),
                    ProductPresentation.Cell(inspection.SelectedJavaPath, Emphasis.Muted),
                    ProductPresentation.Cell(
                        inspection.RequiredMajor is { } req ? $"Java {req}" : "any"),
                ]);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                fields.Add(new ResultField(instance.Id, $"unavailable: {ex.Message}{marker}"));
                rows.Add([
                    name,
                    ProductPresentation.Cell("unavailable", Emphasis.Negative),
                    ProductPresentation.Cell(ex.Message, Emphasis.Negative),
                    ProductPresentation.Cell(null),
                ]);
            }
        }

        var view = ProductPresentation.Table(
            "Java runtimes", ["Instance", "Mode", "Runtime", "Requires"], rows);
        return new RichProductResult(true, fields, view);
    }

    private static ProductCommandResult Inspected(MinecraftJavaInspection inspection)
    {
        var fields = new[]
        {
            new ResultField("Instance", inspection.InstanceId),
            new ResultField("Mode", inspection.Mode.ToString()),
            new ResultField("Executable", inspection.SelectedJavaPath),
            new ResultField("Required major", inspection.RequiredMajor?.ToString() ?? "unknown"),
        };
        return new RichProductResult(
            true, fields, ProductPresentation.Panel($"Java: {inspection.InstanceId}", fields));
    }

    private static ReconciliationSourceConsent SourceConsent(string? value)
    {
        var prefixes = (value ?? string.Empty).Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return prefixes.Any(prefix => string.Equals(
            prefix, "all", StringComparison.OrdinalIgnoreCase))
            ? ReconciliationSourceConsent.All
            : new ReconciliationSourceConsent(false, prefixes);
    }

    private async Task<string> InstanceIdAsync(string? requested, CancellationToken ct) =>
        requested ?? (await instances.SelectedAsync(ct))?.Id
        ?? throw new InvalidOperationException(
            "No Minecraft instance is selected. Use --instance INSTANCE or run instance use INSTANCE.");
}

internal sealed class InstanceOperationsAdapter(
    MinecraftInstanceRegistry instances,
    MinecraftAccountRepository accounts,
    ISecretVault accountSecrets,
    ReconciliationWorkflow? reconciliation = null,
    ReconciliationOperationWorkflow? reconciliationOperations = null,
    LaunchOperationWorkflow? launchOperations = null,
    InstanceIconStore? icons = null,
    DaemonGateway? daemon = null,
    IMinecraftAccountProviderAdapter? microsoftRefresh = null,
    IMinecraftAccountProviderAdapter? elyByRefresh = null,
    bool machineReadable = false,
    Func<MinecraftInstance, CancellationToken, Task>? deleteStorage = null)
    : IInstanceOperations
{
    // A launch's own credential can be rotated on its way out the door; refreshing this early
    // absorbs a token that expires during the handshake, not only one already dead.
    private static readonly TimeSpan ExpirySkew = TimeSpan.FromMinutes(2);
    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        try
        {
            return (operation, input) switch
            {
                ("instance.create", InstanceCreateInput value) =>
                    await CreateAsync(value, ct),
                ("instance.list", InstanceListInput) =>
                    await ListAsync(ct),
                ("instance.show", InstanceShowInput value) =>
                    await ShowAsync(value.Instance, ct),
                ("instance.use", InstanceUseInput value) =>
                    Result(await instances.SelectAsync(value.Instance, ct), selected: true),
                ("instance.rename", InstanceRenameInput value) =>
                    await RenameAsync(value, ct),
                ("instance.configure", InstanceConfigureInput value) =>
                    await ConfigureAsync(value, ct),
                ("instance.delete", InstanceDeleteInput value) =>
                    await DeleteAsync(value, ct),
                ("instance.plan", InstancePlanInput value) when reconciliation is not null =>
                    await PlanAsync(value, ct),
                ("instance.install", InstanceInstallInput { Background: true } value) =>
                    await BackgroundAsync(value.Instance, value.AllowSources, repair: false, ct),
                ("instance.repair", InstanceRepairInput { Background: true } value) =>
                    await BackgroundAsync(value.Instance, value.AllowSources, repair: true, ct),
                ("instance.install", InstanceInstallInput value)
                    when reconciliationOperations is not null =>
                    await ApplyAsync(value.Instance, value.AllowSources, repair: false, ct),
                ("instance.repair", InstanceRepairInput value)
                    when reconciliationOperations is not null =>
                    await ApplyAsync(value.Instance, value.AllowSources, repair: true, ct),
                ("instance.launch", InstanceLaunchInput value) when launchOperations is not null =>
                    await LaunchAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Instance operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(ex.Message);
        }
    }

    // Offline launches carry the bare username; each online provider encodes a launch identity the
    // Minecraft launcher decodes back into its access-token context.
    private static string OnlineLaunchIdentity(MinecraftAccount account) => account.Provider switch
    {
        _ when account.IsOffline => account.Username,
        MinecraftAccountProviders.ElyBy =>
            MinecraftLaunch.ElyByIdentity(account.Username, account.ProfileId),
        _ => MinecraftLaunch.MicrosoftIdentity(account.Username, account.ProfileId),
    };

    private async Task<ProductCommandResult> LaunchAsync(
        InstanceLaunchInput input,
        CancellationToken ct)
    {
        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var account = await LaunchAccountAsync(input.Account, instance.SelectedAccountId, ct);
        // An online launch mints a scoped, short-lived credential from the account's stored bundle.
        // Rotate an expired-or-expiring bundle transparently first — the same refresh `account
        // refresh` performs — so a returning player launches without a manual step. Only an
        // unrefreshable or still-dead credential is refused, exactly as before.
        ProductCommandResult? credentialFailure = null;
        if (!account.IsOffline && input.AllowLaunch)
            (account, credentialFailure) = await EnsureLaunchCredentialAsync(account, ct);
        if (credentialFailure is not null)
            return credentialFailure;
        var request = new ApplicationLaunchRequest(
            new LaunchTarget(instance.Id, MinecraftPlugin.Kind),
            OnlineLaunchIdentity(account),
            Executable: instance.Java.Mode == MinecraftJavaMode.Explicit
                ? instance.Java.Target
                : null,
            AllowLaunch: input.AllowLaunch);
        var operationId = StableOperationId("launch", instance.Id);
        OperationResult<ApplicationLaunchResult> operationResult;
        if (account.IsOffline || !input.AllowLaunch)
        {
            operationResult = await launchOperations!.LaunchAsync(operationId, request, ct);
        }
        else
        {
            // EnsureLaunchCredentialAsync guarantees a present, non-expired handle on this path.
            var credential = new SecretRef(account.CredentialHandle!);
            var projection = MinecraftAccessTokenProjection.Create(accountSecrets, credential);
            operationResult = await launchOperations!.LaunchAsync(
                operationId,
                request,
                new LaunchSecretMaterial(
                    AccountProductPlugin.Id,
                    projection,
                    credential,
                    MinecraftLaunch.AccessToken,
                    account.ExpiryUtc),
                ct);
        }
        // A failed or recovery-required launch still carries its domain result; render it so the
        // operator sees the refusal, exit code or recovery decision rather than a bare status.
        if (operationResult.Value is not { } result)
            return OperationFailure(operationResult);

        var fields = new List<ResultField>
        {
            new("Operation", operationResult.OperationId),
            new("Status", operationResult.Status.ToString()),
            new("Instance", result.Subject.Id),
            new("Account", account.Id),
            new("Approval", result.Approved ? "approved" : "not approved"),
            new("Process", result.Started
                ? result.Successful ? "completed successfully" : "failed"
                : "not started"),
            new("Consent", result.Consent),
        };
        if (result.Refusal is not null)
            fields.Add(new ResultField("Refused", result.Refusal));
        else if (!result.Approved)
            fields.Add(new ResultField(
                "Next", "re-run with --allow-launch to consent to the irreversible process"));
        if (result.ExitCode is not null)
            fields.Add(new ResultField("Exit code", result.ExitCode.Value.ToString()));
        if (result.Error is not null)
            fields.Add(new ResultField("Error", result.Error));
        if (result.Diagnostics is not null)
            fields.Add(new ResultField("Process output", result.Diagnostics));
        if (result.Caveat is not null)
            fields.Add(new ResultField("Caveat", result.Caveat));
        if (result.Recovered.Count > 0)
            fields.Add(new ResultField("Recovered", string.Join("; ", result.Recovered)));
        // Exit success needs both the domain outcome and the operation status: a declined dry run
        // succeeds domain-side with a successful operation, while a refused launch fails either way.
        return new ProductCommandResult(result.Succeeded && operationResult.IsSuccess, fields);
    }

    // Rotates an online account's stored credential when it is spent or about to be, so a launch
    // uses a live token rather than being refused. On success the refreshed account is returned;
    // any inability to refresh (no provider adapter, an offline account, a locked or unavailable
    // vault, a provider error) falls through to the plain refusal below — the pre-refresh behaviour.
    private async Task<(MinecraftAccount Account, ProductCommandResult? Failure)>
        EnsureLaunchCredentialAsync(MinecraftAccount account, CancellationToken ct)
    {
        var expiring = account.ExpiryUtc is { } expiry
            && expiry <= DateTimeOffset.UtcNow.Add(ExpirySkew);
        var adapter = account.Provider switch
        {
            MinecraftAccountProviders.Microsoft => microsoftRefresh,
            MinecraftAccountProviders.ElyBy => elyByRefresh,
            _ => null,
        };
        if (expiring
            && adapter is not null
            && !string.IsNullOrWhiteSpace(account.CredentialHandle))
        {
            try
            {
                var service = new MinecraftAccountService(accounts, accountSecrets);
                var refreshed = await service.RefreshAsync(account.Id, adapter, ct);
                account = refreshed.Account;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // Leave the stale account in place; the checks below refuse it clearly.
            }
        }

        if (account.ExpiryUtc is { } stillExpired && stillExpired <= DateTimeOffset.UtcNow)
            return (account, ProductCommandResult.Failure(
                "The selected online account credential has expired. Sign in again before launching."));
        if (string.IsNullOrWhiteSpace(account.CredentialHandle))
            return (account, ProductCommandResult.Failure(
                "The selected online account has no launch credential. Sign in again before launching."));
        return (account, null);
    }

    private async Task<MinecraftAccount> LaunchAccountAsync(
        string? explicitAccount,
        string? instanceAccount,
        CancellationToken ct)
    {
        if (explicitAccount is not null)
            return await RequiredAccountAsync(explicitAccount, "explicit launch", ct);
        if (instanceAccount is not null)
            return await RequiredAccountAsync(instanceAccount, "instance-selected", ct);
        return await accounts.GetSelectedAsync(ct)
            ?? throw new InvalidOperationException(
                "No Minecraft account is selected. Use --account ACCOUNT, set an instance account, "
                + "or run account use ACCOUNT.");
    }

    private async Task<MinecraftAccount?> OptionalAccountAsync(
        string? accountId,
        CancellationToken ct) => accountId is null
            ? null
            : await RequiredAccountAsync(accountId, "instance", ct);

    private async Task<MinecraftAccount> RequiredAccountAsync(
        string accountId,
        string selection,
        CancellationToken ct) =>
        await accounts.ResolveAsync(accountId, ct)
        ?? throw new InvalidOperationException(
            $"The {selection} Minecraft account '{accountId}' does not exist.");

    private async Task<ProductCommandResult> CreateAsync(
        InstanceCreateInput input,
        CancellationToken ct)
    {
        if (!TryLoader(input, out var loader, out var failure))
            return ProductCommandResult.Failure(failure!);

        var selectedAccount = await OptionalAccountAsync(input.Account, ct);
        var instance = await instances.CreateAsync(new CreateMinecraftInstance(
            MinecraftInstanceRules.Canonicalize(input.Name, nameof(input.Name)),
            input.Name, input.Version, loader, selectedAccount?.Id), ct);

        // The first instance a person creates becomes the selected one, so the commands that follow
        // -- java select, install, launch -- act on it without a separate `instance use`. A later
        // create leaves an existing selection alone, so it never silently moves what a person is
        // working on.
        var alreadySelected = await instances.SelectedAsync(ct);
        if (alreadySelected is null)
        {
            await instances.SelectAsync(instance.Id, ct);
            return Result(instance, selected: true);
        }

        return Result(instance, instance.Id == alreadySelected.Id);
    }

    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        var selected = await instances.SelectedAsync(ct);
        var all = await instances.ListAsync(ct);
        if (all.Count == 0)
            return ProductCommandResult.Success("Instances", "none");

        var fields = all.Select(instance => new ResultField(
            instance.Id,
            $"{instance.DisplayName} — Minecraft {instance.GameVersion}"
            + (instance.Loader is null
                ? string.Empty
                : $" + {LoaderName(instance.Loader.Uid)} {instance.Loader.Version}")
            + (instance.Id == selected?.Id ? " (selected)" : string.Empty)))
            .ToArray();
        // A drawing surface scans instances as one compact table: a lit dot marks the selected
        // instance and lights its name to match, the loader cell is coloured by family, and the
        // canonical id trails muted -- the at-a-glance shape an instance list wants. The flat fields
        // stay the machine and plain truth; nothing is drawn under --json, where icons are unwired.
        if (icons is null)
            return new ProductCommandResult(true, fields);

        var rows = all
            .OrderByDescending(instance => instance.Id == selected?.Id)
            .ThenBy(instance => instance.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(instance => InstanceRow(instance, instance.Id == selected?.Id))
            .ToList();
        var view = ProductPresentation.Table(
            "Instances", [" ", "Name", "Minecraft", "Loader", "Id"], rows);
        return new RichProductResult(true, fields, view);
    }

    private async Task<ProductCommandResult> ShowAsync(string id, CancellationToken ct)
    {
        var instance = await instances.GetAsync(id, ct)
            ?? throw new MinecraftInstanceNotFoundException(id);
        var selected = instance.Id == (await instances.SelectedAsync(ct))?.Id;
        var flat = Result(instance, selected);
        if (icons is null)
            return flat;

        var view = new PresentationView([new CardsSection([CardOf(instance, selected)])]);
        return new RichProductResult(true, flat.Fields, view);
    }

    // A card frames the instance's icon beside its full detail -- the same field set the flat show
    // result carries, so a framed show reads as richly as the plain one rather than as a four-field
    // stub. The icon is the modpack's own when a pack was imported, else a brand-tinted procedural
    // block; a caption gives the icon its own sub-panel beside the detail, and the fallback seed
    // keeps a card illustrated even if the file is later removed under the surface.
    private PresentedCard CardOf(MinecraftInstance instance, bool selected)
    {
        var image = new ImageRef(ImageRole.Icon, icons!.Ensure(instance))
        {
            FallbackSeed = instance.Id,
            Caption = "Icon",
        };
        return new PresentedCard(
            instance.DisplayName, image, InstanceDetailFields(instance, selected))
        {
            TitleEmphasis = selected ? Emphasis.Positive : Emphasis.Neutral,
        };
    }

    // The instance's full detail as coloured fields, mirroring the flat show result: the loader by
    // family, the selected flag lit when set. The name lives in the card title, so it is not
    // repeated as a field.
    private static IReadOnlyList<PresentedField> InstanceDetailFields(
        MinecraftInstance instance, bool selected) =>
    [
        PresentedField.Of("Id", instance.Id, Emphasis.Muted),
        PresentedField.Of("Minecraft", instance.GameVersion),
        instance.Loader is null
            ? PresentedField.Of("Loader", "vanilla", Emphasis.Muted)
            : PresentedField.Of(
                "Loader",
                $"{LoaderName(instance.Loader.Uid)} {instance.Loader.Version}",
                LoaderEmphasis(instance.Loader.Uid)),
        PresentedField.Of("Java", JavaSummary(instance.Java)),
        PresentedField.Of("Memory",
            $"{instance.Launch.MinimumMemoryMiB}-{instance.Launch.MaximumMemoryMiB} MiB"),
        PresentedField.Of("Window", WindowSummary(instance.Launch)),
        PresentedField.Of("Server", ServerSummary(instance.Launch)),
        PresentedField.Of("JVM args", JvmArgsSummary(instance.Launch)),
        PresentedField.Of("Environment", EnvironmentSummary(instance.Launch)),
        PresentedField.Of("Pre-launch", instance.Launch.PreLaunchCommand ?? "none"),
        PresentedField.Of("Post-exit", instance.Launch.PostExitCommand ?? "none"),
        PresentedField.Of(
            "Selected", selected ? "yes" : "no", selected ? Emphasis.Positive : Emphasis.Muted),
    ];

    // One instance as a table row: a lit dot for the selected instance, its name lit to match, the
    // Minecraft version, a loader cell coloured by family, and the canonical id trailing muted. The
    // unselected marker is a blank cell, so only the current instance carries the dot.
    private static IReadOnlyList<PresentedValue> InstanceRow(
        MinecraftInstance instance, bool selected) =>
    [
        ProductPresentation.Cell(selected ? "\u25cf" : " ", Emphasis.Positive),
        ProductPresentation.Cell(
            instance.DisplayName, selected ? Emphasis.Positive : Emphasis.Neutral),
        ProductPresentation.Cell(instance.GameVersion),
        instance.Loader is null
            ? ProductPresentation.Cell("vanilla", Emphasis.Muted)
            : ProductPresentation.Cell(
                $"{LoaderName(instance.Loader.Uid)} {instance.Loader.Version}",
                LoaderEmphasis(instance.Loader.Uid)),
        ProductPresentation.Cell(instance.Id, Emphasis.Muted),
    ];

    // Colour a loader by family so a list of mixed instances tells them apart at a glance: Fabric
    // reads informational aqua, Quilt positive green, Forge accented gold, NeoForge a warning amber,
    // LiteLoader aqua; any other pinned loader stays accented rather than mislabelled.
    private static Emphasis LoaderEmphasis(string uid) => uid switch
    {
        WellKnownUids.Fabric => Emphasis.Info,
        WellKnownUids.Quilt => Emphasis.Positive,
        WellKnownUids.Forge => Emphasis.Accent,
        WellKnownUids.NeoForge => Emphasis.Warning,
        WellKnownUids.LiteLoader => Emphasis.Info,
        _ => Emphasis.Accent,
    };

    private async Task<ProductCommandResult> DeleteAsync(
        InstanceDeleteInput input,
        CancellationToken ct)
    {
        // Resolve first so a mistyped name reports the missing instance rather than nagging for
        // --yes on a deletion that could never land; the confirmation gate then guards a real one.
        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        if (!input.Confirmed)
            return ProductCommandResult.Failure("Instance deletion requires --yes.");
        await instances.DeleteAsync(instance.Id, ct);
        icons?.Remove(instance.Id);
        if (deleteStorage is not null)
        {
            try
            {
                await deleteStorage(instance, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return new ProductCommandResult(false,
                [
                    new ResultField("Instance", instance.Id),
                    new ResultField("Status", "removed from the launcher"),
                    new ResultField("Error", $"Storage cleanup failed: {exception.Message}"),
                ]);
            }
        }
        return ProductCommandResult.Success("Deleted", instance.Id);
    }

    private async Task<ProductCommandResult> RenameAsync(
        InstanceRenameInput input,
        CancellationToken ct)
    {
        var renamed = await instances.RenameAsync(input.Instance, input.Name, ct);
        var selected = renamed.Id == (await instances.SelectedAsync(ct))?.Id;
        return Result(renamed, selected);
    }

    private async Task<ProductCommandResult> ConfigureAsync(
        InstanceConfigureInput input,
        CancellationToken ct)
    {
        if (input.Fullscreen && input.Windowed)
            return ProductCommandResult.Failure(
                "Choose either --fullscreen or --windowed, not both.");
        if (input.Port is < 0 or > ushort.MaxValue)
            return ProductCommandResult.Failure(
                $"--port must be between 0 and {ushort.MaxValue}.");

        var instance = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var current = instance.Launch;
        var (serverAddress, serverPort) = ResolveServer(input, current);

        var extraJvmArguments = input.JvmArgs is null
            ? current.ExtraJvmArguments
            : input.JvmArgs.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        IReadOnlyDictionary<string, string> environment;
        if (input.Env is null)
            environment = current.EnvironmentVariables;
        else if (!TryParseEnvironment(input.Env, out environment, out var envError))
            return ProductCommandResult.Failure(envError);

        // A read-modify-write: each omitted knob keeps the current value, so configuring one setting
        // never resets another. The registry validates the whole settled record before it writes.
        var settings = current with
        {
            MinimumMemoryMiB = input.MinMemoryMiB ?? current.MinimumMemoryMiB,
            MaximumMemoryMiB = input.MaxMemoryMiB ?? current.MaximumMemoryMiB,
            Width = input.Width ?? current.Width,
            Height = input.Height ?? current.Height,
            ServerAddress = serverAddress,
            ServerPort = serverPort,
            // Neither flag leaves the current mode; the two are mutually exclusive above.
            Fullscreen = input.Fullscreen || (!input.Windowed && current.Fullscreen),
            ExtraJvmArguments = extraJvmArguments,
            EnvironmentVariables = environment,
            PreLaunchCommand = MapHook(input.PreLaunch, current.PreLaunchCommand),
            PostExitCommand = MapHook(input.PostExit, current.PostExitCommand),
        };

        var updated = await instances.SetLaunchAsync(instance.Id, settings, ct);
        return Result(updated, updated.Id == (await instances.SelectedAsync(ct))?.Id);
    }

    /// <summary>The stored hook after applying a configure flag: an omitted flag (null) keeps the
    /// current command, an empty or whitespace value clears it (mirroring <c>--server</c>), and any
    /// other value is stored trimmed.</summary>
    private static string? MapHook(string? input, string? current) =>
        input is null ? current
        : string.IsNullOrWhiteSpace(input) ? null
        : input.Trim();

    /// <summary>Parses the comma-separated <c>NAME=VALUE</c> list from <c>--env</c> into a variable
    /// map, or reports the first malformed pair. An empty spec is a valid empty map (a clear). The
    /// registry still validates the settled names and values before writing; this only turns the
    /// wire string into pairs and rejects a pair with no <c>=</c> or an empty name, since the CLI has
    /// no repeatable option to express them individually.</summary>
    private static bool TryParseEnvironment(
        string spec, out IReadOnlyDictionary<string, string> environment, out string error)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in spec.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0)
            {
                environment = map;
                error = $"Environment entry '{pair}' must be NAME=VALUE with a non-empty name.";
                return false;
            }
            map[pair[..separator]] = pair[(separator + 1)..];
        }
        environment = map;
        error = string.Empty;
        return true;
    }

    /// <summary>The auto-join address and port after applying the configure input. A null
    /// <c>--server</c> was not mentioned, so the current address stays and only an explicit
    /// <c>--port</c> moves; an empty <c>--server</c> clears the auto-join entirely, port included; a
    /// new address takes the given port or none.</summary>
    private static (string? Address, ushort? Port) ResolveServer(
        InstanceConfigureInput input, MinecraftLaunchSettings current)
    {
        if (input.Server is null)
            return (current.ServerAddress, input.Port is { } kept ? (ushort)kept : current.ServerPort);
        if (input.Server.Length == 0)
            return (null, null);
        return (input.Server, input.Port is { } port ? (ushort)port : null);
    }

    private async Task<ProductCommandResult> PlanAsync(
        InstancePlanInput input,
        CancellationToken ct)
    {
        // Resolve first: reconciliation would otherwise materialize a target from the bare id and
        // report a cryptic missing-component error, so a mistyped instance must fail as one here.
        var subject = await instances.GetAsync(input.Instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(input.Instance);
        var plan = await reconciliation!.PlanAsync(
            new ReconciliationTarget(subject.Id, MinecraftPlugin.Kind), ct);
        var fields = new List<ResultField>
        {
            new("Instance", plan.Subject.Id),
            new("Stages", plan.Stages.Count.ToString()),
            new("Payload", $"{plan.Stages.Sum(stage => stage.PayloadBytes)} bytes"),
        };
        foreach (var source in plan.Sources)
            fields.Add(new ResultField($"Reach ({source.Kind})", source.Prefix));
        foreach (var stage in plan.Stages)
            fields.Add(new ResultField(
                $"Stage {stage.Stage}",
                stage.RefusalCodes.Count == 0
                    ? stage.Consent
                    : $"REFUSED: {string.Join(", ", stage.RefusalCodes)}"));
        return new ProductCommandResult(true, fields);
    }

    private async Task<ProductCommandResult> ApplyAsync(
        string instance,
        string? allowedSources,
        bool repair,
        CancellationToken ct)
    {
        // Resolve first so install/repair on a mistyped name fails as a missing instance rather than
        // letting reconciliation materialize a phantom target keyed by the raw id.
        var subject = await instances.GetAsync(instance, ct)
            ?? throw new MinecraftInstanceNotFoundException(instance);
        instance = subject.Id;
        var request = new ReconciliationApplyRequest(
            new ReconciliationTarget(instance, MinecraftPlugin.Kind),
            SourceConsent(allowedSources),
            []);
        var operationId = StableOperationId(repair ? "repair" : "install", instance);
        var operationResult = repair
            ? await reconciliationOperations!.RepairAsync(operationId, request, ct)
            : await reconciliationOperations!.InstallAsync(operationId, request, ct);
        // A failed or recovery-required apply still carries its applied/skipped/failed detail; render
        // it so the operator sees exactly which steps did or did not land, not just a status.
        if (operationResult.Value is not { } result)
            return OperationFailure(operationResult);

        var fields = new List<ResultField>
        {
            new("Operation", operationResult.OperationId),
            new("Status", operationResult.Status.ToString()),
            new("Instance", result.Subject.Id),
            new("Outcome", result.Outcome.ToString()),
            new("Applied", result.Applied.ToString()),
            new("Skipped", result.Skipped.ToString()),
        };
        if (result.UnconsentedSources.Count > 0)
            fields.Add(new ResultField(
                "Not consented", string.Join(", ", result.UnconsentedSources)));
        if (result.DeclinedStages.Count > 0)
            fields.Add(new ResultField(
                "Not approved", string.Join(", ", result.DeclinedStages)));
        if (result.Failed.Count > 0)
            fields.Add(new ResultField(
                "Failed",
                string.Join("; ", result.Failed.Select(failure =>
                    $"{failure.Step.Value}: {failure.Code}"))));
        return new ProductCommandResult(result.Succeeded && operationResult.IsSuccess, fields);
    }

    private async Task<ProductCommandResult> BackgroundAsync(
        string instance,
        string? allowedSources,
        bool repair,
        CancellationToken ct)
    {
        if (await DaemonBackground.UnavailableAsync(daemon, ct).ConfigureAwait(false) is { } unavailable)
            return unavailable;

        // Resolve first so a mistyped name fails here rather than in the daemon, and so the printed
        // operation id names the resolved instance id.
        var subject = await instances.GetAsync(instance, ct).ConfigureAwait(false)
            ?? throw new MinecraftInstanceNotFoundException(instance);
        var request = new DaemonRequest(
            DaemonProtocol.Submit,
            Kind: repair ? "repair" : "install",
            Target: subject.Id,
            AllowSources: allowedSources);
        return await DaemonBackground.SubmitAsync(daemon!, machineReadable, request, ct)
            .ConfigureAwait(false);
    }

    private static string StableOperationId(string operation, string instance) =>
        $"instance:{operation}:{instance}";

    private static ProductCommandResult OperationFailure<T>(OperationResult<T> result)
    {
        var fields = new List<ResultField>
        {
            new("Operation", result.OperationId),
            new("Status", result.Status.ToString()),
        };
        fields.AddRange(result.Diagnostics.Select(diagnostic =>
            new ResultField("Error", diagnostic.Item is null
                ? diagnostic.Message
                : $"{diagnostic.Message} ({diagnostic.Item})")));
        if (result.Diagnostics.Count == 0)
            fields.Add(new ResultField("Error", "The operation did not complete successfully."));
        return new ProductCommandResult(false, fields);
    }

    private static ReconciliationSourceConsent SourceConsent(string? value)
    {
        var prefixes = (value ?? string.Empty).Split(
            ',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return prefixes.Any(prefix => string.Equals(
            prefix, "all", StringComparison.OrdinalIgnoreCase))
            ? ReconciliationSourceConsent.All
            : new ReconciliationSourceConsent(false, prefixes);
    }

    private static ProductCommandResult Result(
        MinecraftInstance instance,
        bool selected = false)
    {
        // The flat fields stay the machine-readable and plain truth (--json sees only them); a
        // drawing surface frames the same instance as a titled, colour-coded detail panel, so a
        // create, select, rename or configure confirmation reads as richly as instance show rather
        // than a bare key/value dump.
        var fields = new ResultField[]
        {
            new("Instance", instance.Id),
            new("Name", instance.DisplayName),
            new("Minecraft", instance.GameVersion),
            new("Loader", instance.Loader is null
                ? "vanilla"
                : $"{LoaderName(instance.Loader.Uid)} {instance.Loader.Version}"),
            new("Java", JavaSummary(instance.Java)),
            new("Memory",
                $"{instance.Launch.MinimumMemoryMiB}-{instance.Launch.MaximumMemoryMiB} MiB"),
            new("Window", WindowSummary(instance.Launch)),
            new("Server", ServerSummary(instance.Launch)),
            new("JVM args", JvmArgsSummary(instance.Launch)),
            new("Environment", EnvironmentSummary(instance.Launch)),
            new("Pre-launch", instance.Launch.PreLaunchCommand ?? "none"),
            new("Post-exit", instance.Launch.PostExitCommand ?? "none"),
            new("Selected", selected ? "yes" : "no"),
        };
        var view = PresentationView.Detail(
            instance.DisplayName, InstanceDetailFields(instance, selected));
        return new RichProductResult(true, fields, view);
    }

    private static string JavaSummary(MinecraftJavaPolicy java) => java.Mode switch
    {
        MinecraftJavaMode.Explicit => $"explicit ({java.Target})",
        MinecraftJavaMode.Managed => java.RequiredMajor is { } major
            ? $"managed (Java {major})"
            : "managed",
        MinecraftJavaMode.Discovered => "discovered",
        _ => "automatic",
    };

    private static string WindowSummary(MinecraftLaunchSettings launch) =>
        launch.Fullscreen
            ? $"{launch.Width}x{launch.Height} (fullscreen)"
            : $"{launch.Width}x{launch.Height}";

    private static string ServerSummary(MinecraftLaunchSettings launch) =>
        launch.ServerAddress is null
            ? "none"
            : launch.ServerPort is { } port
                ? $"{launch.ServerAddress}:{port}"
                : launch.ServerAddress;

    private static string JvmArgsSummary(MinecraftLaunchSettings launch) =>
        launch.ExtraJvmArguments.Count == 0
            ? "none"
            : string.Join(' ', launch.ExtraJvmArguments);

    private static string EnvironmentSummary(MinecraftLaunchSettings launch) =>
        launch.EnvironmentVariables.Count == 0
            ? "none"
            : string.Join(", ", launch.EnvironmentVariables.Select(pair => $"{pair.Key}={pair.Value}"));

    /// <summary>The human loader name for a pinned loader uid. Falls back to the raw uid for a
    /// loader this surface does not name, so an unexpected pin is shown honestly rather than
    /// mislabelled.</summary>
    private static string LoaderName(string uid) => uid switch
    {
        WellKnownUids.Fabric => "Fabric",
        WellKnownUids.Quilt => "Quilt",
        WellKnownUids.Forge => "Forge",
        WellKnownUids.NeoForge => "NeoForge",
        WellKnownUids.LiteLoader => "LiteLoader",
        _ => uid,
    };

    private static bool TryLoader(
        InstanceCreateInput input,
        out MinecraftLoader? loader,
        out string? failure)
    {
        loader = null;
        failure = null;
        if (input.Loader is not { } kind)
        {
            if (input.LoaderVersion is null)
                return true;
            failure = "--loader-version requires a --loader "
                + "(fabric, quilt, forge, neoforge or liteloader).";
            return false;
        }
        if (string.IsNullOrWhiteSpace(input.LoaderVersion))
        {
            failure = $"{kind.ToString().ToLowerInvariant()} requires --loader-version.";
            return false;
        }
        loader = kind switch
        {
            LoaderKind.Quilt => MinecraftLoader.Quilt(input.LoaderVersion),
            LoaderKind.Forge => MinecraftLoader.Forge(input.LoaderVersion),
            LoaderKind.NeoForge => MinecraftLoader.NeoForge(input.LoaderVersion),
            LoaderKind.LiteLoader => MinecraftLoader.LiteLoader(input.LoaderVersion),
            _ => MinecraftLoader.Fabric(input.LoaderVersion),
        };
        return true;
    }

}

internal sealed class AccountOperationsAdapter(
    MinecraftAccountRepository accounts,
    ISecretVault vault,
    MicrosoftAccountLoginProvider? microsoft = null,
    IMinecraftAccountProviderAdapter? microsoftRefresh = null,
    ElyByAccountLoginProvider? elyby = null,
    IMinecraftAccountProviderAdapter? elyByRefresh = null,
    MinecraftSkinCache? skins = null) : IAccountOperations
{
    private readonly OfflineAccountOperations _operations = new(accounts);
    private readonly MinecraftAccountService _accounts = new(accounts, vault);

    public async Task<ProductCommandResult> ExecuteAsync(
        string operation,
        object input,
        IExecutionContext context,
        CancellationToken ct)
    {
        // A skin-capable surface draws the accounts as a scannable table with a head-preview column
        // and shows the one account as a card with its skin; both keep their flat fields as the
        // machine-readable and plain truth.
        switch (operation, input)
        {
            case ("account.list", AccountListInput):
                return await ListAsync(ct);
            case ("account.show", AccountShowInput show):
                try
                {
                    return await ShowAsync(show.Account, ct);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    return ProductCommandResult.Failure(exception.Message);
                }
        }

        var result = (operation, input) switch
        {
            ("account.login", AccountLoginInput value) =>
                await LoginAsync(value, context, ct),
            ("account.use", AccountUseInput value) =>
                await _operations.UseAsync(value.Account, ct),
            ("account.refresh", AccountRefreshInput value) =>
                await RefreshAsync(value.Account, ct),
            ("account.logout", AccountLogoutInput value) =>
                await LogoutAsync(value.Account, ct),
            _ => AccountOperationResult.Failure(
                $"Account operation '{operation}' is unavailable."),
        };

        return new ProductCommandResult(result.Succeeded, result.Fields);
    }

    private async Task<ProductCommandResult> ListAsync(CancellationToken ct)
    {
        var flat = await _operations.ListAsync(ct);
        var all = await accounts.ListAsync(ct);
        if (skins is null || !flat.Succeeded || all.Count == 0)
            return new ProductCommandResult(flat.Succeeded, flat.Fields);

        var selectedId = (await accounts.GetSelectedAsync(ct))?.Id;
        // Who and what, one compact row each: a lit dot marks the active account, the provider cell
        // is coloured by provider, and the UUID trails muted as the exact handle. The face lives in
        // account show, so a long list stays scannable rather than a column of tall heads. The flat
        // fields stay the machine and plain truth.
        var rows = all
            .OrderByDescending(account => account.Id == selectedId)
            .ThenBy(account => account.Username, StringComparer.OrdinalIgnoreCase)
            .Select(account => Row(account, account.Id == selectedId))
            .ToList();
        var view = ProductPresentation.Table(
            "Accounts", [" ", "Username", "Provider", "UUID"], rows);
        return new RichProductResult(true, flat.Fields, view);
    }

    private static IReadOnlyList<PresentedValue> Row(MinecraftAccount account, bool selected) =>
    [
        ProductPresentation.Cell(selected ? "\u25cf" : " ", Emphasis.Positive),
        ProductPresentation.Cell(
            account.Username, selected ? Emphasis.Positive : Emphasis.Neutral),
        ProductPresentation.Cell(account.Provider, ProviderEmphasis(account.Provider)),
        ProductPresentation.Cell(account.ProfileId, Emphasis.Muted),
    ];

    // Colour by provider so a table of mixed accounts reads at a glance: an offline identity is
    // muted, a Microsoft account reads as an informational online one, an Ely.by account is
    // accented as the alternative online provider, and any other provider stays accented.
    private static Emphasis ProviderEmphasis(string provider) => provider switch
    {
        MinecraftAccountProviders.Offline => Emphasis.Muted,
        MinecraftAccountProviders.Microsoft => Emphasis.Info,
        MinecraftAccountProviders.ElyBy => Emphasis.Accent,
        _ => Emphasis.Accent,
    };

    private async Task<ProductCommandResult> ShowAsync(string id, CancellationToken ct)
    {
        var flat = await _operations.ShowAsync(id, ct);
        var account = await accounts.ResolveAsync(id, ct);
        if (skins is null || !flat.Succeeded || account is null)
            return new ProductCommandResult(flat.Succeeded, flat.Fields);

        var selected = (await accounts.GetSelectedAsync(ct))?.Id == account.Id;
        var card = await CardAsync(account, selected, ct);
        var view = new PresentationView([new CardsSection([card])]);
        return new RichProductResult(true, flat.Fields, view);
    }

    private async Task<PresentedCard> CardAsync(
        MinecraftAccount account, bool selected, CancellationToken ct)
    {
        var texture = await skins!.HeadTextureAsync(account, ct) ?? string.Empty;
        // The skin sits in its own captioned panel beside the account's detail, so the one account
        // reads as a picture next to who they are, the same two-panel shape a person expects.
        var image = new ImageRef(ImageRole.Avatar, texture)
        {
            FallbackSeed = account.Id,
            Caption = "Skin",
        };
        var fields = new List<PresentedField>
        {
            PresentedField.Of("Username", account.Username),
            PresentedField.Of("Provider", account.Provider, ProviderEmphasis(account.Provider)),
            PresentedField.Of("UUID", account.ProfileId, Emphasis.Muted),
            PresentedField.Of("Id", account.Id, Emphasis.Muted),
        };
        if (selected)
            fields.Add(PresentedField.Of("Selected", "yes", Emphasis.Positive));
        return new PresentedCard($"Account: {account.Username}", image, fields)
        {
            TitleEmphasis = selected ? Emphasis.Positive : Emphasis.Accent,
        };
    }

    private async Task<AccountOperationResult> LoginAsync(
        AccountLoginInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        // Device-code providers share one flow; offline and any unknown provider fall to the flat
        // path, which records an offline name or refuses the provider by name.
        if (string.Equals(input.Provider, MinecraftAccountProviders.Microsoft,
                StringComparison.OrdinalIgnoreCase))
        {
            DeviceCodeAuthenticator? authenticate = microsoft is null ? null : microsoft.AuthenticateAsync;
            return await DeviceCodeLoginAsync(
                MinecraftAccountProviders.Microsoft, "microsoft", "Microsoft", "Microsoft sign-in",
                authenticate, input, context, ct);
        }
        if (string.Equals(input.Provider, MinecraftAccountProviders.ElyBy,
                StringComparison.OrdinalIgnoreCase))
        {
            DeviceCodeAuthenticator? authenticate = elyby is null ? null : elyby.AuthenticateAsync;
            return await DeviceCodeLoginAsync(
                MinecraftAccountProviders.ElyBy, "elyby", "Ely.by", "Ely.by sign-in",
                authenticate, input, context, ct);
        }
        return await _operations.LoginAsync(input.Provider, input.Name, ct);
    }

    // A device-code provider drives its own polling and calls back with the safe user challenge.
    private delegate Task<ProviderRefreshResult> DeviceCodeAuthenticator(
        Func<string, string, CancellationToken, Task> presentChallenge, CancellationToken ct);

    private async Task<AccountOperationResult> DeviceCodeLoginAsync(
        string provider,
        string errorProvider,
        string displayName,
        string promptTitle,
        DeviceCodeAuthenticator? authenticate,
        AccountLoginInput input,
        IExecutionContext context,
        CancellationToken ct)
    {
        if (input.Name is not null)
            return AccountOperationResult.Failure("--name is only valid for offline accounts.");
        if (authenticate is null)
            return AccountFailure(
                $"account.{errorProvider}.not-configured",
                $"{displayName} sign-in is not configured.");

        ProviderRefreshResult authentication;
        try
        {
            authentication = await authenticate(
                (code, uri, token) => context.Prompt.ShowAsync(
                    promptTitle,
                    [
                        $"Open: {uri}",
                        $"Enter code: {code}",
                        $"Waiting for {displayName} sign-in to complete...",
                    ],
                    token),
                ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ReLib.Auth.Abstractions.AuthenticationException)
        {
            return AccountFailure(
                $"account.{errorProvider}.authentication-failed",
                $"{displayName} sign-in did not complete. Start a new device-code login.");
        }
        catch (HttpRequestException)
        {
            return AccountFailure(
                $"account.{errorProvider}.unreachable",
                $"The {displayName} authentication service could not be reached.");
        }
        catch (Exception)
        {
            return AccountFailure(
                $"account.{errorProvider}.internal-failure",
                $"{displayName} sign-in could not be completed safely.");
        }

        MinecraftAccount account;
        try
        {
            account = await _accounts.AddAsync(provider, authentication, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Re.Platform.Local.Secrets.SecretVaultUnavailableException)
        {
            return AccountFailure(
                "account.credential-store-unavailable",
                "The operating-system credential store is unavailable.");
        }
        catch (Re.Platform.Local.Secrets.SecretVaultLockedException)
        {
            return AccountFailure(
                "account.credential-store-locked",
                "The operating-system credential store is locked.");
        }
        catch (Exception)
        {
            return AccountFailure(
                "account.credential-store-failed",
                $"The {displayName} account could not be stored safely.");
        }

        // The first account a fresh setup signs in becomes the selected one, mirroring the offline
        // path and how the first instance is auto-selected, so launch works without account use.
        var selected = await accounts.GetSelectedAsync(ct) is null;
        if (selected)
            await accounts.SelectAsync(account.Id, ct);

        return new AccountOperationResult(true,
        [
            new ResultField("Account", account.Id),
            new ResultField("Provider", account.Provider),
            new ResultField("Profile", account.ProfileId),
            new ResultField("Username", account.Username),
            new ResultField("Expiry", account.ExpiryUtc?.ToString("O") ?? "unknown"),
            new ResultField("Selected", selected ? "yes" : "no"),
        ]);
    }

    private async Task<AccountOperationResult> RefreshAsync(
        string accountId,
        CancellationToken ct)
    {
        var account = await accounts.ResolveAsync(accountId, ct);
        if (account is null)
            return AccountFailure("account.not-found", $"Minecraft account '{accountId}' does not exist.");

        // Each online provider brings its own refresh adapter and error namespace; offline and any
        // other provider have nothing to rotate.
        var (adapter, errorProvider, displayName) = account.Provider switch
        {
            MinecraftAccountProviders.Microsoft =>
                (microsoftRefresh, (string?)"microsoft", (string?)"Microsoft"),
            MinecraftAccountProviders.ElyBy =>
                (elyByRefresh, (string?)"elyby", (string?)"Ely.by"),
            _ => ((IMinecraftAccountProviderAdapter?)null, null, null),
        };
        if (account.IsOffline || errorProvider is null || displayName is null)
        {
            return AccountFailure(
                "account.refresh-unavailable",
                "This account cannot be refreshed.");
        }
        if (adapter is null)
        {
            return AccountFailure(
                $"account.{errorProvider}.not-configured",
                $"{displayName} account refresh is not configured.");
        }
        if (string.IsNullOrWhiteSpace(account.CredentialHandle))
        {
            return AccountFailure(
                "account.credential-missing",
                "The stored account credential is missing. Sign in again.");
        }

        AccountRefreshResult refreshed;
        try
        {
            refreshed = await _accounts.RefreshAsync(account.Id, adapter, ct);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Re.Platform.Local.Secrets.SecretVaultUnavailableException)
        {
            return AccountFailure(
                "account.credential-store-unavailable",
                "The operating-system credential store is unavailable.");
        }
        catch (Re.Platform.Local.Secrets.SecretVaultLockedException)
        {
            return AccountFailure(
                "account.credential-store-locked",
                "The operating-system credential store is locked.");
        }
        catch (Re.Platform.Local.Secrets.SecretNotFoundException)
        {
            return AccountFailure(
                "account.credential-missing",
                "The stored account credential is missing. Sign in again.");
        }
        catch (Exception ex) when (
            ex is MicrosoftAccountRefreshUnavailableException
                or ElyByAccountRefreshUnavailableException)
        {
            return AccountFailure(
                $"account.{errorProvider}.refresh-unavailable",
                $"This {displayName} session cannot be refreshed. Sign in again.");
        }
        catch (HttpRequestException)
        {
            return AccountFailure(
                $"account.{errorProvider}.unreachable",
                $"The {displayName} authentication service could not be reached.");
        }
        catch (Exception ex) when (
            ex is MicrosoftAccountRefreshException or ElyByAccountRefreshException)
        {
            return AccountFailure(
                $"account.{errorProvider}.refresh-failed",
                $"The {displayName} account could not be refreshed. Sign in again if the problem continues.");
        }
        catch (Exception)
        {
            return AccountFailure(
                $"account.{errorProvider}.internal-failure",
                $"The {displayName} account could not be refreshed safely.");
        }

        return new AccountOperationResult(true,
        [
            new ResultField("Account", refreshed.Account.Id),
            new ResultField("Provider", refreshed.Account.Provider),
            new ResultField("Profile", refreshed.Account.ProfileId),
            new ResultField("Username", refreshed.Account.Username),
            new ResultField("Expiry", refreshed.Account.ExpiryUtc?.ToString("O") ?? "unknown"),
            new ResultField(
                "Credential cleanup",
                refreshed.OldCredentialCleanupPending ? "pending" : "complete"),
        ]);
    }

    private async Task<AccountOperationResult> LogoutAsync(
        string accountId,
        CancellationToken ct)
    {
        var account = await accounts.ResolveAsync(accountId, ct);
        if (account?.IsOffline != false)
            return await _operations.LogoutAsync(accountId, ct);

        await _accounts.LogoutAsync(account.Id, ct);
        return new AccountOperationResult(
            true,
            [new ResultField("Logged out", account.Id)]);
    }

    private static AccountOperationResult AccountFailure(string code, string message) => new(false,
    [
        new ResultField("Error code", code),
        new ResultField("Error", message),
    ]);
}
