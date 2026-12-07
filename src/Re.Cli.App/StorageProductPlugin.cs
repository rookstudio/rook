using System.Globalization;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Kernel;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Exposes the content store's read-only audit: how much content it holds and whether
/// every blob still hashes to the address that names it. The plugin owns no repair path, because
/// deciding what content should exist belongs to a collector over reachability, not to an
/// inspector that would rewrite bytes it was asked only to read.</summary>
internal sealed class StorageProductPlugin(
    string storeRoot,
    IReadOnlyList<string>? additionalRoots = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.storage");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new StorageCommandSource(Combine(storeRoot, additionalRoots)));
        builder.AddCommand<StorageUsageCommand, StorageUsageInput, ProductCommandResult>();
        builder.AddCommand<StorageVerifyCommand, StorageVerifyInput, ProductCommandResult>();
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

/// <summary>The content-store roots this plugin's commands inspect; the primary the kernel composes
/// comes first, exactly as admission and lookup order them.</summary>
internal sealed record StorageCommandSource(IReadOnlyList<string> Roots);

/// <summary>Blob count, total bytes and the per-algorithm split, without creating an absent store.</summary>
[Command("re.product/storage.usage", Summary = "Show content-store usage",
    PayloadType = "ContentStoreUsage", Execution = CommandExecution.ReadOnly,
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
        var store = ContentStore.OpenExisting(source.Roots);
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
        if (store.Roots.All(root => !Directory.Exists(root)))
            fields.Add(new ResultField("Store", "absent"));

        return Task.FromResult<ProductCommandResult>(
            new ProductCommandResult(true, fields, usage));
    }
}

/// <summary>Re-hashes every held blob and reports corruption and, on request, strays.</summary>
[Command("re.product/storage.verify", Summary = "Verify content-store blobs",
    PayloadType = "ContentStoreVerification", Execution = CommandExecution.ReadOnly,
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
        var store = ContentStore.OpenExisting(source.Roots);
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

        if (verification.Corrupt.Count == 0)
            return new ProductCommandResult(true, fields, verification);

        return new ProductCommandResult(false, fields, verification)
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
}
