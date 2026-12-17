using Re.Product.Api;

namespace Rook.Desktop.Core.Consent;

/// <summary>Semantic presentation of one declared effect. The kind token is a stable lowercase
/// identifier and carries no command-line or prose instructions.</summary>
public sealed record EffectPresentation(
    EffectKind Kind,
    string KindToken,
    string Scope,
    string? Detail)
{
    /// <summary>Maps one declared effect to its semantic presentation.</summary>
    public static EffectPresentation From(Effect effect)
    {
        ArgumentNullException.ThrowIfNull(effect);
        var redacted = ApiRedaction.RedactText(effect.Detail ?? string.Empty);
        return new EffectPresentation(
            effect.Kind,
            effect.Kind.ToString().ToLowerInvariant(),
            effect.Scope,
            string.IsNullOrEmpty(effect.Detail) ? null : redacted);
    }
}

/// <summary>Semantic presentation of a typed host next-action token, preserving the structured
/// subject/operation/parameters instead of an argument vector.</summary>
public sealed record NextActionPresentation(
    string Kind,
    string? Subject,
    string? OperationId,
    IReadOnlyDictionary<string, string> Parameters)
{
    /// <summary>Maps one typed next action, redacting parameter values.</summary>
    public static NextActionPresentation From(NextAction action)
    {
        ArgumentNullException.ThrowIfNull(action);
        var redacted = ApiRedaction.Redact(action);
        return new NextActionPresentation(
            redacted.Kind,
            redacted.Subject,
            redacted.OperationId,
            redacted.Parameters ?? new Dictionary<string, string>(StringComparer.Ordinal));
    }
}
