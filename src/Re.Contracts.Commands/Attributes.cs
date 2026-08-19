using Re.Abi;

namespace Re.Contracts.Commands;

/// <summary>Declares a property as a positional argument. Applied to a property of a command's
/// <c>TIn</c> record; the declaration builder reads it to build the <see cref="ParamDeclaration"/>.
/// A <see cref="Position"/> of zero with no sibling explicitly-positioned argument means "order of
/// declaration" — the builder assigns declaration indexes.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class ArgumentAttribute : Attribute
{
    /// <summary>Declares a positional argument with a wire name.</summary>
    /// <param name="name">The wire name, kebab-case (e.g. <c>instance-id</c>).</param>
    /// <param name="position">Zero-based argument index; <c>0</c> default means declaration order.</param>
    /// <param name="required">Whether the argument is mandatory.</param>
    /// <param name="help">Help text for surfaces.</param>
    public ArgumentAttribute(string name, int position = 0, bool required = true, string? help = null)
    {
        Name = name;
        Position = position;
        Required = required;
        Help = help;
    }

    /// <summary>The wire name (kebab-case), e.g. <c>instance-id</c>.</summary>
    public string Name { get; }

    /// <summary>Zero-based argument index; <c>0</c> default means declaration order.</summary>
    public int Position { get; init; }

    /// <summary>Whether the argument is mandatory.</summary>
    public bool Required { get; }

    /// <summary>Help text for surfaces.</summary>
    public string? Help { get; }
}

/// <summary>Declares a property as a named option taking a value (<c>--name value</c>).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class OptionAttribute : Attribute
{
    /// <summary>Declares a value-taking option.</summary>
    /// <param name="name">The long name including dashes (e.g. <c>--version</c>).</param>
    /// <param name="shortName">The short alias including dash (e.g. <c>-v</c>), or null.</param>
    /// <param name="required">Whether the option is mandatory.</param>
    /// <param name="help">Help text for surfaces.</param>
    public OptionAttribute(string name, string? shortName = null, bool required = false, string? help = null)
    {
        LongName = name;
        ShortName = shortName;
        Required = required;
        Help = help;
    }

    /// <summary>The long name including dashes (e.g. <c>--version</c>).</summary>
    public string LongName { get; }

    /// <summary>The short alias including dash (e.g. <c>-v</c>), or null.</summary>
    public string? ShortName { get; }

    /// <summary>Whether the option is mandatory.</summary>
    public bool Required { get; }

    /// <summary>Help text for surfaces.</summary>
    public string? Help { get; }
}

/// <summary>Declares a boolean property as a named switch (<c>--force</c>), no value.</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class FlagAttribute : Attribute
{
    /// <summary>Declares a boolean switch.</summary>
    /// <param name="name">The long name including dashes (e.g. <c>--force</c>).</param>
    /// <param name="shortName">The short alias including dash (e.g. <c>-f</c>), or null.</param>
    /// <param name="help">Help text for surfaces.</param>
    public FlagAttribute(string name, string? shortName = null, string? help = null)
    {
        LongName = name;
        ShortName = shortName;
        Help = help;
    }

    /// <summary>The long name including dashes (e.g. <c>--force</c>).</summary>
    public string LongName { get; }

    /// <summary>The short alias including dash (e.g. <c>-f</c>), or null.</summary>
    public string? ShortName { get; }

    /// <summary>Help text for surfaces.</summary>
    public string? Help { get; }
}

/// <summary>Declares that the property's value can be completed by an <see cref="ICompletionSource"/>.
/// The provider type's identity and its sibling dependencies ride in the <see cref="ParamDeclaration"/>;
/// its per-command <see cref="Config"/> is stored in the host's command registry (not serializable,
/// so it stays out of the declaration).</summary>
[AttributeUsage(AttributeTargets.Property)]
public sealed class CompleterAttribute : Attribute
{
    /// <summary>Declares the completion provider for the property.</summary>
    /// <param name="completerType">A type implementing <see cref="ICompletionSource"/>.</param>
    public CompleterAttribute(Type completerType)
    {
        CompleterType = completerType;
    }

    /// <summary>The completion provider type; must implement <see cref="ICompletionSource"/>.</summary>
    public Type CompleterType { get; }

    /// <summary>Per-command configuration handed to the provider in
    /// <see cref="CompletionRequest.Config"/> (e.g. <c>EnabledFilter.Disabled</c>). Not part of the
    /// JSON-serializable declaration.</summary>
    public object? Config { get; set; }

    /// <summary>Wire names of sibling parameters whose already-bound values the provider needs.</summary>
    public string[]? Dependencies { get; set; }
}