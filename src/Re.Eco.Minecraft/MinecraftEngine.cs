using ReLib;
using ReLib.Engine.Abstractions.Java;
using ReLib.Engine.Abstractions.Process;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Profiles;
using ReLib.Meta.Abstractions.Sourcing;

namespace Re.Eco.Minecraft;

/// <summary>Creates ReLib clients over this ecosystem's metadata source and resolves the same
/// profile for planning and starting, so both paths apply one set of merge and platform rules.</summary>
internal sealed class MinecraftEngine(
    HttpClient http,
    IMetaSource metadata,
    string metadataCache,
    IJavaRuntimeLocator? javaLocator = null)
{
    public async Task<LaunchProfile> ResolveAsync(
        IReadOnlyList<MetaComponentRef> roots,
        CancellationToken ct)
    {
        using var client = Create();
        return await client.ResolveAsync(
            roots,
            ReLibClient.CreateDefaultEvaluationContext(),
            ct);
    }

    public ReLibClient Create(
        IProcessLauncher? processLauncher = null,
        IJavaRuntimeLocator? locatorOverride = null) =>
        ReLibClientFactory.Create(new ReLibClientOptions
        {
            HttpClient = http,
            Meta = new MetaConfig { Source = metadata, CacheDirectory = metadataCache },
            // A managed launch supplies a locator that passes its confined runtime target through
            // ReLib's strict inspection unchanged; every other mode keeps the configured locator
            // (null in production, so ReLib discovers an installed runtime).
            Java = new JavaConfig { Locator = locatorOverride ?? javaLocator },
            Launch = new LaunchPipelineConfig { ProcessLauncher = processLauncher },
        });
}
