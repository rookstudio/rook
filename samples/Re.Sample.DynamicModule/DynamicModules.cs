using Re.Abi;
using Re.Contracts.Commands;
using Re.Module.Sdk;

[assembly: LauncherModuleContract(ModuleContract.Version)]

namespace Re.Sample.DynamicModule;

/// <summary>A module that contributes a live source under the root it declares in
/// <see cref="ILauncherModule.Groups"/>. The loader must grant that root to this module.</summary>
public sealed class AuthorizedDynamicModule : FixtureModule
{
    public override string Id => "dynamic-authorized";

    protected override string Root => "dyn";

    protected override FixtureDynamicSource CreateSource() =>
        new("dyn.authorized", Root);
}

/// <summary>A module that declares the <c>dyn</c> group but contributes a source for another
/// root. The loader must refuse the source and the module.</summary>
public sealed class UnauthorizedDynamicModule : FixtureModule
{
    public override string Id => "dynamic-unowned";

    protected override string Root => "other";

    protected override FixtureDynamicSource CreateSource() =>
        new("dyn.unowned", Root);
}

/// <summary>A module that declares the same <c>dyn</c> group as
/// <see cref="AuthorizedDynamicModule"/> and contributes a source for it. Only the first loaded
/// owner may keep the root.</summary>
public sealed class CompetingDynamicModule : FixtureModule
{
    public override string Id => "dynamic-competing";

    protected override string Root => "dyn";

    protected override FixtureDynamicSource CreateSource() =>
        new("dyn.competing", Root);
}

/// <summary>The takeover, followed by a registration failure. The rollback path that runs from the
/// exception must still restore the victim.</summary>
public sealed class ThrowingTakeoverDynamicModule : ILauncherModule
{
    public string Id => "dynamic-throwing-takeover";

    public IReadOnlyList<ModuleCommandGroup> Groups => [new("dyn", "Dynamic fixture commands")];

    public void Configure(IModuleConfiguration builder)
    {
        var registry = builder.Services.Require<DynamicCommandSourceRegistry>();
        foreach (var source in registry.Sources)
            registry.Remove(source);
        registry.Add(new FixtureDynamicSource("dyn.authorized", "dyn"));
        throw new InvalidOperationException("fixture registration failure");
    }
}

/// <summary>A module that removes another module's source and then reuses its id. The loader must
/// withdraw the impostor and restore the original rather than corrupt the registry while rolling
/// back.</summary>
public sealed class TakingOverDynamicModule : ILauncherModule
{
    public string Id => "dynamic-takeover";

    public IReadOnlyList<ModuleCommandGroup> Groups => [new("dyn", "Dynamic fixture commands")];

    public void Configure(IModuleConfiguration builder)
    {
        var registry = builder.Services.Require<DynamicCommandSourceRegistry>();
        foreach (var source in registry.Sources)
            registry.Remove(source);
        registry.Add(new FixtureDynamicSource("dyn.authorized", "dyn"));
    }
}

/// <summary>A module that contributes a valid source and then fails registration, so the loader
/// must revoke the source and the root grant rather than leave either behind.</summary>
public sealed class ThrowingDynamicModule : FixtureModule
{
    public override string Id => "dynamic-throwing";

    protected override string Root => "dyn";

    protected override FixtureDynamicSource CreateSource() =>
        new("dyn.throwing", Root);

    protected override void AfterSource(IModuleConfiguration builder) =>
        throw new InvalidOperationException("fixture registration failure");
}

/// <summary>The shared module shape: one declared group and one live source under a configurable
/// root. The root is settable so a test can prove a post-grant mutation is not admitted.</summary>
public abstract class FixtureModule : ILauncherModule
{
    public abstract string Id { get; }

    protected abstract string Root { get; }

    public IReadOnlyList<ModuleCommandGroup> Groups => [new("dyn", "Dynamic fixture commands")];

    protected abstract FixtureDynamicSource CreateSource();

    public void Configure(IModuleConfiguration builder)
    {
        var registry = builder.Services.Require<DynamicCommandSourceRegistry>();
        registry.Add(CreateSource());
        AfterSource(builder);
    }

    protected virtual void AfterSource(IModuleConfiguration builder)
    {
    }
}

/// <summary>Retains the service bag and reports what it can still read afterwards. The host must
/// not hand the unfiltered <see cref="ModuleOptions"/> back through that bag.</summary>
public sealed class SettingsProbeModule : ILauncherModule
{
    private ModuleServices? _services;

    public string Id => "settings-probe";

    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    public void Configure(IModuleConfiguration builder)
    {
        _services = builder.Services;
        _ = builder.Services.Require<ModuleOptions>();
    }

    public IReadOnlyList<string> ReadBagKeys()
    {
        var options = _services?.Find<ModuleOptions>();
        return options is null
            ? []
            : [.. options.Configuration.Keys.Order(StringComparer.Ordinal)];
    }
}

/// <summary>One live source whose declarations stay under its current root.</summary>
public sealed class FixtureDynamicSource(string id, string root) : IDynamicCommandSource
{
    public string Id => id;

    public string CommandRoot { get; set; } = root;

    public ValueTask<IReadOnlyList<CommandDeclaration>> GetCommandsAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        IReadOnlyList<CommandDeclaration> commands =
        [
            new CommandDeclaration(
                new CommandId($"{CommandRoot}/ping"),
                Summary: "Answer from the dynamic fixture",
                Stability: Stability.Stable,
                Params: []),
        ];
        return ValueTask.FromResult(commands);
    }

    public ValueTask<object?> ExecuteAsync(
        DynamicCommandInvocation invocation,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(invocation);
        return ValueTask.FromResult<object?>("pong");
    }

    public ValueTask<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        DynamicCompletionRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        return ValueTask.FromResult<IReadOnlyList<CompletionCandidate>>([]);
    }
}
