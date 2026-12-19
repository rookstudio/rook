using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

internal sealed class StubTranslationProvider(
    TranslationProviderResult result,
    string provider = "stub-provider",
    string model = "stub-model",
    string version = "1.0.0",
    bool testOnly = false) : ITranslationProvider
{
    public string Provider { get; } = provider;

    public string Model { get; } = model;

    public string Version { get; } = version;

    public bool IsTestOnly { get; } = testOnly;

    public int Calls { get; private set; }

    public TranslationRequest? LastRequest { get; private set; }

    public TranslationProviderResult Translate(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        LastRequest = request;
        cancellationToken.ThrowIfCancellationRequested();
        return result;
    }
}

internal sealed class ThrowingMetadataProvider : ITranslationProvider
{
    public string Provider => throw new InvalidOperationException("metadata failed");

    public string Model => "unused";

    public string Version => "unused";

    public TranslationProviderResult Translate(
        TranslationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("translate should not be reached");
}

internal sealed class ThrowingTranslationsDictionary(
    IReadOnlyDictionary<string, string> inner,
    bool throwOnKeys) : IReadOnlyDictionary<string, string>
{
    public string this[string key] => inner[key];

    public IEnumerable<string> Keys => throwOnKeys
        ? throw new InvalidOperationException("key enumeration failed")
        : inner.Keys;

    public IEnumerable<string> Values => inner.Values;

    public int Count => inner.Count;

    public bool ContainsKey(string key) => throwOnKeys ? inner.ContainsKey(key) : throw new InvalidOperationException("ContainsKey failed");

    public bool TryGetValue(string key, out string value)
    {
        if (!throwOnKeys)
        {
            throw new InvalidOperationException("TryGetValue failed");
        }

        return inner.TryGetValue(key, out value!);
    }

    public IEnumerator<KeyValuePair<string, string>> GetEnumerator() => inner.GetEnumerator();

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class ThrowingDiagnosticsList : IReadOnlyList<ToolchainDiagnostic>
{
    public ToolchainDiagnostic this[int index] => throw new InvalidOperationException("diagnostic indexer failed");

    public int Count => 1;

    public IEnumerator<ToolchainDiagnostic> GetEnumerator() =>
        throw new InvalidOperationException("diagnostic enumeration failed");

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}

internal sealed class InfiniteDiagnosticsList : IReadOnlyList<ToolchainDiagnostic>
{
    public int Moves { get; private set; }

    public ToolchainDiagnostic this[int index] => new(ToolchainDiagnosticCode.ProviderFailure, "infinite provider diagnostic");

    public int Count => int.MaxValue;

    public IEnumerator<ToolchainDiagnostic> GetEnumerator()
    {
        while (true)
        {
            Moves++;
            yield return new ToolchainDiagnostic(ToolchainDiagnosticCode.ProviderFailure, "infinite provider diagnostic");
        }
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
