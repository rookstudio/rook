namespace Re.Localization.Toolchain.Internal;

internal static class TranslationInputValidator
{
    internal static void ValidateGlossary(
        TranslationGlossary? glossary,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        if (glossary is null)
        {
            return;
        }

        if (glossary.Terms is null)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidGlossary,
                "Glossary terms must not be null.");
            return;
        }

        var maxTerms = limits.EffectiveMaxGlossaryTerms;
        var totalTerms = glossary.Terms.Count;
        if (totalTerms > maxTerms)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.LimitExceeded,
                $"Glossary has {totalTerms} terms; the limit is {maxTerms}.");
        }

        var termLength = limits.EffectiveMaxGlossaryTermLength;
        var count = Math.Min(totalTerms, maxTerms);
        for (var index = 0; index < count; index++)
        {
            var term = glossary.Terms[index];
            if (term is null)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidGlossary,
                    "Glossary must not contain null terms.");
                continue;
            }

            ValidateGlossaryText(term.Source, "source", termLength, required: true, diagnostics);
            ValidateGlossaryText(term.Target, "target", termLength, required: true, diagnostics);
            if (term.Note is not null)
            {
                ValidateGlossaryText(term.Note, "note", termLength, required: false, diagnostics);
            }
        }
    }

    internal static void ValidateContext(
        TranslationContext? context,
        ToolchainLimits limits,
        DiagnosticBag diagnostics)
    {
        if (context is null)
        {
            return;
        }

        var maxLength = limits.EffectiveMaxContextLength;
        long total = 0;
        if (!ValidateContextField(context.ModuleId, "moduleId", maxLength, ref total, diagnostics)
            || !ValidateContextField(context.Surface, "surface", maxLength, ref total, diagnostics)
            || !ValidateContextField(context.Tone, "tone", maxLength, ref total, diagnostics)
            || !ValidateContextField(context.Description, "description", maxLength, ref total, diagnostics))
        {
            return;
        }

        if (context.Notes is null)
        {
            return;
        }

        var maxNotes = limits.EffectiveMaxContextNotes;
        var noteCount = context.Notes.Count;
        if (noteCount > maxNotes)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.LimitExceeded,
                $"Context has {noteCount} notes; the limit is {maxNotes}.");
            return;
        }

        for (var index = 0; index < noteCount; index++)
        {
            var note = context.Notes[index];
            if (note is null)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidContext,
                    "Context notes must not contain null entries.");
                continue;
            }

            if (note.Length > maxLength || total + note.Length > maxLength)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.LimitExceeded,
                    $"Context text length exceeds the limit of {maxLength} characters.");
                return;
            }

            total += note.Length;
            ValidateText(note, "note", maxLength, required: false, ToolchainDiagnosticCode.InvalidContext, diagnostics);
        }
    }

    private static bool ValidateContextField(
        string? value,
        string field,
        int maxLength,
        ref long total,
        DiagnosticBag diagnostics)
    {
        if (value is null)
        {
            return true;
        }

        if (value.Length > maxLength || total + value.Length > maxLength)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.LimitExceeded,
                $"Context text length exceeds the limit of {maxLength} characters.");
            return false;
        }

        total += value.Length;
        ValidateText(value, field, maxLength, required: false, ToolchainDiagnosticCode.InvalidContext, diagnostics);
        return true;
    }

    private static void ValidateGlossaryText(
        string? value,
        string field,
        int maxLength,
        bool required,
        DiagnosticBag diagnostics) =>
        ValidateText(value, field, maxLength, required, ToolchainDiagnosticCode.InvalidGlossary, diagnostics);

    private static void ValidateText(
        string? value,
        string field,
        int maxLength,
        bool required,
        ToolchainDiagnosticCode code,
        DiagnosticBag diagnostics)
    {
        if (value is null)
        {
            if (required)
            {
                diagnostics.Add(code, $"{field} must not be null.");
            }

            return;
        }

        if (required && value.Length == 0)
        {
            diagnostics.Add(code, $"{field} must not be empty.");
            return;
        }

        if (value.Length > maxLength)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.LimitExceeded,
                $"{field} length {value.Length} exceeds the limit of {maxLength} characters.");
            return;
        }

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (character is '\n' or '\t')
            {
                continue;
            }

            if (char.IsControl(character) || character is '\u2028' or '\u2029')
            {
                diagnostics.Add(code, $"{field} contains a forbidden control character.");
                return;
            }

            if (IsBidiControl(character))
            {
                diagnostics.Add(code, $"{field} contains a forbidden bidirectional control character.");
                return;
            }

            if (character is '<' or '>')
            {
                diagnostics.Add(code, $"{field} contains forbidden markup characters '<' or '>'.");
                return;
            }

            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                {
                    diagnostics.Add(code, $"{field} contains an unpaired UTF-16 surrogate.");
                    return;
                }

                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                diagnostics.Add(code, $"{field} contains an unpaired UTF-16 surrogate.");
                return;
            }
        }
    }

    private static bool IsBidiControl(char character) =>
        character is '\u200e' or '\u200f' or '\u061c'
        || character is >= '\u202a' and <= '\u202e'
        || character is >= '\u2066' and <= '\u2069';
}
