using Re.Abi;
using Re.Vocab.Core;

namespace Re.Cli;

/// <summary>Declares the platform's vocabulary points so ecosystems have somewhere to contribute.
///
/// <para>A point must be declared before a contribution to it can resolve — that is the ABI's rule and
/// a good one: it makes a contribution to a point nobody owns a diagnostic rather than a silent
/// no-op. Vocabulary points belong to the vocabulary, but a contracts package carries zero
/// implementation, so declaring them is a COMPOSITION concern and lives wherever the host is
/// assembled.</para>
///
/// <para>Provisionally here, in the CLI, because the CLI is currently the only assembled host. When a
/// second surface exists this class moves to a surface-independent composition package rather than
/// being duplicated — recorded in <c>docs/known-gaps.md</c> so it is a scheduled move, not a
/// forgotten one.</para></summary>
public sealed class PlatformVocabularyPlugin : IPlugin
{
    /// <summary>Identity of the plugin that owns the platform's vocabulary points.</summary>
    public static readonly PluginId PluginId = new("re.vocab");

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        // Many contributions, ordered by declaration, all honored: every ecosystem's kinds coexist,
        // and none can displace another's. Signed is the floor because a kind declaration is what the
        // platform routes verbs on — an unsigned package should not be able to inject one.
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.SubjectKinds,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Signed,
                Wire: WireMode.Serializable));

        // Where a third party binds to a VERB rather than to a game. Same policy: an aspect may have
        // many providers, and the platform picks by the kind that claimed it.
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.AspectProviders,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.Priority,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Signed,
                Wire: WireMode.Serializable));
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
