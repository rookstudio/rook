using Re.LauncherHost;
using Re.Abi;
using Re.Application.Doctor;
using Re.Cli.Commands.Product;
using Re.Kernel;

namespace Re.Cli.App;

/// <summary>Shipping read-only product health surface over caller-owned kernel dependencies.</summary>
internal sealed class DoctorProductPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.product.doctor");

    private readonly IProductDoctor _doctor;

    /// <summary>Creates a health surface over an existing application doctor.</summary>
    internal DoctorProductPlugin(IProductDoctor doctor) =>
        _doctor = doctor ?? throw new ArgumentNullException(nameof(doctor));

    /// <summary>Creates a health surface over an explicit probe set.</summary>
    internal DoctorProductPlugin(IReadOnlyList<IDoctorProbe> probes)
        : this(new ProductDoctor(probes ?? throw new ArgumentNullException(nameof(probes))))
    {
    }

    /// <summary>Creates a health surface over the configured kernel workspace without opening an
    /// effect session.</summary>
    internal DoctorProductPlugin(KernelWorkspace workspace)
        : this(CreateDoctor(workspace))
    {
    }

    /// <summary>Creates a health surface over caller-owned kernel inspection ports.</summary>
    internal DoctorProductPlugin(
        IEffectJournalInspection journal,
        IStorageCapacityInspection storage)
        : this(CreateDoctor(journal, storage))
    {
    }

    /// <summary>Creates a health surface over caller-owned journal and realm dependencies.</summary>
    internal DoctorProductPlugin(IJournal journal, IRealm realm)
        : this(CreateDoctor(
            new EffectJournalDoctorProbe(journal),
            new StorageCapacityDoctorProbe(realm)))
    {
    }

    public void Configure(IPluginBuilder builder)
    {
        builder.Export<IProductDoctor>(_ => _doctor);
        builder.AddDoctorCommand();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    /// <summary>Assembles the full shipping probe set from durable locations: the kernel journal and
    /// capacity from the workspace, plus product-state, metadata-cache and vault probes that read
    /// only presence and availability. Every inspection is read-only and none creates a directory,
    /// opens the store read-write, or touches a secret.</summary>
    internal static DoctorProductPlugin CreateProduction(
        KernelWorkspace workspace,
        string storePath,
        IReadOnlyList<IDoctorProbe>? ecosystemProbes = null,
        IReadOnlyList<string>? moduleErrors = null,
        int moduleCount = 1)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(storePath);
        var kernel = new KernelWorkspaceInspection(workspace);
        IDoctorProbe[] platform =
        [
            new EffectJournalDoctorProbe(kernel),
            new StorageCapacityDoctorProbe(kernel, kernel, kernel),
            new ProductStateDoctorProbe(new ProductStateInspection(storePath)),
            new SecretVaultDoctorProbe(new SecretVaultInspection()),
            new ModuleLoadDoctorProbe(moduleErrors ?? [], moduleCount),
        ];
        return new DoctorProductPlugin(
            ecosystemProbes is null or { Count: 0 }
                ? platform
                : [.. platform, .. ecosystemProbes]);
    }

    private static ProductDoctor CreateDoctor(KernelWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var inspection = new KernelWorkspaceInspection(workspace);
        return new ProductDoctor(
        [
            new EffectJournalDoctorProbe(inspection),
            new StorageCapacityDoctorProbe(inspection, inspection, inspection),
        ]);
    }

    private static ProductDoctor CreateDoctor(
        IEffectJournalInspection journal,
        IStorageCapacityInspection storage)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(storage);
        return CreateDoctor(
            new EffectJournalDoctorProbe(journal),
            new StorageCapacityDoctorProbe(storage));
    }

    private static ProductDoctor CreateDoctor(
        IEffectJournalDoctorProbe journal,
        IStorageCapacityDoctorProbe storage) =>
        new([journal, storage]);
}
