using System.IO.Compression;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>An <see cref="IFetcher"/> that reads one entry out of a local archive a person pointed
/// at, so bytes they already hold on disk can enter a realm the one way any bytes may: bounded to an
/// exact size, demanded through a capability, and admitted only against the digest the step promised.
///
/// <para>This is the third source family beside a network read and a projection of bytes already in
/// the realm. It exists for content that has no published address to fetch - a modpack's overrides
/// live only inside the archive the person imported - so the archive is the source and the entry
/// path is the address. It is deliberately scoped to one archive: a fetcher is created for the exact
/// file an import names, so the source it answers for is the file consent was given for, not any file
/// a step could name. A local archive has nowhere to redirect, so <see cref="Within"/> is a no-op and
/// the broker alone bounds which entries a step may read.</para></summary>
public sealed class LocalArchiveFetcher : IFetcher
{
    private readonly string _archivePath;

    /// <summary>The default effect family a local archive entry is read under.</summary>
    public const string DefaultKind = "file";

    /// <summary>Creates a fetcher over one local archive.</summary>
    /// <param name="archivePath">The archive whose entries this fetcher admits; the file an import
    /// named and consent was given for.</param>
    /// <param name="kind">The effect family, so a deployment can address a second archive source
    /// without a second implementation.</param>
    public LocalArchiveFetcher(string archivePath, string kind = DefaultKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        _archivePath = archivePath;
        Kind = kind;
    }

    /// <inheritdoc />
    public string Kind { get; }

    /// <inheritdoc />
    /// <remarks>A local archive is not redirected anywhere, so there is no reach for consent to
    /// enlarge: the same fetcher answers, and the broker bounds which entries a step may read.</remarks>
    public IFetcher Within(IReadOnlyList<string> consented) => this;

    /// <inheritdoc />
    public async Task FetchAsync(
        ICapability capability, Effect source, Stream sink, CancellationToken ct)
    {
        if (source.Kind != Kind || source.Write)
            throw new ArgumentException(
                $"fetcher '{Kind}' requires a read effect of that kind", nameof(source));
        if (source.ExactBytes is not { } exactBytes || exactBytes < 0)
            throw new CapabilityRefusedException(new Diagnostic(
                "fetch.unbounded", null, null,
                $"read of {source.Kind} '{source.Target}' declares no exact byte count"));

        CapabilityGuard.DemandExact(capability, source);

        using var archive = ZipFile.OpenRead(_archivePath);
        var entry = archive.GetEntry(source.Target)
            ?? throw new IOException(
                $"archive '{_archivePath}' has no entry '{source.Target}'");

        // The entry header declares its own length; a mismatch with the published size is refused
        // before a byte is copied, the same way a network fetch refuses a mismatched Content-Length.
        if (entry.Length != exactBytes)
        {
            var relation = entry.Length > exactBytes ? "more" : "fewer";
            throw new IOException(
                $"entry '{source.Target}' declares {entry.Length} bytes, {relation} than the "
                + $"published {exactBytes}");
        }

        await using var body = entry.Open();
        await CopyExactAsync(body, sink, exactBytes, source.Target, ct);
    }

    private static async Task CopyExactAsync(
        Stream body, Stream sink, long exactBytes, string entry, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long copied = 0;

        while (copied < exactBytes)
        {
            var wanted = (int)Math.Min(buffer.Length, exactBytes - copied);
            var read = await body.ReadAsync(buffer.AsMemory(0, wanted), ct);
            if (read == 0)
                throw new IOException(
                    $"entry '{entry}' ended after {copied} bytes; {exactBytes} were declared");

            await sink.WriteAsync(buffer.AsMemory(0, read), ct);
            copied += read;
        }

        var extra = await body.ReadAsync(buffer.AsMemory(0, 1), ct);
        if (extra != 0)
            throw new IOException($"entry '{entry}' exceeded the declared {exactBytes} bytes");
    }
}
