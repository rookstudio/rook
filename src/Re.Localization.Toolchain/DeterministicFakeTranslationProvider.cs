using System.Collections.ObjectModel;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Deterministic in-process fake provider for tests and local authoring flows. It
/// optionally returns explicit per-key translations and otherwise prefixes each source template
/// with a deterministic locale marker that preserves the template structure. No network, AI SDK
/// or code/markup execution is involved.</summary>
public sealed class DeterministicFakeTranslationProvider : ITranslationProvider
{
    private readonly IReadOnlyDictionary<string, string> _overrides;

    /// <summary>Creates the fake provider.</summary>
    /// <param name="overrides">Optional explicit translations keyed by message key; keys absent
    /// from this map receive the deterministic default transformation.</param>
    /// <param name="provider">Provider identifier recorded in provenance.</param>
    /// <param name="model">Model identifier recorded in provenance.</param>
    /// <param name="version">Version recorded in provenance.</param>
    public DeterministicFakeTranslationProvider(
        IReadOnlyDictionary<string, string>? overrides = null,
        string provider = "deterministic-fake",
        string model = "deterministic-fake-v1",
        string version = "1.0.0")
    {
        ArgumentException.ThrowIfNullOrEmpty(provider);
        ArgumentException.ThrowIfNullOrEmpty(model);
        ArgumentException.ThrowIfNullOrEmpty(version);
        Provider = ProviderPolicy.MarkTestOnly(provider);
        Model = model;
        Version = version;
        var copy = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (overrides is not null)
        {
            foreach (var pair in overrides)
            {
                copy[pair.Key] = pair.Value;
            }
        }

        _overrides = new ReadOnlyDictionary<string, string>(copy);
    }

    /// <inheritdoc />
    public string Provider { get; }

    /// <inheritdoc />
    public string Model { get; }

    /// <inheritdoc />
    public string Version { get; }

    /// <inheritdoc />
    public bool IsTestOnly => true;

    /// <inheritdoc />
    public TranslationProviderResult Translate(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var translations = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var unit in request.Units.OrderBy(unit => unit.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_overrides.TryGetValue(unit.Key, out var overrideText))
            {
                translations.Add(unit.Key, overrideText);
            }
            else
            {
                translations.Add(unit.Key, "[" + request.TargetLocale + "] " + unit.SourceText);
            }
        }

        return new TranslationProviderResult(
            new ReadOnlyDictionary<string, string>(translations),
            []);
    }
}
