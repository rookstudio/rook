using Re.Abi;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Sample.Mods;

/// <summary>A sample plugin: a <c>mods.enable</c> command completing from a plugin-owned catalog,
/// referencing launcher contracts and no surface assembly (ADR 0004).</summary>
public sealed class ModsPlugin : IPlugin
{
    /// <summary>The plugin's identity; the app's composition root registers it under this id.</summary>
    public static readonly PluginId Id = new("sample.mods");

    private static readonly ModSpec[] Catalog =
    {
        new("sodium", "Rendering optimization", "performance"),
        new("lithium", "Gameplay optimization", "performance"),
        new("fabric-api", "Modding foundations", "library"),
        new("elytra-trim", "Cosmetic elytra styling", "cosmetic"),
        new("iris", "Shader support", "graphics"),
        new("jei", "Recipe viewer", "utility"),
    };

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        builder.Export<ModSpec[]>(_ => Catalog);

        builder.AddCommand<EnableModCommand, EnableModInput, EnableModOutput>();
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>A mod definition in the sample catalog; Category is the coarse grouping used to filter completion and display.</summary>
public sealed record ModSpec(string Id, string Description, string Category);

/// <summary>Enables a mod from the sample catalog.</summary>
[Command("sample/mods.enable", Summary = "Enable a mod in the sample catalog")]
public sealed class EnableModCommand : ICommand<EnableModInput, EnableModOutput>
{
    private readonly ModSpec[] _catalog;

    /// <summary>Creates the command over the catalog exported by its plugin.</summary>
    public EnableModCommand(ModSpec[] catalog) => _catalog = catalog;

    /// <inheritdoc />
    public Task<EnableModOutput> HandleAsync(EnableModInput input, IExecutionContext context, CancellationToken ct)
    {
        var spec = _catalog.FirstOrDefault(mod => mod.Id == input.ModId)
            ?? throw new InvalidOperationException($"mod '{input.ModId}' is not in the sample catalog.");
        return Task.FromResult(new EnableModOutput(spec.Id, spec.Category, Enabled: true));
    }
}

/// <summary>A positional mod id completing from the catalog, plus a category filter the completer reads as a sibling.</summary>
public sealed record EnableModInput(
    [property: Argument("mod-id"),
     Completer(typeof(ModsCompleter), Dependencies = new[] { "category" })]
    string ModId,
    [property: Option("--category")] string? Category);

/// <summary>Output that describes itself as labelled fields so any surface can present it.</summary>
public sealed record EnableModOutput(string ModId, string Category, bool Enabled) : IPresentableResult
{
    /// <inheritdoc />
    public IReadOnlyList<ResultField> Describe() => new[]
    {
        new ResultField("Mod", ModId),
        new ResultField("State", Enabled ? "enabled" : "disabled"),
        new ResultField("Category", Category),
    };
}

/// <summary>Completes <c>mod-id</c> from the catalog, narrowed by the sibling <c>--category</c> value.</summary>
public sealed class ModsCompleter : ICompletionSource
{
    /// <summary>Last siblings received, for the wiring tests; a null value means a dependency that
    /// was declared but not typed.</summary>
    public static IReadOnlyDictionary<string, object?> LastSiblings { get; private set; } =
        new Dictionary<string, object?>();

    private readonly ModSpec[] _catalog;

    /// <summary>Creates the completer over the exported catalog.</summary>
    public ModsCompleter(ModSpec[] catalog) => _catalog = catalog;

    /// <inheritdoc />
    public Task<IReadOnlyList<CompletionCandidate>> CompleteAsync(
        CompletionRequest request, CancellationToken ct)
    {
        LastSiblings = request.SiblingValues;
        var category = request.SiblingValues.TryGetValue("category", out var value) ? value as string : null;
        var matches = _catalog
            .Where(mod => category is null || mod.Category == category)
            .Where(mod => mod.Id.StartsWith(request.Prefix, StringComparison.OrdinalIgnoreCase))
            .OrderBy(mod => mod.Id)
            .Select(mod => new CompletionCandidate(mod.Id, mod.Category))
            .ToList();
        return Task.FromResult<IReadOnlyList<CompletionCandidate>>(matches);
    }
}