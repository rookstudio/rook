using System.Buffers;
using System.Collections.ObjectModel;
using System.Text.Json;
using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Strict JSON codecs for glossary and context metadata files used by the offline
/// translation request/response workflow. Both accept canonical or pretty JSON and fail closed on
/// unknown/duplicate fields, wrong kinds, malformed text and configured size bounds.</summary>
public static class OfflineTranslationMetadata
{
    private static readonly HashSet<string> AllowedGlossaryRootFields = new(StringComparer.Ordinal)
    {
        "format",
        "terms",
    };

    private static readonly HashSet<string> AllowedGlossaryTermFields = new(StringComparer.Ordinal)
    {
        "source",
        "target",
        "note",
    };

    private static readonly HashSet<string> AllowedContextFields = new(StringComparer.Ordinal)
    {
        "format",
        "moduleId",
        "surface",
        "tone",
        "description",
        "notes",
    };

    /// <summary>Parses a glossary JSON document ({ format: 1, terms: [...] }).</summary>
    public static ToolchainResult<TranslationGlossary> ParseGlossaryUtf8(
        ReadOnlyMemory<byte> utf8Json,
        ToolchainLimits? limits = null)
    {
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        using var document = OfflineJson.ParseDocument(
            utf8Json,
            effective,
            "Glossary",
            diagnostics,
            ToolchainDiagnosticCode.InvalidGlossary);
        if (document is null)
        {
            return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
        }

        try
        {
            return ParseGlossaryRoot(document.RootElement, effective, diagnostics);
        }
        catch (Exception exception) when (OfflineJson.IsDecodeFailure(exception))
        {
            OfflineJson.AddDecodeFailure(
                "Glossary",
                diagnostics,
                ToolchainDiagnosticCode.InvalidGlossary);
            return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
        }
    }

    private static ToolchainResult<TranslationGlossary> ParseGlossaryRoot(
        JsonElement rootElement,
        ToolchainLimits effective,
        DiagnosticBag diagnostics)
    {
        if (!OfflineJson.ReadObjectFields(
                rootElement,
                AllowedGlossaryRootFields,
                "Glossary",
                diagnostics,
                ToolchainDiagnosticCode.InvalidGlossary,
                out var root))
        {
            return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
        }

        if (!OfflineJson.TryReadFormat(
                root,
                "Glossary",
                diagnostics,
                ToolchainDiagnosticCode.InvalidGlossary))
        {
            return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
        }

        if (!root.TryGetValue("terms", out var termsElement))
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidGlossary,
                "Glossary requires a 'terms' field.");
            return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
        }

        if (termsElement.ValueKind != JsonValueKind.Array)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidGlossary,
                "Glossary field 'terms' must be a JSON array.");
            return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
        }

        var maxTerms = effective.EffectiveMaxGlossaryTerms;
        var terms = new List<GlossaryTerm>();
        var count = 0;
        foreach (var element in termsElement.EnumerateArray())
        {
            count++;
            if (count > maxTerms)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.LimitExceeded,
                    $"Glossary contains more than {maxTerms} terms.");
                return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
            }

            if (!OfflineJson.ReadObjectFields(
                    element,
                    AllowedGlossaryTermFields,
                    "Glossary term",
                    diagnostics,
                    ToolchainDiagnosticCode.InvalidGlossary,
                    out var termFields))
            {
                return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
            }

            if (!OfflineJson.TryReadRequiredString(termFields, "source", "Glossary term", diagnostics, ToolchainDiagnosticCode.InvalidGlossary, out var source)
                || !OfflineJson.TryReadRequiredString(termFields, "target", "Glossary term", diagnostics, ToolchainDiagnosticCode.InvalidGlossary, out var target)
                || !OfflineJson.TryReadOptionalString(termFields, "note", "Glossary term", diagnostics, ToolchainDiagnosticCode.InvalidGlossary, out var note))
            {
                return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
            }

            terms.Add(new GlossaryTerm(source!, target!, note));
        }

        var glossary = new TranslationGlossary(new ReadOnlyCollection<GlossaryTerm>(terms.ToArray()));
        TranslationInputValidator.ValidateGlossary(glossary, effective, diagnostics);
        if (diagnostics.HasDiagnostics)
        {
            return ToolchainResult<TranslationGlossary>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<TranslationGlossary>.Success(glossary);
    }

    /// <summary>Formats a glossary as deterministic canonical JSON.</summary>
    public static byte[] SerializeGlossaryUtf8(TranslationGlossary glossary)
    {
        ArgumentNullException.ThrowIfNull(glossary);
        if (glossary.Terms is null)
        {
            throw new ArgumentException("Glossary terms must not be null.", nameof(glossary));
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, OfflineJson.CreateWriterOptions(indented: false)))
        {
            writer.WriteStartObject();
            writer.WriteNumber("format", 1);
            writer.WriteStartArray("terms");
            foreach (var term in glossary.Terms)
            {
                writer.WriteStartObject();
                writer.WriteString("source", term.Source);
                writer.WriteString("target", term.Target);
                if (term.Note is not null)
                {
                    writer.WriteString("note", term.Note);
                }

                writer.WriteEndObject();
            }

            writer.WriteEndArray();
            writer.WriteEndObject();
        }

        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>Parses a context JSON document ({ format: 1, moduleId?, surface?, tone?,
    /// description?, notes? }).</summary>
    public static ToolchainResult<TranslationContext> ParseContextUtf8(
        ReadOnlyMemory<byte> utf8Json,
        ToolchainLimits? limits = null)
    {
        var effective = limits ?? ToolchainLimits.Default;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);
        using var document = OfflineJson.ParseDocument(
            utf8Json,
            effective,
            "Context",
            diagnostics,
            ToolchainDiagnosticCode.InvalidContext);
        if (document is null)
        {
            return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
        }

        try
        {
            return ParseContextRoot(document.RootElement, effective, diagnostics);
        }
        catch (Exception exception) when (OfflineJson.IsDecodeFailure(exception))
        {
            OfflineJson.AddDecodeFailure(
                "Context",
                diagnostics,
                ToolchainDiagnosticCode.InvalidContext);
            return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
        }
    }

    private static ToolchainResult<TranslationContext> ParseContextRoot(
        JsonElement contextElement,
        ToolchainLimits effective,
        DiagnosticBag diagnostics)
    {
        if (!OfflineJson.ReadObjectFields(
                contextElement,
                AllowedContextFields,
                "Context",
                diagnostics,
                ToolchainDiagnosticCode.InvalidContext,
                out var fields))
        {
            return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
        }

        if (!OfflineJson.TryReadFormat(
                fields,
                "Context",
                diagnostics,
                ToolchainDiagnosticCode.InvalidContext))
        {
            return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
        }

        if (!OfflineJson.TryReadOptionalString(fields, "moduleId", "Context", diagnostics, ToolchainDiagnosticCode.InvalidContext, out var moduleId)
            || !OfflineJson.TryReadOptionalString(fields, "surface", "Context", diagnostics, ToolchainDiagnosticCode.InvalidContext, out var surface)
            || !OfflineJson.TryReadOptionalString(fields, "tone", "Context", diagnostics, ToolchainDiagnosticCode.InvalidContext, out var tone)
            || !OfflineJson.TryReadOptionalString(fields, "description", "Context", diagnostics, ToolchainDiagnosticCode.InvalidContext, out var description))
        {
            return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
        }

        IReadOnlyList<string>? notes = null;
        if (fields.TryGetValue("notes", out var notesElement))
        {
            if (notesElement.ValueKind != JsonValueKind.Array)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidContext,
                    "Context field 'notes' must be a JSON array.");
                return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
            }

            var maxNotes = effective.EffectiveMaxContextNotes;
            var values = new List<string>();
            var count = 0;
            foreach (var element in notesElement.EnumerateArray())
            {
                count++;
                if (count > maxNotes)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.LimitExceeded,
                        $"Context contains more than {maxNotes} notes.");
                    return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
                }

                if (element.ValueKind != JsonValueKind.String)
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.InvalidContext,
                        "Context notes must be strings.");
                    return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
                }

                var note = element.GetString() ?? string.Empty;
                if (OfflineJson.ContainsUnpairedSurrogate(note))
                {
                    diagnostics.Add(
                        ToolchainDiagnosticCode.InvalidContext,
                        "Context note contains invalid Unicode string data.");
                    return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
                }

                values.Add(note);
            }

            notes = new ReadOnlyCollection<string>(values.ToArray());
        }

        var context = new TranslationContext(moduleId, surface, tone, description, notes);
        TranslationInputValidator.ValidateContext(context, effective, diagnostics);
        if (diagnostics.HasDiagnostics)
        {
            return ToolchainResult<TranslationContext>.Failure(diagnostics.ToList());
        }

        return ToolchainResult<TranslationContext>.Success(context);
    }

    /// <summary>Formats context metadata as deterministic canonical JSON.</summary>
    public static byte[] SerializeContextUtf8(TranslationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer, OfflineJson.CreateWriterOptions(indented: false)))
        {
            WriteContext(writer, context);
        }

        return buffer.WrittenSpan.ToArray();
    }

    internal static void WriteContext(Utf8JsonWriter writer, TranslationContext context)
    {
        writer.WriteStartObject();
        writer.WriteNumber("format", 1);
        if (context.ModuleId is not null)
        {
            writer.WriteString("moduleId", context.ModuleId);
        }

        if (context.Surface is not null)
        {
            writer.WriteString("surface", context.Surface);
        }

        if (context.Tone is not null)
        {
            writer.WriteString("tone", context.Tone);
        }

        if (context.Description is not null)
        {
            writer.WriteString("description", context.Description);
        }

        if (context.Notes is not null)
        {
            OfflineJson.WriteStringArray(writer, "notes", context.Notes);
        }

        writer.WriteEndObject();
    }

    internal static void WriteGlossary(Utf8JsonWriter writer, TranslationGlossary glossary)
    {
        writer.WriteStartObject();
        writer.WriteNumber("format", 1);
        writer.WriteStartArray("terms");
        foreach (var term in glossary.Terms)
        {
            writer.WriteStartObject();
            writer.WriteString("source", term.Source);
            writer.WriteString("target", term.Target);
            if (term.Note is not null)
            {
                writer.WriteString("note", term.Note);
            }

            writer.WriteEndObject();
        }

        writer.WriteEndArray();
        writer.WriteEndObject();
    }
}
