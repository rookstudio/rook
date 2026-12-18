using Re.Abi;
using Re.Application.Doctor;
using Re.Contracts.Commands;

namespace Re.Cli.Commands.Product;

/// <summary>Checks durable product state and managed resources without changing them.</summary>
[Payload(typeof(LauncherDoctorView))]
[Command("re.product/doctor", Summary = "Check launcher health")]
public sealed class DoctorCommand(IProductDoctor service)
    : ICommand<DoctorInput, DoctorResult>
{
    /// <inheritdoc />
    public async Task<DoctorResult> HandleAsync(
        DoctorInput input,
        IExecutionContext context,
        CancellationToken ct) =>
        DoctorResult.FromReport(await service.InspectAsync(new DoctorRequest(), ct));
}

/// <summary>Input for a complete product health inspection.</summary>
public sealed record DoctorInput();

/// <summary>Bounded, surface-neutral doctor result. The presenter turns it into the typed
/// <see cref="LauncherDoctorView"/> payload and the terminal report.</summary>
public sealed record DoctorResult(
    bool Healthy,
    bool Truncated,
    IReadOnlyList<DoctorDiagnostic> Diagnostics)
{
    /// <summary>Creates a stable command result from an application report.</summary>
    public static DoctorResult FromReport(DoctorReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new DoctorResult(report.IsHealthy, report.Truncated, report.Diagnostics);
    }
}

/// <summary>Adds the product doctor command to a plugin.</summary>
public static class DoctorCommandRegistration
{
    /// <summary>Registers product diagnostics.</summary>
    public static void AddDoctorCommand(this IPluginBuilder builder) =>
        builder.AddCommand<DoctorCommand, DoctorInput, DoctorResult>();
}
