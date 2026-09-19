using Re.Platform.Local.Secrets;

namespace Re.Platform.Local.Tests.Secrets;

internal sealed class FakeSecretServiceBackend : ISecretServiceBackend
{
    private readonly Dictionary<string, string> _values = [];

    public Exception? Failure { get; set; }

    public int LookupCount { get; private set; }

    public Task StoreAsync(string id, string value, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfFailed();
        _values.Add(id, value);
        return Task.CompletedTask;
    }

    public Task<string?> LookupAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfFailed();
        LookupCount++;
        return Task.FromResult(_values.GetValueOrDefault(id));
    }

    public Task<bool> DeleteAsync(string id, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ThrowIfFailed();
        return Task.FromResult(_values.Remove(id));
    }

    private void ThrowIfFailed()
    {
        if (Failure is not null)
            throw Failure;
    }
}
