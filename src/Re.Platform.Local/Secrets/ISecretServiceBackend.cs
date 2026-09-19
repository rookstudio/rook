using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("Re.Platform.Local.Tests")]

namespace Re.Platform.Local.Secrets;

internal interface ISecretServiceBackend
{
    Task StoreAsync(string id, string value, CancellationToken ct);

    Task<string?> LookupAsync(string id, CancellationToken ct);

    Task<bool> DeleteAsync(string id, CancellationToken ct);
}
