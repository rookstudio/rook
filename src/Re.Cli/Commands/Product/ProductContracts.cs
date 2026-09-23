using Re.Abi;
using Re.Vocab.Core;
using System.Text.Json.Serialization;

namespace Re.Cli.Commands.Product;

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

/// <summary>Content-store maintenance use cases exposed to product surfaces.</summary>
public interface IStoreOperations : IProductOperations;

/// <summary>A serializable command result shared by terminal and future GUI surfaces.</summary>
public record ProductCommandResult(
    bool Succeeded,
    IReadOnlyList<ResultField> Fields) : IPresentableResult, ICommandOutcome
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe() => Fields;

    /// <summary>Creates a successful result containing one field.</summary>
    public static ProductCommandResult Success(string label, string? value) =>
        new(true, [new ResultField(label, value)]);

    /// <summary>Creates a failed result containing one actionable diagnostic.</summary>
    public static ProductCommandResult Failure(string diagnostic) =>
        new(false, [new ResultField("Error", diagnostic)]);
}

/// <summary>A product result that also offers a rich presentation (cards, tables, images) for a
/// surface that can draw one, while its inherited flat fields stay the machine-readable and
/// plain-text truth. The view is never serialized: <c>--json</c> sees only the fields.</summary>
public sealed record RichProductResult(
    bool Succeeded,
    IReadOnlyList<ResultField> Fields,
    [property: JsonIgnore] PresentationView View)
    : ProductCommandResult(Succeeded, Fields), IRichlyPresentable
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
