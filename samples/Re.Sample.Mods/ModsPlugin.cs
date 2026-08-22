using Re.Abi;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Spectre.Console;

namespace Re.Sample.Mods;

/// <summary>A sample third-party plugin. Registers a <c>mods.enable</c> command whose
/// <c>mod-id</c> argument completes from a plugin-owned catalog (filtered by the sibling
/// <c>--category</c> value), renders its result through the unified Re.Cli.UiKit (registering the
/// renderer in the shared <see cref="RendererRegistry.Default"/>), and exposes the catalog as a
/// service for its command and completer. References only launcher-core contracts + UiKit — no
/// Re.Host — which is the hard-lint shape of any real plugin.</summary>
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

        // Rich result renderer, registered in the shared UiKit registry — the same visual
        // language any other plugin uses, reached from plugin code (no Re.Host on the path).
        RendererRegistry.Default.Register<EnableModOutput>((output, _) =>
        {
            var state = output.Enabled ? "[green]enabled[/]" : "[red]disabled[/]";
            var card = Ui.Frame(
                Ui.Pairs(("Mod", $"[bold]{output.ModId}[/]"), ("State", state), ("Category", output.Category)),
                title: "Mod");
            Ui.Write(card);
        });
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

/// <summary>Output of <see cref="EnableModCommand"/>.</summary>
public sealed record EnableModOutput(string ModId, string Category, bool Enabled);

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