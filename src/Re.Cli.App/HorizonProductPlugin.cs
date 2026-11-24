using Re.Abi;
using Re.Application.Launching;
using Re.Cli.Commands.Product;
using Re.Contracts.Commands;
using Re.Eco.Horizon;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>The separate Horizon product surface. It owns local installation, preparation,
/// instances and the selected session, and routes Play through the same consented launch workflow
/// as any other ecosystem.</summary>
internal sealed class HorizonProductPlugin(
    IHorizonLauncher launcher,
    LaunchWorkflow launch,
    IHorizonSessionSource? sessions = null,
    HorizonInstaller? installer = null,
    HorizonPreparation? preparation = null,
    HorizonState? state = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.horizon");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IHorizonOperations>(_ =>
            new HorizonOperationsAdapter(
                launcher, launch, sessions, installer, preparation, state));
        builder.Export<IHorizonInstanceListing>(_ => new HorizonInstanceListing(launcher));
        builder.AddHorizonCommands();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Turns local Horizon facts into the same product result shape every other command uses,
/// so JSON scripts and the terminal see one contract.</summary>
internal sealed class HorizonOperationsAdapter(
    IHorizonLauncher launcher,
    LaunchWorkflow launch,
    IHorizonSessionSource? sessions = null,
    HorizonInstaller? installer = null,
    HorizonPreparation? preparation = null,
    HorizonState? state = null) : IHorizonOperations
{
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
                ("horizon.status", HorizonStatusInput) => await StatusAsync(ct),
                ("horizon.instances", HorizonInstancesInput) => await InstancesAsync(ct),
                ("horizon.show", HorizonShowInput value) => await ShowAsync(value, ct),
                ("horizon.play", HorizonPlayInput value) => await PlayAsync(value, ct),
                ("horizon.install", HorizonInstallInput value) => await InstallAsync(value, ct),
                ("horizon.prepare", HorizonPrepareInput value) => await PrepareAsync(value, ct),
                ("horizon.create", HorizonCreateInput value) => await CreateAsync(value, ct),
                ("horizon.select", HorizonSelectInput value) => await SelectAsync(value, ct),
                ("horizon.remove", HorizonRemoveInput value) => await RemoveAsync(value, ct),
                ("horizon.versions", HorizonVersionsInput value) => await VersionsAsync(value, ct),
                ("horizon.accounts", HorizonAccountsInput) => await AccountsAsync(ct),
                ("horizon.mods", HorizonModsInput value) => await ModsAsync(value, ct),
                _ => ProductCommandResult.Failure(
                    $"Horizon operation '{operation}' is not available in this build."),
            };
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return ProductCommandResult.Failure(exception.Message);
        }
    }

    private async Task<ProductCommandResult> StatusAsync(CancellationToken ct)
    {
        var status = await launcher.StatusAsync(ct);
        var platformSession = sessions is not null && await sessions.CanProvideAsync(ct);
        var canPlay = status.Accounts.Owner || platformSession;
        var selected = status.SelectedInstance;
        var account = status.Accounts.Accounts.FirstOrDefault(item => item.Selected);
        var fields = new List<ResultField>
        {
            new("Installation", status.LauncherPath),
            new("Build source", status.LauncherVersion),
            new("Instances", status.Instances.Count.ToString()),
            new("Selected instance", selected is null
                ? "none"
                : $"{selected.Name} ({selected.Id})"),
            new("Selected version", status.Versions.Selected ?? "none"),
            new("Signed-in account", account is null ? "none" : account.Name),
            new("Play session", platformSession
                ? "selected rl Microsoft account"
                : status.Accounts.Owner ? "Horizon account" : "none"),
            new("Owns Minecraft", canPlay ? "yes" : "no"),
            new("Sign-in configured", status.Accounts.SignInConfigured ? "yes" : "no"),
        };
        if (!canPlay)
        {
            fields.Add(new ResultField(
                "Next",
                status.Versions.Selected is null
                    ? "Install and prepare a build: rl horizon install; rl horizon prepare"
                    : "Play offline: rl horizon play --offline --allow-launch; or select a "
                        + "Microsoft account: rl account login microsoft"));
        }
        return new RichProductResult(
            true, fields, ProductPresentation.Panel("Horizon", fields));
    }

    private async Task<ProductCommandResult> InstancesAsync(CancellationToken ct)
    {
        var instances = await launcher.InstancesAsync(ct);
        if (instances.Count == 0)
            return ProductCommandResult.Success("Instances", "none");

        var fields = instances
            .Select(instance => new ResultField(
                $"{instance.Name} ({instance.Id})",
                $"{instance.Kind}; {instance.HorizonVersion}; {Played(instance)}"))
            .ToArray();
        var view = ProductPresentation.Table(
            "Horizon instances",
            [" ", "Name", "Id", "Kind", "Version", "Played"],
            instances.Select(instance => new[]
            {
                ProductPresentation.Cell(
                    instance.Selected ? "\u25cf" : " ",
                    instance.Selected ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(
                    instance.Name,
                    instance.Selected ? Emphasis.Accent : Emphasis.Neutral),
                ProductPresentation.Cell(instance.Id, Emphasis.Muted),
                ProductPresentation.Cell(instance.Kind),
                ProductPresentation.Cell(instance.HorizonVersion),
                ProductPresentation.Cell(Played(instance), Emphasis.Muted),
            }));
        return new RichProductResult(true, fields, view);
    }

    private async Task<ProductCommandResult> ShowAsync(
        HorizonShowInput input,
        CancellationToken ct)
    {
        var instance = await HorizonResolver.ResolveAsync(launcher, input.Instance, ct);
        var fields = Fields(instance);
        return new RichProductResult(
            true, fields, ProductPresentation.Panel(instance.Name, fields));
    }

    private async Task<ProductCommandResult> PlayAsync(
        HorizonPlayInput input,
        CancellationToken ct)
    {
        var instance = await HorizonResolver.ResolveAsync(launcher, input.Instance, ct);
        var result = await launch.LaunchAsync(
            new ApplicationLaunchRequest(
                new LaunchTarget(instance.Id, HorizonPlugin.Kind),
                Identity: input.Offline ? input.Username ?? "Player" : null,
                AllowLaunch: input.AllowLaunch,
                Offline: input.Offline),
            ct);

        var fields = new List<ResultField>
        {
            new("Instance", $"{instance.Name} ({instance.Id})"),
            new("Launch", result.Approved ? "approved" : "preview"),
        };
        if (result.Started)
            fields.Add(new ResultField("Started", "yes"));
        if (result.ExitCode is { } exit)
            fields.Add(new ResultField("Exit code", exit.ToString()));
        if (result.Refusal is { } refusal)
            fields.Add(new ResultField("Refusal", refusal));
        if (result.Error is { } error)
            fields.Add(new ResultField("Error", error));
        if (result.Diagnostics is { } diagnostics)
            fields.Add(new ResultField("Diagnostics", diagnostics));
        fields.Add(new ResultField(
            "Caveat", result.Caveat ?? HorizonPlugin.LaunchCaveat));
        if (!result.Approved)
            fields.Add(new ResultField("Consent", result.Consent));
        if (result.Recovered.Count > 0)
            fields.Add(new ResultField("Recovered", string.Join("; ", result.Recovered)));

        if (result.Refusal is not null || (result.Approved && !result.Successful))
            return new ProductCommandResult(false, fields);
        return new RichProductResult(true, fields, ProductPresentation.Panel("Horizon Play", fields));
    }

    private async Task<ProductCommandResult> InstallAsync(
        HorizonInstallInput input,
        CancellationToken ct)
    {
        if (installer is null)
            return ProductCommandResult.Failure("This build has no Horizon installer.");
        var result = await installer.InstallAsync(input.Version, progress: null, ct);
        var fields = new List<ResultField>
        {
            new("Tag", result.Tag),
            new("Directory", result.Directory),
            new("Minecraft", result.Minecraft),
            new("Java", result.JavaMajor.ToString()),
            new("Prepared", "no; run: rl horizon prepare --build " + result.Tag),
        };
        return new RichProductResult(true, fields, ProductPresentation.Panel("Horizon installed", fields));
    }

    private async Task<ProductCommandResult> PrepareAsync(
        HorizonPrepareInput input,
        CancellationToken ct)
    {
        if (preparation is null)
            return ProductCommandResult.Failure("This build has no Horizon preparation pipeline.");
        var tag = input.Version;
        if (string.IsNullOrWhiteSpace(tag))
            tag = (await launcher.VersionsAsync(includeAvailable: false, ct)).Selected;
        if (string.IsNullOrWhiteSpace(tag))
            return ProductCommandResult.Failure(
                "No Horizon build is installed. Run: rl horizon install");
        var result = await preparation.PrepareAsync(tag, input.JavaHome, progress: null, ct);
        var fields = new List<ResultField>
        {
            new("Tag", result.Version),
            new("Minecraft", result.Minecraft),
            new("Resources", result.ResourcesDirectory),
            new("Next", "rl horizon play --allow-launch"),
        };
        return new RichProductResult(true, fields, ProductPresentation.Panel("Horizon prepared", fields));
    }

    private async Task<ProductCommandResult> CreateAsync(
        HorizonCreateInput input,
        CancellationToken ct)
    {
        if (state is null)
            return ProductCommandResult.Failure("This build has no local Horizon instance state.");
        var instance = await state.CreateAsync(input.Name, ct);
        var fields = new List<ResultField>
        {
            new("Name", instance.Name),
            new("Id", instance.Id),
            new("Home", instance.Home),
            new("Selected", "yes"),
        };
        return new RichProductResult(true, fields, ProductPresentation.Panel("Horizon instance created", fields));
    }

    private async Task<ProductCommandResult> SelectAsync(
        HorizonSelectInput input,
        CancellationToken ct)
    {
        if (state is null)
            return ProductCommandResult.Failure("This build has no local Horizon instance state.");
        var instance = await state.SelectAsync(input.Instance, ct);
        return ProductCommandResult.Success(
            "Selected", $"{instance.Name} ({instance.Id})");
    }

    private async Task<ProductCommandResult> RemoveAsync(
        HorizonRemoveInput input,
        CancellationToken ct)
    {
        if (state is null)
            return ProductCommandResult.Failure("This build has no local Horizon instance state.");
        var removed = await state.RemoveAsync(input.Instance, ct);
        return removed
            ? ProductCommandResult.Success("Removed", input.Instance)
            : ProductCommandResult.Failure($"No Horizon instance '{input.Instance}'.");
    }

    private async Task<ProductCommandResult> VersionsAsync(
        HorizonVersionsInput input,
        CancellationToken ct)
    {
        var versions = await launcher.VersionsAsync(input.Available, ct);
        if (versions.Entries.Count == 0)
            return ProductCommandResult.Success(
                "Versions",
                input.Available ? "Horizon published none" : "none installed");

        var fields = versions.Entries
            .Select(version => new ResultField(
                version.Tag,
                version.Installed
                    ? "installed"
                    : version.AvailableHere ? "available" : "no build for this platform"))
            .ToArray();
        var view = ProductPresentation.Table(
            input.Available ? "Horizon releases" : "Installed Horizon builds",
            [" ", "Tag", "Date", "State"],
            versions.Entries.Select(version => new[]
            {
                ProductPresentation.Cell(
                    string.Equals(version.Tag, versions.Selected, StringComparison.Ordinal)
                        ? "\u25cf"
                        : " ",
                    Emphasis.Accent),
                ProductPresentation.Cell(version.Tag),
                ProductPresentation.Cell(version.Date, Emphasis.Muted),
                ProductPresentation.Cell(
                    version.Installed
                        ? "installed"
                        : version.AvailableHere ? "available" : "no build",
                    version.Installed ? Emphasis.Positive : Emphasis.Neutral),
            }));
        return new RichProductResult(true, fields, view);
    }

    private async Task<ProductCommandResult> AccountsAsync(CancellationToken ct)
    {
        var platform = sessions is not null && await sessions.CanProvideAsync(ct);
        if (platform)
        {
            return ProductCommandResult.Success(
                "Account",
                "selected rl Microsoft account; ready for Play");
        }
        return ProductCommandResult.Success(
            "Account",
            "no Microsoft account is selected in rl; Play can use --offline or: "
            + "rl account login microsoft");
    }

    private async Task<ProductCommandResult> ModsAsync(
        HorizonModsInput input,
        CancellationToken ct)
    {
        var instance = await HorizonResolver.ResolveAsync(launcher, input.Instance, ct);
        var mods = await launcher.ModsAsync(instance.Id, ct);
        if (mods.Count == 0)
            return ProductCommandResult.Success("Mods", "none installed by Horizon's browser");

        var fields = mods
            .Select(mod => new ResultField($"{mod.Title} ({mod.Slug})", $"{mod.Version}, {mod.Source}"))
            .ToArray();
        var view = ProductPresentation.Table(
            $"Horizon mods — {instance.Name}",
            ["Title", "Version", "Source", "Slug", "File"],
            mods.Select(mod => new[]
            {
                ProductPresentation.Cell(mod.Title),
                ProductPresentation.Cell(mod.Version),
                ProductPresentation.Cell(mod.Source, Emphasis.Muted),
                ProductPresentation.Cell(mod.Slug, Emphasis.Muted),
                ProductPresentation.Cell(mod.File, Emphasis.Muted),
            }));
        return new RichProductResult(true, fields, view);
    }

    private static IReadOnlyList<ResultField> Fields(HorizonInstance instance)
    {
        var fields = new List<ResultField>
        {
            new("Name", instance.Name),
            new("Id", instance.Id),
            new("Kind", instance.Kind),
            new("Home", instance.Home),
            new("Version", instance.HorizonVersion),
            new("Group", instance.Group),
            new("Icon", instance.Icon),
            new("Selected", instance.Selected ? "yes" : "no"),
            new("Played", Played(instance)),
            new("Last played", instance.LastPlayedMilliseconds is { } milliseconds
                ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
                    .UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'")
                : null),
        };
        if (instance.Java is { } java)
        {
            fields.Add(new ResultField("Minecraft", java.Minecraft));
            fields.Add(new ResultField("Loader", java.Loader));
            fields.Add(new ResultField("Java home", java.Home));
            fields.Add(new ResultField("Memory MiB", java.MemoryMiB?.ToString()));
            fields.Add(new ResultField("JVM arguments", java.JvmArguments));
            fields.Add(new ResultField("Window", java.Window));
        }
        return fields;
    }

    private static string Played(HorizonInstance instance)
    {
        var played = TimeSpan.FromSeconds(instance.PlayedSeconds);
        return played.TotalHours >= 1
            ? $"{(int)played.TotalHours}h {played.Minutes}m"
            : $"{played.Minutes}m";
    }
}

/// <summary>Completion over Horizon's local instance list; a missing state file is an empty menu,
/// never a broken shell completion.</summary>
internal sealed class HorizonInstanceListing(IHorizonLauncher launcher) : IHorizonInstanceListing
{
    public async Task<IReadOnlyList<CompletionCandidate>> ListAsync(CancellationToken ct)
    {
        try
        {
            var instances = await launcher.InstancesAsync(ct);
            return instances.Select(instance => new CompletionCandidate(
                instance.Id,
                $"{instance.Name} — {instance.Kind}, {instance.HorizonVersion}"
                + (instance.Selected ? ", selected" : string.Empty))).ToArray();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return [];
        }
    }
}
