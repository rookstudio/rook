using Re.Abi;
using Re.Vocab.Core;

namespace Re.Cli;

/// <summary>Declares the platform's vocabulary points so ecosystems have somewhere to contribute; a
/// point must be declared before a contribution to it can resolve, or the contribution is a
/// diagnostic, not a silent no-op. Provisionally in the CLI, the only assembled host — a scheduled
/// move when a second surface exists (<c>docs/known-gaps.md</c>).</summary>
public sealed class PlatformVocabularyPlugin : IPlugin
{
    /// <summary>Identity of the plugin that owns the platform's vocabulary points.</summary>
    public static readonly PluginId PluginId = new("re.vocab");

    /// <inheritdoc />
    public void Configure(IPluginBuilder builder)
    {
        // All honored: every ecosystem's kinds coexist. Signed is the floor because the platform
        // routes verbs on kind declarations.
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.SubjectKinds,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Signed,
                Wire: WireMode.Serializable));

        // Where a third party binds to a verb rather than a game; the platform picks by the kind
        // that claimed it.
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.AspectProviders,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.Priority,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Signed,
                Wire: WireMode.Serializable));

        // Declaring reach buys nothing on its own — a surface still has to be told yes — so the
        // floor is the same Signed as a kind declaration, and every contribution is honored: two
        // ecosystems needing the same host is not a conflict, and each is granted its own anyway.
        builder.DefineExtensionPoint<SourceDeclaration>(
            VocabularyPoints.Sources,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Signed,
                Wire: WireMode.Serializable));
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
