using System.Globalization;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Kernel;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Exposes the content store's audit, verified relocation and target-driven rebalance:
/// how much content it holds, whether every blob still hashes to the address that names it, how to
/// move one root's blobs into another, and how to drain every root that exceeds its soft target.
/// Collection and re-fetching stay outside the plugin, because deciding what content should exist
/// belongs to a collector over reachability, not to an inspector or a mover.</summary>
internal sealed class StorageProductPlugin(
    string storeRoot,
    IReadOnlyList<string>? additionalRoots = null,
    IReadOnlyList<ContentStoreRootCapacity>? capacities = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.storage");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new StorageCommandSource(
            Combine(storeRoot, additionalRoots), capacities ?? []));
        builder.AddCommand<StorageUsageCommand, StorageUsageInput, ProductCommandResult>();
        builder.AddCommand<StorageVerifyCommand, StorageVerifyInput, ProductCommandResult>();
        builder.AddCommand<StorageRelocateCommand, StorageRelocateInput, ProductCommandResult>();
        builder.AddCommand<StorageRebalanceCommand, StorageRebalanceInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;

    private static IReadOnlyList<string> Combine(
        string primary, IReadOnlyList<string>? additionalRoots)
    {
        var roots = new List<string> { primary };
        var seen = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)
        {
            Path.GetFullPath(primary),
        };
        foreach (var root in additionalRoots ?? [])
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            if (seen.Add(Path.GetFullPath(root)))
                roots.Add(root);
        }
        return roots;
    }
}

/// <summary>The content-store roots and soft targets this plugin's commands inspect; the primary
/// the kernel composes comes first, exactly as admission and lookup order them.</summary>
internal sealed record StorageCommandSource(
    IReadOnlyList<string> Roots,
    IReadOnlyList<ContentStoreRootCapacity> Capacities);

/// <summary>Typed machine payload of the relocation preview.</summary>
internal sealed record StorageRelocationPreview(
    string Source,
    string Target,
    long BlobCount,
    long TotalBytes);

/// <summary>Blob count, total bytes and the per-algorithm split, without creating an absent store.</summary>
[Payload(typeof(ContentStoreUsage))]
[Command("re.product/storage.usage", Summary = "Show content-store usage", Execution = CommandExecution.ReadOnly,
    Description =
        "Counts the blobs the kernel content store holds, their total size and the split by hash "
        + "algorithm. The layout on disk is the only source, and an absent store reads as zero "
        + "without being created.",
    Examples = new[] { "rl storage usage", "rl --json storage usage" })]
internal sealed class StorageUsageCommand(StorageCommandSource source)
    : ICommand<StorageUsageInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        StorageUsageInput input, IExecutionContext context, CancellationToken ct)
    {
        var store = ContentStore.OpenExisting(source.Roots, source.Capacities);
        var usage = store.Usage();
        var fields = new List<ResultField>
        {
            new("Blobs", usage.BlobCount.ToString(CultureInfo.InvariantCulture)),
            new("Bytes", usage.TotalBytes.ToString(CultureInfo.InvariantCulture)),
            new("Size", StorageText.Bytes(usage.TotalBytes)),
        };
        foreach (var algorithm in usage.Algorithms)
        {
            fields.Add(new ResultField(
                $"Algorithm {algorithm.Algorithm}",
                $"{algorithm.BlobCount.ToString(CultureInfo.InvariantCulture)} blobs, "
                + $"{StorageText.Bytes(algorithm.TotalBytes)}"));
        }

        fields.Add(new ResultField("Roots", string.Join(", ", store.Roots)));
        foreach (var root in usage.Roots)
        {
            fields.Add(new ResultField(
                "Root",
                StorageText.Root(root.Root, root.Bytes, root.CapacityBytes, root.FreeBytes)));
        }
        if (store.Roots.All(root => !Directory.Exists(root)))
            fields.Add(new ResultField("Store", "absent"));

        var sections = new List<PresentationSection>
        {
            new FieldsSection([
                PresentedField.Of("Size", StorageText.Bytes(usage.TotalBytes), Emphasis.Accent),
                PresentedField.Of("Bytes", usage.TotalBytes.ToString(CultureInfo.InvariantCulture)),
                PresentedField.Of("Blobs", usage.BlobCount.ToString(CultureInfo.InvariantCulture)),
                .. fields.Where(field => field.Label == "Store").Select(field => PresentedField.Of("Store", field.Value)),
            ]) { Title = "Content store" },
        };
        if (usage.Algorithms.Count > 0)
            sections.Add(new TableSection(["Algorithm", "Blobs", "Size"], usage.Algorithms.Select(item =>
                (IReadOnlyList<PresentedValue>)[new(item.Algorithm), new(item.BlobCount.ToString()),
                    new(StorageText.Bytes(item.TotalBytes))]).ToArray()) { Title = "By digest" });
        sections.Add(new CardsSection(usage.Roots.Select(root =>
        {
            var capacity = root.CapacityBytes is { } limit ? $"target {StorageText.Bytes(limit)}" : "no target";
            var free = root.FreeBytes is { } available ? $" · {StorageText.Bytes(available)} free" : "";
            return new PresentedCard(root.Root, null, [
                PresentedField.Of("", $"{StorageText.Bytes(root.Bytes)} used · {capacity}{free}",
                    root.Bytes > root.CapacityBytes ? Emphasis.Warning : Emphasis.Muted),
            ]);
        }).ToArray()) { Title = "Roots" });
        return Task.FromResult<ProductCommandResult>(
            new RichProductResult(true, fields, new PresentationView(sections), usage));
    }
}

/// <summary>Re-hashes every held blob and reports corruption and, on request, strays.</summary>
[Payload(typeof(ContentStoreVerification))]
[Command("re.product/storage.verify", Summary = "Verify content-store blobs", Execution = CommandExecution.ReadOnly,
    Description =
        "Re-hashes every blob against the digest naming it. Corruption is a failed result listing "
        + "the affected paths; --strays also reports files that do not spell a valid blob layout. "
        + "Verification is read-only: it never deletes, moves or repairs anything.",
    Examples = new[] { "rl storage verify", "rl storage verify --strays", "rl --json storage verify" })]
internal sealed class StorageVerifyCommand(StorageCommandSource source)
    : ICommand<StorageVerifyInput, ProductCommandResult>
{
    private const int ShownEntries = 50;

    public async Task<ProductCommandResult> HandleAsync(
        StorageVerifyInput input, IExecutionContext context, CancellationToken ct)
    {
        var store = ContentStore.OpenExisting(source.Roots, source.Capacities);
        var verification = await store
            .VerifyAsync(input.Strays, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Checked", verification.Checked.ToString(CultureInfo.InvariantCulture)),
            new("Corrupt", verification.Corrupt.Count.ToString(CultureInfo.InvariantCulture)),
            new("Strays", verification.Strays.Count.ToString(CultureInfo.InvariantCulture)),
        };
        foreach (var corrupt in verification.Corrupt.Take(ShownEntries))
        {
            var detail = corrupt.Actual is { } actual
                ? $"expected {corrupt.Expected}, found {actual}"
                : $"expected {corrupt.Expected}: {corrupt.Error}";
            fields.Add(new ResultField("Corrupt blob", $"{corrupt.Path} ({detail})"));
        }

        foreach (var stray in verification.Strays.Take(ShownEntries))
            fields.Add(new ResultField("Stray", stray));

        fields.Add(new ResultField("Roots", string.Join(", ", store.Roots)));
        if (store.Roots.All(root => !Directory.Exists(root)))
            fields.Add(new ResultField("Store", "absent"));

        var clean = verification.Corrupt.Count == 0;
        var summary = fields.Where(field => field.Label is not ("Corrupt blob" or "Stray"))
            .Select(field => PresentedField.Of(field.Label,
                field.Label == "Strays" && !input.Strays ? "not checked" : field.Value,
                field.Label == "Corrupt" ? clean ? Emphasis.Positive : Emphasis.Negative : Emphasis.Neutral)).ToArray();
        var sections = new List<PresentationSection> { new FieldsSection(summary) { Title = "Store verification" } };
        void Findings(string label, string title, int count, Emphasis emphasis)
        {
            if (count > 0)
                sections.Add(new FieldsSection(fields.Where(field => field.Label == label)
                    .Select(field => PresentedField.Of("", field.Value, emphasis)).ToArray())
                    { Title = $"{title} ({Math.Min(ShownEntries, count)} of {count})" });
        }
        Findings("Corrupt blob", "Corrupt blobs", verification.Corrupt.Count, Emphasis.Negative);
        Findings("Stray", "Stray files", verification.Strays.Count, Emphasis.Warning);
        if (clean)
            return new RichProductResult(true, fields, new PresentationView(sections), verification);

        sections.Add(new FieldsSection([PresentedField.Of("Advice", StorageText.Next)]));
        return new RichProductResult(false, fields, new PresentationView(sections), verification)
        {
            Error = new ProductError(
                "storage.corrupt",
                $"{verification.Corrupt.Count.ToString(CultureInfo.InvariantCulture)} "
                + $"blob(s) do not match their address. {StorageText.Next}"),
        };
    }
}

internal sealed record StorageUsageInput();

internal sealed record StorageVerifyInput(
    [property: Flag("--strays", help: "Also report files that are not blobs.")] bool Strays = false);

/// <summary>Moves one configured root's blobs into another after a preview.</summary>
[Command("re.product/storage.relocate", Summary = "Move blobs between content-store roots", Execution = CommandExecution.Standard,
    Description =
        "Moves every blob from one configured content-store root into another. The source defaults "
        + "to the primary root. Each blob is re-hashed, copied to a pending file in the target, "
        + "verified, sealed and published before the source copy is removed; a blob already present "
        + "in the target is skipped and a corrupt source is reported rather than moved. Without "
        + "--yes the command prints the source, target and size estimate and changes nothing.",
    Examples = new[]
    {
        "rl storage relocate /mnt/data/rook-store",
        "rl storage relocate /mnt/data/rook-store --yes",
        "rl storage relocate /mnt/data/rook-store --from /var/lib/rook-store --yes",
    })]
internal sealed class StorageRelocateCommand(StorageCommandSource source)
    : ICommand<StorageRelocateInput, ProductCommandResult>
{
    private const int ShownEntries = 50;

    public async Task<ProductCommandResult> HandleAsync(
        StorageRelocateInput input, IExecutionContext context, CancellationToken ct)
    {
        var requestedSource = input.From ?? source.Roots[0];
        if (!TryResolveRoot(source.Roots, requestedSource, out var sourceRoot))
        {
            return ProductCommandResult.Refusal(
                "storage.root.unknown",
                $"'{requestedSource}' is not a configured content-store root.");
        }

        if (!TryResolveRoot(source.Roots, input.Target, out var targetRoot))
        {
            return ProductCommandResult.Refusal(
                "storage.root.unknown",
                $"'{input.Target}' is not a configured content-store root.");
        }

        if (SamePath(sourceRoot, targetRoot))
        {
            return ProductCommandResult.Refusal(
                "storage.root.same",
                "The source and target are the same content-store root.");
        }

        if (!input.Yes)
        {
            var estimate = ContentStore.OpenExisting(sourceRoot).Usage();
            return new ProductCommandResult(
                true,
                [
                    new ResultField("Source", sourceRoot),
                    new ResultField("Target", targetRoot),
                    new ResultField("Blobs", estimate.BlobCount.ToString(CultureInfo.InvariantCulture)),
                    new ResultField("Bytes", estimate.TotalBytes.ToString(CultureInfo.InvariantCulture)),
                    new ResultField("Size", StorageText.Bytes(estimate.TotalBytes)),
                    new ResultField("Consent", "Re-run with --yes to move the blobs."),
                ],
                new StorageRelocationPreview(
                    sourceRoot, targetRoot, estimate.BlobCount, estimate.TotalBytes));
        }

        var store = ContentStore.OpenExisting(source.Roots, source.Capacities);
        var relocation = await store
            .RelocateAsync(sourceRoot, targetRoot, ct)
            .ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Source", relocation.Source),
            new("Target", relocation.Target),
            new("Moved", relocation.Moved.ToString(CultureInfo.InvariantCulture)),
            new("Skipped", relocation.Skipped.ToString(CultureInfo.InvariantCulture)),
            new("Bytes", relocation.MovedBytes.ToString(CultureInfo.InvariantCulture)),
            new("Size", StorageText.Bytes(relocation.MovedBytes)),
        };
        foreach (var corrupt in relocation.Corrupt.Take(ShownEntries))
        {
            var detail = corrupt.Actual is { } actual
                ? $"expected {corrupt.Expected}, found {actual}"
                : $"expected {corrupt.Expected}: {corrupt.Error}";
            fields.Add(new ResultField("Not moved", $"{corrupt.Path} ({detail})"));
        }

        if (relocation.Healthy)
            return new ProductCommandResult(true, fields, relocation);

        return new ProductCommandResult(false, fields, relocation)
        {
            Error = new ProductError(
                "storage.corrupt",
                $"{relocation.Corrupt.Count.ToString(CultureInfo.InvariantCulture)} "
                + "blob(s) were left in place because they could not be verified. Fix or re-fetch "
                + "the reported blobs, then re-run the relocation."),
        };
    }

    private static bool TryResolveRoot(
        IReadOnlyList<string> roots, string candidate, out string resolved)
    {
        resolved = string.Empty;
        try
        {
            var full = ComparableRoot(candidate);
            foreach (var root in roots)
            {
                if (PathComparison.Equals(ComparableRoot(root), full))
                {
                    resolved = root;
                    return true;
                }
            }
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException
                                      or PathTooLongException)
        {
            return false;
        }
        return false;
    }

    private static bool SamePath(string left, string right) =>
        PathComparison.Equals(ComparableRoot(left), ComparableRoot(right));

    private static string ComparableRoot(string path) =>
        Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static StringComparer PathComparison =>
        OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
}

/// <summary>Drains every root above its soft target into roots with room, without naming a pair.</summary>
[Command("re.product/storage.rebalance", Summary = "Move content back under root targets", Execution = CommandExecution.Standard,
    Description =
        "Plans a rebalance from the configured per-root capacity targets and moves blobs out of "
        + "every root that exceeds its target into roots with room. Each candidate is re-hashed, "
        + "copied to a pending file in the destination, verified and only then removed from the "
        + "source. A root without a target may receive overflow but is never drained, and a root "
        + "whose excess cannot fit anywhere keeps it. Without --yes the command prints the plan and "
        + "changes nothing; the plan is explicit rather than a background move.",
    Examples = new[]
    {
        "rl storage rebalance",
        "rl storage rebalance --yes",
        "rl --json storage rebalance --yes",
    })]
internal sealed class StorageRebalanceCommand(StorageCommandSource source)
    : ICommand<StorageRebalanceInput, ProductCommandResult>
{
    private const int ShownEntries = 50;

    public async Task<ProductCommandResult> HandleAsync(
        StorageRebalanceInput input, IExecutionContext context, CancellationToken ct)
    {
        var store = ContentStore.OpenExisting(source.Roots, source.Capacities);
        if (store.Capacities.Count == 0)
        {
            return ProductCommandResult.Refusal(
                "storage.capacity.none",
                "No per-root capacity target is configured. Set RL_KERNEL_STORE_CAPACITY to "
                + "ROOT=SIZE entries for configured roots, then re-run the rebalance.");
        }

        if (!input.Yes)
        {
            var plan = store.PlanRebalance();
            var fields = new List<ResultField>
            {
                new("Planned moves", plan.MoveCount.ToString(CultureInfo.InvariantCulture)),
                new("Planned bytes", plan.MoveBytes.ToString(CultureInfo.InvariantCulture)),
                new("Planned size", StorageText.Bytes(plan.MoveBytes)),
            };
            AddRoots(fields, plan.Roots);
            fields.Add(new ResultField(
                "Within targets",
                plan.WithinTargets ? "yes" : "no; available destinations cannot hold the excess"));
            fields.Add(new ResultField("Consent", "Re-run with --yes to move the planned blobs."));
            return new ProductCommandResult(true, fields, plan);
        }

        var result = await store.RebalanceAsync(ct).ConfigureAwait(false);
        var applied = new List<ResultField>
        {
            new("Moved", result.Moved.ToString(CultureInfo.InvariantCulture)),
            new("Skipped", result.Skipped.ToString(CultureInfo.InvariantCulture)),
            new("Bytes", result.MovedBytes.ToString(CultureInfo.InvariantCulture)),
            new("Size", StorageText.Bytes(result.MovedBytes)),
        };
        AddRoots(applied, result.Roots);
        applied.Add(new ResultField("Within targets", result.WithinTargets ? "yes" : "no"));
        foreach (var corrupt in result.Corrupt.Take(ShownEntries))
        {
            var detail = corrupt.Actual is { } actual
                ? $"expected {corrupt.Expected}, found {actual}"
                : $"expected {corrupt.Expected}: {corrupt.Error}";
            applied.Add(new ResultField("Not moved", $"{corrupt.Path} ({detail})"));
        }

        if (!result.Healthy)
        {
            return new ProductCommandResult(false, applied, result)
            {
                Error = new ProductError(
                    "storage.corrupt",
                    $"{result.Corrupt.Count.ToString(CultureInfo.InvariantCulture)} "
                    + "blob(s) were left in place because they could not be verified. Fix or "
                    + "re-fetch the reported blobs, then re-run the rebalance."),
            };
        }

        if (!result.WithinTargets)
        {
            return new ProductCommandResult(false, applied, result)
            {
                Error = new ProductError(
                    "storage.balance.incomplete",
                    "One or more roots remain above their capacity target because no destination "
                    + "had room. Add a root, raise a target, or re-run after freeing space."),
            };
        }

        return new ProductCommandResult(true, applied, result);
    }

    private static void AddRoots(
        List<ResultField> fields, IReadOnlyList<ContentStoreRootBalance> roots)
    {
        foreach (var root in roots)
        {
            fields.Add(new ResultField(
                "Root",
                StorageText.Root(root.Root, root.Bytes, root.CapacityBytes, freeBytes: null)));
        }
    }
}

internal sealed record StorageRelocateInput(
    [property: Argument("target", help: "Configured content-store root to move blobs into.")]
    string Target,
    [property: Option("--from", help: "Configured source root; defaults to the primary root.")]
    string? From = null,
    [property: Flag("--yes", help: "Move the blobs; without it, only a preview is printed.")]
    bool Yes = false);

internal sealed record StorageRebalanceInput(
    [property: Flag("--yes", help: "Move the planned blobs; without it, only a preview is printed.")]
    bool Yes = false);

/// <summary>Compact byte sizes for the storage surface, independent of terminal width.</summary>
internal static class StorageText
{
    public const string Next =
        "Content may be re-fetched by reinstalling the affected game; verification changes nothing.";

    public static string Bytes(long value)
    {
        if (value < 1024)
            return $"{value} B";
        double size = value;
        string[] units = ["KiB", "MiB", "GiB", "TiB"];
        var unit = -1;
        do
        {
            size /= 1024;
            unit++;
        }
        while (size >= 1024 && unit < units.Length - 1);
        return string.Create(CultureInfo.InvariantCulture, $"{size:0.0} {units[unit]}");
    }

    public static string Root(
        string root, long bytes, long? capacityBytes, long? freeBytes)
    {
        var target = capacityBytes is { } capacity
            ? $"target {Bytes(capacity)}"
            : "no target";
        var text = $"{root}: {Bytes(bytes)}, {target}";
        return freeBytes is { } free ? $"{text}, {Bytes(free)} free" : text;
    }
}
