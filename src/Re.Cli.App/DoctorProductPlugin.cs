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

    private static ProductDoctor CreateDoctor(KernelWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        var inspection = new KernelWorkspaceInspection(workspace);
        return CreateDoctor(inspection, inspection);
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
