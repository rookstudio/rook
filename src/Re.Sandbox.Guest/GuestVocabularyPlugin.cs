using Re.Abi;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest;

/// <summary>Declares the platform vocabulary points inside a guest worker's plugin host so guest
/// plugins can contribute subject kinds and sources with the same policies the launcher host uses.
/// The declaration mirrors <c>Re.Host.PlatformVocabularyPlugin</c>; the host still decides trust
/// and replays honored contributions through its own vocabulary points.</summary>
internal sealed class GuestVocabularyPlugin : IPlugin
{
    internal static readonly PluginId PluginId = new("re.vocab");

    public void Configure(IPluginBuilder builder)
    {
        builder.DefineExtensionPoint<SubjectKindDeclaration>(
            VocabularyPoints.SubjectKinds,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable));

        builder.DefineExtensionPoint<SourceDeclaration>(
            VocabularyPoints.Sources,
            new ExtensionPointPolicy(
                Cardinality.Many,
                Ordering.DeclarationOrder,
                OnConflict.AllHonored,
                MinimumTrust: TrustLevel.Unsigned,
                Wire: WireMode.Serializable));
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}
