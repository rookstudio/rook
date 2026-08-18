namespace Re.Contracts.Games;

/// <summary>Identifies a game definition contributed to the platform, e.g. <c>minecraft</c> or
/// <c>terraria</c>. Convention: lowercase, dots and hyphens only. Deliberately defined by
/// <c>Re.Contracts.Games</c> rather than the ABI — the ABI stays game-agnostic (§12.1).</summary>
public readonly record struct GameId(string Value)
{
    /// <inheritdoc />
    public override string ToString() => Value;
}

/// <summary>Contribution to the <c>re.games/definitions</c> extension point: a game the platform
/// can launch instances of. A plugin (game package) contributes one per title it supports.
/// This minimal v0.2 shape carries identity only — content kinds and layout factory arrive with
/// the instances/content contract packages in a later slice. Immutable positional record, wire-first.</summary>
public sealed record GameDefinition(GameId Id, string DisplayName);