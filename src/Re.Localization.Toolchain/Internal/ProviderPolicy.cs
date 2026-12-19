namespace Re.Localization.Toolchain.Internal;

internal static class ProviderPolicy
{
    internal const string TestOnlyPrefix = "test-only:";

    internal static bool IsTestOnly(string? provider) =>
        provider is not null && provider.StartsWith(TestOnlyPrefix, StringComparison.Ordinal);

    internal static string MarkTestOnly(string? provider)
    {
        if (string.IsNullOrEmpty(provider))
        {
            return TestOnlyPrefix + "unknown";
        }

        return IsTestOnly(provider) ? provider : TestOnlyPrefix + provider;
    }
}
