using System.Text;
using System.Text.Json;

namespace Re.Application.Diagnostics;

/// <summary>Strict reader for the closed diagnostics rule-pack schema. Unknown fields, duplicate
/// keys, comments, trailing commas, non-finite numbers, control characters and every bound are
/// refused before a pack becomes usable. Nothing in a document can name a path, command, script,
/// regular expression or network destination.</summary>
internal static class DiagnosticRulePackValidator
{
    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly Lazy<IReadOnlySet<string>> OfficialEnrolledNamespaces = new(
        LoadOfficialEnrolledNamespaces,
        LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowTrailingCommas = false,
        CommentHandling = JsonCommentHandling.Disallow,
        MaxDepth = 16,
    };

    internal static IReadOnlySet<string> EnrolledNamespaces => OfficialEnrolledNamespaces.Value;

    internal static bool TryValidate(
        string json,
        out DiagnosticRulePack? pack,
        out string? error,
        IReadOnlySet<string>? enrolledNamespaces = null)
    {
        pack = null;
        error = null;
        if (json is null)
        {
            error = "Diagnostics rule pack is missing.";
            return false;
        }

        try
        {
            if (StrictUtf8.GetByteCount(json) > DiagnosticRulePackConstants.MaxDocumentBytes)
            {
                error = $"Diagnostics rule pack exceeds the "
                    + $"{DiagnosticRulePackConstants.MaxDocumentBytes}-byte limit.";
                return false;
            }
        }
        catch (EncoderFallbackException)
        {
            error = "Diagnostics rule pack is not valid Unicode text.";
            return false;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException exception)
        {
            error = $"Diagnostics rule pack is not valid strict JSON: {exception.Message}";
            return false;
        }

        using (document)
        {
            return TryReadPack(
                document.RootElement,
                enrolledNamespaces ?? EnrolledNamespaces,
                out pack,
                out error);
        }
    }

    private static bool TryReadPack(
        JsonElement root,
        IReadOnlySet<string> enrolled,
        out DiagnosticRulePack? pack,
        out string? error)
    {
        pack = null;
        error = null;
        if (!TryReadObject(
                root,
                "rule pack",
                ["schemaVersion", "kind", "id", "version", "displayName", "namespace", "gameIds", "redact", "rules"],
                out var fields,
                out error))
        {
            return false;
        }

        if (!TryReadRequiredInt(fields, "schemaVersion", "rule pack", out var schemaVersion, out error)
            || schemaVersion != DiagnosticRulePackConstants.SchemaVersion)
        {
            error ??= $"Rule pack schemaVersion must be {DiagnosticRulePackConstants.SchemaVersion}.";
            return false;
        }

        if (!TryReadRequiredString(fields, "kind", "rule pack", out var kind, out error)
            || !string.Equals(kind, DiagnosticRulePackConstants.Kind, StringComparison.Ordinal))
        {
            error ??= $"Rule pack kind must be '{DiagnosticRulePackConstants.Kind}'.";
            return false;
        }

        if (!TryReadRequiredString(fields, "id", "rule pack", out var id, out error)
            || !IsSafePackageId(id))
        {
            error ??= "Rule pack id must be 1-64 safe ASCII characters.";
            return false;
        }

        if (!TryReadRequiredString(fields, "version", "rule pack", out var version, out error)
            || !DiagnosticVersion.IsWellFormed(version))
        {
            error ??= "Rule pack version must be a semantic version x.y.z[-prerelease] up to 64 characters.";
            return false;
        }

        if (!TryReadRequiredString(fields, "displayName", "rule pack", out var displayName, out error)
            || !IsPlainText(displayName, DiagnosticRulePackConstants.MaxDisplayNameLength))
        {
            error ??= "Rule pack displayName must be 1-120 plain-text characters.";
            return false;
        }

        if (!TryReadRequiredString(fields, "namespace", "rule pack", out var @namespace, out error)
            || !IsNamespaceSlug(@namespace))
        {
            error ??= "Rule pack namespace must be a lowercase slug of 1-32 characters.";
            return false;
        }

        var firstSegment = id.Split('.')[0];
        if (!string.Equals(firstSegment, @namespace, StringComparison.Ordinal)
            || id.Length <= @namespace.Length + 1)
        {
            error = $"Rule pack id '{id}' must begin with namespace '{@namespace}.'.";
            return false;
        }

        if (!enrolled.Contains(@namespace))
        {
            error = $"Rule pack namespace '{@namespace}' is not an enrolled revocation namespace.";
            return false;
        }

        if (!TryReadStringArray(
                fields,
                "gameIds",
                "rule pack",
                required: true,
                min: 1,
                max: DiagnosticRulePackConstants.MaxGameIds,
                out var gameIds,
                out error))
        {
            return false;
        }

        foreach (var gameId in gameIds!)
        {
            if (!DiagnosticRulePackVocabulary.IsEcosystemId(gameId))
            {
                error = $"Rule pack gameIds must be exact ecosystem ids such as 'eco:example', not '{gameId}'.";
                return false;
            }
        }

        if (!TryReadStringArray(
                fields,
                "redact",
                "rule pack",
                required: false,
                min: 0,
                max: DiagnosticRulePackConstants.MaxRedactTokens,
                out var redact,
                out error))
        {
            return false;
        }

        var redactTokens = redact ?? [];
        foreach (var token in redactTokens)
        {
            if (token.Length is < DiagnosticRulePackConstants.MinRedactLength
                or > DiagnosticRulePackConstants.MaxRedactLength
                || string.IsNullOrWhiteSpace(token)
                || HasControl(token))
            {
                error = "Rule pack redact entries must be 4-64 literal non-control characters.";
                return false;
            }
        }

        if (!fields.TryGetValue("rules", out var rulesElement)
            || rulesElement.ValueKind != JsonValueKind.Array)
        {
            error = "Rule pack rules must be an array.";
            return false;
        }

        var ruleCount = rulesElement.GetArrayLength();
        if (ruleCount is < 1 or > DiagnosticRulePackConstants.MaxRules)
        {
            error = $"Rule pack must contain 1-{DiagnosticRulePackConstants.MaxRules} rules.";
            return false;
        }

        var rules = new List<DiagnosticRule>(ruleCount);
        var emittedCodes = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var ruleElement in rulesElement.EnumerateArray())
        {
            var label = $"rule[{index}]";
            if (!TryReadRule(ruleElement, label, @namespace, out var rule, out error))
                return false;
            if (!emittedCodes.Add(rule!.Code))
            {
                error = $"Rule pack emits duplicate diagnostic code '{rule.Code}'.";
                return false;
            }
            if (rule.Code.Length > DiagnosticRulePackConstants.MaxEmittedCodeLength)
            {
                error = $"Rule code '{rule.Code}' exceeds the emitted code length limit.";
                return false;
            }
            rules.Add(rule);
            index++;
        }

        pack = new DiagnosticRulePack(
            id,
            version,
            displayName,
            @namespace,
            gameIds!,
            redactTokens,
            rules);
        return true;
    }

    private static bool TryReadRule(
        JsonElement element,
        string label,
        string @namespace,
        out DiagnosticRule? rule,
        out string? error)
    {
        rule = null;
        error = null;
        if (!TryReadObject(
                element,
                label,
                ["id", "severity", "title", "detail", "confidence", "filters", "match", "next"],
                out var fields,
                out error))
        {
            return false;
        }

        if (!TryReadRequiredString(fields, "id", label, out var id, out error)
            || !DiagnosticRulePackVocabulary.IsRuleId(id))
        {
            error ??= $"{label} id must be a lowercase slug of 1-64 characters.";
            return false;
        }

        if (!TryReadRequiredString(fields, "severity", label, out var severity, out error)
            || !DiagnosticRulePackVocabulary.Severities.Contains(severity))
        {
            error ??= $"{label} severity must be error, warning or info.";
            return false;
        }

        if (!TryReadRequiredString(fields, "title", label, out var title, out error)
            || !IsPlainText(title, DiagnosticRulePackConstants.MaxTitleLength))
        {
            error ??= $"{label} title must be 1-160 plain-text characters.";
            return false;
        }

        if (!TryReadRequiredString(fields, "detail", label, out var detail, out error)
            || !IsPlainText(detail, DiagnosticRulePackConstants.MaxDetailLength))
        {
            error ??= $"{label} detail must be 1-600 plain-text characters.";
            return false;
        }

        var confidence = 1d;
        if (fields.TryGetValue("confidence", out var confidenceElement))
        {
            if (confidenceElement.ValueKind != JsonValueKind.Number
                || !confidenceElement.TryGetDouble(out confidence)
                || !double.IsFinite(confidence)
                || confidence is < 0 or > 1)
            {
                error = $"{label} confidence must be a finite number between 0 and 1.";
                return false;
            }
        }

        DiagnosticRuleFilters? filters = null;
        if (fields.TryGetValue("filters", out var filtersElement))
        {
            if (!TryReadFilters(filtersElement, $"{label}.filters", out filters, out error))
                return false;
        }

        if (!fields.TryGetValue("match", out var matchElement)
            || matchElement.ValueKind != JsonValueKind.Array)
        {
            error = $"{label} match must be an array of clauses.";
            return false;
        }

        var clauseCount = matchElement.GetArrayLength();
        if (clauseCount is < 1 or > DiagnosticRulePackConstants.MaxClauses)
        {
            error = $"{label} match must contain 1-{DiagnosticRulePackConstants.MaxClauses} clauses.";
            return false;
        }

        var clauses = new List<DiagnosticRuleClause>(clauseCount);
        var clauseIndex = 0;
        foreach (var clauseElement in matchElement.EnumerateArray())
        {
            if (!TryReadClause(clauseElement, $"{label}.match[{clauseIndex}]", out var clause, out error))
                return false;
            clauses.Add(clause!);
            clauseIndex++;
        }

        DiagnosticRuleNext? next = null;
        if (fields.TryGetValue("next", out var nextElement))
        {
            if (!TryReadNext(nextElement, $"{label}.next", out next, out error))
                return false;
        }

        rule = new DiagnosticRule(
            id,
            @namespace + "." + id,
            severity,
            title,
            detail,
            confidence,
            filters,
            clauses,
            next);
        return true;
    }

    private static bool TryReadFilters(
        JsonElement element,
        string label,
        out DiagnosticRuleFilters? filters,
        out string? error)
    {
        filters = null;
        error = null;
        if (!TryReadObject(
                element,
                label,
                ["loaders", "sides", "os", "arch", "gameVersions", "sourceKinds", "levels"],
                out var fields,
                out error))
        {
            return false;
        }

        if (!TryReadFilterArray(
                fields, "loaders", label, 1, DiagnosticRulePackConstants.MaxFilterValues,
                DiagnosticRulePackVocabulary.IsLoaderToken, out var loaders, out error)
            || !TryReadFilterArray(
                fields, "sides", label, 1, 2,
                value => DiagnosticRulePackVocabulary.Sides.Contains(value), out var sides, out error)
            || !TryReadFilterArray(
                fields, "os", label, 1, 6,
                value => DiagnosticRulePackVocabulary.Os.Contains(value), out var os, out error)
            || !TryReadFilterArray(
                fields, "arch", label, 1, 4,
                value => DiagnosticRulePackVocabulary.Arch.Contains(value), out var arch, out error)
            || !TryReadFilterArray(
                fields, "gameVersions", label, 1, DiagnosticRulePackConstants.MaxFilterValues,
                DiagnosticRulePackVocabulary.IsGameVersionToken, out var gameVersions, out error)
            || !TryReadFilterArray(
                fields, "sourceKinds", label, 1, 5,
                value => DiagnosticRulePackVocabulary.SourceKinds.Contains(value),
                out var sourceKinds, out error)
            || !TryReadFilterArray(
                fields, "levels", label, 1, 6,
                value => DiagnosticRulePackVocabulary.Levels.Contains(value), out var levels, out error))
        {
            return false;
        }

        filters = new DiagnosticRuleFilters(
            loaders,
            sides,
            os,
            arch,
            gameVersions,
            sourceKinds,
            levels);
        return true;
    }

    private static bool TryReadFilterArray(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        string label,
        int min,
        int max,
        Func<string, bool> validate,
        out IReadOnlyList<string>? values,
        out string? error)
    {
        values = null;
        error = null;
        if (!fields.TryGetValue(name, out var element))
            return true;
        if (!TryReadStringArray(
                fields, name, label, required: false, min, max, out values, out error))
        {
            return false;
        }
        foreach (var value in values!)
        {
            if (!validate(value))
            {
                error = $"{label}.{name} contains invalid value '{value}'.";
                return false;
            }
        }
        return true;
    }

    private static bool TryReadClause(
        JsonElement element,
        string label,
        out DiagnosticRuleClause? clause,
        out string? error)
    {
        clause = null;
        error = null;
        if (!TryReadObject(element, label, ["all"], out var fields, out error))
            return false;
        if (!fields.TryGetValue("all", out var allElement)
            || allElement.ValueKind != JsonValueKind.Array)
        {
            error = $"{label}.all must be an array of literal atoms.";
            return false;
        }

        var count = allElement.GetArrayLength();
        if (count is < 1 or > DiagnosticRulePackConstants.MaxAtoms)
        {
            error = $"{label}.all must contain 1-{DiagnosticRulePackConstants.MaxAtoms} atoms.";
            return false;
        }

        var atoms = new List<DiagnosticRuleAtom>(count);
        var index = 0;
        foreach (var atomElement in allElement.EnumerateArray())
        {
            if (!TryReadAtom(atomElement, $"{label}.all[{index}]", out var atom, out error))
                return false;
            atoms.Add(atom!);
            index++;
        }

        clause = new DiagnosticRuleClause(atoms);
        return true;
    }

    private static bool TryReadAtom(
        JsonElement element,
        string label,
        out DiagnosticRuleAtom? atom,
        out string? error)
    {
        atom = null;
        error = null;
        if (!TryReadObject(element, label, ["literal", "ignoreCase"], out var fields, out error))
            return false;

        if (!fields.TryGetValue("literal", out var literalElement)
            || literalElement.ValueKind != JsonValueKind.String)
        {
            error = $"{label}.literal must be a string.";
            return false;
        }

        var literal = literalElement.GetString()!;
        if (literal.Length is < 1 or > DiagnosticRulePackConstants.MaxLiteralLength
            || string.IsNullOrWhiteSpace(literal)
            || HasControl(literal))
        {
            error = $"{label}.literal must be 1-64 characters of non-control text with a non-blank value.";
            return false;
        }

        var ignoreCase = false;
        if (fields.TryGetValue("ignoreCase", out var ignoreElement))
        {
            if (ignoreElement.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                error = $"{label}.ignoreCase must be a boolean.";
                return false;
            }
            ignoreCase = ignoreElement.GetBoolean();
        }

        atom = new DiagnosticRuleAtom(literal, ignoreCase);
        return true;
    }

    private static bool TryReadNext(
        JsonElement element,
        string label,
        out DiagnosticRuleNext? next,
        out string? error)
    {
        next = null;
        error = null;
        if (!TryReadObject(element, label, ["kind", "sourceKind"], out var fields, out error))
            return false;
        if (!TryReadRequiredString(fields, "kind", label, out var kind, out error)
            || !DiagnosticRuleNext.Kinds.Contains(kind))
        {
            error ??= $"{label}.kind must be a closed action kind.";
            return false;
        }

        string? sourceKind = null;
        if (fields.TryGetValue("sourceKind", out var sourceElement))
        {
            if (sourceElement.ValueKind != JsonValueKind.String)
            {
                error = $"{label}.sourceKind must be a string.";
                return false;
            }
            sourceKind = sourceElement.GetString();
        }

        if (string.Equals(kind, DiagnosticRuleNext.ViewSource, StringComparison.Ordinal))
        {
            if (sourceKind is null || !DiagnosticRulePackVocabulary.SourceKinds.Contains(sourceKind))
            {
                error = $"{label}.sourceKind is required for view-source and must be a text source kind.";
                return false;
            }
        }
        else if (sourceKind is not null)
        {
            error = $"{label}.sourceKind is only allowed for view-source.";
            return false;
        }

        next = new DiagnosticRuleNext(kind, sourceKind);
        return true;
    }

    private static bool TryReadObject(
        JsonElement element,
        string label,
        IReadOnlyList<string> allowed,
        out Dictionary<string, JsonElement> fields,
        out string? error)
    {
        fields = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        error = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            error = $"{label} must be a JSON object.";
            return false;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allowedSet = new HashSet<string>(allowed, StringComparer.Ordinal);
        foreach (var property in element.EnumerateObject())
        {
            if (!seen.Add(property.Name))
            {
                error = $"{label} contains duplicate property '{property.Name}'.";
                return false;
            }
            if (!allowedSet.Contains(property.Name))
            {
                error = $"{label} contains unknown property '{property.Name}'.";
                return false;
            }
            fields[property.Name] = property.Value;
        }

        return true;
    }

    private static bool TryReadStringArray(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        string label,
        bool required,
        int min,
        int max,
        out IReadOnlyList<string>? values,
        out string? error)
    {
        values = null;
        error = null;
        if (!fields.TryGetValue(name, out var element))
        {
            if (required)
            {
                error = $"{label} is missing required property '{name}'.";
                return false;
            }
            return true;
        }
        if (element.ValueKind != JsonValueKind.Array)
        {
            error = $"{label}.{name} must be an array.";
            return false;
        }

        var count = element.GetArrayLength();
        if (count < min || count > max)
        {
            error = $"{label}.{name} must contain {min}-{max} entries.";
            return false;
        }

        var result = new List<string>(count);
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                error = $"{label}.{name} entries must be strings.";
                return false;
            }
            var text = item.GetString()!;
            if (HasControl(text))
            {
                error = $"{label}.{name} entries must not contain control characters.";
                return false;
            }
            result.Add(text);
        }
        values = result;
        return true;
    }

    private static bool TryReadRequiredString(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        string label,
        out string value,
        out string? error)
    {
        value = string.Empty;
        error = null;
        if (!fields.TryGetValue(name, out var element))
        {
            error = $"{label} is missing required property '{name}'.";
            return false;
        }
        if (element.ValueKind != JsonValueKind.String)
        {
            error = $"{label}.{name} must be a string.";
            return false;
        }
        value = element.GetString()!;
        if (HasControl(value))
        {
            error = $"{label}.{name} must not contain control characters.";
            return false;
        }
        return true;
    }

    private static bool TryReadRequiredInt(
        IReadOnlyDictionary<string, JsonElement> fields,
        string name,
        string label,
        out int value,
        out string? error)
    {
        value = 0;
        error = null;
        if (!fields.TryGetValue(name, out var element))
        {
            error = $"{label} is missing required property '{name}'.";
            return false;
        }
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out value))
        {
            error = $"{label}.{name} must be an integer.";
            return false;
        }
        return true;
    }

    private static bool HasControl(string? value) =>
        value is not null && value.Any(char.IsControl);

    private static bool IsPlainText(string? value, int maxLength) =>
        value is { Length: > 0 }
        && value.Length <= maxLength
        && !string.IsNullOrWhiteSpace(value)
        && !HasControl(value);

    private static bool IsSafePackageId(string? id) =>
        id is { Length: > 0 and <= DiagnosticRulePackConstants.MaxIdLength }
        && char.IsAsciiLetterOrDigit(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static bool IsNamespaceSlug(string? value) =>
        value is { Length: > 0 and <= 32 }
        && (char.IsAsciiLetterLower(value[0]) || char.IsAsciiDigit(value[0]))
        && value.All(character => char.IsAsciiLetterLower(character)
            || char.IsAsciiDigit(character)
            || character == '-');

    private static IReadOnlySet<string> LoadOfficialEnrolledNamespaces()
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        using var stream = typeof(DiagnosticRulePackValidator).Assembly
            .GetManifestResourceStream("Re.Application.official-enrollment.json");
        if (stream is null)
            return result;
        try
        {
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("domains", out var domains)
                || domains.ValueKind != JsonValueKind.Array)
            {
                return result;
            }
            foreach (var domain in domains.EnumerateArray())
            {
                if (!domain.TryGetProperty("namespaces", out var namespaces)
                    || namespaces.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }
                foreach (var item in namespaces.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String && item.GetString() is { Length: > 0 } name)
                        result.Add(name);
                }
            }
        }
        catch (JsonException)
        {
            result.Clear();
        }
        return result;
    }
}
