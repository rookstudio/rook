using Re.Localization;
using Re.Localization.Toolchain;

namespace Re.Localization.Tool;

/// <summary>Author-facing command-line entry point over the neutral localization toolchain
/// operations: validate, check, format, extract, export, coverage, diff, merge and offline
/// file/cache translate. The deterministic fake provider is available only through the explicit
/// test-only <c>--fake-for-tests</c> mode and never produces publishable or reviewed output.</summary>
public static class Program
{
    /// <summary>Runs one CLI command and returns a process exit code.</summary>
    public static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            PrintUsage();
            return 2;
        }

        try
        {
            return args[0] switch
            {
                "validate" => RunValidate(args[1..]),
                "check" => RunCheck(args[1..]),
                "format" => RunFormat(args[1..]),
                "extract" => RunExtract(args[1..]),
                "export" => RunExport(args[1..]),
                "coverage" => RunCoverage(args[1..]),
                "diff" => RunDiff(args[1..]),
                "merge" => RunMerge(args[1..]),
                "translate" => RunTranslate(args[1..]),
                _ => PrintUsageAndReturn(),
            };
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or InvalidOperationException)
        {
            Console.Error.WriteLine($"localization-tool: {exception.Message}");
            return 1;
        }
    }

    private static int RunValidate(string[] args)
    {
        if (args.Length != 1 || !IsPathToken(args[0]))
        {
            return PrintUsageAndReturn();
        }

        var catalog = ReadCatalog(args[0]);
        if (catalog is null)
        {
            return 1;
        }

        var result = catalog.IsSourceCatalog
            ? ToolchainValidator.ValidateSourceCatalog(catalog)
            : ToolchainValidator.ValidateCatalog(catalog);
        if (!result.IsValid)
        {
            PrintDiagnostics(result.Diagnostics);
            return 1;
        }

        Console.WriteLine($"valid {catalog.Locale} {catalog.ContentHash} messages={catalog.Messages.Count}");
        return 0;
    }

    private static int RunCheck(string[] args)
    {
        if (args.Length != 2 || !IsPathToken(args[0]) || !IsPathToken(args[1]))
        {
            return PrintUsageAndReturn();
        }

        var source = ReadCatalog(args[0]);
        var overlay = ReadCatalog(args[1]);
        if (source is null || overlay is null)
        {
            return 1;
        }

        var result = ToolchainValidator.ValidateOverlay(source, overlay);
        if (!result.IsValid)
        {
            PrintDiagnostics(result.Diagnostics);
            return 1;
        }

        Console.WriteLine($"valid overlay {overlay.Locale} for {source.Locale} {source.ContentHash}");
        return 0;
    }

    private static int RunFormat(string[] args)
    {
        var format = CatalogFormat.Pretty;
        string? output = null;
        var input = string.Empty;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--pretty":
                    format = CatalogFormat.Pretty;
                    break;
                case "--canonical":
                    format = CatalogFormat.Canonical;
                    break;
                case "--output":
                    if (!TryReadOptionValue(args, ref index, out var outputValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    output = outputValue;
                    break;
                default:
                    if (!IsPathToken(args[index]) || input.Length > 0)
                    {
                        return PrintUsageAndReturn();
                    }

                    input = args[index];
                    break;
            }
        }

        if (input.Length == 0)
        {
            return PrintUsageAndReturn();
        }

        var result = CatalogFormatter.Reformat(File.ReadAllBytes(input), format);
        if (!result.IsSuccess)
        {
            PrintDiagnostics(result.Diagnostics);
            return 1;
        }

        WriteOutput(result.Value!, output, "formatted");
        return 0;
    }

    private static int RunExtract(string[] args)
    {
        string? output = null;
        var input = string.Empty;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--output":
                    if (!TryReadOptionValue(args, ref index, out var outputValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    output = outputValue;
                    break;
                default:
                    if (!IsPathToken(args[index]) || input.Length > 0)
                    {
                        return PrintUsageAndReturn();
                    }

                    input = args[index];
                    break;
            }
        }

        if (input.Length == 0)
        {
            return PrintUsageAndReturn();
        }

        var catalog = ReadCatalog(input);
        if (catalog is null)
        {
            return 1;
        }

        var extracted = TranslationUnitExtractor.Extract(catalog);
        if (!extracted.IsSuccess)
        {
            PrintDiagnostics(extracted.Diagnostics);
            return 1;
        }

        var bytes = TranslationUnitJson.FormatExtractedUnits(extracted.Value!);
        if (output is not null)
        {
            File.WriteAllBytes(output, bytes);
            Console.WriteLine($"wrote {output} ({extracted.Value!.Units.Count} units)");
        }
        else
        {
            Console.OpenStandardOutput().Write(bytes);
        }

        return 0;
    }

    private static int RunExport(string[] args)
    {
        string? sourcePath = null;
        string? locale = null;
        string? glossaryPath = null;
        string? contextPath = null;
        string? output = null;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--source":
                    if (!TryReadOptionValue(args, ref index, out var sourceValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    sourcePath = sourceValue;
                    break;
                case "--locale":
                    if (!TryReadOptionValue(args, ref index, out var localeValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    locale = localeValue;
                    break;
                case "--glossary":
                    if (!TryReadOptionValue(args, ref index, out var glossaryValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    glossaryPath = glossaryValue;
                    break;
                case "--context":
                    if (!TryReadOptionValue(args, ref index, out var contextValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    contextPath = contextValue;
                    break;
                case "--output":
                    if (!TryReadOptionValue(args, ref index, out var outputValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    output = outputValue;
                    break;
                default:
                    return PrintUsageAndReturn();
            }
        }

        if (sourcePath is null || locale is null)
        {
            return PrintUsageAndReturn();
        }

        var source = ReadCatalog(sourcePath);
        if (source is null)
        {
            return 1;
        }

        TranslationGlossary? glossary = null;
        if (glossaryPath is not null)
        {
            var parsedGlossary = OfflineTranslationMetadata.ParseGlossaryUtf8(File.ReadAllBytes(glossaryPath));
            if (!parsedGlossary.IsSuccess)
            {
                PrintDiagnostics(parsedGlossary.Diagnostics);
                return 1;
            }

            glossary = parsedGlossary.Value;
        }

        TranslationContext? context = null;
        if (contextPath is not null)
        {
            var parsedContext = OfflineTranslationMetadata.ParseContextUtf8(File.ReadAllBytes(contextPath));
            if (!parsedContext.IsSuccess)
            {
                PrintDiagnostics(parsedContext.Diagnostics);
                return 1;
            }

            context = parsedContext.Value;
        }

        var exported = OfflineTranslationWorkflow.ExportRequestJson(source, locale, glossary, context);
        if (!exported.IsSuccess)
        {
            PrintDiagnostics(exported.Diagnostics);
            return 1;
        }

        WriteOutput(exported.Value!, output, "exported");
        return 0;
    }

    private static int RunCoverage(string[] args)
    {
        string? sourcePath = null;
        string? requiredRaw = null;
        var overlayPaths = new List<string>();
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--source":
                    if (!TryReadOptionValue(args, ref index, out var sourceValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    sourcePath = sourceValue;
                    break;
                case "--overlay":
                    if (!TryReadOptionValue(args, ref index, out var overlayValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    overlayPaths.Add(overlayValue);
                    break;
                case "--required":
                    if (!TryReadOptionValue(args, ref index, out var requiredValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    requiredRaw = requiredValue;
                    break;
                default:
                    return PrintUsageAndReturn();
            }
        }

        if (sourcePath is null)
        {
            return PrintUsageAndReturn();
        }

        var source = ReadCatalog(sourcePath);
        if (source is null)
        {
            return 1;
        }

        var overlays = new List<LocalizationCatalog>();
        foreach (var path in overlayPaths)
        {
            var overlay = ReadCatalog(path);
            if (overlay is null)
            {
                return 1;
            }

            overlays.Add(overlay);
        }

        string[]? required = null;
        if (requiredRaw is not null)
        {
            required = requiredRaw.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        }

        var report = CoverageChecker.Check(source, overlays, required);
        Console.WriteLine($"source {report.SourceLocale} {report.SourceHash}");
        Console.WriteLine(report.RequiredLocales.Count == 0
            ? "required -"
            : $"required {string.Join(",", report.RequiredLocales)}");
        foreach (var locale in report.Locales)
        {
            Console.WriteLine(
                $"locale {locale.Locale} required={Bool(locale.IsRequired)} exists={Bool(locale.Exists)} "
                + $"fresh={Bool(locale.IsFresh)} covered={locale.CoveredKeyCount}/{locale.SourceKeyCount}");
            if (locale.MissingKeys.Count > 0)
            {
                Console.WriteLine($"  missing {string.Join(",", locale.MissingKeys)}");
            }

            foreach (var diagnostic in locale.Diagnostics)
            {
                Console.WriteLine($"  diagnostic {FormatDiagnostic(diagnostic)}");
            }
        }

        foreach (var diagnostic in report.Diagnostics)
        {
            Console.WriteLine($"diagnostic {FormatDiagnostic(diagnostic)}");
        }

        Console.WriteLine($"complete={Bool(report.IsComplete)}");
        return report.IsComplete ? 0 : 1;
    }

    private static int RunDiff(string[] args)
    {
        if (args.Length == 3 && args[0] == "--overlays")
        {
            if (!IsPathToken(args[1]) || !IsPathToken(args[2]))
            {
                return PrintUsageAndReturn();
            }

            var previous = ReadCatalog(args[1]);
            var current = ReadCatalog(args[2]);
            if (previous is null || current is null)
            {
                return 1;
            }

            var revision = OverlayDiffer.DiffOverlays(previous, current);
            Console.WriteLine(
                $"overlay {revision.Locale} sourceHashChanged={Bool(revision.SourceHashChanged)} "
                + $"unchanged={revision.UnchangedCount}");
            foreach (var change in revision.Added)
            {
                Console.WriteLine($"added {change.Key}={change.CurrentMessage}");
            }

            foreach (var change in revision.Removed)
            {
                Console.WriteLine($"removed {change.Key}");
            }

            foreach (var change in revision.Changed)
            {
                Console.WriteLine($"changed {change.Key}: {change.PreviousMessage} -> {change.CurrentMessage}");
            }

            PrintDiagnostics(revision.Diagnostics);
            return revision.Diagnostics.Count == 0 ? 0 : 1;
        }

        if (args.Length != 2 || !IsPathToken(args[0]) || !IsPathToken(args[1]))
        {
            return PrintUsageAndReturn();
        }

        var source = ReadCatalog(args[0]);
        var overlay = ReadCatalog(args[1]);
        if (source is null || overlay is null)
        {
            return 1;
        }

        var diff = OverlayDiffer.Diff(source, overlay);
        Console.WriteLine(
            $"source {diff.SourceLocale} {diff.SourceHash}\n"
            + $"overlay {diff.Locale} sourceHash={diff.OverlaySourceHash ?? "none"} "
            + $"fresh={Bool(diff.IsFresh)} applicable={Bool(diff.IsApplicable)}");
        Console.WriteLine(diff.MissingKeys.Count == 0
            ? "missing -"
            : $"missing {string.Join(",", diff.MissingKeys)}");
        Console.WriteLine(diff.ExtraKeys.Count == 0
            ? "extra -"
            : $"extra {string.Join(",", diff.ExtraKeys)}");
        Console.WriteLine(diff.UntranslatedKeys.Count == 0
            ? "untranslated -"
            : $"untranslated {string.Join(",", diff.UntranslatedKeys)}");
        PrintDiagnostics(diff.Diagnostics);
        return diff.IsApplicable ? 0 : 1;
    }

    private static int RunMerge(string[] args)
    {
        string? sourcePath = null;
        string? basePath = null;
        string? overridesPath = null;
        string? output = null;
        var format = CatalogFormat.Pretty;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--source":
                    if (!TryReadOptionValue(args, ref index, out var sourceValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    sourcePath = sourceValue;
                    break;
                case "--base":
                    if (!TryReadOptionValue(args, ref index, out var baseValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    basePath = baseValue;
                    break;
                case "--overrides":
                    if (!TryReadOptionValue(args, ref index, out var overridesValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    overridesPath = overridesValue;
                    break;
                case "--output":
                    if (!TryReadOptionValue(args, ref index, out var outputValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    output = outputValue;
                    break;
                case "--pretty":
                    format = CatalogFormat.Pretty;
                    break;
                case "--canonical":
                    format = CatalogFormat.Canonical;
                    break;
                default:
                    return PrintUsageAndReturn();
            }
        }

        if (sourcePath is null || overridesPath is null)
        {
            return PrintUsageAndReturn();
        }

        var source = ReadCatalog(sourcePath);
        var baseOverlay = basePath is null ? null : ReadCatalog(basePath);
        var overrides = ReadCatalog(overridesPath);
        if (source is null || overrides is null || (basePath is not null && baseOverlay is null))
        {
            return 1;
        }

        var result = HumanOverrideMerger.Merge(source, baseOverlay, overrides);
        if (!result.IsSuccess)
        {
            PrintDiagnostics(result.Diagnostics);
            return 1;
        }

        WriteOutput(CatalogFormatter.FormatUtf8(result.Value!, format), output, "merged");
        return 0;
    }

    private static int RunTranslate(string[] args)
    {
        string? sourcePath = null;
        string? locale = null;
        string? responsePath = null;
        string? cachePath = null;
        string? glossaryPath = null;
        string? contextPath = null;
        string? overridesPath = null;
        string? output = null;
        var format = CatalogFormat.Pretty;
        var fakeForTests = false;
        for (var index = 0; index < args.Length; index++)
        {
            switch (args[index])
            {
                case "--source":
                    if (!TryReadOptionValue(args, ref index, out var sourceValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    sourcePath = sourceValue;
                    break;
                case "--locale":
                    if (!TryReadOptionValue(args, ref index, out var localeValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    locale = localeValue;
                    break;
                case "--response":
                    if (!TryReadOptionValue(args, ref index, out var responseValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    responsePath = responseValue;
                    break;
                case "--cache":
                    if (!TryReadOptionValue(args, ref index, out var cacheValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    cachePath = cacheValue;
                    break;
                case "--glossary":
                    if (!TryReadOptionValue(args, ref index, out var glossaryValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    glossaryPath = glossaryValue;
                    break;
                case "--context":
                    if (!TryReadOptionValue(args, ref index, out var contextValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    contextPath = contextValue;
                    break;
                case "--overrides":
                    if (!TryReadOptionValue(args, ref index, out var overridesValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    overridesPath = overridesValue;
                    break;
                case "--output":
                    if (!TryReadOptionValue(args, ref index, out var outputValue))
                    {
                        return PrintUsageAndReturn();
                    }

                    output = outputValue;
                    break;
                case "--pretty":
                    format = CatalogFormat.Pretty;
                    break;
                case "--canonical":
                    format = CatalogFormat.Canonical;
                    break;
                case "--fake-for-tests":
                    fakeForTests = true;
                    break;
                default:
                    return PrintUsageAndReturn();
            }
        }

        if (sourcePath is null || locale is null)
        {
            return PrintUsageAndReturn();
        }

        if (fakeForTests)
        {
            if (responsePath is not null
                || cachePath is not null
                || glossaryPath is not null
                || contextPath is not null
                || overridesPath is not null)
            {
                Console.Error.WriteLine(
                    "localization-tool: --fake-for-tests is a test-only mode and cannot be combined with response, cache, glossary, context or overrides.");
                return 2;
            }

            var fakeSource = ReadCatalog(sourcePath);
            if (fakeSource is null)
            {
                return 1;
            }

            var fakeResult = TranslationPipeline.Translate(
                fakeSource,
                locale,
                new DeterministicFakeTranslationProvider(),
                provenanceKind: TranslationProvenanceKind.MachineProvisional);
            if (!fakeResult.IsSuccess)
            {
                PrintDiagnostics(fakeResult.Diagnostics);
                return 1;
            }

            var fakeBytes = CatalogFormatter.FormatUtf8(fakeResult.Value!, format);
            Console.Error.WriteLine(
                "warning: --fake-for-tests emits provisional test-only fixture data that is not publishable.");
            if (output is null)
            {
                Console.OpenStandardOutput().Write(fakeBytes);
            }
            else
            {
                File.WriteAllBytes(output, fakeBytes);
                Console.WriteLine($"wrote {output} (test-only fake, not publishable)");
            }

            return 0;
        }

        var source = ReadCatalog(sourcePath);
        if (source is null)
        {
            return 1;
        }

        TranslationResponse? response = null;
        if (responsePath is not null)
        {
            var parsedResponse = TranslationResponse.ParseUtf8(File.ReadAllBytes(responsePath));
            if (!parsedResponse.IsSuccess)
            {
                PrintDiagnostics(parsedResponse.Diagnostics);
                return 1;
            }

            response = parsedResponse.Value;
        }

        OfflineTranslationCache? cache = null;
        if (cachePath is not null)
        {
            if (File.Exists(cachePath))
            {
                var parsedCache = OfflineTranslationCache.ParseUtf8(File.ReadAllBytes(cachePath));
                if (!parsedCache.IsSuccess)
                {
                    PrintDiagnostics(parsedCache.Diagnostics);
                    return 1;
                }

                cache = parsedCache.Value;
            }
            else
            {
                cache = OfflineTranslationCache.Empty;
            }
        }

        TranslationGlossary? glossary = null;
        if (glossaryPath is not null)
        {
            var parsedGlossary = OfflineTranslationMetadata.ParseGlossaryUtf8(File.ReadAllBytes(glossaryPath));
            if (!parsedGlossary.IsSuccess)
            {
                PrintDiagnostics(parsedGlossary.Diagnostics);
                return 1;
            }

            glossary = parsedGlossary.Value;
        }

        TranslationContext? context = null;
        if (contextPath is not null)
        {
            var parsedContext = OfflineTranslationMetadata.ParseContextUtf8(File.ReadAllBytes(contextPath));
            if (!parsedContext.IsSuccess)
            {
                PrintDiagnostics(parsedContext.Diagnostics);
                return 1;
            }

            context = parsedContext.Value;
        }

        LocalizationCatalog? overrides = null;
        if (overridesPath is not null)
        {
            overrides = ReadCatalog(overridesPath);
            if (overrides is null)
            {
                return 1;
            }
        }

        var outcome = OfflineTranslationWorkflow.Translate(
            source,
            locale,
            response,
            cache,
            glossary,
            context,
            overrides);
        if (!outcome.IsSuccess)
        {
            PrintDiagnostics(outcome.Diagnostics);
            return 1;
        }

        if (cachePath is not null)
        {
            File.WriteAllBytes(cachePath, outcome.Value!.Cache.SerializeUtf8());
        }

        var bytes = CatalogFormatter.FormatUtf8(
            outcome.Value!.Overlay,
            format);
        WriteOutput(bytes, output, overrides is not null ? "merged" : "translated");
        return 0;
    }

    private static LocalizationCatalog? ReadCatalog(string path)
    {
        var result = CatalogFormatter.ParseUtf8(File.ReadAllBytes(path));
        if (!result.IsSuccess)
        {
            PrintDiagnostics(result.Diagnostics);
            return null;
        }

        return result.Value;
    }

    private static bool TryReadOptionValue(string[] args, ref int index, out string value)
    {
        value = string.Empty;
        if (index + 1 >= args.Length)
        {
            return false;
        }

        var candidate = args[index + 1];
        if (candidate.Length == 0 || candidate.StartsWith("--", StringComparison.Ordinal))
        {
            return false;
        }

        value = candidate;
        index++;
        return true;
    }

    private static bool IsPathToken(string value) =>
        value.Length > 0 && !value.StartsWith("--", StringComparison.Ordinal);

    private static void PrintDiagnostics(IReadOnlyList<ToolchainDiagnostic> diagnostics)
    {
        foreach (var diagnostic in diagnostics)
        {
            Console.Error.WriteLine($"diagnostic {FormatDiagnostic(diagnostic)}");
        }
    }

    private static string FormatDiagnostic(ToolchainDiagnostic diagnostic)
    {
        var suffix = string.Empty;
        if (diagnostic.Key is not null)
        {
            suffix += $" key={diagnostic.Key}";
        }

        if (diagnostic.Argument is not null)
        {
            suffix += $" argument={diagnostic.Argument}";
        }

        if (diagnostic.Locale is not null)
        {
            suffix += $" locale={diagnostic.Locale}";
        }

        if (diagnostic.SourceCode is not null)
        {
            suffix += $" core={diagnostic.SourceCode}";
        }

        return $"{diagnostic.Code}: {diagnostic.Message}{suffix}";
    }

    private static void WriteOutput(byte[] bytes, string? output, string verb)
    {
        if (output is null)
        {
            Console.OpenStandardOutput().Write(bytes);
            return;
        }

        File.WriteAllBytes(output, bytes);
        Console.WriteLine($"wrote {output} ({verb})");
    }

    private static string Bool(bool value) => value ? "true" : "false";

    private static int PrintUsageAndReturn()
    {
        PrintUsage();
        return 2;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine(
            """
            usage: Re.Localization.Tool <command> [options]
              validate <catalog.json>
              check <source.json> <overlay.json>
              format <catalog.json> [--pretty|--canonical] [--output <path>]
              extract <source.json> [--output <path>]
              export --source <source.json> --locale <tag> [--glossary <path>] [--context <path>] [--output <path>]
              coverage --source <source.json> [--overlay <overlay.json>]... [--required <de,fr>]
              diff <source.json> <overlay.json>
              diff --overlays <previous.json> <current.json>
              merge --source <source.json> [--base <overlay.json>] --overrides <human.json> [--pretty|--canonical] [--output <path>]
              translate --source <source.json> --locale <tag> [--response <path>] [--cache <path>] [--glossary <path>] [--context <path>] [--overrides <human.json>] [--pretty|--canonical] [--output <path>]
              translate --source <source.json> --locale <tag> --fake-for-tests [--pretty|--canonical] [--output <path>]
            """);
    }
}
