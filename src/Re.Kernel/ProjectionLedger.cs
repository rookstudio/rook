using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>A durable, best-effort record that a given target, projected from a given recipe, hashed
/// to a canonical tree digest. It accelerates a projection's satisfaction check: a recorded digest
/// the visible tree still hashes to is a match without reopening a single source archive.
///
/// <para>It is never authority — the promise carries the recipe, so recovery needs nothing here —
/// and it may only ever short-circuit to a match: an absent, stale, or unreadable record costs one
/// full verification, never correctness. It lives beside the journal rather than in it because a
/// lost record is a slower launch, not a broken invariant, so it need not share the journal's
/// write-ahead guarantees.</para></summary>
internal sealed class ProjectionLedger
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string? _directory;

    /// <summary>Opens the ledger over <paramref name="directory"/>. A null directory makes every
    /// record a no-op and every lookup a miss, so a realm without one simply always verifies in
    /// full — the fail-safe default.</summary>
    public ProjectionLedger(string? directory)
    {
        _directory = directory;
        if (_directory is not null)
            Directory.CreateDirectory(_directory);
    }

    /// <summary>The digest recorded for exactly this target and promise, or null when none is held.
    /// The stored target and promise are checked against the query so a key collision or a target
    /// re-projected under a newer promise reads as a miss rather than a wrong answer.</summary>
    public async Task<string?> RecordedDigestAsync(
        string target, Fingerprint promise, CancellationToken ct)
    {
        if (_directory is null)
            return null;

        Record? record;
        try
        {
            await using var file = new FileStream(
                RecordPath(target), FileMode.Open, FileAccess.Read, FileShare.Read,
                1 << 12, useAsync: true);
            record = await JsonSerializer.DeserializeAsync<Record>(file, Json, ct);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            // An unreadable or malformed record is a miss, so a corrupt ledger degrades to a full
            // verification rather than a refused launch.
            return null;
        }

        return record is not null
            && string.Equals(record.Target, target, StringComparison.Ordinal)
            && string.Equals(record.Promise, promise.Value, StringComparison.Ordinal)
            ? record.Digest
            : null;
    }

    /// <summary>Records the canonical digest for this target and promise, replacing any earlier one.
    /// A record that will not persist is dropped silently: the accelerator has no say over
    /// correctness, so it never turns a good projection into a failure.</summary>
    public async Task RecordAsync(
        string target, Fingerprint promise, string digest, CancellationToken ct)
    {
        if (_directory is null)
            return;

        var path = RecordPath(target);
        var pending = path + ".re-pending";
        try
        {
            await using (var file = new FileStream(
                pending, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 12, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                    file, new Record(target, promise.Value, digest), Json, ct);
                await file.FlushAsync(ct);
                file.Flush(flushToDisk: true);
            }

            File.Move(pending, path, overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(pending);
            }
            catch (IOException)
            {
                // A leftover pending file is noise the next record overwrites, not a failure.
            }
        }
    }

    /// <summary>Every target a record is currently held for, so a caller can re-resolve each and
    /// collect the records whose target is gone. A record whose file is unreadable or malformed is
    /// skipped rather than yielded — the same miss-not-fail stance <see cref="RecordedDigestAsync"/>
    /// takes — because a ledger that cannot be swept cleanly is still only a slower launch. A null
    /// directory yields nothing.</summary>
    public async IAsyncEnumerable<string> EnumerateTargetsAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        if (_directory is null)
            yield break;

        foreach (var path in Directory.EnumerateFiles(_directory, "*.json"))
        {
            ct.ThrowIfCancellationRequested();

            Record? record = null;
            try
            {
                await using var file = new FileStream(
                    path, FileMode.Open, FileAccess.Read, FileShare.Read,
                    1 << 12, useAsync: true);
                record = await JsonSerializer.DeserializeAsync<Record>(file, Json, ct);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
            {
                // A record we cannot read cannot be re-resolved, so a sweep skips it rather than
                // treating an unreadable file as either live or orphaned.
            }

            if (record is not null)
                yield return record.Target;
        }
    }

    /// <summary>Deletes the record held for this target, if any. Best-effort and idempotent: a
    /// record that will not delete is left in place, because the accelerator has no say over
    /// correctness and a stale record only ever costs a future full verification.</summary>
    public void Prune(string target)
    {
        if (_directory is null)
            return;

        try
        {
            File.Delete(RecordPath(target));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A record that resists deletion is left in place; it stays a harmless accelerator.
        }
    }

    private string RecordPath(string target) => Path.Combine(
        _directory!,
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(target))) + ".json");

    private sealed record Record(string Target, string Promise, string Digest);
}
