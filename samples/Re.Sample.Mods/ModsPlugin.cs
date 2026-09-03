using Re.Abi;
using Re.Contracts.Commands;
using Re.Vocab.Core;

namespace Re.Sample.Mods;

/// <summary>A sample third-party plugin. Registers a <c>mods.enable</c> command whose <c>mod-id</c>
/// argument completes from a plugin-owned catalog (filtered by the sibling <c>--category</c> value),
/// and exposes the catalog as a service for its command and completer.
///
/// <para>It references launcher-core contracts and the vocabulary — and NO surface assembly. Its
/// result describes itself as fields and a surface draws them (ADR 0004). It used to register a
/// renderer against the CLI's UiKit, which bound it to one surface and made a GUI-only feature
/// expressible; the reference list is the proof that it no longer does.</para></summary>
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

/// <summary>A mod definition in the sample catalog.</summary>
/// <param name="Id">The mod's stable id.</param>
/// <param name="Description">Human-readable one-liner.</param>
/// <param name="Category">A coarse grouping used to filter completion and display.</param>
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

/// <summary>Input for <see cref="EnableModCommand"/>: a positional mod id (complete from the
/// catalog) and an optional category filter that the completer reads as a sibling value.</summary>
public sealed record EnableModInput(
    [property: Argument("mod-id"),
     Completer(typeof(ModsCompleter), Dependencies = new[] { "category" })]
    string ModId,
    [property: Option("--category")] string? Category);

/// <summary>Output of <see cref="EnableModCommand"/>. Describes itself as labelled fields so any
/// surface can present it: the CLI draws a table, a GUI would draw a card, and neither needs this
/// assembly to know they exist.</summary>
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

/// <summary>Completes <c>mod-id</c> against the plugin's catalog, optionally narrowed by the
/// sibling <c>--category</c> value already on the line. Resolved from the plugin's container, so
/// it receives the same catalog the command uses.</summary>
public sealed class ModsCompleter : ICompletionSource
{
    /// <summary>Last sibling values received, for tests proving the dependency wiring reaches the
    /// provider. A key whose value is null was declared as a dependency but not typed.</summary>
    public static IReadOnlyDictionary<string, object?> LastSiblings { get; private set; } =
        new Dictionary<string, object?>();

    private readonly ModSpec[] _catalog;

    /// <summary>Creates the completer over the exported catalog.</summary>
    public ModsCompleter(ModSpec[] catalog) => _catalog = catalog;

    /// <inheritdoc />
    public Task<IReadOnlyList<string>> CompleteAsync(CompletionRequest request, CancellationToken ct)
    {
        LastSiblings = request.SiblingValues;
        var category = request.SiblingValues.TryGetValue("category", out var value) ? value as string : null;
        var matches = _catalog
            .Where(mod => category is null || mod.Category == category)
            .Where(mod => mod.Id.StartsWith(request.Prefix, StringComparison.OrdinalIgnoreCase))
            .Select(mod => mod.Id)
            .OrderBy(id => id)
            .ToList();
        return Task.FromResult<IReadOnlyList<string>>(matches);
    }
}