namespace Re.Localization;

internal static class LocalizationRules
{
    internal static bool ValidateKey(
        string? key,
        LocalizationLimits limits,
        List<LocalizationDiagnostic> diagnostics)
    {
        if (string.IsNullOrEmpty(key))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidKey,
                "Message key must not be empty.",
                Key: key));
            return false;
        }

        if (key.Length > limits.MaxKeyLength)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidKey,
                $"Message key length {key.Length} exceeds the limit of {limits.MaxKeyLength} characters.",
                Key: key));
            return false;
        }

        var segments = key.Split('.');
        if (segments.Length > limits.MaxKeySegments)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidKey,
                $"Message key has {segments.Length} segments; the limit is {limits.MaxKeySegments}.",
                Key: key));
            return false;
        }

        foreach (var segment in segments)
        {
            if (segment.Length == 0 || segment.Length > limits.MaxSegmentLength)
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidKey,
                    $"Each message key segment must be 1-{limits.MaxSegmentLength} characters.",
                    Key: key));
                return false;
            }

            if (!char.IsAsciiLetter(segment[0]))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidKey,
                    $"Message key segment '{segment}' must start with an ASCII letter.",
                    Key: key));
                return false;
            }

            foreach (var character in segment)
            {
                if (!char.IsAsciiLetterOrDigit(character) && character is not ('_' or '-'))
                {
                    diagnostics.Add(new LocalizationDiagnostic(
                        LocalizationDiagnosticCode.InvalidKey,
                        $"Message key segment '{segment}' contains an unsupported character.",
                        Key: key));
                    return false;
                }
            }
        }

        return true;
    }

    internal static bool ContainsUnpairedSurrogate(string value)
    {
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (char.IsHighSurrogate(character))
            {
                if (index + 1 >= value.Length || !char.IsLowSurrogate(value[index + 1]))
                {
                    return true;
                }

                index++;
            }
            else if (char.IsLowSurrogate(character))
            {
                return true;
            }
        }

        return false;
    }

    internal static bool TryNormalizeProvenance(
        TranslationProvenance? input,
        LocalizationLimits limits,
        List<LocalizationDiagnostic> diagnostics,
        string? locale,
        out TranslationProvenance? normalized)
    {
        normalized = null;
        if (input is null)
        {
            return true;
        }

        var start = diagnostics.Count;
        if (!Enum.IsDefined(input.Kind))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidProvenance,
                "Provenance kind is not defined.",
                Locale: locale));
            return false;
        }

        var requiresMachineFields = input.Kind is TranslationProvenanceKind.MachineProvisional
            or TranslationProvenanceKind.MachineReviewed;
        ValidateMetadata(
            input.Provider,
            "provider",
            requiresMachineFields,
            limits,
            locale,
            diagnostics);
        ValidateMetadata(
            input.Model,
            "model",
            requiresMachineFields,
            limits,
            locale,
            diagnostics);
        ValidateMetadata(
            input.Version,
            "version",
            requiresMachineFields,
            limits,
            locale,
            diagnostics);

        string? sourceHash = null;
        if (input.SourceHash is not null)
        {
            if (!LocalizationHash.TryNormalize(input.SourceHash, out var normalizedHash))
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidSourceHash,
                    $"Source hash '{input.SourceHash}' is not in 'sha256:<64 hex>' form.",
                    Locale: locale));
            }
            else
            {
                sourceHash = normalizedHash;
            }
        }

        if (diagnostics.Count != start)
        {
            return false;
        }

        normalized = new TranslationProvenance(
            input.Kind,
            input.Provider,
            input.Model,
            input.Version,
            sourceHash);
        return true;
    }

    private static void ValidateMetadata(
        string? value,
        string fieldName,
        bool required,
        LocalizationLimits limits,
        string? locale,
        List<LocalizationDiagnostic> diagnostics)
    {
        if (value is null)
        {
            if (required)
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidProvenance,
                    $"Machine provenance requires a '{fieldName}' value.",
                    Locale: locale));
            }

            return;
        }

        if (value.Length == 0 || string.IsNullOrWhiteSpace(value))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidProvenance,
                $"Provenance '{fieldName}' must not be empty.",
                Locale: locale));
            return;
        }

        if (value.Length > limits.MaxProvenanceFieldLength)
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidProvenance,
                $"Provenance '{fieldName}' exceeds the limit of {limits.MaxProvenanceFieldLength} characters.",
                Locale: locale));
            return;
        }

        if (ContainsUnpairedSurrogate(value))
        {
            diagnostics.Add(new LocalizationDiagnostic(
                LocalizationDiagnosticCode.InvalidProvenance,
                $"Provenance '{fieldName}' contains an unpaired UTF-16 surrogate.",
                Locale: locale));
            return;
        }

        foreach (var character in value)
        {
            if (char.IsControl(character) || character is '\u2028' or '\u2029')
            {
                diagnostics.Add(new LocalizationDiagnostic(
                    LocalizationDiagnosticCode.InvalidProvenance,
                    $"Provenance '{fieldName}' contains a control character.",
                    Locale: locale));
                return;
            }
        }
    }
}
