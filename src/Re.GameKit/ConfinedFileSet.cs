using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Re.GameKit;

/// <summary>A set of writes, directories, relative symbolic links and deletions confined to one
/// root and committed without following a symbolic link. On Linux and macOS every parent directory
/// is opened with <c>O_DIRECTORY|O_NOFOLLOW</c> and the final rename happens through that descriptor;
/// on Windows every parent is opened relative to the root handle with
/// <c>FILE_OPEN_REPARSE_POINT</c> and the temporary file, rename and delete run against that parent
/// handle. Replacing a parent with a link therefore cannot redirect the write outside the root.
/// Unsupported platforms keep the lexical check and reparse-point refusal. Sealed roots are refused
/// before the first byte, independently of the caller's own consent flags. Streamed writes are
/// staged into a sibling temporary file inside the target directory, so a target never appears
/// before commit and disposal removes the staged temporary files.</summary>
public sealed class ConfinedFileSet : IDisposable
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer TargetComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;

    internal static bool UsesUnixDescriptors =>
        OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();

    private readonly string _root;
    private readonly string[] _seals;
    private readonly List<StagedWrite> _writes = [];
    private readonly List<StagedLink> _links = [];
    private readonly List<string> _directories = [];
    private readonly List<string> _deletes = [];
    private readonly HashSet<string> _targets = new(TargetComparison);
    private readonly bool _portableDeletes;
    private bool _committed;

    /// <summary>Creates a set over <paramref name="root"/>. Every target is relative to it.</summary>
    /// <param name="root">The absolute or relative directory every write stays below.</param>
    /// <param name="sealedRoots">Directories nothing may write or delete below.</param>
    public ConfinedFileSet(string root, IEnumerable<string>? sealedRoots = null)
        : this(root, sealedRoots, forcePortableDeletes: false)
    {
    }

    // Test seam: lets a Linux test exercise the non-Linux delete and staged-temp cleanup path
    // without changing production selection or using an environment variable.
    internal ConfinedFileSet(
        string root,
        IEnumerable<string>? sealedRoots,
        bool forcePortableDeletes)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _seals = (sealedRoots ?? [])
            .Where(seal => !string.IsNullOrWhiteSpace(seal))
            .Select(Path.GetFullPath)
            .ToArray();
        _portableDeletes = forcePortableDeletes;
    }

    /// <summary>The root every target is relative to.</summary>
    public string Root => _root;

    /// <summary>Stages one byte write. The path is validated and its target sealed-checked
    /// immediately, so an invalid plan fails before any byte reaches the filesystem. Nothing
    /// appears at the target before <see cref="Commit"/>; a failed commit or <see cref="Dispose"/>
    /// removes the temporary file. The destination is replaced.</summary>
    public void Write(string relative, ReadOnlySpan<byte> bytes) =>
        Write(relative, bytes, mode: null, replace: true);

    /// <summary>Stages one byte write with an optional Unix mode applied to the temporary file
    /// before the rename. The destination is replaced.</summary>
    public void Write(string relative, ReadOnlySpan<byte> bytes, UnixFileMode? mode) =>
        Write(relative, bytes, mode, replace: true);

    /// <summary>Stages one byte write. When <paramref name="replace"/> is false the commit
    /// publishes the temporary file only if the destination does not exist. The check is atomic on
    /// Linux (hard link) and Windows; macOS uses the runtime's check-then-rename and is not atomic.
    /// Linux requires hard-link support in the destination filesystem.</summary>
    public void Write(
        string relative,
        ReadOnlySpan<byte> bytes,
        UnixFileMode? mode,
        bool replace)
    {
        var normalized = TargetUnique(relative);
        _writes.Add(new StagedWrite(normalized, bytes.ToArray(), null, mode, replace));
    }

    /// <summary>Stages one streamed write by copying <paramref name="source"/> into a temporary
    /// file in the target directory. The source is read completely before this method returns and
    /// remains owned by the caller. The target does not appear before <see cref="Commit"/>;
    /// <see cref="Dispose"/> removes the temporary file if the set is discarded. The destination
    /// is replaced.</summary>
    public void Write(string relative, Stream source) =>
        Write(relative, source, mode: null, replace: true);

    /// <summary>Stages one streamed write with an optional Unix mode applied to the staged
    /// temporary file before the rename. The destination is replaced.</summary>
    public void Write(string relative, Stream source, UnixFileMode? mode) =>
        Write(relative, source, mode, replace: true);

    /// <summary>Stages one streamed write. When <paramref name="replace"/> is false the commit
    /// publishes the temporary file only if the destination does not exist. The check is atomic on
    /// Linux (hard link) and Windows; macOS uses the runtime's check-then-rename and is not atomic.
    /// Linux requires hard-link support in the destination filesystem.</summary>
    public void Write(string relative, Stream source, UnixFileMode? mode, bool replace)
    {
        ArgumentNullException.ThrowIfNull(source);
        var normalized = TargetUnique(relative);
        try
        {
            var temporary = UsesUnixDescriptors
                ? StageStreamUnix(normalized, source, mode)
                : OperatingSystem.IsWindows()
                    ? WindowsConfinedFile.StageStream(_root, normalized, source)
                    : StageStreamPortable(normalized, source, mode);
            _writes.Add(new StagedWrite(normalized, null, temporary, mode, replace));
        }
        catch
        {
            _targets.Remove(normalized);
            throw;
        }
    }

    /// <summary>Asynchronously stages one streamed write. The source is copied into a temporary
    /// file in the target directory and remains owned by the caller. The target does not appear
    /// before <see cref="CommitAsync"/>; disposal removes the temporary file on failure. The
    /// destination is replaced.</summary>
    public Task WriteAsync(
        string relative,
        Stream source,
        CancellationToken ct = default) =>
        WriteAsync(relative, source, mode: null, replace: true, ct);

    /// <summary>Asynchronously stages one streamed write with an optional Unix mode applied to the
    /// staged temporary file before the rename. The destination is replaced.</summary>
    public Task WriteAsync(
        string relative,
        Stream source,
        UnixFileMode? mode,
        CancellationToken ct = default) =>
        WriteAsync(relative, source, mode, replace: true, ct);

    /// <summary>Asynchronously stages one streamed write. When <paramref name="replace"/> is false
    /// the commit publishes the temporary file only if the destination does not exist. The check is
    /// atomic on Linux (hard link) and Windows; macOS uses the runtime's check-then-rename and is not
    /// atomic. Linux requires hard-link support in the destination filesystem.</summary>
    public async Task WriteAsync(
        string relative,
        Stream source,
        UnixFileMode? mode,
        bool replace,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        var normalized = TargetUnique(relative);
        try
        {
            ct.ThrowIfCancellationRequested();
            var temporary = UsesUnixDescriptors
                ? await StageStreamUnixAsync(normalized, source, mode, ct).ConfigureAwait(false)
                : OperatingSystem.IsWindows()
                    ? await WindowsConfinedFile
                        .StageStreamAsync(_root, normalized, source, ct).ConfigureAwait(false)
                    : await StageStreamPortableAsync(normalized, source, mode, ct).ConfigureAwait(false);
            _writes.Add(new StagedWrite(normalized, null, temporary, mode, replace));
        }
        catch
        {
            _targets.Remove(normalized);
            throw;
        }
    }

    /// <summary>Stages one directory. The directory is created by <see cref="Commit"/>, never
    /// before it.</summary>
    public void CreateDirectory(string relative) => _directories.Add(TargetUnique(relative));

    /// <summary>Stages one symbolic link. The link path is validated and seal-checked like a write
    /// target, and must be publishable: its final component may replace a file or an existing link
    /// but not a real directory, and no parent component may be another staged link, a
    /// non-directory or an existing link. <paramref name="target"/> must be relative (no absolute,
    /// drive or UNC target) and is resolved from the link's parent through the other staged links
    /// in this set and any existing on-disk components without following them; a target that pops
    /// above the root, passes through an existing link, cycles or nests too deeply is refused
    /// before anything is published. Publication replaces an existing entry via the same no-follow
    /// parent walk as a write.</summary>
    public void CreateSymbolicLink(string relative, string target)
    {
        var normalized = TargetUnique(relative);
        _links.Add(new StagedLink(normalized, LinkTarget(normalized, target)));
    }

    /// <summary>Stages one file deletion.</summary>
    public void Remove(string relative) => _deletes.Add(Target(relative));

    /// <summary>Commits every staged directory, write, symbolic link and deletion. Each file is
    /// published atomically through a fresh no-follow parent walk; a write staged with
    /// <c>replace: false</c> fails if the destination already exists. A failure leaves earlier
    /// targets committed, later targets uncommitted and their temporary files removed.</summary>
    public void Commit()
    {
        EnsureReady();
        ValidateLinks();
        try
        {
            if (_writes.Count > 0 || _links.Count > 0 || _directories.Count > 0)
                Directory.CreateDirectory(_root);
            foreach (var relative in _directories)
                CreateDirectoryTarget(relative);
            foreach (var write in _writes)
                CommitWrite(write);
            foreach (var link in _links)
                CommitLink(link);
            foreach (var relative in _deletes)
                DeleteTarget(relative);
            _committed = true;
        }
        catch
        {
            foreach (var write in _writes)
                DeleteStagedTemp(write);
            throw;
        }
    }

    /// <summary>Asynchronously commits every staged directory, write, symbolic link and deletion.
    /// A write staged with <c>replace: false</c> fails if the destination already exists.</summary>
    public async Task CommitAsync(CancellationToken ct = default)
    {
        EnsureReady();
        ValidateLinks();
        try
        {
            if (_writes.Count > 0 || _links.Count > 0 || _directories.Count > 0)
                Directory.CreateDirectory(_root);
            foreach (var relative in _directories)
            {
                ct.ThrowIfCancellationRequested();
                CreateDirectoryTarget(relative);
            }
            foreach (var write in _writes)
            {
                ct.ThrowIfCancellationRequested();
                if (UsesUnixDescriptors)
                    await CommitWriteUnixAsync(write, ct).ConfigureAwait(false);
                else if (OperatingSystem.IsWindows())
                    await WindowsConfinedFile.CommitWriteAsync(
                        _root,
                        write.Relative,
                        write.Bytes,
                        write.TempName,
                        write.Replace,
                        ct).ConfigureAwait(false);
                else
                    await CommitWritePortableAsync(write, ct).ConfigureAwait(false);
            }
            foreach (var link in _links)
            {
                ct.ThrowIfCancellationRequested();
                CommitLink(link);
            }
            foreach (var relative in _deletes)
            {
                ct.ThrowIfCancellationRequested();
                DeleteTarget(relative);
            }
            _committed = true;
        }
        catch
        {
            foreach (var write in _writes)
                DeleteStagedTemp(write);
            throw;
        }
    }

    /// <summary>Discards staged bytes and best-effort removes staged temporary files. No target
    /// appears before commit.</summary>
    public void Dispose()
    {
        foreach (var write in _writes)
            DeleteStagedTemp(write);
        _writes.Clear();
        _links.Clear();
        _directories.Clear();
        _deletes.Clear();
    }

    internal static string NormalizeRelative(string relative)
    {
        if (!PathSafety.TryRelative(relative, out var normalized)
            || !string.Equals(normalized, relative, StringComparison.Ordinal)
            || normalized.Contains('\\', StringComparison.Ordinal))
        {
            throw new PathSafetyException(
                $"'{relative}' is not a normalized relative path for a confined write.");
        }
        return normalized;
    }

    private string Target(string relative)
    {
        var normalized = NormalizeRelative(relative);
        var target = Path.GetFullPath(Path.Combine(_root, normalized));
        if (!string.Equals(target, _root, PathComparison)
            && !target.StartsWith(
                _root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                PathComparison))
        {
            throw new PathSafetyException($"'{relative}' escapes the confined root.");
        }
        foreach (var seal in _seals)
        {
            if (string.Equals(target, seal, PathComparison)
                || target.StartsWith(
                    seal.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar,
                    PathComparison))
            {
                throw new PathSafetyException(
                    $"'{relative}' is inside sealed '{seal}'.");
            }
        }
        return normalized;
    }

    private string TargetUnique(string relative)
    {
        var normalized = Target(relative);
        if (!_targets.Add(normalized))
        {
            throw new InvalidOperationException(
                $"'{relative}' is already staged in this confined file set.");
        }
        return normalized;
    }

    private void EnsureReady()
    {
        if (_committed)
            throw new InvalidOperationException("A confined file set commits once.");
    }

    internal static void RefuseLinkedParent(string root, string relative)
    {
        var current = root;
        var segments = relative.Split('/');
        for (var index = 0; index < segments.Length - 1; index++)
        {
            current = Path.Combine(current, segments[index]);
            if (new DirectoryInfo(current).LinkTarget is not null
                || (Directory.Exists(current)
                    && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0))
            {
                throw new PathSafetyException(
                    $"'{relative}' would be accessed through a symbolic link.");
            }
            if (!Directory.Exists(current))
                return;
        }
    }

    internal static void RefuseLinkedTarget(string target)
    {
        if (new DirectoryInfo(target).LinkTarget is not null
            || (Directory.Exists(target)
                && (File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0))
        {
            throw new PathSafetyException($"'{target}' is a symbolic link.");
        }
    }

    private void CommitWrite(StagedWrite write)
    {
        if (UsesUnixDescriptors)
            CommitWriteUnix(write);
        else if (OperatingSystem.IsWindows())
            WindowsConfinedFile.CommitWrite(
                _root, write.Relative, write.Bytes, write.TempName, write.Replace);
        else
            CommitWritePortable(write);
    }

    private void CommitWriteUnix(StagedWrite write)
    {
        var target = Path.Combine(_root, write.Relative);
        var (directory, name) = Split(target);
        var parent = OpenParent(_root, directory);
        var temporary = write.TempName ?? TemporaryName();
        var temporaryConsumed = false;
        var published = false;
        try
        {
            if (write.TempName is null)
            {
                var handle = Native.openat(
                    parent,
                    temporary,
                    Native.OWriteOnly | Native.OCreate | Native.OExclusive
                        | Native.OCloseOnExec | Native.ONoFollow,
                    Native.Mode0600);
                if (handle < 0)
                    throw Native.Error($"cannot create '{target}'");
                WriteBytes(handle, write.Bytes!, write.Mode);
            }
            if (write.Replace)
            {
                if (Native.renameat(parent, temporary, parent, name) != 0)
                    throw Native.Error($"cannot replace '{target}'");
                temporaryConsumed = true;
                published = true;
            }
            else if (Native.linkat(parent, temporary, parent, name, 0) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == Native.EExist)
                    throw Native.Error($"'{target}' already exists.", error);
                throw Native.Error($"cannot publish '{target}'", error);
            }
            else
            {
                published = true;
            }
        }
        finally
        {
            if (!temporaryConsumed)
                _ = Native.unlinkat(parent, temporary, 0);
            if (published)
                _ = Native.fsync(parent);
            _ = Native.close(parent);
        }
    }

    private async Task CommitWriteUnixAsync(StagedWrite write, CancellationToken ct)
    {
        var target = Path.Combine(_root, write.Relative);
        var (directory, name) = Split(target);
        var parent = OpenParent(_root, directory);
        var temporary = write.TempName ?? TemporaryName();
        var temporaryConsumed = false;
        var published = false;
        try
        {
            if (write.TempName is null)
            {
                ct.ThrowIfCancellationRequested();
                var handle = Native.openat(
                    parent,
                    temporary,
                    Native.OWriteOnly | Native.OCreate | Native.OExclusive
                        | Native.OCloseOnExec | Native.ONoFollow,
                    Native.Mode0600);
                if (handle < 0)
                    throw Native.Error($"cannot create '{target}'");
                await WriteBytesAsync(handle, write.Bytes!, write.Mode, ct).ConfigureAwait(false);
            }
            ct.ThrowIfCancellationRequested();
            if (write.Replace)
            {
                if (Native.renameat(parent, temporary, parent, name) != 0)
                    throw Native.Error($"cannot replace '{target}'");
                temporaryConsumed = true;
                published = true;
            }
            else if (Native.linkat(parent, temporary, parent, name, 0) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == Native.EExist)
                    throw Native.Error($"'{target}' already exists.", error);
                throw Native.Error($"cannot publish '{target}'", error);
            }
            else
            {
                published = true;
            }
        }
        finally
        {
            if (!temporaryConsumed)
                _ = Native.unlinkat(parent, temporary, 0);
            if (published)
                _ = Native.fsync(parent);
            _ = Native.close(parent);
        }
    }

    private void CommitWritePortable(StagedWrite write)
    {
        var target = Path.Combine(_root, write.Relative);
        RefuseLinkedParent(_root, write.Relative);
        var directory = Path.GetDirectoryName(target)!;
        if (write.TempName is not null)
        {
            MovePortable(Path.Combine(directory, write.TempName), target, write.Replace);
            return;
        }
        if (write.Replace)
        {
            PublishPortable(target, write.Bytes!, write.Mode);
            return;
        }
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, TemporaryName());
        try
        {
            WritePortableTemp(path, write.Bytes!, write.Mode);
            MovePortable(path, target, replace: false);
        }
        catch
        {
            TryDeletePath(path);
            throw;
        }
    }

    private async Task CommitWritePortableAsync(StagedWrite write, CancellationToken ct)
    {
        var target = Path.Combine(_root, write.Relative);
        RefuseLinkedParent(_root, write.Relative);
        var directory = Path.GetDirectoryName(target)!;
        if (write.TempName is not null)
        {
            ct.ThrowIfCancellationRequested();
            MovePortable(Path.Combine(directory, write.TempName), target, write.Replace);
            return;
        }
        if (write.Replace)
        {
            await PublishPortableAsync(target, write.Bytes!, write.Mode, ct).ConfigureAwait(false);
            return;
        }
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, TemporaryName());
        try
        {
            await WritePortableTempAsync(path, write.Bytes!, write.Mode, ct).ConfigureAwait(false);
            MovePortable(path, target, replace: false);
        }
        catch
        {
            TryDeletePath(path);
            throw;
        }
    }

    private static void PublishPortable(string target, byte[] bytes, UnixFileMode? mode)
    {
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, TemporaryName());
        try
        {
            WritePortableTemp(path, bytes, mode);
            MovePortable(path, target, replace: true);
        }
        catch
        {
            TryDeletePath(path);
            throw;
        }
    }

    private static async Task PublishPortableAsync(
        string target,
        byte[] bytes,
        UnixFileMode? mode,
        CancellationToken ct)
    {
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, TemporaryName());
        try
        {
            await WritePortableTempAsync(path, bytes, mode, ct).ConfigureAwait(false);
            MovePortable(path, target, replace: true);
        }
        catch
        {
            TryDeletePath(path);
            throw;
        }
    }

    private static void MovePortable(string temporary, string target, bool replace)
    {
        try
        {
            File.Move(temporary, target, overwrite: replace);
        }
        catch (IOException exception) when (!replace && File.Exists(target))
        {
            throw new IOException($"'{target}' already exists.", exception);
        }
        catch (UnauthorizedAccessException exception) when (Directory.Exists(target))
        {
            // Windows reports a directory collision as access denied; callers and tests treat a
            // file write over a directory as the same IOException on every platform.
            throw new IOException($"'{target}' is a directory and cannot be replaced by a file.", exception);
        }
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(target));
    }

    private static void WritePortableTemp(string path, byte[] bytes, UnixFileMode? mode)
    {
        using (var output = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            64 * 1024,
            FileOptions.WriteThrough))
        {
            output.Write(bytes);
            output.Flush(flushToDisk: true);
        }
        ApplyMode(path, mode);
    }

    private static async Task WritePortableTempAsync(
        string path,
        byte[] bytes,
        UnixFileMode? mode,
        CancellationToken ct)
    {
        await using (var output = new FileStream(
            path,
            FileMode.CreateNew,
            FileAccess.Write,
            FileShare.None,
            64 * 1024,
            FileOptions.WriteThrough | FileOptions.Asynchronous))
        {
            await output.WriteAsync(bytes, ct).ConfigureAwait(false);
            await output.FlushAsync(ct).ConfigureAwait(false);
        }
        ApplyMode(path, mode);
    }

    private const int MaxLinkDepth = 40;

    /// <summary>Validates every staged link against the final tree before anything is published.
    /// Targets are resolved from each link's parent through the other staged links, so the result
    /// does not depend on commit order; existing on-disk symlinks are refused rather than read.</summary>
    private void ValidateLinks()
    {
        if (_links.Count == 0)
            return;
        var links = new Dictionary<string, StagedLink>(TargetComparison);
        foreach (var link in _links)
            links[link.Relative] = link;
        PreflightLinkPaths(links);
        var resolved = new Dictionary<string, ResolvedLink>(TargetComparison);
        foreach (var link in _links)
        {
            _ = ResolveStagedLink(
                link, links, resolved, new HashSet<string>(TargetComparison), depth: 0);
        }
    }

    /// <summary>Proves every staged link can actually be published before any target resolution
    /// treats it as part of the final tree. A final component may replace a file or an existing
    /// link, but not a real directory; parent components must be ordinary directories and cannot
    /// be other staged links.</summary>
    private void PreflightLinkPaths(IReadOnlyDictionary<string, StagedLink> links)
    {
        foreach (var link in links.Values)
        {
            var full = Path.Combine(_root, link.Relative);
            if (Directory.Exists(full) && !IsLinked(full))
            {
                throw new PathSafetyException(
                    $"Symbolic link '{link.Relative}' would replace a directory.");
            }

            var segments = link.Relative.Split('/');
            var parent = new List<string>(segments.Length);
            for (var index = 0; index < segments.Length - 1; index++)
            {
                parent.Add(segments[index]);
                var relative = string.Join('/', parent);
                if (links.ContainsKey(relative))
                {
                    throw new PathSafetyException(
                        $"Symbolic link '{link.Relative}' is below staged link '{relative}'.");
                }
                RefuseNonDirectory(relative, link.Relative);
            }
        }
    }

    private void RefuseNonDirectory(string relative, string owner)
    {
        var full = Path.Combine(_root, relative);
        if (IsLinked(full))
        {
            throw new PathSafetyException(
                $"Symbolic link '{owner}' is below link '{relative}'.");
        }
        if ((File.Exists(full) || Directory.Exists(full)) && !Directory.Exists(full))
        {
            throw new PathSafetyException(
                $"Symbolic link '{owner}' is below non-directory '{relative}'.");
        }
    }

    private ResolvedLink ResolveStagedLink(
        StagedLink link,
        IReadOnlyDictionary<string, StagedLink> links,
        IDictionary<string, ResolvedLink> resolved,
        HashSet<string> expanding,
        int depth)
    {
        if (resolved.TryGetValue(link.Relative, out var cached))
        {
            if (depth + cached.Height > MaxLinkDepth)
                throw TooDeep(link.Relative);
            return cached;
        }
        if (depth >= MaxLinkDepth || !expanding.Add(link.Relative))
        {
            throw TooDeep(link.Relative);
        }

        try
        {
            var result = new List<string>();
            var height = 1;
            var segments = link.Relative.Split('/');
            for (var index = 0; index < segments.Length - 1; index++)
            {
                result.Add(segments[index]);
                RefuseExistingLink(string.Join('/', result), link.Relative);
            }
            foreach (var segment in link.Target.Split('/'))
            {
                if (segment.Length == 0 || segment == ".")
                    continue;
                if (segment == "..")
                {
                    if (result.Count == 0)
                    {
                        throw new PathSafetyException(
                            $"Symbolic link '{link.Relative}' escapes the confined root.");
                    }
                    result.RemoveAt(result.Count - 1);
                    continue;
                }

                var candidate = result.Count == 0
                    ? segment
                    : string.Join('/', result) + "/" + segment;
                if (links.TryGetValue(candidate, out var nested))
                {
                    var nestedResolved = ResolveStagedLink(
                        nested, links, resolved, expanding, depth + 1);
                    result = new List<string>(nestedResolved.Path);
                    height = Math.Max(height, nestedResolved.Height + 1);
                    continue;
                }

                RefuseExistingLink(candidate, link.Relative);
                result.Add(segment);
            }

            if (depth + height > MaxLinkDepth)
                throw TooDeep(link.Relative);
            var computed = new ResolvedLink(result.ToArray(), height);
            resolved[link.Relative] = computed;
            return computed;
        }
        finally
        {
            expanding.Remove(link.Relative);
        }
    }

    private static PathSafetyException TooDeep(string relative) =>
        new($"Symbolic link '{relative}' has a cycle or is nested too deeply.");

    internal static bool IsLinked(string path)
    {
        var info = Directory.Exists(path)
            ? (FileSystemInfo)new DirectoryInfo(path)
            : new FileInfo(path);
        return info.LinkTarget is not null
            || ((File.Exists(path) || Directory.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0);
    }

    private void RefuseExistingLink(string relative, string owner)
    {
        if (IsLinked(Path.Combine(_root, relative)))
        {
            throw new PathSafetyException(
                $"Symbolic link '{owner}' resolves through existing link '{relative}'.");
        }
    }

    private void CommitLink(StagedLink link)
    {
        if (UsesUnixDescriptors)
            CommitLinkUnix(link);
        else if (OperatingSystem.IsWindows())
            WindowsConfinedFile.CommitLink(_root, link.Relative, link.Target);
        else
            CommitLinkPortable(link);
    }

    private void CommitLinkUnix(StagedLink link)
    {
        var target = Path.Combine(_root, link.Relative);
        var (directory, name) = Split(target);
        var parent = OpenParent(_root, directory);
        var temporary = TemporaryName();
        var consumed = false;
        try
        {
            if (Native.symlinkat(link.Target, parent, temporary) != 0)
                throw Native.Error($"cannot create symbolic link '{target}'");
            if (Native.renameat(parent, temporary, parent, name) != 0)
                throw Native.Error($"cannot replace '{target}'");
            consumed = true;
            _ = Native.fsync(parent);
        }
        finally
        {
            if (!consumed)
                _ = Native.unlinkat(parent, temporary, 0);
            _ = Native.close(parent);
        }
    }

    private void CommitLinkPortable(StagedLink link)
    {
        var target = Path.Combine(_root, link.Relative);
        RefuseLinkedParent(_root, link.Relative);
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temporary = Path.Combine(directory, TemporaryName());
        try
        {
            File.CreateSymbolicLink(temporary, link.Target);
            File.Move(temporary, target, overwrite: true);
            DurableFileSystem.FlushDirectory(directory);
        }
        catch
        {
            TryDeletePath(temporary);
            throw;
        }
    }

    /// <summary>Validates a link target as a path relative to the link's parent. The target may
    /// use <c>..</c> only while it stays below the set root; absolute, drive-qualified and
    /// outside-resolving targets are refused before staging.</summary>
    private static string LinkTarget(string relativeLink, string target)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        var text = target.Replace('\\', '/');
        if (text.StartsWith('/')
            || text.StartsWith('~')
            || (text.Length >= 2 && char.IsAsciiLetter(text[0]) && text[1] == ':'))
        {
            throw new PathSafetyException(
                $"Symbolic link '{relativeLink}' has an absolute target '{target}'.");
        }

        var resolved = new List<string>();
        var segments = relativeLink.Split('/');
        for (var index = 0; index < segments.Length - 1; index++)
            resolved.Add(segments[index]);
        foreach (var segment in text.Split('/'))
        {
            if (segment.Length == 0 || segment == ".")
                continue;
            if (segment == "..")
            {
                if (resolved.Count == 0)
                {
                    throw new PathSafetyException(
                        $"Symbolic link '{relativeLink}' escapes the confined root.");
                }
                resolved.RemoveAt(resolved.Count - 1);
                continue;
            }
            if (segment.Contains('\0'))
            {
                throw new PathSafetyException(
                    $"Symbolic link '{relativeLink}' has an invalid target.");
            }
            resolved.Add(segment);
        }
        return text;
    }

    private void CreateDirectoryTarget(string relative) => CreateDirectoryAt(_root, relative);

    internal static void CreateDirectoryAt(string root, string relative)
    {
        var target = Path.Combine(root, relative);
        if (UsesUnixDescriptors)
        {
            var handle = OpenParent(root, target);
            _ = Native.close(handle);
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            WindowsConfinedFile.CreateDirectory(root, relative);
            return;
        }
        RefuseLinkedParent(root, relative);
        RefuseLinkedTarget(target);
        Directory.CreateDirectory(target);
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(target));
    }

    private static void DeletePortable(string root, string relative)
    {
        RefuseLinkedParent(root, relative);
        var target = Path.Combine(root, relative);
        if (!File.Exists(target) && !Directory.Exists(target))
            return;
        if (IsLinked(target))
        {
            // Remove the link itself; never traverse it into its target.
            File.Delete(target);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(target));
            return;
        }
        if (File.Exists(target))
        {
            File.Delete(target);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(target));
        }
    }

    private static void DeleteUnix(string target, string root)
    {
        var (directory, name) = Split(target);
        var parent = OpenParent(root, directory, create: false);
        if (parent < 0)
            return;
        try
        {
            if (Native.unlinkat(parent, name, 0) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != Native.ENoEnt)
                    throw Native.Error($"cannot delete '{target}'", error);
            }
            else
            {
                _ = Native.fsync(parent);
            }
        }
        finally
        {
            _ = Native.close(parent);
        }
    }

    private void DeleteTarget(string relative)
    {
        if (UsesUnixDescriptors && !_portableDeletes)
            DeleteUnix(Path.Combine(_root, relative), _root);
        else if (OperatingSystem.IsWindows() && !_portableDeletes)
            WindowsConfinedFile.Delete(_root, relative);
        else
            DeletePortable(_root, relative);
    }

    private string StageStreamUnix(string relative, Stream source, UnixFileMode? mode)
    {
        var target = Path.Combine(_root, relative);
        var (directory, name) = Split(target);
        var parent = OpenParent(_root, directory);
        var temporary = TemporaryName();
        var handle = Native.openat(
            parent,
            temporary,
            Native.OWriteOnly | Native.OCreate | Native.OExclusive
                | Native.OCloseOnExec | Native.ONoFollow,
            Native.Mode0600);
        if (handle < 0)
        {
            _ = Native.close(parent);
            throw Native.Error($"cannot create '{target}'");
        }
        var kept = false;
        try
        {
            using var owned = new SafeFileHandle((IntPtr)handle, ownsHandle: true);
            using (var output = new FileStream(
                owned,
                FileAccess.Write,
                bufferSize: 64 * 1024,
                isAsync: false))
            {
                source.CopyTo(output, 64 * 1024);
                output.Flush(flushToDisk: true);
                ApplyMode(handle, mode);
            }
            kept = true;
            return temporary;
        }
        finally
        {
            if (!kept)
                _ = Native.unlinkat(parent, temporary, 0);
            _ = Native.close(parent);
        }
    }

    private async Task<string> StageStreamUnixAsync(
        string relative,
        Stream source,
        UnixFileMode? mode,
        CancellationToken ct)
    {
        var target = Path.Combine(_root, relative);
        var (directory, name) = Split(target);
        var parent = OpenParent(_root, directory);
        var temporary = TemporaryName();
        var handle = Native.openat(
            parent,
            temporary,
            Native.OWriteOnly | Native.OCreate | Native.OExclusive
                | Native.OCloseOnExec | Native.ONoFollow,
            Native.Mode0600);
        if (handle < 0)
        {
            _ = Native.close(parent);
            throw Native.Error($"cannot create '{target}'");
        }
        var kept = false;
        try
        {
            using var owned = new SafeFileHandle((IntPtr)handle, ownsHandle: true);
            await using (var output = new FileStream(
                owned,
                FileAccess.Write,
                bufferSize: 64 * 1024,
                isAsync: false))
            {
                await source.CopyToAsync(output, 64 * 1024, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
                ApplyMode(handle, mode);
            }
            kept = true;
            return temporary;
        }
        finally
        {
            if (!kept)
                _ = Native.unlinkat(parent, temporary, 0);
            _ = Native.close(parent);
        }
    }

    private string StageStreamPortable(string relative, Stream source, UnixFileMode? mode)
    {
        var target = Path.Combine(_root, relative);
        RefuseLinkedParent(_root, relative);
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temporary = TemporaryName();
        var path = Path.Combine(directory, temporary);
        try
        {
            using (var output = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.WriteThrough))
            {
                source.CopyTo(output, 64 * 1024);
                output.Flush(flushToDisk: true);
            }
            ApplyMode(path, mode);
            return temporary;
        }
        catch
        {
            TryDeletePath(path);
            throw;
        }
    }

    private async Task<string> StageStreamPortableAsync(
        string relative,
        Stream source,
        UnixFileMode? mode,
        CancellationToken ct)
    {
        var target = Path.Combine(_root, relative);
        RefuseLinkedParent(_root, relative);
        var directory = Path.GetDirectoryName(target)!;
        Directory.CreateDirectory(directory);
        var temporary = TemporaryName();
        var path = Path.Combine(directory, temporary);
        try
        {
            await using (var output = new FileStream(
                path,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                64 * 1024,
                FileOptions.WriteThrough | FileOptions.Asynchronous))
            {
                await source.CopyToAsync(output, 64 * 1024, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
            }
            ApplyMode(path, mode);
            return temporary;
        }
        catch
        {
            TryDeletePath(path);
            throw;
        }
    }

    private static void WriteBytes(int handle, byte[] bytes, UnixFileMode? mode)
    {
        using var owned = new SafeFileHandle((IntPtr)handle, ownsHandle: true);
        using var output = new FileStream(
            owned,
            FileAccess.Write,
            bufferSize: 64 * 1024,
            isAsync: false);
        output.Write(bytes);
        output.Flush(flushToDisk: true);
        ApplyMode(handle, mode);
    }

    private static async Task WriteBytesAsync(
        int handle,
        byte[] bytes,
        UnixFileMode? mode,
        CancellationToken ct)
    {
        using var owned = new SafeFileHandle((IntPtr)handle, ownsHandle: true);
        await using var output = new FileStream(
            owned,
            FileAccess.Write,
            bufferSize: 64 * 1024,
            isAsync: false);
        await output.WriteAsync(bytes, ct).ConfigureAwait(false);
        await output.FlushAsync(ct).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
        ApplyMode(handle, mode);
    }

    private static void ApplyMode(int handle, UnixFileMode? mode)
    {
        if (OperatingSystem.IsWindows())
            return;
        // openat is variadic, and the fixed P/Invoke signature does not pass its mode argument
        // reliably through every Apple ABI. Set the requested mode, or the owner-readable 0600
        // default, on the open descriptor before the temporary file can be published.
        var requested = mode ?? (UnixFileMode.UserRead | UnixFileMode.UserWrite);
        _ = Native.fchmod(handle, (uint)requested & 0x1FFu);
    }

    private static void ApplyMode(string path, UnixFileMode? mode)
    {
        if (OperatingSystem.IsWindows() || mode is not { } requested)
            return;
        try
        {
            File.SetUnixFileMode(path, requested);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Mode restoration is best effort on filesystems that cannot represent it.
        }
    }

    private void DeleteStagedTemp(StagedWrite write)
    {
        if (write.TempName is null)
            return;
        var target = Path.Combine(_root, write.Relative);
        var directory = Path.GetDirectoryName(target)!;
        if (OperatingSystem.IsWindows() && !_portableDeletes)
        {
            WindowsConfinedFile.DeleteStagedTemp(_root, write.Relative, write.TempName);
            return;
        }
        if (UsesUnixDescriptors && !_portableDeletes)
        {
            int parent;
            try
            {
                parent = OpenParent(_root, directory, create: false);
            }
            catch (Exception exception) when (exception is IOException or PathSafetyException)
            {
                return;
            }
            if (parent < 0)
                return;
            try
            {
                _ = Native.unlinkat(parent, write.TempName, 0);
            }
            finally
            {
                _ = Native.close(parent);
            }
            return;
        }
        try
        {
            RefuseLinkedParent(_root, write.Relative);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PathSafetyException)
        {
            return;
        }
        TryDeletePath(Path.Combine(directory, write.TempName));
    }

    private static void TryDeletePath(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort: the original failure is the useful diagnostic.
        }
    }

    internal static string TemporaryName() =>
        ".re-" + Guid.NewGuid().ToString("n") + ".tmp";

    internal static (string Directory, string Name) Split(string target)
    {
        var directory = Path.GetDirectoryName(target)
            ?? throw new PathSafetyException($"'{target}' has no parent directory.");
        return (directory, Path.GetFileName(target));
    }

    internal static int OpenParent(string root, string directory, bool create = true)
    {
        var full = Path.GetFullPath(directory);
        var trustedRoot = Path.GetFullPath(root);
        // The configured root itself is trusted and may sit behind a symlinked home or library
        // path; only the remainder below it is walked with O_NOFOLLOW.
        var handle = Native.open(
            trustedRoot,
            Native.ODirectory | Native.OCloseOnExec);
        if (handle < 0)
        {
            if (!create)
                return -1;
            Directory.CreateDirectory(trustedRoot);
            handle = Native.open(trustedRoot, Native.ODirectory | Native.OCloseOnExec);
        }
        if (handle < 0)
            throw Native.Error($"cannot open '{trustedRoot}'");
        var relative = Path.GetRelativePath(trustedRoot, full);
        if (relative == ".")
            return handle;
        if (relative == ".."
            || relative.StartsWith(
                ".." + Path.DirectorySeparatorChar,
                StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            _ = Native.close(handle);
            throw new PathSafetyException($"'{directory}' is outside the confined root.");
        }
        foreach (var segment in relative.Split(
            Path.DirectorySeparatorChar,
            StringSplitOptions.RemoveEmptyEntries))
        {
            var next = Native.openat(
                handle,
                segment,
                Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                0);
            if (next < 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error != Native.ENoEnt)
                {
                    _ = Native.close(handle);
                    throw Native.Error($"cannot open '{Path.Combine(directory, segment)}'", error);
                }
                if (!create)
                {
                    _ = Native.close(handle);
                    return -1;
                }
                if (Native.mkdirat(handle, segment, Native.Mode0755) != 0
                    && Marshal.GetLastPInvokeError() != Native.EExist)
                {
                    _ = Native.close(handle);
                    throw Native.Error($"cannot create '{Path.Combine(directory, segment)}'");
                }
                _ = Native.fsync(handle);
                next = Native.openat(
                    handle,
                    segment,
                    Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                    0);
                if (next < 0)
                {
                    _ = Native.close(handle);
                    throw Native.Error($"cannot open '{Path.Combine(directory, segment)}'");
                }
            }
            _ = Native.close(handle);
            handle = next;
        }
        return handle;
    }

    private sealed record StagedWrite(
        string Relative,
        byte[]? Bytes,
        string? TempName,
        UnixFileMode? Mode,
        bool Replace);

    private sealed record StagedLink(string Relative, string Target);

    private sealed record ResolvedLink(string[] Path, int Height);

    internal static class Native
    {
        internal const int OReadOnly = 0;
        internal const int OWriteOnly = 1;
        internal static readonly int OCreate = OperatingSystem.IsMacOS() ? 0x200 : 0x40;
        internal static readonly int OExclusive = OperatingSystem.IsMacOS() ? 0x800 : 0x80;
        internal static readonly int ODirectory = OperatingSystem.IsMacOS() ? 0x100000 : 0x10000;
        internal static readonly int ONoFollow = OperatingSystem.IsMacOS() ? 0x100 : 0x20000;
        internal static readonly int OCloseOnExec =
            OperatingSystem.IsMacOS() ? 0x1000000 : 0x80000;
        internal const int Mode0600 = 0x180;
        internal const int Mode0755 = 0x1ED;
        internal const int ENoEnt = 2;
        internal const int EExist = 17;
        internal const int EXDev = 18;
        internal const int ENotDir = 20;
        internal const int EIsDir = 21;
        internal const int EInval = 22;
        internal const int EPerm = 1;
        internal static readonly int ENotEmp = OperatingSystem.IsMacOS() ? 66 : 39;
        internal static readonly int ELoop = OperatingSystem.IsMacOS() ? 62 : 40;
        internal static readonly int AtRemoveDir = OperatingSystem.IsMacOS() ? 0x80 : 0x200;
        internal static readonly int DirentNameOffset = OperatingSystem.IsMacOS() ? 21 : 19;

        [DllImport("libc", SetLastError = true)]
        internal static extern int open(string path, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int openat(int dirfd, string path, int flags, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int mkdirat(int dirfd, string path, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int renameat(int olddirfd, string oldpath, int newdirfd, string newpath);

        [DllImport("libc", SetLastError = true)]
        internal static extern int renameat2(
            int olddirfd,
            string oldpath,
            int newdirfd,
            string newpath,
            uint flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int linkat(
            int olddirfd,
            string oldpath,
            int newdirfd,
            string newpath,
            int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int unlinkat(int dirfd, string path, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int symlinkat(string target, int newdirfd, string linkpath);

        [DllImport("libc", SetLastError = true)]
        internal static extern int fchmod(int fd, uint mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int fsync(int fd);

        [DllImport("libc", SetLastError = true)]
        internal static extern int dup(int fd);

        [DllImport("libc", SetLastError = true)]
        internal static extern IntPtr fdopendir(int fd);

        [DllImport("libc", SetLastError = true)]
        internal static extern IntPtr readdir(IntPtr directory);

        [DllImport("libc", SetLastError = true)]
        internal static extern int closedir(IntPtr directory);

        [DllImport("libc", SetLastError = true)]
        internal static extern int close(int fd);

        internal static IOException Error(string message, int? error = null) =>
            new(message, new System.ComponentModel.Win32Exception(
                error ?? Marshal.GetLastPInvokeError()));
    }
}

/// <summary>Anchored one-shot directory, link and move operations for callers that mutate a tree
/// directly under a trusted root. Linux and macOS walk every parent below the root through
/// no-follow directory descriptors; Windows walks relative to the root handle with
/// <c>FILE_OPEN_REPARSE_POINT</c>. The root itself is trusted and may sit behind a link; swapping
/// a parent inside the root for a link therefore cannot redirect the operation outside it.</summary>
public static class ConfinedFileSystem
{
    /// <summary>Creates <paramref name="relative"/> and any missing parents below
    /// <paramref name="root"/> without following a link.</summary>
    public static void CreateDirectory(string root, string relative)
    {
        var normalized = ConfinedFileSet.NormalizeRelative(relative);
        ConfinedFileSet.CreateDirectoryAt(Path.GetFullPath(root), normalized);
    }

    /// <summary>Deletes a file or link at <paramref name="relative"/> without following the link.
    /// A real directory is refused. Returns false when the entry does not exist.</summary>
    public static bool DeleteFileOrLink(string root, string relative)
    {
        var normalized = ConfinedFileSet.NormalizeRelative(relative);
        var fullRoot = Path.GetFullPath(root);
        if (ConfinedFileSet.UsesUnixDescriptors)
            return DeleteFileOrLinkUnix(fullRoot, normalized);
        if (OperatingSystem.IsWindows())
            return WindowsConfinedFile.DeleteFileOrLink(fullRoot, normalized);
        return DeleteFileOrLinkPortable(fullRoot, normalized);
    }

    /// <summary>Deletes a directory at <paramref name="relative"/>. A link at the final component
    /// is removed as a link, never traversed. Non-recursive deletion refuses a non-empty
    /// directory. Returns false when the entry does not exist.</summary>
    public static bool DeleteDirectory(string root, string relative, bool recursive = false)
    {
        var normalized = ConfinedFileSet.NormalizeRelative(relative);
        var fullRoot = Path.GetFullPath(root);
        if (ConfinedFileSet.UsesUnixDescriptors)
            return DeleteDirectoryUnix(fullRoot, normalized, recursive);
        if (OperatingSystem.IsWindows())
            return WindowsConfinedFile.DeleteDirectory(fullRoot, normalized, recursive);
        return DeleteDirectoryPortable(fullRoot, normalized, recursive);
    }

    /// <summary>Moves a file <paramref name="sourceRelative"/> below <paramref name="sourceRoot"/>
    /// to <paramref name="destinationRelative"/> below <paramref name="destinationRoot"/>. Both
    /// parents are walked without following a link. When <paramref name="replace"/> is false an
    /// existing destination is refused.</summary>
    public static void MoveFile(
        string sourceRoot,
        string sourceRelative,
        string destinationRoot,
        string destinationRelative,
        bool replace = false)
    {
        var source = ConfinedFileSet.NormalizeRelative(sourceRelative);
        var destination = ConfinedFileSet.NormalizeRelative(destinationRelative);
        var sourceFullRoot = Path.GetFullPath(sourceRoot);
        var destinationFullRoot = Path.GetFullPath(destinationRoot);
        if (ConfinedFileSet.UsesUnixDescriptors)
        {
            MoveUnix(
                sourceFullRoot, source, destinationFullRoot, destination,
                directory: false, replace);
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            WindowsConfinedFile.Move(
                sourceFullRoot, source, destinationFullRoot, destination,
                directory: false, replace);
            return;
        }
        MovePortable(
            sourceFullRoot, source, destinationFullRoot, destination,
            directory: false, replace);
    }

    /// <summary>Moves a directory <paramref name="sourceRelative"/> below
    /// <paramref name="sourceRoot"/> to <paramref name="destinationRelative"/> below
    /// <paramref name="destinationRoot"/>. Both parents are walked without following a link.
    /// When <paramref name="replace"/> is false an existing destination is refused.</summary>
    public static void MoveDirectory(
        string sourceRoot,
        string sourceRelative,
        string destinationRoot,
        string destinationRelative,
        bool replace = false)
    {
        var source = ConfinedFileSet.NormalizeRelative(sourceRelative);
        var destination = ConfinedFileSet.NormalizeRelative(destinationRelative);
        var sourceFullRoot = Path.GetFullPath(sourceRoot);
        var destinationFullRoot = Path.GetFullPath(destinationRoot);
        if (ConfinedFileSet.UsesUnixDescriptors)
        {
            MoveUnix(
                sourceFullRoot, source, destinationFullRoot, destination,
                directory: true, replace);
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            WindowsConfinedFile.Move(
                sourceFullRoot, source, destinationFullRoot, destination,
                directory: true, replace);
            return;
        }
        MovePortable(
            sourceFullRoot, source, destinationFullRoot, destination,
            directory: true, replace);
    }

    /// <summary>Creates a directory link at <paramref name="relative"/> pointing to
    /// <paramref name="target"/>. Linux and macOS create a symbolic link with the target text as
    /// given; Windows creates a junction (resolving a relative target against the link's parent).
    /// An existing file or link is replaced atomically where the platform permits; a real
    /// directory is refused.</summary>
    public static void CreateDirectoryLink(string root, string relative, string target)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        if (target.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The link target contains a NUL character.", nameof(target));
        var normalized = ConfinedFileSet.NormalizeRelative(relative);
        var fullRoot = Path.GetFullPath(root);
        if (ConfinedFileSet.UsesUnixDescriptors)
        {
            CreateLinkUnix(fullRoot, normalized, target);
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            WindowsConfinedFile.CreateLink(fullRoot, normalized, target, directory: true);
            return;
        }
        CreateLinkPortable(fullRoot, normalized, target, directory: true);
    }

    /// <summary>Creates a file link at <paramref name="relative"/> pointing to
    /// <paramref name="target"/>. Linux and macOS create a symbolic link with the target text as
    /// given; Windows creates a file symbolic link and preserves whether the target is relative.
    /// An existing file or link is replaced where the platform permits; a real directory is
    /// refused.</summary>
    public static void CreateFileLink(string root, string relative, string target)
    {
        ArgumentException.ThrowIfNullOrEmpty(target);
        if (target.Contains('\0', StringComparison.Ordinal))
            throw new ArgumentException("The link target contains a NUL character.", nameof(target));
        var normalized = ConfinedFileSet.NormalizeRelative(relative);
        var fullRoot = Path.GetFullPath(root);
        if (ConfinedFileSet.UsesUnixDescriptors)
        {
            CreateLinkUnix(fullRoot, normalized, target);
            return;
        }
        if (OperatingSystem.IsWindows())
        {
            WindowsConfinedFile.CreateLink(fullRoot, normalized, target, directory: false);
            return;
        }
        CreateLinkPortable(fullRoot, normalized, target, directory: false);
    }

    private static string FullPath(string root, string relative) =>
        Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));

    private static bool DeleteFileOrLinkUnix(string root, string relative)
    {
        var full = FullPath(root, relative);
        var (directory, name) = ConfinedFileSet.Split(full);
        var parent = ConfinedFileSet.OpenParent(root, directory, create: false);
        if (parent < 0)
            return false;
        try
        {
            if (ConfinedFileSet.Native.unlinkat(parent, name, 0) == 0)
            {
                _ = ConfinedFileSet.Native.fsync(parent);
                return true;
            }
            var error = Marshal.GetLastPInvokeError();
            if (error == ConfinedFileSet.Native.ENoEnt)
                return false;
            if (error == ConfinedFileSet.Native.EIsDir || error == ConfinedFileSet.Native.EPerm)
            {
                throw new IOException(
                    $"'{full}' is a directory.",
                    new System.ComponentModel.Win32Exception(error));
            }
            throw ConfinedFileSet.Native.Error($"cannot delete '{full}'", error);
        }
        finally
        {
            _ = ConfinedFileSet.Native.close(parent);
        }
    }

    private static bool DeleteDirectoryUnix(string root, string relative, bool recursive)
    {
        var full = FullPath(root, relative);
        var (directory, name) = ConfinedFileSet.Split(full);
        var parent = ConfinedFileSet.OpenParent(root, directory, create: false);
        if (parent < 0)
            return false;
        try
        {
            var child = ConfinedFileSet.Native.openat(
                parent,
                name,
                ConfinedFileSet.Native.ODirectory
                    | ConfinedFileSet.Native.ONoFollow
                    | ConfinedFileSet.Native.OCloseOnExec,
                0);
            if (child < 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == ConfinedFileSet.Native.ENoEnt)
                    return false;
                if (error == ConfinedFileSet.Native.ELoop
                    || error == ConfinedFileSet.Native.ENotDir)
                {
                    var probe = ConfinedFileSet.Native.openat(
                        parent,
                        name,
                        ConfinedFileSet.Native.OReadOnly
                            | ConfinedFileSet.Native.ONoFollow
                            | ConfinedFileSet.Native.OCloseOnExec,
                        0);
                    if (probe >= 0)
                    {
                        _ = ConfinedFileSet.Native.close(probe);
                        throw new IOException(
                            $"'{full}' is not a directory.",
                            new System.ComponentModel.Win32Exception(
                                ConfinedFileSet.Native.ENotDir));
                    }
                    var probeError = Marshal.GetLastPInvokeError();
                    if (probeError == ConfinedFileSet.Native.ENoEnt)
                        return false;
                    if (probeError != ConfinedFileSet.Native.ELoop)
                        throw ConfinedFileSet.Native.Error($"cannot open '{full}'", probeError);
                    if (ConfinedFileSet.Native.unlinkat(parent, name, 0) == 0)
                    {
                        _ = ConfinedFileSet.Native.fsync(parent);
                        return true;
                    }
                    var linkError = Marshal.GetLastPInvokeError();
                    if (linkError == ConfinedFileSet.Native.ENoEnt)
                        return false;
                    throw ConfinedFileSet.Native.Error($"cannot delete '{full}'", linkError);
                }
                throw ConfinedFileSet.Native.Error($"cannot open '{full}'", error);
            }
            try
            {
                if (recursive)
                    RemoveDirectoryContents(child, full);
                else if (HasDirectoryEntries(child))
                    throw new IOException($"'{full}' is not empty.");
            }
            finally
            {
                _ = ConfinedFileSet.Native.close(child);
            }
            if (ConfinedFileSet.Native.unlinkat(
                    parent,
                    name,
                    ConfinedFileSet.Native.AtRemoveDir) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == ConfinedFileSet.Native.ENoEnt)
                    return false;
                throw ConfinedFileSet.Native.Error($"cannot delete '{full}'", error);
            }
            _ = ConfinedFileSet.Native.fsync(parent);
            return true;
        }
        finally
        {
            _ = ConfinedFileSet.Native.close(parent);
        }
    }

    private static bool DeleteFileOrLinkPortable(string root, string relative)
    {
        ConfinedFileSet.RefuseLinkedParent(root, relative);
        var full = FullPath(root, relative);
        if (ConfinedFileSet.IsLinked(full))
        {
            File.Delete(full);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(full));
            return true;
        }
        if (Directory.Exists(full))
            throw new IOException($"'{full}' is a directory.");
        if (!File.Exists(full))
            return false;
        File.Delete(full);
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(full));
        return true;
    }

    private static bool DeleteDirectoryPortable(string root, string relative, bool recursive)
    {
        ConfinedFileSet.RefuseLinkedParent(root, relative);
        var full = FullPath(root, relative);
        if (ConfinedFileSet.IsLinked(full))
        {
            File.Delete(full);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(full));
            return true;
        }
        if (!Directory.Exists(full))
            return false;
        if (!recursive && Directory.EnumerateFileSystemEntries(full).Any())
            throw new IOException($"'{full}' is not empty.");
        Directory.Delete(full, recursive);
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(full));
        return true;
    }

    private static void MoveUnix(
        string sourceRoot,
        string sourceRelative,
        string destinationRoot,
        string destinationRelative,
        bool directory,
        bool replace)
    {
        var sourceFull = FullPath(sourceRoot, sourceRelative);
        var destinationFull = FullPath(destinationRoot, destinationRelative);
        var (sourceDirectory, sourceName) = ConfinedFileSet.Split(sourceFull);
        var (destinationDirectory, destinationName) = ConfinedFileSet.Split(destinationFull);
        var sourceParent = ConfinedFileSet.OpenParent(
            sourceRoot, sourceDirectory, create: false);
        if (sourceParent < 0)
        {
            throw new FileNotFoundException(
                $"Source '{sourceFull}' does not exist.", sourceFull);
        }
        try
        {
            var destinationParent = ConfinedFileSet.OpenParent(
                destinationRoot, destinationDirectory, create: true);
            try
            {
                if (RenameUnix(
                        sourceParent,
                        sourceName,
                        destinationParent,
                        destinationName,
                        replace))
                {
                    _ = ConfinedFileSet.Native.fsync(sourceParent);
                    _ = ConfinedFileSet.Native.fsync(destinationParent);
                    return;
                }
                var error = Marshal.GetLastPInvokeError();
                if (!directory && error == ConfinedFileSet.Native.EXDev)
                {
                    MoveFileCrossVolumeUnix(
                        sourceParent,
                        sourceName,
                        sourceFull,
                        destinationRoot,
                        destinationRelative,
                        replace);
                    return;
                }
                if (error == ConfinedFileSet.Native.EExist)
                {
                    throw new IOException(
                        $"'{destinationFull}' already exists.",
                        new System.ComponentModel.Win32Exception(error));
                }
                throw ConfinedFileSet.Native.Error(
                    $"cannot move '{sourceFull}' to '{destinationFull}'", error);
            }
            finally
            {
                _ = ConfinedFileSet.Native.close(destinationParent);
            }
        }
        finally
        {
            _ = ConfinedFileSet.Native.close(sourceParent);
        }
    }

    private static bool RenameUnix(
        int sourceParent,
        string sourceName,
        int destinationParent,
        string destinationName,
        bool replace)
    {
        if (replace)
            return ConfinedFileSet.Native.renameat(
                sourceParent, sourceName, destinationParent, destinationName) == 0;
        if (OperatingSystem.IsLinux())
        {
            try
            {
                if (ConfinedFileSet.Native.renameat2(
                        sourceParent,
                        sourceName,
                        destinationParent,
                        destinationName,
                        1) == 0)
                {
                    return true;
                }
                var error = Marshal.GetLastPInvokeError();
                if (error is not (ConfinedFileSet.Native.EInval or 38))
                    return false;
            }
            catch (Exception exception) when (exception is DllNotFoundException
                or EntryPointNotFoundException
                or MarshalDirectiveException)
            {
                // Fall through to the check-then-rename path on libc without renameat2.
            }
        }

        var probe = ConfinedFileSet.Native.openat(
            destinationParent,
            destinationName,
            ConfinedFileSet.Native.OReadOnly
                | ConfinedFileSet.Native.ONoFollow
                | ConfinedFileSet.Native.OCloseOnExec,
            0);
        if (probe >= 0)
        {
            _ = ConfinedFileSet.Native.close(probe);
            Marshal.SetLastPInvokeError(ConfinedFileSet.Native.EExist);
            return false;
        }
        var probeError = Marshal.GetLastPInvokeError();
        if (probeError != ConfinedFileSet.Native.ENoEnt)
        {
            Marshal.SetLastPInvokeError(ConfinedFileSet.Native.EExist);
            return false;
        }
        return ConfinedFileSet.Native.renameat(
            sourceParent, sourceName, destinationParent, destinationName) == 0;
    }

    private static void MoveFileCrossVolumeUnix(
        int sourceParent,
        string sourceName,
        string sourceFull,
        string destinationRoot,
        string destinationRelative,
        bool replace)
    {
        var descriptor = ConfinedFileSet.Native.openat(
            sourceParent,
            sourceName,
            ConfinedFileSet.Native.OReadOnly
                | ConfinedFileSet.Native.ONoFollow
                | ConfinedFileSet.Native.OCloseOnExec,
            0);
        if (descriptor < 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == ConfinedFileSet.Native.ELoop
                || error == ConfinedFileSet.Native.ENotDir)
                throw new IOException($"'{sourceFull}' is not a regular file.");
            throw ConfinedFileSet.Native.Error($"cannot open '{sourceFull}'", error);
        }
        UnixFileMode? mode = null;
        if (!OperatingSystem.IsWindows())
        {
            try
            {
                mode = File.GetUnixFileMode(sourceFull);
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                mode = null;
            }
        }
        using (var stream = new FileStream(
            new SafeFileHandle((IntPtr)descriptor, ownsHandle: true),
            FileAccess.Read,
            64 * 1024,
            isAsync: false))
        using (var set = new ConfinedFileSet(destinationRoot))
        {
            set.Write(destinationRelative, stream, mode, replace);
            set.Commit();
        }
        if (ConfinedFileSet.Native.unlinkat(sourceParent, sourceName, 0) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error != ConfinedFileSet.Native.ENoEnt)
                throw ConfinedFileSet.Native.Error($"cannot remove moved source '{sourceFull}'", error);
        }
        _ = ConfinedFileSet.Native.fsync(sourceParent);
    }

    private static void MovePortable(
        string sourceRoot,
        string sourceRelative,
        string destinationRoot,
        string destinationRelative,
        bool directory,
        bool replace)
    {
        ConfinedFileSet.RefuseLinkedParent(sourceRoot, sourceRelative);
        ConfinedFileSet.RefuseLinkedParent(destinationRoot, destinationRelative);
        var sourceFull = FullPath(sourceRoot, sourceRelative);
        var destinationFull = FullPath(destinationRoot, destinationRelative);
        if (directory)
        {
            if (!Directory.Exists(sourceFull))
                throw new DirectoryNotFoundException($"Source '{sourceFull}' does not exist.");
            if (Directory.Exists(destinationFull) || ConfinedFileSet.IsLinked(destinationFull))
                throw new IOException($"'{destinationFull}' already exists.");
            Directory.CreateDirectory(Path.GetDirectoryName(destinationFull)!);
            Directory.Move(sourceFull, destinationFull);
        }
        else
        {
            if (!File.Exists(sourceFull) && !ConfinedFileSet.IsLinked(sourceFull))
                throw new FileNotFoundException($"Source '{sourceFull}' does not exist.", sourceFull);
            if (!replace && (File.Exists(destinationFull)
                || Directory.Exists(destinationFull)
                || ConfinedFileSet.IsLinked(destinationFull)))
            {
                throw new IOException($"'{destinationFull}' already exists.");
            }
            Directory.CreateDirectory(Path.GetDirectoryName(destinationFull)!);
            File.Move(sourceFull, destinationFull, overwrite: replace);
        }
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(sourceFull));
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(destinationFull));
    }

    private static void CreateLinkUnix(string root, string relative, string target)
    {
        var full = FullPath(root, relative);
        var (directory, name) = ConfinedFileSet.Split(full);
        var parent = ConfinedFileSet.OpenParent(root, directory, create: true);
        var temporary = ConfinedFileSet.TemporaryName();
        var consumed = false;
        try
        {
            if (ConfinedFileSet.Native.symlinkat(target, parent, temporary) != 0)
                throw ConfinedFileSet.Native.Error($"cannot create symbolic link '{full}'");
            if (ConfinedFileSet.Native.renameat(parent, temporary, parent, name) != 0)
                throw ConfinedFileSet.Native.Error($"cannot replace '{full}'");
            consumed = true;
            _ = ConfinedFileSet.Native.fsync(parent);
        }
        finally
        {
            if (!consumed)
                _ = ConfinedFileSet.Native.unlinkat(parent, temporary, 0);
            _ = ConfinedFileSet.Native.close(parent);
        }
    }

    private static void CreateLinkPortable(
        string root,
        string relative,
        string target,
        bool directory)
    {
        ConfinedFileSet.RefuseLinkedParent(root, relative);
        var full = FullPath(root, relative);
        var parent = Path.GetDirectoryName(full)!;
        Directory.CreateDirectory(parent);
        if (ConfinedFileSet.IsLinked(full) || File.Exists(full))
        {
            File.Delete(full);
        }
        else if (Directory.Exists(full))
        {
            throw new IOException($"'{full}' is a directory.");
        }
        if (directory)
            Directory.CreateSymbolicLink(full, target);
        else
            File.CreateSymbolicLink(full, target);
        DurableFileSystem.FlushDirectory(parent);
    }

    private static void RemoveDirectoryContents(int descriptor, string label)
    {
        var duplicate = ConfinedFileSet.Native.dup(descriptor);
        if (duplicate < 0)
            throw ConfinedFileSet.Native.Error($"cannot read '{label}'");
        var stream = ConfinedFileSet.Native.fdopendir(duplicate);
        if (stream == IntPtr.Zero)
        {
            _ = ConfinedFileSet.Native.close(duplicate);
            throw ConfinedFileSet.Native.Error($"cannot read '{label}'");
        }
        try
        {
            while (true)
            {
                var entry = ConfinedFileSet.Native.readdir(stream);
                if (entry == IntPtr.Zero)
                    break;
                var name = Marshal.PtrToStringUTF8(
                    IntPtr.Add(entry, ConfinedFileSet.Native.DirentNameOffset));
                if (string.IsNullOrEmpty(name) || name is "." or "..")
                    continue;
                if (ConfinedFileSet.Native.unlinkat(descriptor, name, 0) == 0)
                    continue;
                var error = Marshal.GetLastPInvokeError();
                if (error == ConfinedFileSet.Native.ENoEnt)
                    continue;
                if (error != ConfinedFileSet.Native.EIsDir
                    && error != ConfinedFileSet.Native.EPerm)
                {
                    throw ConfinedFileSet.Native.Error($"cannot delete '{label}/{name}'", error);
                }
                var child = ConfinedFileSet.Native.openat(
                    descriptor,
                    name,
                    ConfinedFileSet.Native.ODirectory
                        | ConfinedFileSet.Native.ONoFollow
                        | ConfinedFileSet.Native.OCloseOnExec,
                    0);
                if (child < 0)
                {
                    var childError = Marshal.GetLastPInvokeError();
                    if (childError == ConfinedFileSet.Native.ENoEnt)
                        continue;
                    if (childError == ConfinedFileSet.Native.ELoop
                        || childError == ConfinedFileSet.Native.ENotDir)
                    {
                        if (ConfinedFileSet.Native.unlinkat(descriptor, name, 0) != 0
                            && Marshal.GetLastPInvokeError() != ConfinedFileSet.Native.ENoEnt)
                        {
                            throw ConfinedFileSet.Native.Error(
                                $"cannot delete '{label}/{name}'");
                        }
                        continue;
                    }
                    throw ConfinedFileSet.Native.Error(
                        $"cannot open '{label}/{name}'", childError);
                }
                try
                {
                    RemoveDirectoryContents(child, label + "/" + name);
                }
                finally
                {
                    _ = ConfinedFileSet.Native.close(child);
                }
                if (ConfinedFileSet.Native.unlinkat(
                        descriptor,
                        name,
                        ConfinedFileSet.Native.AtRemoveDir) != 0
                    && Marshal.GetLastPInvokeError() != ConfinedFileSet.Native.ENoEnt)
                {
                    throw ConfinedFileSet.Native.Error($"cannot delete '{label}/{name}'");
                }
            }
        }
        finally
        {
            _ = ConfinedFileSet.Native.closedir(stream);
        }
    }

    private static bool HasDirectoryEntries(int descriptor)
    {
        var duplicate = ConfinedFileSet.Native.dup(descriptor);
        if (duplicate < 0)
            throw ConfinedFileSet.Native.Error("cannot read directory");
        var stream = ConfinedFileSet.Native.fdopendir(duplicate);
        if (stream == IntPtr.Zero)
        {
            _ = ConfinedFileSet.Native.close(duplicate);
            throw ConfinedFileSet.Native.Error("cannot read directory");
        }
        try
        {
            while (true)
            {
                var entry = ConfinedFileSet.Native.readdir(stream);
                if (entry == IntPtr.Zero)
                    return false;
                var name = Marshal.PtrToStringUTF8(
                    IntPtr.Add(entry, ConfinedFileSet.Native.DirentNameOffset));
                if (!string.IsNullOrEmpty(name) && name is not "." and not "..")
                    return true;
            }
        }
        finally
        {
            _ = ConfinedFileSet.Native.closedir(stream);
        }
    }
}

/// <summary>Anchored path mutations used by the deployment and delivery executors. On Linux every
/// parent below the caller's root is opened with <c>O_DIRECTORY|O_NOFOLLOW</c> and the final
/// rename/unlink/symlink runs through those descriptors, so swapping a parent to a link cannot
/// redirect the effect outside the root. Other platforms keep the documented check-then-act path
/// operations with reparse-point checks.</summary>
internal static class ConfinedPaths
{
    private const int AtRemoveDir = 0x200;
    private const int ENoEnt = 2;
    private const int EExist = 17;
    private const int EXDev = 18;
    private const int ENotDir = 20;
    private const int EIsDir = 21;
    private const int EInval = 22;
    private const int EPerM = 1;
    private const int ELoop = 40;

    internal readonly record struct Parent(int Descriptor, string Name) : IDisposable
    {
        public void Dispose()
        {
            if (Name is not null && Descriptor >= 0)
                DurableFileSystem.CloseDescriptor(Descriptor);
        }
    }

    internal static void EnsureDirectory(string root, string directory, Action<string>? created = null)
    {
        var full = Path.GetFullPath(directory);
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        if (string.Equals(rootFull, full, comparison))
        {
            if (!Directory.Exists(rootFull))
            {
                created?.Invoke(rootFull);
                Directory.CreateDirectory(rootFull);
                DurableFileSystem.FlushDirectory(Path.GetDirectoryName(rootFull));
            }
            return;
        }
        if (!OperatingSystem.IsLinux())
        {
            RefuseLinkedParents(rootFull, full);
            if (IsLinkedPath(full))
                throw new IOException($"'{full}' is a symbolic link.");
            if (Directory.Exists(full))
                return;
            var current = rootFull;
            var relative = Relative(rootFull, full);
            if (relative.Length == 0)
                return;
            foreach (var segment in relative.Split(Path.DirectorySeparatorChar))
            {
                current = Path.Combine(current, segment);
                if (Directory.Exists(current))
                    continue;
                created?.Invoke(current);
                Directory.CreateDirectory(current);
                DurableFileSystem.FlushDirectory(Path.GetDirectoryName(current));
            }
            return;
        }

        var descriptor = OpenRoot(rootFull, create: true);
        try
        {
            var relative = Relative(rootFull, full);
            if (relative.Length == 0)
                return;
            var current = rootFull;
            foreach (var segment in relative.Split(
                Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, segment);
                var next = Native.openat(
                    descriptor,
                    segment,
                    Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                    0);
                if (next >= 0)
                {
                    _ = Native.close(descriptor);
                    descriptor = next;
                    continue;
                }
                var error = Marshal.GetLastPInvokeError();
                if (error == ENotDir || error == ELoop)
                    throw new IOException($"'{current}' crosses a symbolic link.");
                if (error != ENoEnt)
                    throw Native.Error($"cannot open '{current}'", error);
                created?.Invoke(current);
                if (Native.mkdirat(descriptor, segment, Native.Mode0755) != 0
                    && Marshal.GetLastPInvokeError() != EExist)
                {
                    throw Native.Error($"cannot create '{current}'");
                }
                _ = Native.fsync(descriptor);
                next = Native.openat(
                    descriptor,
                    segment,
                    Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                    0);
                if (next < 0)
                    throw Native.Error($"cannot open '{current}'");
                _ = Native.close(descriptor);
                descriptor = next;
            }
        }
        finally
        {
            _ = Native.close(descriptor);
        }
    }

    /// <summary>Moves one path. The destination must be below <paramref name="destinationRoot"/>;
    /// the source uses the same no-follow walk when it is below <paramref name="sourceRoot"/> and
    /// resolves normally when it is an external caller-owned staging path.</summary>
    internal static void Move(
        string source,
        string? sourceRoot,
        string destination,
        string destinationRoot,
        bool crossVolumeFallback = false)
    {
        var sourceFull = Path.GetFullPath(source);
        var destinationFull = Path.GetFullPath(destination);
        if (!OperatingSystem.IsLinux())
        {
            if (sourceRoot is not null && PathSafety.IsWithin(sourceRoot, sourceFull))
                RefuseLinkedParents(sourceRoot, sourceFull);
            RefuseLinkedParents(destinationRoot, destinationFull);
            if (Directory.Exists(sourceFull))
                Directory.Move(sourceFull, destinationFull);
            else
                File.Move(sourceFull, destinationFull);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(sourceFull));
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(destinationFull));
            return;
        }

        var sourceParent = sourceRoot is not null
            && PathSafety.IsWithin(sourceRoot, sourceFull)
            ? OpenParent(sourceRoot, sourceFull, create: false)
            : OpenExternalParent(sourceFull);
        try
        {
            using var destinationParent = OpenParent(
                destinationRoot, destinationFull, create: true);
            if (RenameNoReplace(
                sourceParent.Descriptor,
                sourceParent.Name,
                destinationParent.Descriptor,
                destinationParent.Name))
            {
                _ = Native.fsync(sourceParent.Descriptor);
                _ = Native.fsync(destinationParent.Descriptor);
                return;
            }
            var error = Marshal.GetLastPInvokeError();
            if (error == EXDev && crossVolumeFallback)
            {
                MoveCrossVolume(sourceParent, destinationParent);
                return;
            }
            if (error == EExist)
            {
                throw new IOException(
                    $"'{destinationFull}' already exists.",
                    new System.ComponentModel.Win32Exception(error));
            }
            throw Native.Error($"cannot move '{sourceFull}' to '{destinationFull}'", error);
        }
        finally
        {
            sourceParent.Dispose();
        }
    }

    /// <summary>Deletes a file, symbolic link or (when <paramref name="recursive"/>) directory
    /// through an anchored parent descriptor and fsyncs that parent after the unlink.</summary>
    internal static bool Delete(string target, string root, bool recursive = true)
    {
        var full = Path.GetFullPath(target);
        if (!OperatingSystem.IsLinux())
        {
            RefuseLinkedParents(root, full);
            if (Directory.Exists(full) && !IsLinkedPath(full))
            {
                if (!recursive)
                    Directory.Delete(full);
                else
                    Directory.Delete(full, recursive: true);
                DurableFileSystem.FlushDirectory(Path.GetDirectoryName(full));
                return true;
            }
            if (!File.Exists(full) && new FileInfo(full).LinkTarget is null)
                return false;
            File.Delete(full);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(full));
            return true;
        }

        if (!TryOpenParent(root, full, create: false, out var parent))
            return false;
        try
        {
            if (Native.unlinkat(parent.Descriptor, parent.Name, 0) == 0)
            {
                _ = Native.fsync(parent.Descriptor);
                return true;
            }
            var error = Marshal.GetLastPInvokeError();
            if (error == ENoEnt)
                return false;
            if ((error != EIsDir && error != EPerM) || !recursive)
                throw Native.Error($"cannot delete '{full}'", error);

            var child = Native.openat(
                parent.Descriptor,
                parent.Name,
                Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                0);
            if (child < 0)
            {
                var childError = Marshal.GetLastPInvokeError();
                if (childError == ENoEnt)
                    return false;
                if (childError is ELoop or ENotDir)
                {
                    if (Native.unlinkat(parent.Descriptor, parent.Name, 0) == 0)
                    {
                        _ = Native.fsync(parent.Descriptor);
                        return true;
                    }
                    throw Native.Error($"cannot delete '{full}'");
                }
                throw Native.Error($"cannot open '{full}'", childError);
            }
            try
            {
                RemoveContents(child, full);
                _ = Native.fsync(child);
            }
            finally
            {
                _ = Native.close(child);
            }
            if (Native.unlinkat(parent.Descriptor, parent.Name, AtRemoveDir) != 0
                && Marshal.GetLastPInvokeError() != ENoEnt)
            {
                throw Native.Error($"cannot delete '{full}'");
            }
            _ = Native.fsync(parent.Descriptor);
            return true;
        }
        finally
        {
            parent.Dispose();
        }
    }

    internal static Parent OpenParentForWrite(string root, string fullPath) =>
        OpenParent(root, fullPath, create: true);

    internal static string AnchoredPath(int directory, string name) =>
        "/proc/self/fd/"
        + directory.ToString(CultureInfo.InvariantCulture)
        + "/" + name;

    internal static void PublishNoReplace(int directory, string temporary, string name)
    {
        if (Native.linkat(directory, temporary, directory, name, 0) != 0)
        {
            var error = Marshal.GetLastPInvokeError();
            if (error == EExist)
                throw new IOException(
                    $"'{name}' already exists.",
                    new System.ComponentModel.Win32Exception(error));
            throw Native.Error($"cannot publish '{name}'", error);
        }
        _ = Native.unlinkat(directory, temporary, 0);
        _ = Native.fsync(directory);
    }

    internal static bool TryUnlinkAt(int directory, string name, bool flush = true)
    {
        if (Native.unlinkat(directory, name, 0) == 0)
        {
            if (flush)
                _ = Native.fsync(directory);
            return true;
        }
        var error = Marshal.GetLastPInvokeError();
        if (error == ENoEnt)
            return false;
        throw Native.Error($"cannot delete '{name}'", error);
    }

    internal static bool TryDeleteEmptyDirectory(string root, string folder)
    {
        var full = Path.GetFullPath(folder);
        if (!OperatingSystem.IsLinux())
        {
            RefuseLinkedParents(root, full);
            if (!Directory.Exists(full) || IsLinkedPath(full)
                || Directory.EnumerateFileSystemEntries(full).Any())
            {
                return false;
            }
            Directory.Delete(full);
            DurableFileSystem.FlushDirectory(Path.GetDirectoryName(full));
            return true;
        }
        if (!TryOpenParent(root, full, create: false, out var parent))
            return false;
        try
        {
            if (Native.unlinkat(parent.Descriptor, parent.Name, AtRemoveDir) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error is ENoEnt or ENotDir or ELoop or EExist or 39)
                    return false;
                throw Native.Error($"cannot delete '{full}'", error);
            }
            _ = Native.fsync(parent.Descriptor);
            return true;
        }
        finally
        {
            parent.Dispose();
        }
    }

    private static bool RenameNoReplace(
        int sourceDirectory,
        string sourceName,
        int destinationDirectory,
        string destinationName)
    {
        try
        {
            if (Native.renameat2(
                sourceDirectory,
                sourceName,
                destinationDirectory,
                destinationName,
                1) == 0)
            {
                return true;
            }
            var error = Marshal.GetLastPInvokeError();
            if (error is not (EInval or 38))
                return false;
        }
        catch (Exception exception) when (exception is DllNotFoundException
            or EntryPointNotFoundException
            or MarshalDirectiveException)
        {
            // Older libc without renameat2 falls through to the check-then-rename path.
        }

        // Fallback for libc without renameat2: refuse an existing entry, then rename. Linux
        // filesystems with renameat2 use the atomic no-replace flag above.
        var probe = Native.openat(
            destinationDirectory,
            destinationName,
            Native.OReadOnly | Native.ONoFollow | Native.OCloseOnExec,
            0);
        if (probe >= 0)
        {
            _ = Native.close(probe);
            Marshal.SetLastPInvokeError(EExist);
            return false;
        }
        var probeError = Marshal.GetLastPInvokeError();
        if (probeError != ENoEnt)
        {
            // ELOOP means a symbolic link already occupies the destination.
            Marshal.SetLastPInvokeError(EExist);
            return false;
        }
        if (Native.renameat(
            sourceDirectory,
            sourceName,
            destinationDirectory,
            destinationName) == 0)
        {
            return true;
        }
        return false;
    }

    private static void MoveCrossVolume(Parent source, Parent destination)
    {
        var link = ReadLinkAt(source.Descriptor, source.Name);
        var temporary = ".re-" + Guid.NewGuid().ToString("n") + ".tmp";
        var created = false;
        try
        {
            if (link is not null)
            {
                if (Native.symlinkat(link, destination.Descriptor, temporary) != 0)
                    throw Native.Error($"cannot recreate symbolic link '{source.Name}'");
                created = true;
            }
            else
            {
                var fileDescriptor = Native.openat(
                    source.Descriptor,
                    source.Name,
                    Native.ONoFollow | Native.OCloseOnExec,
                    0);
                if (fileDescriptor < 0)
                    throw Native.Error($"cannot open '{source.Name}'");
                try
                {
                    var anchoredSource = "/proc/self/fd/"
                        + fileDescriptor.ToString(CultureInfo.InvariantCulture);
                    var anchoredDestination = "/proc/self/fd/"
                        + destination.Descriptor.ToString(CultureInfo.InvariantCulture)
                        + "/" + temporary;
                    ContentDeploymentLinks.Copy(anchoredSource, anchoredDestination);
                    created = true;
                }
                finally
                {
                    _ = Native.close(fileDescriptor);
                }
            }

            if (Native.linkat(
                destination.Descriptor,
                temporary,
                destination.Descriptor,
                destination.Name,
                0) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                throw Native.Error(
                    $"cannot publish '{destination.Name}'", error);
            }
            _ = Native.unlinkat(destination.Descriptor, temporary, 0);
            created = false;
            _ = Native.fsync(destination.Descriptor);
            if (Native.unlinkat(source.Descriptor, source.Name, 0) != 0
                && Marshal.GetLastPInvokeError() != ENoEnt)
            {
                throw Native.Error($"cannot remove moved source '{source.Name}'");
            }
            _ = Native.fsync(source.Descriptor);
        }
        catch
        {
            if (created)
                _ = Native.unlinkat(destination.Descriptor, temporary, 0);
            throw;
        }
    }

    private static void RemoveContents(int directory, string label)
    {
        var duplicate = Native.dup(directory);
        if (duplicate < 0)
            throw Native.Error($"cannot read '{label}'");
        var stream = Native.fdopendir(duplicate);
        if (stream == IntPtr.Zero)
        {
            _ = Native.close(duplicate);
            throw Native.Error($"cannot read '{label}'");
        }
        try
        {
            while (true)
            {
                var entry = Native.readdir(stream);
                if (entry == IntPtr.Zero)
                    break;
                // Linux dirent: ino(8), off(8), reclen(2), type(1), name at offset 19.
                var name = Marshal.PtrToStringUTF8(entry + 19);
                if (string.IsNullOrEmpty(name) || name is "." or "..")
                    continue;
                if (Native.unlinkat(directory, name, 0) == 0)
                    continue;
                var error = Marshal.GetLastPInvokeError();
                if (error == ENoEnt)
                    continue;
                if (error != EIsDir && error != EPerM)
                    throw Native.Error($"cannot delete '{label}/{name}'", error);

                var child = Native.openat(
                    directory,
                    name,
                    Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                    0);
                if (child < 0)
                {
                    var childError = Marshal.GetLastPInvokeError();
                    if (childError == ENoEnt)
                        continue;
                    if (childError is ELoop or ENotDir)
                    {
                        if (Native.unlinkat(directory, name, 0) != 0
                            && Marshal.GetLastPInvokeError() != ENoEnt)
                        {
                            throw Native.Error($"cannot delete '{label}/{name}'");
                        }
                        continue;
                    }
                    throw Native.Error($"cannot open '{label}/{name}'", childError);
                }
                try
                {
                    RemoveContents(child, label + "/" + name);
                }
                finally
                {
                    _ = Native.close(child);
                }
                if (Native.unlinkat(directory, name, AtRemoveDir) != 0
                    && Marshal.GetLastPInvokeError() != ENoEnt)
                {
                    throw Native.Error($"cannot delete '{label}/{name}'");
                }
            }
        }
        finally
        {
            _ = Native.closedir(stream);
        }
    }

    private static Parent OpenParent(string root, string fullPath, bool create)
    {
        if (!TryOpenParent(root, fullPath, create, out var parent))
            throw new IOException($"Cannot open the parent directory of '{fullPath}'.");
        return parent;
    }

    private static bool TryOpenParent(
        string root,
        string fullPath,
        bool create,
        out Parent parent)
    {
        parent = default;
        var full = Path.GetFullPath(fullPath);
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (string.Equals(rootFull, full, StringComparison.Ordinal)
            || !PathSafety.IsWithin(rootFull, full))
        {
            throw new IOException($"'{full}' is outside root '{rootFull}'.");
        }

        var relative = Path.GetRelativePath(rootFull, full);
        var segments = relative.Split(
            Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new IOException($"'{full}' has no file name below '{rootFull}'.");
        var name = segments[^1];
        var descriptor = OpenRoot(rootFull, create);
        if (descriptor < 0)
        {
            parent = new Parent(-1, name);
            return false;
        }
        try
        {
            for (var index = 0; index < segments.Length - 1; index++)
            {
                var segment = segments[index];
                var next = Native.openat(
                    descriptor,
                    segment,
                    Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                    0);
                if (next < 0)
                {
                    var error = Marshal.GetLastPInvokeError();
                    if (error == ENoEnt && create)
                    {
                        if (Native.mkdirat(descriptor, segment, Native.Mode0755) != 0
                            && Marshal.GetLastPInvokeError() != EExist)
                        {
                            throw Native.Error(
                                $"cannot create '{Path.Combine(rootFull, segment)}'");
                        }
                        _ = Native.fsync(descriptor);
                        next = Native.openat(
                            descriptor,
                            segment,
                            Native.ODirectory | Native.ONoFollow | Native.OCloseOnExec,
                            0);
                        if (next < 0)
                            throw Native.Error(
                                $"cannot open '{Path.Combine(rootFull, segment)}'");
                    }
                    else if (error == ENoEnt)
                    {
                        _ = Native.close(descriptor);
                        descriptor = -1;
                        parent = new Parent(-1, name);
                        return false;
                    }
                    else if (error is ELoop or ENotDir)
                    {
                        throw new IOException(
                            $"'{Path.Combine(rootFull, segment)}' crosses a symbolic link.");
                    }
                    else
                    {
                        throw Native.Error(
                            $"cannot open '{Path.Combine(rootFull, segment)}'", error);
                    }
                }
                _ = Native.close(descriptor);
                descriptor = next;
            }
            parent = new Parent(descriptor, name);
            descriptor = -1;
            return true;
        }
        finally
        {
            if (descriptor >= 0)
                _ = Native.close(descriptor);
        }
    }

    private static Parent OpenExternalParent(string fullPath)
    {
        var full = Path.GetFullPath(fullPath);
        var directory = Path.GetDirectoryName(full)
            ?? throw new IOException($"'{full}' has no parent directory.");
        var name = Path.GetFileName(full);
        if (string.IsNullOrEmpty(name))
            throw new IOException($"'{full}' has no file name.");
        var descriptor = Native.open(directory, Native.ODirectory | Native.OCloseOnExec);
        if (descriptor < 0)
            throw Native.Error($"cannot open '{directory}'");
        return new Parent(descriptor, name);
    }

    private static int OpenRoot(string root, bool create)
    {
        var descriptor = Native.open(root, Native.ODirectory | Native.OCloseOnExec);
        if (descriptor >= 0)
            return descriptor;
        if (!create)
            return -1;
        Directory.CreateDirectory(root);
        DurableFileSystem.FlushDirectory(Path.GetDirectoryName(root));
        descriptor = Native.open(root, Native.ODirectory | Native.OCloseOnExec);
        if (descriptor < 0)
            throw Native.Error($"cannot open '{root}'");
        return descriptor;
    }

    private static string Relative(string root, string full)
    {
        var relative = Path.GetRelativePath(root, full);
        if (relative == ".")
            return string.Empty;
        if (relative == ".."
            || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            || Path.IsPathRooted(relative))
        {
            throw new IOException($"'{full}' escapes root '{root}'.");
        }
        return relative;
    }

    private static void RefuseLinkedParents(string root, string fullPath)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var full = Path.GetFullPath(fullPath);
        if (!PathSafety.IsWithin(rootFull, full)
            || string.Equals(rootFull, full, StringComparison.Ordinal))
        {
            throw new IOException($"'{full}' is outside root '{rootFull}'.");
        }
        var current = rootFull;
        var segments = Relative(rootFull, full).Split(
            Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
        for (var index = 0; index < segments.Length - 1; index++)
        {
            current = Path.Combine(current, segments[index]);
            if (IsLinkedPath(current))
                throw new IOException($"'{full}' crosses a symbolic link.");
            if (!Directory.Exists(current))
                return;
        }
    }

    private static bool IsLinkedPath(string path)
    {
        try
        {
            if (new DirectoryInfo(path).LinkTarget is not null
                || new FileInfo(path).LinkTarget is not null)
            {
                return true;
            }
            return (File.Exists(path) || Directory.Exists(path))
                && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string? ReadLinkAt(int directory, string name)
    {
        var buffer = new byte[4096];
        var length = Native.readlinkat(directory, name, buffer, (nuint)buffer.Length);
        if (length >= 0)
            return Encoding.UTF8.GetString(buffer, 0, checked((int)length));
        var error = Marshal.GetLastPInvokeError();
        if (error == EInval)
            return null;
        throw Native.Error($"cannot inspect '{name}'", error);
    }

    private static class Native
    {
        internal const int OReadOnly = 0;
        internal const int ODirectory = 0x10000;
        internal const int ONoFollow = 0x20000;
        internal const int OCloseOnExec = 0x80000;
        internal const int Mode0755 = 0x1ED;

        [DllImport("libc", EntryPoint = "open", SetLastError = true)]
        internal static extern int open(string path, int flags);

        [DllImport("libc", EntryPoint = "openat", SetLastError = true)]
        internal static extern int openat(int dirfd, string path, int flags, int mode);

        [DllImport("libc", EntryPoint = "mkdirat", SetLastError = true)]
        internal static extern int mkdirat(int dirfd, string path, int mode);

        [DllImport("libc", EntryPoint = "renameat", SetLastError = true)]
        internal static extern int renameat(
            int olddirfd, string oldpath, int newdirfd, string newpath);

        [DllImport("libc", EntryPoint = "renameat2", SetLastError = true)]
        internal static extern int renameat2(
            int olddirfd,
            string oldpath,
            int newdirfd,
            string newpath,
            uint flags);

        [DllImport("libc", EntryPoint = "linkat", SetLastError = true)]
        internal static extern int linkat(
            int olddirfd, string oldpath, int newdirfd, string newpath, int flags);

        [DllImport("libc", EntryPoint = "symlinkat", SetLastError = true)]
        internal static extern int symlinkat(string target, int newdirfd, string linkpath);

        [DllImport("libc", EntryPoint = "unlinkat", SetLastError = true)]
        internal static extern int unlinkat(int dirfd, string path, int flags);

        [DllImport("libc", EntryPoint = "readlinkat", SetLastError = true)]
        internal static extern nint readlinkat(
            int dirfd, string path, [Out] byte[] buffer, nuint bufferSize);

        [DllImport("libc", EntryPoint = "fsync", SetLastError = true)]
        internal static extern int fsync(int fd);

        [DllImport("libc", EntryPoint = "close", SetLastError = true)]
        internal static extern int close(int fd);

        [DllImport("libc", EntryPoint = "dup", SetLastError = true)]
        internal static extern int dup(int fd);

        [DllImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
        internal static extern IntPtr fdopendir(int fd);

        [DllImport("libc", EntryPoint = "readdir", SetLastError = true)]
        internal static extern IntPtr readdir(IntPtr directory);

        [DllImport("libc", EntryPoint = "closedir", SetLastError = true)]
        internal static extern int closedir(IntPtr directory);

        internal static IOException Error(string message, int? error = null) =>
            new(message, new System.ComponentModel.Win32Exception(
                error ?? Marshal.GetLastPInvokeError()));
    }
}
