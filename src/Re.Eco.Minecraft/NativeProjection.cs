using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Kernel.Contracts;
using Re.Vocab.Core;
using ReLib.Meta.Abstractions;
using ReLib.Meta.Abstractions.Libraries;
using ReLib.Meta.Abstractions.Profiles;

namespace Re.Eco.Minecraft;

/// <summary>Spells the platform's neutral archive-projection protocol for the native classifier
/// jars selected by this profile. The kernel understands archives, not Minecraft
/// metadata.</summary>
internal static class NativeProjection
{
    private const string SchemaId = "re.archive/project@1";
    private const string PromisePrefix = "archive-projection-v1:";

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    /// <summary>Builds the extraction step and its immutable generation target. Null means this
    /// profile publishes no native classifier for the current platform.</summary>
    public static NativeProjectionPlan Build(string subject, LaunchProfile profile)
    {
        var sources = profile.Libraries
            .Select(library => Source(subject, library))
            .Where(source => source is not null)
            .Cast<SourceRecipe>()
            .DistinctBy(source => source.Target, StringComparer.Ordinal)
            .ToList();
        var recipe = new Recipe(
            sources,
            [".so", ".dll", ".dylib"],
            Flatten: true,
            UnixExecutable: true);
        var json = JsonSerializer.SerializeToUtf8Bytes(recipe, Json);
        var promise = PromisePrefix + Base64Url(json);
        var generation = Convert.ToHexStringLower(SHA256.HashData(json))[..16];
        var target = $"{subject}/natives/{generation}";
        var step = new PlannedStep(
            new StepEnvelope(
                new StepId(target),
                sources.Select(source => new Effect("fs", source.Target, Write: false))
                    .Append(new Effect("fs", target, Write: true))
                    .ToList(),
                Reversibility.Compensable,
                Interruptible: true,
                new Payload(SchemaId, default)),
            new Dictionary<string, string>(StringComparer.Ordinal) { [target] = promise });

        return new NativeProjectionPlan(target, step);
    }

    private static SourceRecipe? Source(string subject, LibraryEntry library)
    {
        if (library.Natives is null)
            return null;

        var classifier = Layout.NativeClassifier(library.Natives.Natives, Platform.OsName);
        if (classifier is null)
            return null;

        var coordinate = Layout.WithClassifier(library.Name, classifier);
        var published = library.Classifiers is not null
            && library.Classifiers.TryGetValue(classifier, out var entry) ? entry : null;
        var digest = published?.Sha1 ?? throw new InvalidOperationException(
            $"'{coordinate}' publishes no SHA-1, so its extracted bytes cannot be tied to a "
            + "verified archive");

        return new SourceRecipe(
            Layout.Library(subject, coordinate),
            Promise.Published("sha1", digest),
            library.ExtractExcludes);
    }

    private static string Base64Url(byte[] bytes) => Convert.ToBase64String(bytes)
        .TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record Recipe(
        IReadOnlyList<SourceRecipe> Sources,
        IReadOnlyList<string> Suffixes,
        bool Flatten,
        bool UnixExecutable);

    private sealed record SourceRecipe(
        string Target,
        string Promise,
        IReadOnlyList<string> ExcludePrefixes);
}

/// <summary>One profile's native generation and the step that materializes it.</summary>
internal sealed record NativeProjectionPlan(string Target, PlannedStep Step);
