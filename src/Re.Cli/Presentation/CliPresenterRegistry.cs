namespace Re.Cli;

/// <summary>The single presenter seam: maps a result type to the presenter that turns it into the
/// CLI result boundary and draws it. Built-in command presenters are registered explicitly; old
/// contract-4 results resolve to <see cref="LegacyModuleResultPresenter"/> and any remaining typed
/// record without an explicit presenter resolves to <see cref="RecordPresenter"/>.</summary>
internal sealed class CliPresenterRegistry
{
    private readonly Dictionary<Type, ICliPresenter> _presenters = new();

    /// <summary>The default presenter for plain typed records.</summary>
    public RecordPresenter Records { get; } = new();

    /// <summary>The sole compatibility presenter for contract-4 result types.</summary>
    public LegacyModuleResultPresenter Legacy { get; } = new();

    /// <summary>The built-in presenter set: every platform command owns one explicit presenter.</summary>
    public static CliPresenterRegistry CreateDefault()
    {
        var registry = new CliPresenterRegistry();
        registry.Register(new ContainPresenter());
        registry.Register(new EnumeratePresenter());
        registry.Register(new KindsPresenter());
        registry.Register(new PluginListPresenter());
        registry.Register(new PresentPresenter());
        registry.Register(new SnapshotDescribePresenter());
        registry.Register(new SessionListPresenter());
        registry.Register(new SessionShowPresenter());
        registry.Register(new SessionLogsPresenter());
        registry.Register(new SessionStopPresenter());
        registry.Register(new PlanShowPresenter());
        registry.Register(new PlanApplyPresenter());
        registry.Register(new LaunchPresenter());
        registry.Register(new JournalShowPresenter());
        registry.Register(new KernelRecoverPresenter());
        registry.Register(new PlatformStatusPresenter());
        registry.Register(new DoctorPresenter());
        registry.Register(new CommandCatalogPresenter());
        return registry;
    }

    /// <summary>Registers (or replaces) the presenter for its own result type.</summary>
    public void Register(ICliPresenter presenter)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        _presenters[presenter.ResultType] = presenter;
    }

    /// <summary>Resolves the presenter for a concrete result type without implicit scanning:
    /// exact registered type first, then the one legacy module adapter, then the record presenter.</summary>
    public ICliPresenter Resolve(Type resultType)
    {
        ArgumentNullException.ThrowIfNull(resultType);
        if (_presenters.TryGetValue(resultType, out var presenter))
            return presenter;
        if (LegacyModuleResultPresenter.Handles(resultType))
            return Legacy;
        return Records;
    }
}
