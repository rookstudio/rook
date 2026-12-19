using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Respect.CommandLine;

if (args.Length < 1)
{
    Console.Error.WriteLine(
        "usage: PassiveSentinelSnapshotWriter <snapshot-path> "
        + "[--modules <root> --catalog <catalog-root> --profile-root <root>]");
    return 2;
}

var snapshotPath = Path.GetFullPath(args[0]);
string? modulesRoot = null;
string? catalogRoot = null;
string? profileRoot = null;
for (var index = 1; index < args.Length; index++)
{
    switch (args[index])
    {
        case "--modules" when index + 1 < args.Length:
            modulesRoot = Path.GetFullPath(args[++index]);
            break;
        case "--catalog" when index + 1 < args.Length:
            catalogRoot = Path.GetFullPath(args[++index]);
            break;
        case "--profile-root" when index + 1 < args.Length:
            profileRoot = Path.GetFullPath(args[++index]);
            break;
        default:
            Console.Error.WriteLine($"unknown snapshot fixture option '{args[index]}'");
            return 2;
    }
}

if ((modulesRoot is null) != (catalogRoot is null)
    || (modulesRoot is not null) != (profileRoot is not null))
{
    Console.Error.WriteLine(
        "--modules, --catalog and --profile-root must be provided together");
    return 2;
}

var directory = Path.GetDirectoryName(snapshotPath);
if (!string.IsNullOrWhiteSpace(directory))
    Directory.CreateDirectory(directory);

var registry = new CommandRegistry();
registry.Register(new CommandContribution
{
    SourceId = "passive-sentinel-fixture",
    Descriptor = CommandBuilder.Create("fixture.echo", "echo")
        .Summary("Echo a fixture line.")
        .Build(),
});

var application = new CommandLineApplication(registry, new ApplicationOptions
{
    Name = "rl",
    Version = "fixture",
    StandardOutput = TextWriter.Null,
    StandardError = TextWriter.Null,
    HandleConsoleCancellation = false,
}).AddCompletion();

CompletionSnapshotInputs? inputs = null;
if (!await CompletionSnapshot.TryWriteAsync(
        application, snapshotPath, inputs, CancellationToken.None).ConfigureAwait(false))
{
    Console.Error.WriteLine("snapshot writer: failed to write the fixture snapshot");
    return 1;
}

if (modulesRoot is not null && catalogRoot is not null && profileRoot is not null)
{
    var now = DateTimeOffset.UtcNow;
    var descriptors = new List<ModuleDescriptor>();
    using var loaded = new LauncherModuleSet();
    foreach (var moduleDirectory in Directory.EnumerateDirectories(modulesRoot)
                 .OrderBy(path => path, StringComparer.Ordinal))
    {
        if (!ModuleManifestReader.TryRead(moduleDirectory, out var manifest, out var error))
        {
            Console.Error.WriteLine($"snapshot writer: {error}");
            return 1;
        }
        descriptors.Add(ModuleDescriptor.FromManifest(manifest));
        loaded.Modules.Add(new LoadedModule(new FixtureModule(manifest.Id), [])
        {
            SnapshotPath = moduleDirectory,
            Verification = string.IsNullOrWhiteSpace(manifest.Signature)
                ? ModuleVerification.DigestOnly
                : ModuleVerification.Signed,
            ManifestVersion = manifest.Version,
            SchemaVersion = manifest.SchemaVersion,
        });
    }
    var catalog = new ModuleCatalogStore(catalogRoot).Publish(descriptors, now);
    var paths = new ProductPaths(
        Path.Combine(profileRoot, "data"),
        Path.Combine(profileRoot, "config"),
        Path.Combine(profileRoot, "cache"),
        Path.Combine(profileRoot, "run"));
    var deployment = new ModuleDeployment(modulesRoot, ModuleTrustPolicy.Permissive, []);
    var inventory = ModuleInventoryProjection.Build(
        paths,
        deployment,
        loaded,
        catalog,
        revocations: null,
        revocationError: null,
        now);
    new ModuleInventoryReadModelStore(catalogRoot).Write(inventory);
}

return 0;

internal sealed class FixtureModule(string id) : ILauncherModule
{
    public string Id { get; } = id;
    public IReadOnlyList<ModuleCommandGroup> Groups => [];
    public void Configure(IModuleConfiguration builder) =>
        throw new InvalidOperationException("passive fixture must not register module code");
}
