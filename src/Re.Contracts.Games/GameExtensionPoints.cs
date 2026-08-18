using Re.Abi;

namespace Re.Contracts.Games;

/// <summary>Platform- and game-package-declared extension points whose contribution type is
/// <see cref="GameDefinition"/>. Static declaration points only — no implementation (§12.3).</summary>
public static class GameExtensionPoints
{
    /// <summary>Point collecting every known game: one <see cref="GameDefinition"/> per title.
    /// Renamed from <c>re.instances/games</c> (pattern: point name = contribution type pluralized).</summary>
    public static readonly ExtensionPointId Definitions = new("re.games/definitions");
}