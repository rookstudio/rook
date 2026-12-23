namespace Re.Sandbox.Guest;

/// <summary>Shared validation for environment variable names across bootstrap snapshots and
/// guest process/session launch contracts.</summary>
internal static class GuestEnvironmentRules
{
    internal static bool IsValidKey(string? key)
    {
        if (string.IsNullOrEmpty(key) || key.Length > 128)
            return false;
        if (key[0] is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or '_'))
            return false;
        for (var index = 1; index < key.Length; index++)
        {
            var character = key[index];
            if (character is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z')
                or (>= '0' and <= '9') or '_'))
            {
                return false;
            }
        }
        return true;
    }
}
