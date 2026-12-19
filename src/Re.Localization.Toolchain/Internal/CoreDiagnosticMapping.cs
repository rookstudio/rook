namespace Re.Localization.Toolchain.Internal;

internal static class CoreDiagnosticMapping
{
    internal static ToolchainDiagnostic ToCatalog(LocalizationDiagnostic diagnostic) =>
        new(
            ToolchainDiagnosticCode.InvalidCatalog,
            diagnostic.Message,
            diagnostic.Key,
            diagnostic.Argument,
            diagnostic.Locale,
            diagnostic.Code);

    internal static ToolchainDiagnostic? ToOverlay(
        LocalizationDiagnostic diagnostic,
        LocalizationCatalog source,
        LocalizationCatalog overlay,
        bool includeKeySet)
    {
        if (diagnostic.Code == LocalizationDiagnosticCode.KeySetMismatch)
        {
            if (!includeKeySet)
            {
                return null;
            }

            if (diagnostic.Key is { } key && source.Messages.ContainsKey(key) && !overlay.Messages.ContainsKey(key))
            {
                return new ToolchainDiagnostic(
                    ToolchainDiagnosticCode.MissingKey,
                    diagnostic.Message,
                    key,
                    diagnostic.Argument,
                    diagnostic.Locale,
                    diagnostic.Code);
            }

            return new ToolchainDiagnostic(
                ToolchainDiagnosticCode.ExtraKey,
                diagnostic.Message,
                diagnostic.Key,
                diagnostic.Argument,
                diagnostic.Locale,
                diagnostic.Code);
        }

        var code = diagnostic.Code switch
        {
            LocalizationDiagnosticCode.MissingProvenance => ToolchainDiagnosticCode.MissingProvenance,
            LocalizationDiagnosticCode.InvalidProvenance => ToolchainDiagnosticCode.InvalidProvenance,
            LocalizationDiagnosticCode.MissingSourceHash => ToolchainDiagnosticCode.MissingSourceHash,
            LocalizationDiagnosticCode.InvalidSourceHash => ToolchainDiagnosticCode.InvalidSourceHash,
            LocalizationDiagnosticCode.SourceHashMismatch => ToolchainDiagnosticCode.StaleSourceHash,
            LocalizationDiagnosticCode.SourceLocaleMismatch => ToolchainDiagnosticCode.SourceLocaleMismatch,
            LocalizationDiagnosticCode.ArgumentMismatch => ToolchainDiagnosticCode.ArgumentMismatch,
            LocalizationDiagnosticCode.ArgumentKindMismatch => ToolchainDiagnosticCode.ArgumentKindMismatch,
            LocalizationDiagnosticCode.ArgumentStyleMismatch => ToolchainDiagnosticCode.ArgumentStyleMismatch,
            LocalizationDiagnosticCode.SelectOptionMismatch => ToolchainDiagnosticCode.SelectOptionMismatch,
            LocalizationDiagnosticCode.PluralOptionMismatch => ToolchainDiagnosticCode.ExplicitPluralBranchMismatch,
            LocalizationDiagnosticCode.UnsupportedLocale => ToolchainDiagnosticCode.UnsupportedLocale,
            LocalizationDiagnosticCode.InvalidLocale => ToolchainDiagnosticCode.InvalidLocale,
            _ => ToolchainDiagnosticCode.InvalidOverlay,
        };

        return new ToolchainDiagnostic(
            code,
            diagnostic.Message,
            diagnostic.Key,
            diagnostic.Argument,
            diagnostic.Locale,
            diagnostic.Code);
    }

    internal static ToolchainDiagnostic ToTranslation(LocalizationDiagnostic diagnostic)
    {
        var code = diagnostic.Code switch
        {
            LocalizationDiagnosticCode.InvalidLocale => ToolchainDiagnosticCode.InvalidLocale,
            LocalizationDiagnosticCode.MissingProvenance => ToolchainDiagnosticCode.MissingProvenance,
            LocalizationDiagnosticCode.InvalidProvenance => ToolchainDiagnosticCode.InvalidProvenance,
            LocalizationDiagnosticCode.MissingSourceHash => ToolchainDiagnosticCode.MissingSourceHash,
            LocalizationDiagnosticCode.InvalidSourceHash => ToolchainDiagnosticCode.InvalidSourceHash,
            LocalizationDiagnosticCode.SourceHashMismatch => ToolchainDiagnosticCode.StaleSourceHash,
            LocalizationDiagnosticCode.SourceLocaleMismatch => ToolchainDiagnosticCode.SourceLocaleMismatch,
            LocalizationDiagnosticCode.MessageTooLong
                or LocalizationDiagnosticCode.TooManyMessages
                or LocalizationDiagnosticCode.TooManyArguments
                or LocalizationDiagnosticCode.TooManyBranches
                or LocalizationDiagnosticCode.NestingTooDeep
                or LocalizationDiagnosticCode.JsonTooLarge => ToolchainDiagnosticCode.LimitExceeded,
            _ => ToolchainDiagnosticCode.MalformedTranslation,
        };

        return new ToolchainDiagnostic(
            code,
            diagnostic.Message,
            diagnostic.Key,
            diagnostic.Argument,
            diagnostic.Locale,
            diagnostic.Code);
    }
}
