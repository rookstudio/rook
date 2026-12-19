using Re.Localization.Toolchain.Internal;

namespace Re.Localization.Toolchain;

/// <summary>Segments a validated ICU message template into its structured part model.</summary>
public static class MessageSegmenter
{
    /// <summary>Validates and segments one message template. Malformed syntax, forbidden
    /// markup/control characters and limit violations return diagnostics and no layout.</summary>
    public static ToolchainResult<MessageLayout> Segment(string message, ToolchainLimits? limits = null)
    {
        var effective = limits ?? ToolchainLimits.Default;
        var localizationLimits = effective.EffectiveLocalization;
        var diagnostics = new DiagnosticBag(effective.EffectiveMaxDiagnostics);

        if (message is null)
        {
            diagnostics.Add(
                ToolchainDiagnosticCode.InvalidMessage,
                "Message text must not be null.");
            return ToolchainResult<MessageLayout>.Failure(diagnostics.ToList());
        }

        var validation = MessageFormatter.Validate(message, localizationLimits);
        foreach (var diagnostic in validation.Diagnostics)
        {
            diagnostics.Add(new ToolchainDiagnostic(
                ToolchainDiagnosticCode.InvalidMessage,
                diagnostic.Message,
                diagnostic.Key,
                diagnostic.Argument,
                diagnostic.Locale,
                diagnostic.Code));
        }

        if (validation.IsValid)
        {
            try
            {
                var parts = TemplateParser.Parse(message, localizationLimits);
                return ToolchainResult<MessageLayout>.Success(TemplateParser.BuildLayout(parts));
            }
            catch (TemplateParseException exception)
            {
                diagnostics.Add(
                    ToolchainDiagnosticCode.InvalidMessage,
                    $"Message could not be segmented: {exception.Message}");
            }
        }

        return ToolchainResult<MessageLayout>.Failure(diagnostics.ToList());
    }
}
