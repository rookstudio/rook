using Re.Module.Sdk;

namespace Re.LauncherHost;

/// <summary>Host-resolved HTTP credential binding for one admitted guest module. The secret value
/// is resolved from host configuration only and never enters the guest bootstrap, configuration,
/// environment, request JSON, logs or replies.</summary>
internal sealed record GuestHttpCredentialBinding(
    string Name,
    IReadOnlySet<string> Origins,
    string Header,
    string? Prefix,
    string? Value,
    bool Optional);

/// <summary>Resolves declared <c>sandbox.grants.json</c> <c>usage: http</c> credential grants into
/// host-held bindings using only the module manifest's declared setting names and host
/// configuration. Missing required settings, non-secret-looking setting names and ambiguous
/// overlapping bindings fail closed at module session creation.</summary>
internal static class GuestHttpCredentialBindings
{
    private static readonly HashSet<string> ForbiddenHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Connection", "Content-Length", "Transfer-Encoding", "Upgrade", "Trailer",
        "TE", "Expect", "Keep-Alive", "Proxy-Authenticate", "Proxy-Authorization",
        "Proxy-Connection", "Accept-Encoding",
    };

    internal static IReadOnlyList<GuestHttpCredentialBinding> Resolve(
        ModuleSandboxGrants grants,
        IReadOnlySet<string> declaredSettings,
        IReadOnlyDictionary<string, string> configuration)
    {
        if (grants.Credentials.Count == 0)
            return [];

        var originGrants = grants.Origins
            .Where(origin => !string.IsNullOrWhiteSpace(origin.Name))
            .ToDictionary(origin => origin.Name, StringComparer.Ordinal);
        var resolved = new List<GuestHttpCredentialBinding>();
        foreach (var grant in grants.Credentials)
        {
            if (!string.Equals(grant.Usage, "http", StringComparison.Ordinal))
                continue;

            if (string.IsNullOrWhiteSpace(grant.Setting)
                || !declaredSettings.Contains(grant.Setting))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' references a host setting its manifest does not declare.");
            }

            var setting = grant.Setting;
            if (!IsValidSettingName(setting))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' references an invalid host setting name.");
            }
            if (!IsSecretSettingName(setting))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' must bind a secret-looking host setting.");
            }
            if (!IsValidHeader(grant.Header))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' has an invalid HTTP header binding.");
            }
            if (grant.Prefix is not null && !IsValidPrefix(grant.Prefix))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' has an invalid HTTP header prefix.");
            }
            if (grant.Origins.Any(origin => !originGrants.ContainsKey(origin)))
            {
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' references an unknown origin.");
            }

            if (!configuration.TryGetValue(setting, out var value)
                || string.IsNullOrWhiteSpace(value))
            {
                if (grant.Optional)
                    continue;
                throw new InvalidOperationException(
                    $"Credential grant '{grant.Name}' requires the host setting '{setting}'.");
            }
            if (value.Length > 4096 || value.Any(char.IsControl))
            {
                throw new InvalidOperationException(
                    $"The host value for credential grant '{grant.Name}' is invalid.");
            }

            resolved.Add(new GuestHttpCredentialBinding(
                grant.Name,
                grant.Origins.ToHashSet(StringComparer.Ordinal),
                grant.Header!,
                grant.Prefix,
                value,
                grant.Optional));
        }

        for (var left = 0; left < resolved.Count; left++)
        {
            for (var right = left + 1; right < resolved.Count; right++)
            {
                var a = resolved[left];
                var b = resolved[right];
                if (!string.Equals(a.Header, b.Header, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (OriginsOverlap(a.Origins, b.Origins, originGrants))
                {
                    throw new InvalidOperationException(
                        $"Credential grants '{a.Name}' and '{b.Name}' define overlapping HTTP header bindings.");
                }
            }
        }

        return resolved;
    }

    internal static bool IsSecretSettingName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;
        var upper = name.ToUpperInvariant();
        if (upper.EndsWith("_PUBLIC_KEY", StringComparison.Ordinal))
            return false;
        return upper.EndsWith("_TOKEN", StringComparison.Ordinal)
            || upper.EndsWith("_SECRET", StringComparison.Ordinal)
            || upper.EndsWith("_PASSWORD", StringComparison.Ordinal)
            || upper.EndsWith("_PASSWD", StringComparison.Ordinal)
            || upper.EndsWith("_API_KEY", StringComparison.Ordinal)
            || upper.EndsWith("_KEY", StringComparison.Ordinal)
            || upper.Contains("_TOKEN_", StringComparison.Ordinal)
            || upper.Contains("_SECRET_", StringComparison.Ordinal);
    }

    private static bool OriginsOverlap(
        IReadOnlySet<string> left,
        IReadOnlySet<string> right,
        IReadOnlyDictionary<string, SandboxOriginGrant> originGrants)
    {
        foreach (var name in left)
        {
            if (right.Contains(name))
                return true;
        }

        foreach (var leftName in left)
        {
            if (!originGrants.TryGetValue(leftName, out var leftGrant))
                continue;
            foreach (var rightName in right)
            {
                if (!originGrants.TryGetValue(rightName, out var rightGrant))
                    continue;
                if (!string.Equals(leftGrant.Host, rightGrant.Host, StringComparison.OrdinalIgnoreCase)
                    || leftGrant.Port != rightGrant.Port)
                {
                    continue;
                }
                if (PrefixesOverlap(leftGrant.PathPrefix, rightGrant.PathPrefix))
                    return true;
            }
        }
        return false;
    }

    private static bool PrefixesOverlap(string left, string right)
    {
        if (left == "/" || right == "/")
            return true;
        return PrefixContains(left, right) || PrefixContains(right, left);
    }

    private static bool PrefixContains(string path, string prefix)
    {
        if (!path.StartsWith(prefix, StringComparison.Ordinal))
            return false;
        return path.Length == prefix.Length || prefix.EndsWith('/')
            || path[prefix.Length] == '/';
    }

    private static bool IsValidHeader(string? header)
    {
        if (string.IsNullOrEmpty(header)
            || header.Length > 128
            || ForbiddenHeaders.Contains(header)
            || header.StartsWith("Content-", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        foreach (var character in header)
        {
            if (char.IsAsciiLetterOrDigit(character)
                || character is '!' or '#' or '$' or '%' or '&' or '\'' or '*' or '+'
                    or '-' or '.' or '^' or '_' or '`' or '|' or '~')
            {
                continue;
            }
            return false;
        }
        return true;
    }

    private static bool IsValidPrefix(string prefix)
    {
        if (prefix.Length > 128)
            return false;
        foreach (var character in prefix)
        {
            if (character is < ' ' or > '~')
                return false;
        }
        return true;
    }

    private static bool IsValidSettingName(string name)
    {
        if (name.Length is < 1 or > 128)
            return false;
        foreach (var character in name)
        {
            if (char.IsWhiteSpace(character) || char.IsControl(character))
                return false;
        }
        return true;
    }
}
