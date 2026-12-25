namespace Re.Module.Sharing.Desktop;

/// <summary>Wire and presentation bounds shared by the Sharing view model. The exchange input
/// bound is matched to the host transport so an over-limit paste is refused with a friendly,
/// explicit error instead of being silently cut or choking the text box.</summary>
internal static class SharingLimits
{
    /// <summary>Largest share-code or link text accepted through the paste field. This matches
    /// the exchange transport input guard (128K characters, 256 KiB UTF-8); larger profiles must
    /// use a .rlshare file through the picker.</summary>
    internal const int MaxPastedReference = 128 * 1024;

    /// <summary>Largest UTF-8 byte count accepted through the paste field (256 KiB).</summary>
    internal const int MaxPastedBytes = 256 * 1024;

    /// <summary>Largest provider message rendered in a banner or review error.</summary>
    internal const int MaxErrorMessage = 480;

    /// <summary>Largest profile/card name rendered in the view model.</summary>
    internal const int MaxName = 160;
}

/// <summary>Stable provider refusal raised by the sharing gateway for both thrown transport
/// failures and refusal codes.</summary>
internal sealed class ShareExchangeException(
    string code, string message, string? gameName = null, bool manageModules = false)
    : Exception(string.IsNullOrWhiteSpace(message) ? DefaultMessage(code) : message)
{
    internal string Code { get; } = code ?? string.Empty;

    internal string? GameName { get; } = gameName;

    internal bool ManageModules { get; } = manageModules;

    internal static string DefaultMessage(string? code) => code switch
    {
        "share.game-unsupported" =>
            "This profile's game needs a module that is not installed or enabled. Open Modules to install or enable it.",
        "share.invalid-profile" => "This share code or file is damaged or incomplete.",
        "share.profile-not-found" => "That shared profile was not found.",
        "share.plan-changed" => "The profile changed after review. Preview it again before importing.",
        "share.sources-not-allowed" =>
            "The import reaches sources that were not included in the reviewed preview. Preview again before importing.",
        "share.write-not-allowed" => "Writing local game files was not approved for this import.",
        "share.local-changes" =>
            "The local game target has changes an automatic update would overwrite. Update it explicitly from the game or profile.",
        "share.feed-older" => "The feed is older than the revision already applied.",
        "share.revision-conflict" => "The feed changed content without a new revision; it was not applied.",
        "share.feed-unreachable" => "The feed could not be read. Check the link or file, then try again.",
        "share.feed-identity-changed" => "The feed now belongs to a different profile or game and was not applied.",
        "share.no-feed" => "This profile has no feed to follow or sync.",
        "share.apply-failed" => "The game adapter could not apply this profile. The previous state was kept.",
        "share.auto-apply-unsupported" =>
            "This game profile does not allow background auto-apply. Use Sync now instead.",
        "share.rollback-unavailable" => "No stored generation can be restored for this profile.",
        "sharing.list-changed" =>
            "The shared profile list changed while loading. Refresh to see the current list.",
        "sharing.list-invalid" =>
            "The shared profile list returned an invalid page. Refresh to try again.",
        _ => "The sharing action could not be completed.",
    };

    internal static bool IsMissingModule(string? code) =>
        code is "share.game-unsupported" or "share.module-unsupported" or "module.not-installed";
}

internal static class SharingErrors
{
    /// <summary>Maps a provider refusal or transport exception to a single-line, user-displayable
    /// sentence. Provider refusals already carry curated text; transport errors fall back to a
    /// stable friendly sentence.</summary>
    internal static string Friendly(Exception exception, string fallback)
    {
        if (exception is ShareExchangeException refusal)
        {
            var text = Sanitize(refusal.Message);
            return text.Length > 0 ? text : ShareExchangeException.DefaultMessage(refusal.Code);
        }
        var message = Sanitize(exception.Message);
        return message.Length > 0 ? message : fallback;
    }

    internal static string ForRefusal(string? code, string? message, string fallback)
    {
        var text = Sanitize(message);
        if (text.Length > 0)
            return text;
        var mapped = ShareExchangeException.DefaultMessage(code);
        return string.IsNullOrEmpty(code) ? fallback : mapped;
    }

    internal static string Sanitize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;
        var builder = new System.Text.StringBuilder(Math.Min(value.Length, SharingLimits.MaxErrorMessage));
        var lastSpace = false;
        foreach (var character in value)
        {
            if (builder.Length >= SharingLimits.MaxErrorMessage)
                break;
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                if (!lastSpace && builder.Length > 0)
                {
                    builder.Append(' ');
                    lastSpace = true;
                }
                continue;
            }
            lastSpace = false;
            builder.Append(character);
        }
        var result = builder.ToString().Trim();
        return result.Length <= SharingLimits.MaxErrorMessage
            ? result
            : result[..(SharingLimits.MaxErrorMessage - 1)].TrimEnd() + "\u2026";
    }
}

internal static class SharingFormatting
{
    internal static string CleanName(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
            return fallback;
        var builder = new System.Text.StringBuilder(Math.Min(value.Length, SharingLimits.MaxName));
        var space = false;
        foreach (var character in value.Trim())
        {
            if (builder.Length >= SharingLimits.MaxName)
                break;
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                if (!space && builder.Length > 0)
                {
                    builder.Append(' ');
                    space = true;
                }
                continue;
            }
            space = false;
            builder.Append(character);
        }
        var result = builder.ToString().Trim();
        return result.Length == 0 ? fallback : result;
    }

    internal static string Bytes(long bytes)
    {
        if (bytes <= 0)
            return "0 B";
        if (bytes >= 1024L * 1024 * 1024)
            return (bytes / (1024.0 * 1024 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " GiB";
        if (bytes >= 1024L * 1024)
            return (bytes / (1024.0 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " MiB";
        if (bytes >= 1024)
            return (bytes / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " KiB";
        return bytes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " B";
    }

    internal static string CodeCharacters(int characters)
    {
        if (characters <= 0)
            return "0 characters";
        if (characters >= 1024 * 1024)
            return (characters / (1024.0 * 1024)).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "M characters";
        if (characters >= 1024)
            return (characters / 1024.0).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + "K characters";
        return characters.ToString(System.Globalization.CultureInfo.InvariantCulture)
            + (characters == 1 ? " character" : " characters");
    }

    internal static string ChangeVerb(string? change) => (change ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "add" => "Add",
        "update" => "Update",
        "remove" => "Remove",
        "keep" => "Keep",
        var other when other.Length > 0 => char.ToUpperInvariant(other[0]) + other[1..],
        _ => "Change",
    };

    internal static string SourceLine(ShareSourceData source)
    {
        var prefix = SharingErrors.Sanitize(source.Prefix);
        var purpose = SharingErrors.Sanitize(source.Purpose);
        if (prefix.Length == 0)
            return purpose;
        return purpose.Length == 0 ? prefix : $"{prefix} \u2014 {purpose}";
    }

    internal static string FileLine(ShareFileData file)
    {
        var name = CleanName(file.Name, "File");
        var version = string.IsNullOrWhiteSpace(file.Version) ? string.Empty : $" ({SharingErrors.Sanitize(file.Version)})";
        var parts = new List<string>(4) { ChangeVerb(file.Change), name + version };
        if (file.Size > 0)
            parts.Add(Bytes(file.Size));
        if (file.Required)
            parts.Add("required");
        if (file.Trusted)
            parts.Add("trusted");
        var line = string.Join(" \u00b7 ", parts);
        var reason = SharingErrors.Sanitize(file.Reason);
        return reason.Length == 0 ? line : $"{line} \u2014 {reason}";
    }

    internal static string LocalTime(DateTimeOffset? value)
    {
        if (value is not { } stamp)
            return string.Empty;
        try
        {
            return stamp.ToLocalTime().ToString("g", System.Globalization.CultureInfo.CurrentCulture);
        }
        catch (ArgumentOutOfRangeException)
        {
            return string.Empty;
        }
    }

    internal static string SuggestFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var builder = new System.Text.StringBuilder(Math.Min(name.Length, 80));
        foreach (var character in name)
        {
            if (builder.Length >= 80)
                break;
            builder.Append(char.IsControl(character) || char.IsWhiteSpace(character)
                ? ' '
                : invalid.Contains(character) ? '_' : character);
        }
        var stem = builder.ToString().Trim().Trim('.');
        if (stem.Length == 0)
            stem = "profile";
        return stem + ".rlshare";
    }
}
