using Re.Kernel.Contracts;
using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Re.Kernel;

/// <summary>A realm over a local directory tree: every access asks the presented handle first, all
/// path building lives here so the kernel never joins strings, and committed bytes go through a
/// content-addressed store, so two targets holding the same content hold it once.</summary>
public sealed class LocalRealm : IRealm
{
    private readonly string _root;
    private readonly string _stage;
    private readonly string _kind;
    private readonly string _algorithm;
    private readonly MaterializationPolicy _policy;
    private readonly ProjectionLedger _projections;
    private readonly FingerprintLedger _fingerprints;
    private readonly IReadOnlyList<Seal> _seals;

    /// <summary>Opens a realm rooted at <paramref name="root"/>.</summary>
    /// <param name="root">Directory the realm owns. Nothing outside it is reachable.</param>
    /// <param name="stage">Directory for staged, uncommitted writes.</param>
    /// <param name="store">Directory for admitted content; must share a volume with the root, or
    /// every materialization degrades to a copy across a device boundary.</param>
    /// <param name="kind">Effect family this realm answers for, e.g. <c>fs</c>.</param>
    /// <param name="materialization">Which shares are allowed here; the default clones but never
    /// shares an inode, since only a realm whose targets are read-only content may do that.</param>
    /// <param name="algorithm">How this realm names content when nothing asks for another.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling for one staged blob.</param>
    /// <param name="projections">Optional directory for the projection digest ledger; null keeps
    /// the realm verifying every derived tree in full rather than by a recorded digest.</param>
    /// <param name="storeRoots">Every content-store root in lookup order, primary first; null keeps
    /// the single <paramref name="store"/> root. Additional roots are searched for content and are
    /// created only when admission places a blob in them.</param>
    /// <param name="seals">Areas no write may reach after resolution, so an in-realm link cannot
    /// redirect a granted target into a sealed sibling.</param>
    public LocalRealm(
        string root,
        string stage,
        string store,
        string kind = "fs",
        MaterializationPolicy? materialization = null,
        string algorithm = "sha256",
        long? maxBlobBytes = null,
        string? projections = null,
        IReadOnlyList<string>? storeRoots = null,
        IReadOnlyList<Seal>? seals = null)
        : this(
            root, stage, store, [], kind, materialization, algorithm, maxBlobBytes,
            projections, storeRoots, seals)
    {
    }

    /// <summary>Opens a realm with soft byte targets for its content-store roots.</summary>
    /// <param name="root">Directory the realm owns. Nothing outside it is reachable.</param>
    /// <param name="stage">Directory for staged, uncommitted writes.</param>
    /// <param name="store">Directory for admitted content.</param>
    /// <param name="storeCapacities">Soft byte targets for some or all store roots; each target
    /// must name a configured root. An empty list keeps every root untargeted.</param>
    /// <param name="kind">Effect family this realm answers for, e.g. <c>fs</c>.</param>
    /// <param name="materialization">Which shares are allowed here; the default clones but never
    /// shares an inode, since only a realm whose targets are read-only content may do that.</param>
    /// <param name="algorithm">How this realm names content when nothing asks for another.</param>
    /// <param name="maxBlobBytes">Optional admission ceiling for one staged blob.</param>
    /// <param name="projections">Optional directory for the projection digest ledger.</param>
    /// <param name="storeRoots">Every content-store root in lookup order, primary first.</param>
    /// <param name="seals">Areas no write may reach after resolution, so an in-realm link cannot
    /// redirect a granted target into a sealed sibling.</param>
    public LocalRealm(
        string root,
        string stage,
        string store,
        IReadOnlyList<ContentStoreRootCapacity> storeCapacities,
        string kind = "fs",
        MaterializationPolicy? materialization = null,
        string algorithm = "sha256",
        long? maxBlobBytes = null,
        string? projections = null,
        IReadOnlyList<string>? storeRoots = null,
        IReadOnlyList<Seal>? seals = null)
    {
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(stage);
        _root = CanonicalDirectory(root);
        _stage = CanonicalDirectory(stage);
        _kind = kind;
        _seals = seals ?? [];
        _algorithm = BlobId.Knows(algorithm)
            ? algorithm
            : throw new ArgumentException(
                $"unknown hash algorithm '{algorithm}'", nameof(algorithm));
        Directory.CreateDirectory(_root);
        Directory.CreateDirectory(_stage);
        Store = storeRoots is { Count: > 0 }
            ? new ContentStore(storeRoots, storeCapacities ?? [], maxBlobBytes)
            : new ContentStore(store, storeCapacities ?? [], maxBlobBytes);
        _projections = new ProjectionLedger(projections);
        _fingerprints = new FingerprintLedger(
            projections is null ? null : Path.Combine(projections, "fingerprints"), _root);

        // The probe lives in the staging area so it measures the volume the commits rename within,
        // and the world stays byte-free by construction. The world can sit outside the workspace
        // when a host declares an external realm root, so the same-volume answer is taken between
        // the store and that world, not between the store and the workspace's own stage.
        Features = Probe(_stage) with
        {
            // Unknown is never treated as a cross-volume boundary: only an observed mismatch
            // refuses an effect plan, so non-Linux hosts keep working.
            SameVolume = VolumeProbe.SameVolume(_root, store) ?? true,
        };
        _policy = (materialization ?? MaterializationPolicy.Default).Within(Features);
    }

    /// <inheritdoc />
    public RealmFeatures Features { get; }

    /// <summary>The content this realm has admitted; shared with any other realm opened over the
    /// same directory, which is how two instances of a game cost one copy of a library.</summary>
    public ContentStore Store { get; }

    /// <inheritdoc />
    public Task<long?> CapacityAsync(CancellationToken ct)
    {
        try
        {
            return Task.FromResult<long?>(
                new DriveInfo(Path.GetPathRoot(_root)!).AvailableFreeSpace);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException
                                      or ArgumentException)
        {
            // Unknown is reported as unknown; "plenty" would let a plan start writing without room.
            return Task.FromResult<long?>(null);
        }
    }

    /// <inheritdoc />
    public async Task<Fingerprint?> FingerprintAsync(
        string target, string? algorithm, CancellationToken ct)
    {
        var path = Resolve(target);
        if (!TryStamp(path, out var stamp))
            return null;

        // Answered in the currency asked for: a step whose promise came from a publisher's sha1 is
        // verified against sha1, and an algorithm this realm cannot compute is refused rather than
        // silently answered in another - which would read as corruption.
        var wanted = algorithm ?? _algorithm;
        if (!BlobId.Knows(wanted))
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.unknown-digest", null, null,
                $"'{wanted}' is not an algorithm this realm can verify"));

        // The resolved path is the row's identity, so a spelling that resolves somewhere else
        // (a link, a different case) never reads the same record. A hit requires the file to still
        // exist with the exact length and timestamps the digest was computed from: metadata is the
        // correctness boundary, which is why every write this realm performs also drops the row.
        var relative = RelativeToRoot(path, target);
        if (_fingerprints.TryGet(relative, wanted, stamp, out var cached))
            return new Fingerprint($"{wanted}:{cached}");

        BlobId digest;
        try
        {
            if (SafeTree.Available)
            {
                using var file = SafeTree.OpenReadAt(_root, relative);
                digest = await ContentStore.DigestHandleAsync(file, wanted, ct);
            }
            else
            {
                digest = await ContentStore.DigestAsync(path, wanted, ct);
            }
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            // Gone between the stamp and the open: nothing is there, so nothing is claimed.
            return null;
        }
        catch (IOException) when (!File.Exists(path))
        {
            // The descriptor-relative open reports a generic I/O error for a vanished entry; if
            // nothing is at the path now, that is absence rather than an unreadable file.
            return null;
        }

        // Record only if the file still carries the metadata it had before hashing; a file replaced
        // mid-read would otherwise lend its fresh timestamps to bytes that were never re-hashed.
        if (TryStamp(path, out var after) && after == stamp)
            _fingerprints.Record(relative, wanted, after, digest.Hex);

        return digest.Fingerprint;
    }

    /// <summary>The fingerprint accelerator, exposed inside the assembly and its tests so a hit can
    /// be told from an equal re-hash.</summary>
    internal FingerprintLedger Fingerprints => _fingerprints;

    /// <inheritdoc />
    public async Task StageAsync(StepId step, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        await using var file = CreateStage(step);
        await file.WriteAsync(content, ct);
        await file.FlushAsync(ct);
        file.Flush(flushToDisk: true);
    }

    /// <inheritdoc />
    public Task<Materialization> CommitAsync(
        StepId step, string target, Fingerprint? promised, CancellationToken ct) =>
        CommitAsync(step, target, promised, source: null, ct);

    private async Task<Materialization> CommitAsync(
        StepId step, string target, Fingerprint? promised,
        SafeFileHandle? source, CancellationToken ct)
    {
        var path = Resolve(target);
        var algorithm = _algorithm;

        // Verified in the currency the promise was made in, or refused: answering a sha1 promise
        // with a sha256 address would read as corruption where there is none.
        if (promised is { } promise)
        {
            if (!BlobId.TryParse(promise.Value, out var wanted))
                throw new CapabilityRefusedException(new Diagnostic(
                    "realm.unknown-digest", null, null,
                    $"'{promise.Value}' is not an address this realm can verify"));
            algorithm = wanted.Algorithm;
        }

        // Admission consumes the staged form, so the crash window between it and the rename leaves
        // nothing staged and nothing at the target: recovery reads that as "never started" and the
        // retry finds its content already in the store. A live writer passes the descriptor it
        // wrote, so a replacement at the predictable stage path cannot substitute the bytes.
        var id = source is not null
            ? await Store.AdmitAsync(source, StagePath(step), algorithm, ct)
            : await Store.AdmitAsync(StagePath(step), algorithm, ct);

        // The store addresses a blob by what it actually is, so admission IS the verification: the
        // digest is already computed and a mismatch means the promise was broken, checked here so
        // the wrong bytes never reach the world. The rejected blob stays behind as honestly named
        // cache rather than corruption (docs/known-gaps.md: nothing collects it yet).
        if (promised is { } expected
            && !string.Equals(id.ToString(), expected.Value, StringComparison.Ordinal))
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.promise-broken", null, null,
                $"content for '{target}' is {id} but {expected.Value} was promised"));

        // A commit replaces whatever was at the target with bytes this realm just placed. Any record
        // for it describes the file that is gone, so it is dropped rather than left for a metadata
        // comparison that must not be allowed to bless bytes the realm did not verify here.
        var materialization = Store.MaterializeRelative(
            id, RawRelative(target), _policy, _root);
        _fingerprints.Invalidate(RelativeToRoot(path, target));
        return materialization;
    }

    /// <inheritdoc />
    public Task<bool> HasStagedAsync(StepId step, CancellationToken ct) =>
        Task.FromResult(File.Exists(StagePath(step)) || Directory.Exists(TreeStagePath(step)));

    /// <summary>Whether anything — a file or a directory — is at <paramref name="target"/>. A
    /// fingerprint answers null for a directory, so a delete's post-check asks this instead. The
    /// target is resolved exactly as a write is, so an escape is refused here too.</summary>
    /// <param name="target">The opaque target to look at.</param>
    public bool Exists(string target)
    {
        var path = Resolve(target);
        return File.Exists(path) || Directory.Exists(path);
    }

    /// <summary>Deletes <paramref name="target"/>, but only if the handle says so. A file, or a
    /// symbolic link (removing the link, never what it points at), or an empty directory is
    /// removed; a non-empty directory is left alone and the failure is reported rather than emptied
    /// behind the user's back. A target that is already absent is a successful no-op, which is what
    /// makes a delete idempotent under a retry after an interruption.</summary>
    /// <param name="capability">The handle issued for this step.</param>
    /// <param name="step">Whose delete this is.</param>
    /// <param name="target">What to remove.</param>
    /// <param name="ct">Cancellation.</param>
    public Task DeleteAsync(ICapability capability, StepId step, string target, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CapabilityGuard.Demand(capability, EffectKinds.FileDelete, target, write: true);

        // The final entry is resolved without following its own link, so a symbolic link is removed
        // as a link rather than deleting the content it names; every parent is still resolved and
        // confined by the realm's ordinary escape check. On Linux the removal itself goes through
        // descriptors opened with O_NOFOLLOW: a parent swapped for a link after the check makes the
        // open fail instead of letting unlinkat reach the sealed target.
        var path = ResolveAuthorizedWithoutFinalLink(capability, target);
        _fingerprints.Invalidate(RelativeToRoot(path, target));
        if (!SafeTree.Available)
        {
            var entry = new FileInfo(path);
            if (entry.LinkTarget is not null)
            {
                entry.Delete();
                return Task.CompletedTask;
            }
            if (File.Exists(path))
            {
                File.Delete(path);
                return Task.CompletedTask;
            }
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: false);
            return Task.CompletedTask;
        }

        SafeTree.Delete(_root, RelativeToRoot(path, target));
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DiscardAsync(StepId step, CancellationToken ct)
    {
        var staged = StagePath(step);
        if (SafeTree.Available)
            SafeTree.Delete(_stage, Path.GetRelativePath(_stage, staged));
        else
            File.Delete(staged);
        var tree = TreeStagePath(step);
        if (Directory.Exists(tree))
            Directory.Delete(tree, recursive: true);
        return Task.CompletedTask;
    }

    /// <summary>Creates an empty staged directory for one derived tree. It is invisible to world
    /// readers and recovery can discard it by the same step id as an ordinary staged
    /// file.</summary>
    internal string PrepareTreeStage(StepId step)
    {
        var path = TreeStagePath(step);
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Publishes one complete staged tree by a single rename. Existing targets are never
    /// replaced: immutable generations make a conflict evidence instead of deleting old
    /// data.</summary>
    internal void CommitTree(StepId step, string target)
    {
        var stage = TreeStagePath(step);
        var path = Resolve(target);
        if (File.Exists(path) || Directory.Exists(path))
            throw new IOException($"tree target '{target}' already exists");
        if (SafeTree.Available)
        {
            SafeTree.PublishDirectory(
                _stage, Path.GetRelativePath(_stage, stage),
                _root, RawRelative(target));
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Directory.Move(stage, path);
        }

        // A published generation is bytes this realm placed; no earlier record for the target may
        // answer for it.
        _fingerprints.Invalidate(RelativeToRoot(path, target));
    }

    /// <summary>The canonical tree digest recorded for a derived target under exactly this promise,
    /// or null when none is held. A projection verifier compares it against the visible tree to
    /// answer "satisfied" without reopening a single source archive.</summary>
    internal Task<string?> RecordedProjectionDigestAsync(
        string target, Fingerprint promise, CancellationToken ct) =>
        _projections.RecordedDigestAsync(target, promise, ct);

    /// <summary>Records the canonical tree digest a verified projection hashed to, so the next check
    /// is a digest comparison rather than a re-derivation. Best-effort: a record that will not
    /// persist only costs a future full verification.</summary>
    internal Task RecordProjectionAsync(
        string target, Fingerprint promise, string digest, CancellationToken ct) =>
        _projections.RecordAsync(target, promise, digest, ct);

    /// <summary>Collects projection ledger records whose target no longer exists, so the accelerator's
    /// on-disk footprint tracks the live projections rather than growing without bound as generations
    /// come and go. A record is a pure fail-safe accelerator — it may only ever short-circuit a
    /// satisfaction check to a match — so collecting one is free of correctness risk: the worst case
    /// is one later full verification. A target counts as gone only when it is present under neither
    /// the final-link resolver an archive projection verifies through nor the no-final-link resolver
    /// the artifact-tree family uses, so a live projection under either shape is never collected and
    /// no per-record projection-kind discriminator is needed. Returns the number of records
    /// collected.</summary>
    internal async Task<int> PruneOrphanedProjectionsAsync(CancellationToken ct)
    {
        var collected = 0;
        await foreach (var target in _projections.EnumerateTargetsAsync(ct).ConfigureAwait(false))
        {
            if (TargetPresent(target))
                continue;

            _projections.Prune(target);
            collected++;
        }

        return collected;
    }

    /// <summary>True when the target resolves to an existing path under either verifier resolver.
    /// A target that resolves outside the realm can never name a live projection, so it reads as
    /// absent rather than throwing.</summary>
    private bool TargetPresent(string target)
    {
        return ResolvesToExisting(Inspect) || ResolvesToExisting(InspectWithoutFinalLink);

        bool ResolvesToExisting(Func<string, string> resolve)
        {
            string path;
            try
            {
                path = resolve(target);
            }
            catch (CapabilityRefusedException)
            {
                return false;
            }

            return File.Exists(path) || Directory.Exists(path);
        }
    }

    /// <summary>Creates a private projection workspace on the realm staging volume.</summary>
    internal string CreatePrivateProjectionWorkspace(string purpose)
    {
        var path = Path.Combine(
            _stage, $".projection-{purpose}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return path;
    }

    /// <summary>Opens a regular file without following its final symbolic link.</summary>
    internal FileStream OpenRegularRead(string target)
    {
        var path = ResolveWithoutFinalLink(target);
        return SafeTree.Available
            ? new FileStream(
                SafeTree.OpenReadAt(_root, RelativeToRoot(path, target)),
                FileAccess.Read, 1 << 16)
            : RegularFileHandle.Open(path);
    }

    /// <summary>Resolves a target and proves the resolved path is still the access the handle
    /// granted. A link inside the realm can otherwise turn a granted target into a sealed or
    /// ungranted sibling while every raw-string check still passes.</summary>
    private string ResolveAuthorized(ICapability capability, string target, bool write) =>
        Authorize(capability, target, Resolve(target), write);

    private string ResolveAuthorizedWithoutFinalLink(ICapability capability, string target) =>
        Authorize(capability, target, ResolveWithoutFinalLink(target), write: true);

    private string Authorize(
        ICapability capability,
        string target,
        string resolved,
        bool write)
    {
        var relative = Path.GetRelativePath(_root, resolved).Replace('\\', '/');
        if (relative is "." or ".."
            || relative.StartsWith("../", StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            throw Escape(target);
        }

        if (!write)
            return resolved; // a read through an in-realm link stays inside the realm

        foreach (var seal in _seals)
        {
            var prefix = SealPrefix(seal);
            if (prefix is null
                || !string.Equals(
                    EffectFamily(seal.Kind), EffectFamily(_kind), StringComparison.Ordinal))
                continue;
            if (prefix.Length == 0 || CapabilityBroker.CoversSeal(prefix, relative))
            {
                throw new CapabilityRefusedException(new Diagnostic(
                    "realm.sealed", null, null,
                    $"'{target}' resolves to sealed '{relative}' ({seal.Reason})"));
            }
        }

        if (!capability.Effects.Any(effect =>
                string.Equals(
                    EffectFamily(effect.Kind), EffectFamily(_kind), StringComparison.Ordinal)
                && effect.Write
                && CapabilityBroker.CoversPath(effect.Target, relative)))
        {
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.redirected", null, null,
                $"'{target}' resolves to '{relative}', which this handle did not grant"));
        }

        return resolved;
    }

    /// <summary>Seals are declared by modules that may name an absolute root (and may use the
    /// host's path separators). Enforcement compares realm-relative targets, so convert a prefix
    /// under this root to its relative suffix; a prefix outside this realm can never match here.</summary>
    private string? SealPrefix(Seal seal)
    {
        if (string.IsNullOrEmpty(seal.Prefix))
            return string.Empty;
        var normalized = seal.Prefix.Replace('\\', '/');
        if (!Path.IsPathRooted(seal.Prefix))
            return normalized;
        try
        {
            var absolute = Path.GetFullPath(seal.Prefix);
            var relative = Path.GetRelativePath(_root, absolute).Replace('\\', '/');
            if (relative is "." or ".."
                || relative.StartsWith("../", StringComparison.Ordinal)
                || Path.IsPathRooted(relative))
            {
                return relative == "." ? string.Empty : null;
            }
            return relative;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    private static string EffectFamily(string kind) =>
        string.Equals(kind, EffectKinds.FileDelete, StringComparison.Ordinal)
            ? EffectKinds.FileSystem
            : kind;

    private string ResolveWithoutFinalLink(string target)
    {
        var segments = target.Split('/', '\\');
        if (segments.Length == 0 || CapabilityBroker.IsRelative(target) || Path.IsPathRooted(target))
            throw Escape(target);
        var parent = segments.Length == 1
            ? _root
            : Resolve(string.Join('/', segments[..^1]));
        var path = Path.GetFullPath(Path.Combine(parent, segments[^1]));
        EnsureContained(path, target);
        return path;
    }

    /// <summary>Resolves a target for observation by trusted kernel machinery. It grants no access
    /// to contributed code and retains the realm's escape and relative-component checks.</summary>
    internal string Inspect(string target) => Resolve(target);

    /// <summary>Preserves the final entry so a tree observer can reject a symbolic-link root.</summary>
    internal string InspectWithoutFinalLink(string target) => ResolveWithoutFinalLink(target);

    /// <summary>Resolves an opaque target to its local path, but only after the handle authorizes
    /// the requested access. Process arguments use this narrow bridge instead of learning the realm
    /// root or joining paths outside the realm.</summary>
    public string Locate(ICapability capability, string target, bool write = false)
    {
        CapabilityGuard.Demand(capability, _kind, target, write);
        return ResolveAuthorized(capability, target, write);
    }

    /// <summary>Reads a target, but only if the handle says so.</summary>
    public byte[] Read(ICapability capability, string target)
    {
        CapabilityGuard.Demand(capability, _kind, target, write: false);
        var path = ResolveAuthorized(capability, target, write: false);
        if (!SafeTree.Available)
            return File.ReadAllBytes(path);
        using var file = new FileStream(
            SafeTree.OpenReadAt(_root, RelativeToRoot(path, target)),
            FileAccess.Read, 1 << 16);
        using var buffer = new MemoryStream();
        file.CopyTo(buffer);
        return buffer.ToArray();
    }

    /// <summary>Stages and commits a write, but only if the handle says so.</summary>
    /// <param name="capability">The handle issued for this step.</param>
    /// <param name="step">Whose write this is.</param>
    /// <param name="target">Where the bytes go.</param>
    /// <param name="content">The bytes.</param>
    /// <param name="promised">What was promised for the target, verified before the commit; null
    /// promises nothing.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task WriteAsync(
        ICapability capability, StepId step, string target, ReadOnlyMemory<byte> content,
        Fingerprint? promised, CancellationToken ct)
    {
        CapabilityGuard.Demand(capability, _kind, target, write: true);
        _ = ResolveAuthorized(capability, target, write: true);
        if (!SafeTree.Available)
        {
            await StageAsync(step, content, ct);
            _ = ResolveAuthorized(capability, target, write: true);
            await CommitAsync(step, target, promised, ct);
            return;
        }

        await using var file = CreateStage(step);
        await file.WriteAsync(content, ct);
        await file.FlushAsync(ct);
        file.Flush(flushToDisk: true);
        _ = ResolveAuthorized(capability, target, write: true);
        await CommitAsync(step, target, promised, file.SafeFileHandle, ct);
    }

    /// <summary>Fetches into a staged form and commits it, but only if the handle says so — for
    /// both halves: the target must be writable before anyone is asked for bytes, and the source
    /// must be granted before a packet moves.</summary>
    /// <param name="capability">The handle issued for this step.</param>
    /// <param name="step">Whose write this is.</param>
    /// <param name="target">Where the bytes go.</param>
    /// <param name="fetcher">The family that can read <paramref name="source"/>.</param>
    /// <param name="source">The exact bounded read effect; this realm never parses its target.</param>
    /// <param name="promised">What was promised for the target; a fetch without one is a download
    /// nothing can vouch for, and it is refused before a packet moves rather than believed.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task WriteAsync(
        ICapability capability, StepId step, string target,
        IFetcher fetcher, Effect source, Fingerprint? promised, CancellationToken ct)
    {
        CapabilityGuard.Demand(capability, _kind, target, write: true);

        // A local write carries bytes the caller already holds; a fetch takes them from outside,
        // where nothing but the promise stands between a plan and whatever answered. Refused here
        // rather than at the commit, because bytes nothing could verify are bytes nobody should
        // ask a server for.
        if (promised is null)
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.unpromised-fetch", null, null,
                $"nothing is promised for '{target}', so bytes fetched from '{source.Target}' could "
                + "only be believed; the platform verifies every fetched byte before it commits "
                + "one"));

        // Refused before the first packet: an unwritable target makes the bytes pointless, and
        // asking for them anyway would tell a server about a plan that was never allowed to run.
        _ = ResolveAuthorized(capability, target, write: true);

        if (source.ExactBytes is not { } exactBytes || exactBytes < 0)
            throw new CapabilityRefusedException(new Diagnostic(
                "fetch.unbounded", null, null,
                $"read of {source.Kind} '{source.Target}' declares no exact byte count"));

        if (!SafeTree.Available)
        {
            await using (var portable = CreateStage(step))
            await using (var portableBounded =
                new BoundedWriteStream(portable, exactBytes, source.Target))
            {
                await fetcher.FetchAsync(capability, source, portableBounded, ct);
                if (portableBounded.Written != exactBytes)
                    throw new IOException(
                        $"'{source.Target}' ended after {portableBounded.Written} bytes; the "
                        + $"publisher declared {exactBytes}");
                await portableBounded.FlushAsync(ct);
                portable.Flush(flushToDisk: true);
            }

            _ = ResolveAuthorized(capability, target, write: true);
            await CommitAsync(step, target, promised, ct);
            return;
        }

        SafeFileHandle stageHandle;
        await using (var file = CreateStage(step))
        await using (var bounded = new BoundedWriteStream(file, exactBytes, source.Target))
        {
            stageHandle = file.SafeFileHandle;
            await fetcher.FetchAsync(capability, source, bounded, ct);
            if (bounded.Written != exactBytes)
                throw new IOException(
                    $"'{source.Target}' ended after {bounded.Written} bytes; the publisher declared "
                    + exactBytes);
            await bounded.FlushAsync(ct);
            file.Flush(flushToDisk: true);
            _ = ResolveAuthorized(capability, target, write: true);
            await CommitAsync(step, target, promised, stageHandle, ct);
        }
    }

    /// <summary>The read-effect family a step declares to re-materialize a target from bytes the
    /// content store already holds, addressed by the blob id itself. Unlike a network or archive
    /// read this reaches nothing outside the machine: the bytes were admitted under their own digest
    /// by an earlier operation, so a plan naming this source is asking the realm to place a blob it
    /// already trusts, not to believe a new one. It is how an <c>instance repair</c> restores a pack
    /// override deleted from a live instance, whose only surviving copy is the store blob the import
    /// admitted.</summary>
    public const string StoreSourceKind = "store";

    /// <summary>Places a blob the store already holds at <paramref name="target"/>, addressed by the
    /// blob id carried in <paramref name="source"/>'s target, refused when the handle does not cover
    /// the write or the read, or when the store no longer holds that blob.
    ///
    /// <para>No staging and no re-admission: the store is content-addressed, so a held blob is
    /// already the exact bytes its id names, and materializing it is the same rename a commit ends
    /// with. The promise is redundant with the source address by construction - both are the blob id
    /// - so a broken promise is impossible here rather than merely caught. A store that has dropped
    /// the blob is a named failure, exactly as an export refuses when its bytes are gone.</para></summary>
    /// <param name="capability">The handle issued for this step; it must cover both the store read
    /// and the filesystem write.</param>
    /// <param name="step">Whose write this is.</param>
    /// <param name="target">Where the blob is placed.</param>
    /// <param name="source">The store read effect; its target is the blob id.</param>
    /// <param name="ct">Cancellation.</param>
    public Task MaterializeFromStoreAsync(
        ICapability capability, StepId step, string target,
        Effect source, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (source.Kind != StoreSourceKind || source.Write)
            throw new ArgumentException(
                $"a store materialization requires a read effect of kind '{StoreSourceKind}'",
                nameof(source));

        // Both halves are demanded before anything is placed: the write target must be granted, and
        // the store read must be covered by the same handle, so a step that named a blob nobody
        // granted it is refused before a byte moves.
        CapabilityGuard.Demand(capability, _kind, target, write: true);
        CapabilityGuard.Demand(capability, StoreSourceKind, source.Target, write: false);

        if (!BlobId.TryParse(source.Target, out var id))
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.unknown-digest", null, null,
                $"'{source.Target}' is not a blob address this realm can materialize"));

        if (!Store.Has(id))
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.store-missing-blob", null, null,
                $"the content store no longer holds {id}, so '{target}' cannot be restored from it; "
                + "re-import the pack to readmit the bytes"));

        var path = ResolveAuthorized(capability, target, write: true);
        Store.MaterializeRelative(id, RawRelative(target), _policy, _root);
        _fingerprints.Invalidate(RelativeToRoot(path, target));
        return Task.CompletedTask;
    }

    /// <summary>Creates a stage file without following a link someone placed at its predictable
    /// name. Deleting a link removes the link, not its target; <see cref="FileMode.CreateNew"/>
    /// then refuses a replacement rather than writing through it.</summary>
    /// <summary>Checks that a resolved path is still below the realm and returns the relative
    /// spelling a descriptor-relative operation opens without following links.</summary>
    private string RelativeToRoot(string path, string target)
    {
        var relative = Path.GetRelativePath(_root, path).Replace('\\', '/');
        if (relative is "." or ".."
            || relative.StartsWith("../", StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
            throw Escape(target);
        return relative;
    }

    /// <summary>Reads the metadata a cached fingerprint is guarded by. An entry that is gone,
    /// unreadable or replaced between the stat and the read is a miss, never a recorded digest.</summary>
    private static bool TryStamp(string path, out FileStamp stamp)
    {
        stamp = default;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists)
                return false;

            // Creation time is the change time on filesystems that keep no birth time; either way it
            // moves on a write, and a file whose timestamps moved is re-hashed rather than trusted.
            stamp = new FileStamp(
                info.Length,
                info.LastWriteTimeUtc.Ticks,
                info.CreationTimeUtc.Ticks);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>The raw target spelling, validated by <see cref="Resolve"/> elsewhere, used for
    /// descriptor-relative publication. It is deliberately not the resolved path: opening the
    /// spelling and refusing every symbolic-link component is what makes a parent swap fail closed
    /// instead of redirecting the rename.</summary>
    private static string RawRelative(string target) =>
        target.Replace('\\', '/');

    private FileStream CreateStage(StepId step)
    {
        var path = StagePath(step);
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The create below reports the real conflict if the entry is still there.
        }

        return SafeTree.Available
            ? SafeTree.CreateFile(_stage, Path.GetRelativePath(_stage, path))
            : new FileStream(
                path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    private string StagePath(StepId step) =>
        Path.Combine(_stage, Uri.EscapeDataString(step.Value) + ".staged");

    private string TreeStagePath(StepId step) =>
        Path.Combine(_stage, Uri.EscapeDataString(step.Value) + ".tree-staged");

    /// <summary>Turns an opaque target into a path inside the root, refusing escapes; the handle
    /// check alone would be one symlink away from a breach.</summary>
    private string Resolve(string target)
    {
        // Refused before GetFullPath can collapse them, so even a caller that somehow holds a
        // handle cannot bypass the broker's check.
        if (CapabilityBroker.IsRelative(target))
            throw new CapabilityRefusedException(new Diagnostic(
                "realm.relative-target", null, null,
                $"'{target}' contains relative path components; the realm writes canonical "
                + "paths only"));

        if (Path.IsPathRooted(target))
            throw Escape(target);

        var path = _root;
        foreach (var segment in target.Split('/', '\\'))
        {
            path = Path.Combine(path, segment);
            var info = new DirectoryInfo(path);
            if (info.LinkTarget is null)
                continue;

            FileSystemInfo? resolved;
            try
            {
                resolved = info.ResolveLinkTarget(returnFinalTarget: true);
            }
            catch (IOException)
            {
                throw Escape(target);
            }
            if (resolved is null)
                throw Escape(target);
            path = Path.GetFullPath(resolved.FullName);
            EnsureContained(path, target);
        }

        path = Path.GetFullPath(path);
        EnsureContained(path, target);
        return path;
    }

    private static string CanonicalDirectory(string path)
    {
        var full = Path.GetFullPath(path);
        var info = new DirectoryInfo(full);
        return info.LinkTarget is null
            ? full
            : Path.GetFullPath(info.ResolveLinkTarget(returnFinalTarget: true)!.FullName);
    }

    private void EnsureContained(string path, string target)
    {
        if (path != _root
            && !path.StartsWith(
                _root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw Escape(target);
    }

    private static CapabilityRefusedException Escape(string target) =>
        new(new Diagnostic(
            "realm.escape", null, null, $"'{target}' resolves outside the realm root"));

    private sealed class BoundedWriteStream(Stream inner, long limit, string source) : Stream
    {
        public long Written { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => inner.CanWrite;
        public override long Length => Written;
        public override long Position
        {
            get => Written;
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) =>
            inner.FlushAsync(cancellationToken);

        public override void Write(byte[] buffer, int offset, int count) =>
            Write(buffer.AsSpan(offset, count));

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureFits(buffer.Length);
            inner.Write(buffer);
            Written += buffer.Length;
        }

        public override async ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            EnsureFits(buffer.Length);
            await inner.WriteAsync(buffer, cancellationToken);
            Written += buffer.Length;
        }

        public override Task WriteAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            // The realm owns the file and flushes it after this wrapper is disposed.
            base.Dispose(disposing);
        }

        private void EnsureFits(int count)
        {
            if (count < 0 || Written > limit - count)
                throw new IOException(
                    $"'{source}' exceeded the publisher's declared {limit} bytes");
        }
    }

    /// <summary>Asks the filesystem what it can do instead of assuming; reflink and hardlink
    /// support vary, and the platform must degrade honestly.</summary>
    private static RealmFeatures Probe(string root)
    {
        var reflink = false;
        var hardlink = false;

        var probe = Path.Combine(root, ".re-probe");
        var clone = probe + ".clone";
        var link = probe + ".link";
        try
        {
            File.Delete(clone);
            File.Delete(link);
            File.WriteAllBytes(probe, new byte[] { 1, 2, 3, 4 });
            reflink = FileLinks.TryClone(probe, clone);
            hardlink = FileLinks.TryHardLink(link, probe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // A realm that cannot be probed declares nothing, which makes every promise degrade.
        }
        finally
        {
            foreach (var path in new[] { probe, clone, link })
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // best effort: a leftover probe file is noise, not a failure
                }
        }

        return new RealmFeatures(
            AtomicSwap: true, // File.Move(overwrite) is a rename on every supported platform
            Reflink: reflink,
            Hardlink: hardlink,
            CaseSensitive: CaseSensitive(root),
            Reserve: false); // no portable preallocation yet; declared false rather than assumed
    }

    /// <summary>Asks the filesystem, not the OS, whether case distinguishes targets; a
    /// case-insensitive volume under a case-sensitive OS would plan colliding targets.</summary>
    private static bool CaseSensitive(string root)
    {
        try
        {
            File.WriteAllBytes(Path.Combine(root, ".re-case"), new byte[] { 1 });
            var different = !File.Exists(Path.Combine(root, ".RE-CASE"));
            File.Delete(Path.Combine(root, ".re-case"));
            return different;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return true; // cannot ask: assume the stricter world rather than the looser one
        }
    }
}

internal static class RegularFileHandle
{
    private const int OReadOnly = 0;
    private const int ONonBlock = 0x800;
    private const int OCloseOnExec = 0x80000;
    private const int ONoFollow = 0x20000;
    private const int FGetFl = 3;
    private const int FSetFl = 4;
    private const uint FileTypeMask = 0xF000;
    private const uint RegularFile = 0x8000;

    public static FileStream Open(string path)
    {
        var handle = OperatingSystem.IsLinux()
            ? OpenLinux(path)
            : OperatingSystem.IsWindows()
                ? OpenWindows(path)
                : throw new PlatformNotSupportedException(
                    "regular no-follow file opens are supported only on Linux and Windows");
        return new FileStream(handle, FileAccess.Read, 1 << 16, isAsync: false);
    }

    private static SafeFileHandle OpenLinux(string path)
    {
        var fd = OpenUnix(path, OReadOnly | ONonBlock | OCloseOnExec | ONoFollow);
        if (fd < 0)
            throw new IOException($"cannot safely open regular file '{path}'", new Win32Exception());
        var handle = new SafeFileHandle((IntPtr)fd, ownsHandle: true);
        try
        {
            if (FStat(fd, out var status) != 0 || (status.Mode & FileTypeMask) != RegularFile)
                throw new IOException($"'{path}' is not a regular file");
            var flags = Fcntl(fd, FGetFl, 0);
            if (flags < 0 || Fcntl(fd, FSetFl, flags & ~ONonBlock) != 0)
                throw new IOException($"cannot configure regular file '{path}'");
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenWindows(string path)
    {
        const uint genericRead = 0x80000000;
        const uint shareRead = 1;
        const uint shareWrite = 2;
        const uint shareDelete = 4;
        const uint openExisting = 3;
        const uint openReparsePoint = 0x00200000;
        const uint sequentialScan = 0x08000000;
        var handle = CreateFileWindows(
            path, genericRead, shareRead | shareWrite | shareDelete, IntPtr.Zero,
            openExisting, openReparsePoint | sequentialScan, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw new IOException(
                $"cannot safely open regular file '{path}'", new Win32Exception(error));
        }
        if (!GetFileInformationByHandleEx(
                handle, 9, out var attributes, (uint)Marshal.SizeOf<FileAttributeTagInfo>())
            || (attributes.FileAttributes & 0x10) != 0
            || (attributes.FileAttributes & 0x400) != 0)
        {
            handle.Dispose();
            throw new IOException($"'{path}' is not a regular non-reparse file");
        }
        return handle;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct StatBuffer
    {
        public ulong Device;
        public ulong Inode;
        public ulong LinkCount;
        public uint Mode;
        public uint UserId;
        public uint GroupId;
        public uint Padding;
        public ulong DeviceType;
        public long Size;
        public long BlockSize;
        public long Blocks;
        public long AccessSeconds;
        public long AccessNanoseconds;
        public long ModifySeconds;
        public long ModifyNanoseconds;
        public long ChangeSeconds;
        public long ChangeNanoseconds;
        public long Reserved0;
        public long Reserved1;
        public long Reserved2;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInfo
    {
        public uint FileAttributes;
        public uint ReparseTag;
    }

    [DllImport("libc", EntryPoint = "open", SetLastError = true)]
    private static extern int OpenUnix(
        [MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);

    [DllImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static extern int FStat(int fd, out StatBuffer status);

    [DllImport("libc", EntryPoint = "fcntl", SetLastError = true)]
    private static extern int Fcntl(int fd, int command, int value);

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", SetLastError = true,
        CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFileWindows(
        string fileName, uint desiredAccess, uint shareMode, IntPtr securityAttributes,
        uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", EntryPoint = "GetFileInformationByHandleEx", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file, int infoClass, out FileAttributeTagInfo info, uint size);
}
