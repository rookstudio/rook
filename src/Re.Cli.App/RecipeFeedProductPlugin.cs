using System.Globalization;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Registers the host-owned <c>rl feed install</c> surface. A signed game-pack feed is
/// data the host verifies and stages below the product data root; the command is registered on
/// every start, but it contacts nothing until the user names a source and asks for the install.
/// The <c>feed</c> root is deliberately host-owned: <c>recipe</c> belongs to the dynamic game-pack
/// module, and a compiled command must not claim part of a module-owned tree.</summary>
internal sealed class RecipeFeedProductPlugin(
    ProductPaths paths,
    IPackAdmission? admission,
    HttpClient http) : IPlugin
{
    internal static readonly PluginId Id = new("re.product.packfeed");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new RecipeFeedCommandSource(paths, admission, http));
        builder.AddCommand<RecipeFeedInstallCommand, RecipeFeedInstallInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>The composition values the feed command needs, resolved from its plugin container.</summary>
internal sealed record RecipeFeedCommandSource(
    ProductPaths Paths,
    IPackAdmission? Admission,
    HttpClient Http);

/// <summary>Installs a signed pack feed from an https directory or a local directory after showing
/// the verified pack list. The feed is read by the game-pack runtime on the next start.</summary>
[Payload(typeof(PackFeedInstall))]
[Command("re.product/feed.install", Summary = "Install a signed game-pack feed", Execution = CommandExecution.LongRunning,
    Description =
        "Verifies the detached index signature with this launcher's pack admission, checks every "
        + "pack digest and revocation, then stores the feed as an immutable generation under "
        + "<data>/recipe-packs/generations and selects it in feed.json. The source is an https "
        + "directory URL or a local directory containing index.json, index.sig and the pack "
        + "documents named by the signed index. Without --yes the feed is fetched and verified "
        + "but nothing is written; --yes installs it. A failure keeps the previous generation, "
        + "and the game-pack runtime reads the selected generation after a restart.",
    Examples = new[]
    {
        "rl feed install --from https://example.invalid/recipe-packs/",
        "rl feed install --from ./recipe-packs --yes",
        "rl feed install --from /srv/rook/recipe-packs --yes",
    })]
internal sealed class RecipeFeedInstallCommand(RecipeFeedCommandSource source)
    : ICommand<RecipeFeedInstallInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        RecipeFeedInstallInput input, IExecutionContext context, CancellationToken ct)
    {
        if (RecipePackFeedInstaller.AdmissionProblem(source.Admission) is { } problem)
            return ProductCommandResult.Refusal("pack-feed.admission-unavailable", problem);

        try
        {
            if (!input.Yes)
            {
                var preview = await RecipePackFeedInstaller.PreviewAsync(
                    input.From,
                    source.Admission!,
                    source.Http,
                    ct).ConfigureAwait(false);
                var fields = new List<ResultField>
                {
                    new("Source", preview.Source),
                    new("Packs", preview.Packs.Count.ToString(CultureInfo.InvariantCulture)),
                    new("Bytes", preview.Bytes.ToString(CultureInfo.InvariantCulture)),
                    new("Install", "not written; rerun with --yes"),
                };
                AddRows(fields, preview.Packs);
                return new ProductCommandResult(
                    true,
                    fields,
                    new PackFeedInstall(
                        preview.Source, null, false, preview.Packs, preview.Bytes));
            }

            var result = await RecipePackFeedInstaller.InstallAsync(
                input.From,
                source.Paths.Data,
                source.Admission!,
                source.Http,
                ct).ConfigureAwait(false);
            var installed = new List<ResultField>
            {
                new("Source", result.Source),
                new("Feed", result.Directory),
                new("Packs", result.Packs.Count.ToString(CultureInfo.InvariantCulture)),
                new("Bytes", result.Bytes.ToString(CultureInfo.InvariantCulture)),
                new("Restart", "the game-pack runtime reads the new feed at the next start"),
            };
            AddRows(installed, result.Packs);
            return new ProductCommandResult(
                true,
                installed,
                new PackFeedInstall(
                    result.Source, result.Directory, true, result.Packs, result.Bytes));
        }
        catch (RecipePackFeedException exception)
        {
            return ProductCommandResult.Refusal(exception.Code, exception.Message);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException)
        {
            return ProductCommandResult.Refusal(
                "pack-feed.install-failed",
                $"The feed was not installed: {exception.Message}");
        }
    }

    private static void AddRows(
        List<ResultField> fields, IReadOnlyList<RecipePackFeedEntry> packs)
    {
        foreach (var pack in packs)
            fields.Add(new ResultField($"Pack {pack.Id}", $"{pack.Version} {pack.File}"));
    }
}

/// <summary>The typed payload shared by the preview and the applied install.</summary>
internal sealed record PackFeedInstall(
    string Source,
    string? Directory,
    bool Installed,
    IReadOnlyList<RecipePackFeedEntry> Packs,
    long Bytes);

/// <summary>The feed source and the write consent.</summary>
internal sealed record RecipeFeedInstallInput(
    [property: Option("--from", required: true,
        help: "Directory or https URL containing index.json, index.sig and the packs.")]
    string From,
    [property: Flag("--yes",
        help: "Write the verified feed; without it the command only verifies and prints the plan.",
        Effect = ParamEffect.Write)]
    bool Yes = false);
