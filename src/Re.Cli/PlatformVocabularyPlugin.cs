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
        // All honored: every ecosystem's kinds coexist. Trust is decided where the bytes are
        // admitted (pinned distribution refuses an unsigned package) and again at a sensitive verb;
        // a kind declaration itself is not an authorization grant, so an unsigned module in
        // permissive mode can still contribute one and have its commands diagnosed honestly.
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.SubjectKinds,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable));

        // Declaring reach buys nothing on its own — a surface still has to be told yes — so a
        // source declaration needs no publisher identity either; every contribution is honored and
        // each consumer is granted its own. Two ecosystems needing the same host is not a conflict.
        builder.DefineExtensionPoint<SourceDeclaration>(
            VocabularyPoints.Sources,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable));
    }

    /// <inheritdoc />
    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    /// <inheritdoc />
    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
