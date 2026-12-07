using Re.Abi;
using Re.Vocab.Core;
using System.Text.Json.Serialization;

namespace Re.Product;

/// <summary>A GUI-neutral product use-case group consumed by thin CLI commands.</summary>
public interface IProductOperations
{
    /// <summary>Runs one named use case with its serializable input.</summary>
    Task<ProductCommandResult> ExecuteAsync(
        string operation, object input, IExecutionContext context, CancellationToken ct);
}

/// <summary>Account use cases exposed to product surfaces.</summary>
public interface IAccountOperations : IProductOperations;

/// <summary>Instance use cases exposed to product surfaces.</summary>
public interface IInstanceOperations : IProductOperations;

/// <summary>Version catalog use cases exposed to product surfaces.</summary>
public interface IVersionOperations : IProductOperations;

/// <summary>Java runtime use cases exposed to product surfaces.</summary>
public interface IJavaOperations : IProductOperations;

/// <summary>Mod desired-state use cases exposed to product surfaces.</summary>
public interface IModOperations : IProductOperations;

/// <summary>Modpack use cases exposed to product surfaces.</summary>
public interface IPackOperations : IProductOperations;

/// <summary>Instance snapshot and restore use cases exposed to product surfaces.</summary>
public interface ISnapshotOperations : IProductOperations;

/// <summary>Game-neutral save snapshot use cases exposed to product surfaces.</summary>
public interface ISaveOperations : IProductOperations;

/// <summary>Game-neutral content profile, catalog and plan use cases exposed to product surfaces.</summary>
public interface IContentOperations : IProductOperations;

/// <summary>A read-only source of content addresses that a store collector must not reclaim. The
/// platform publishes its durable save snapshots here; a game's own collector unions these
/// references with the addresses its instances can reach, so an otherwise-unreachable restore
/// point is not mistaken for garbage. The addresses are blob tokens (<c>algorithm:hex</c>), not
/// filesystem paths, and the source never changes the store.</summary>
public interface IContentReferences
{
    /// <summary>Every referenced blob token, deduplicated. An implementation that cannot read its
    /// durable state must throw rather than return a partial set, because collection is
    /// fail-closed.</summary>
    Task<IReadOnlyList<string>> ListReferencedAsync(CancellationToken ct = default);
}

/// <summary>Game-neutral diagnostic use cases exposed to product surfaces.</summary>
public interface IDiagnosticOperations : IProductOperations;

/// <summary>Game-neutral capture use cases exposed to product surfaces.</summary>
public interface ICaptureOperations : IProductOperations;

/// <summary>Content-store maintenance use cases exposed to product surfaces.</summary>
public interface IStoreOperations : IProductOperations;

/// <summary>A serializable command result shared by terminal and future GUI surfaces. The flat
/// <see cref="Fields"/> stay the plain-text and current machine truth; <see cref="Payload"/> is the
/// optional typed payload a GUI reads instead of parsing labels. It is omitted from JSON when a
/// command has no typed shape yet, so adding a payload never invents one for callers that do not
/// need it.</summary>
public record ProductCommandResult(
    bool Succeeded,
    IReadOnlyList<ResultField> Fields,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] object? Payload = null)
    : IPresentableResult, ICommandOutcome
{
    /// <summary>Version of the machine-readable <see cref="Payload"/> contract. It is independent of
    /// the launcher assembly version and only changes when a payload shape changes incompatibly.</summary>
    public int SchemaVersion { get; init; } = LauncherContract.Version;

    /// <summary>The typed failure, when the command did not succeed. A surface reads
    /// <see cref="ProductError.Code"/> and <see cref="ProductError.Next"/> instead of parsing the
    /// flat fields; the fields remain for plain text and older scripts.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ProductError? Error { get; init; }

    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe() => Fields;

    /// <summary>Creates a successful result containing one field.</summary>
    public static ProductCommandResult Success(string label, string? value) =>
        new(true, [new ResultField(label, value)]);

    /// <summary>Creates a failed result containing one actionable diagnostic.</summary>
    public static ProductCommandResult Failure(string diagnostic) =>
        new(false, [new ResultField("Error", diagnostic)])
        {
            Error = new ProductError("command.failed", diagnostic),
        };

    /// <summary>Creates a failed result with a stable machine code and an actionable diagnostic.
    /// The CLI envelope turns the structured error into a Diagnostic for a surface.</summary>
    public static ProductCommandResult Refusal(string code, string diagnostic) =>
        new(false, [new ResultField("Error code", code), new ResultField("Error", diagnostic)])
        {
            Error = new ProductError(code, diagnostic),
        };

    /// <summary>Creates a failed result from a typed error, keeping the code, next action and
    /// details available to every surface.</summary>
    public static ProductCommandResult Failed(ProductError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(false, [new ResultField("Error code", error.Code), new ResultField("Error", error.Message)])
        {
            Error = error,
        };
    }
}

/// <summary>A stable, non-secret command failure. <see cref="Code"/> is a machine token,
/// <see cref="Message"/> is the human diagnostic, <see cref="Next"/> is the command that continues
/// the workflow, and <see cref="Details"/> carries evidence a surface may display without parsing
/// prose.</summary>
public sealed record ProductError(
    string Code,
    string Message,
    string? Next = null,
    IReadOnlyDictionary<string, string>? Details = null);

/// <summary>A product result that also offers a rich presentation (cards, tables, images) for a
/// surface that can draw one, while its inherited flat fields stay the plain-text truth and its
/// optional <see cref="ProductCommandResult.Payload"/> is the typed machine payload. The view is never
/// serialized; <c>--json</c> sees the fields and data.</summary>
public sealed record RichProductResult(
    bool Succeeded,
    IReadOnlyList<ResultField> Fields,
    [property: JsonIgnore] PresentationView View,
    object? Payload = null)
    : ProductCommandResult(Succeeded, Fields, Payload), IRichlyPresentable
{
    /// <inheritdoc />
    public PresentationView Present() => View;
}

/// <summary>Base for commands that only adapt CLI input to an application use case.</summary>
public abstract class ProductCommand<TService, TInput>(TService service, string operation)
    : ICommand<TInput, ProductCommandResult>
    where TService : class, IProductOperations
{
    /// <inheritdoc />
    public Task<ProductCommandResult> HandleAsync(
        TInput input, IExecutionContext context, CancellationToken ct) =>
        service.ExecuteAsync(operation, input!, context, ct);
}
