namespace Re.Localization.Toolchain;

/// <summary>Arg-kind of a typed formatting argument inside a message template.</summary>
public enum MessageFormatKind
{
    /// <summary>A bounded named-style <c>number</c> format argument.</summary>
    Number,

    /// <summary>A bounded named-style <c>date</c> format argument.</summary>
    Date,

    /// <summary>A bounded named-style <c>time</c> format argument.</summary>
    Time,

    /// <summary>A bounded named-style <c>list</c> format argument.</summary>
    List,
}

/// <summary>How one argument name is used inside a message template.</summary>
public enum MessageArgumentKind
{
    /// <summary>A bare placeholder <c>{name}</c>.</summary>
    Placeholder,

    /// <summary>A cardinal <c>plural</c> expression.</summary>
    Plural,

    /// <summary>An ordinal <c>selectordinal</c> expression.</summary>
    SelectOrdinal,

    /// <summary>A <c>select</c> expression.</summary>
    Select,

    /// <summary>A <c>number</c> formatting argument.</summary>
    Number,

    /// <summary>A <c>date</c> formatting argument.</summary>
    Date,

    /// <summary>A <c>time</c> formatting argument.</summary>
    Time,

    /// <summary>A <c>list</c> formatting argument.</summary>
    List,
}

/// <summary>One structural part of an ICU message template within the supported subset.</summary>
public abstract record MessagePart;

/// <summary>Literal text in a parsed template.</summary>
public sealed record TextPart(string Text) : MessagePart;

/// <summary>A bare placeholder expression <c>{name}</c>.</summary>
public sealed record PlaceholderPart(string Name) : MessagePart;

/// <summary>A typed formatting expression with its effective named style (including defaults).</summary>
public sealed record FormatPart(string Name, MessageFormatKind Kind, string Style) : MessagePart;

/// <summary>The plural count token <c>#</c> inside a plural or selectordinal branch.</summary>
public sealed record PluralCountPart : MessagePart;

/// <summary>One keyword or explicit <c>=N</c> branch of a plural or selectordinal expression.</summary>
/// <param name="Selector">The normalized selector: a CLDR category keyword or <c>=N</c>.</param>
/// <param name="ExplicitValue">The explicit numeric selector when the branch is <c>=N</c>;
/// otherwise <c>null</c>.</param>
/// <param name="Body">The branch body parts.</param>
public sealed record PluralBranch(string Selector, long? ExplicitValue, IReadOnlyList<MessagePart> Body);

/// <summary>One branch of a select expression.</summary>
/// <param name="Selector">The option name.</param>
/// <param name="Body">The branch body parts.</param>
public sealed record SelectBranch(string Selector, IReadOnlyList<MessagePart> Body);

/// <summary>A plural or selectordinal expression. Explicit <c>=N</c> branches are ordered by
/// numeric selector; keyword branches follow the fixed CLDR category order
/// <c>zero, one, two, few, many, other</c>. The source template text remains available on the
/// owning <see cref="TranslationUnit"/>.</summary>
/// <param name="Name">The argument name.</param>
/// <param name="IsOrdinal">True for <c>selectordinal</c>; false for cardinal <c>plural</c>.</param>
/// <param name="Branches">The deterministic branch list.</param>
public sealed record PluralPart(string Name, bool IsOrdinal, IReadOnlyList<PluralBranch> Branches) : MessagePart;

/// <summary>A select expression. Branches are ordered by selector ordinal order.</summary>
/// <param name="Name">The argument name.</param>
/// <param name="Branches">The deterministic branch list.</param>
public sealed record SelectPart(string Name, IReadOnlyList<SelectBranch> Branches) : MessagePart;

/// <summary>Structural summary of one argument name used by a message template.</summary>
/// <param name="Name">The argument name.</param>
/// <param name="Kinds">All ways the argument is used, in a fixed deterministic order.</param>
/// <param name="SelectOptions">All select branch option names, sorted ordinal.</param>
/// <param name="ExplicitPluralBranches">All explicit cardinal <c>=N</c> selectors, sorted.</param>
/// <param name="ExplicitOrdinalBranches">All explicit ordinal <c>=N</c> selectors, sorted.</param>
/// <param name="PluralCategories">Keyword branches used by cardinal plural expressions, in CLDR
/// category order.</param>
/// <param name="OrdinalCategories">Keyword branches used by selectordinal expressions, in CLDR
/// category order.</param>
public sealed record ArgumentRequirement(
    string Name,
    IReadOnlyList<MessageArgumentKind> Kinds,
    IReadOnlyList<string> SelectOptions,
    IReadOnlyList<long> ExplicitPluralBranches,
    IReadOnlyList<long> ExplicitOrdinalBranches,
    IReadOnlyList<string> PluralCategories,
    IReadOnlyList<string> OrdinalCategories);

/// <summary>Segmented form of one validated ICU message template: its ordered parts and the
/// per-argument structural summary used for parity checks.</summary>
/// <param name="Parts">The top-level message parts.</param>
/// <param name="Arguments">Per-argument requirements ordered by argument name.</param>
public sealed record MessageLayout(
    IReadOnlyList<MessagePart> Parts,
    IReadOnlyList<ArgumentRequirement> Arguments);
