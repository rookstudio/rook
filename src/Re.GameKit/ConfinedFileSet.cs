using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Re.GameKit;

/// <summary>A set of writes, directories and deletions confined to one root and committed without
/// following a symbolic link. On Linux every parent directory is opened with
/// <c>O_DIRECTORY|O_NOFOLLOW</c> and the final rename happens through that descriptor, so replacing
/// a parent with a link between the check and the write is refused rather than followed. Other
/// platforms keep the lexical check and reparse-point refusal. Sealed roots are refused before the
/// first byte, independently of the caller's own consent flags. Streamed writes are staged into a
/// sibling temporary file inside the target directory, so a target never appears before commit and
/// disposal removes the staged temporary files.</summary>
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

    private readonly string _root;
    private readonly string[] _seals;
    private readonly List<StagedWrite> _writes = [];
    private readonly List<string> _directories = [];
    private readonly List<string> _deletes = [];
    private readonly HashSet<string> _targets = new(TargetComparison);
    private bool _committed;

    /// <summary>Creates a set over <paramref name="root"/>. Every target is relative to it.</summary>
    /// <param name="root">The absolute or relative directory every write stays below.</param>
    /// <param name="sealedRoots">Directories nothing may write or delete below.</param>
    public ConfinedFileSet(string root, IEnumerable<string>? sealedRoots = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.GetFullPath(root);
        _seals = (sealedRoots ?? [])
            .Where(seal => !string.IsNullOrWhiteSpace(seal))
            .Select(Path.GetFullPath)
            .ToArray();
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
            var temporary = OperatingSystem.IsLinux()
                ? StageStreamLinux(normalized, source, mode)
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
            var temporary = OperatingSystem.IsLinux()
                ? await StageStreamLinuxAsync(normalized, source, mode, ct).ConfigureAwait(false)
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

    /// <summary>Stages one file deletion.</summary>
    public void Remove(string relative) => _deletes.Add(Target(relative));

    /// <summary>Commits every staged directory, write and deletion. Each file is published
    /// atomically through a fresh no-follow parent walk; a write staged with
    /// <c>replace: false</c> fails if the destination already exists. A failure leaves earlier
    /// targets committed, later targets uncommitted and their temporary files removed.</summary>
    public void Commit()
    {
        EnsureReady();
        try
        {
            if (_writes.Count > 0 || _directories.Count > 0)
                Directory.CreateDirectory(_root);
            foreach (var relative in _directories)
                CreateDirectoryTarget(relative);
            foreach (var write in _writes)
                CommitWrite(write);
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

    /// <summary>Asynchronously commits every staged directory, write and deletion. A write
    /// staged with <c>replace: false</c> fails if the destination already exists.</summary>
    public async Task CommitAsync(CancellationToken ct = default)
    {
        EnsureReady();
        try
        {
            if (_writes.Count > 0 || _directories.Count > 0)
                Directory.CreateDirectory(_root);
            foreach (var relative in _directories)
            {
                ct.ThrowIfCancellationRequested();
                CreateDirectoryTarget(relative);
            }
            foreach (var write in _writes)
            {
                ct.ThrowIfCancellationRequested();
                if (OperatingSystem.IsLinux())
                    await CommitWriteLinuxAsync(write, ct).ConfigureAwait(false);
                else
                    await CommitWritePortableAsync(write, ct).ConfigureAwait(false);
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
        _directories.Clear();
        _deletes.Clear();
    }

    private string Target(string relative)
    {
        if (!PathSafety.TryRelative(relative, out var normalized)
            || !string.Equals(normalized, relative, StringComparison.Ordinal)
            || normalized.Contains('\\', StringComparison.Ordinal))
        {
            throw new PathSafetyException(
                $"'{relative}' is not a normalized relative path for a confined write.");
        }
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

    private static void RefuseLinkedParent(string root, string relative)
    {
        var current = root;
        var segments = relative.Split('/');
        for (var index = 0; index < segments.Length - 1; index++)
        {
            current = Path.Combine(current, segments[index]);
            if (!Directory.Exists(current))
                return;
            if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0
                || new DirectoryInfo(current).LinkTarget is not null)
            {
                throw new PathSafetyException(
                    $"'{relative}' would be written through a symbolic link.");
            }
        }
    }

    private static void RefuseLinkedTarget(string target)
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
        if (OperatingSystem.IsLinux())
            CommitWriteLinux(write);
        else
            CommitWritePortable(write);
    }

    private void CommitWriteLinux(StagedWrite write)
    {
        var target = Path.Combine(_root, write.Relative);
        var (directory, name) = Split(target);
        var parent = OpenParent(_root, directory);
        var temporary = write.TempName ?? TemporaryName();
        var temporaryConsumed = false;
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
            }
            else if (Native.linkat(parent, temporary, parent, name, 0) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == Native.EExist)
                    throw Native.Error($"'{target}' already exists.", error);
                throw Native.Error($"cannot publish '{target}'", error);
            }
        }
        finally
        {
            if (!temporaryConsumed)
                _ = Native.unlinkat(parent, temporary, 0);
            _ = Native.close(parent);
        }
    }

    private async Task CommitWriteLinuxAsync(StagedWrite write, CancellationToken ct)
    {
        var target = Path.Combine(_root, write.Relative);
        var (directory, name) = Split(target);
        var parent = OpenParent(_root, directory);
        var temporary = write.TempName ?? TemporaryName();
        var temporaryConsumed = false;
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
            }
            else if (Native.linkat(parent, temporary, parent, name, 0) != 0)
            {
                var error = Marshal.GetLastPInvokeError();
                if (error == Native.EExist)
                    throw Native.Error($"'{target}' already exists.", error);
                throw Native.Error($"cannot publish '{target}'", error);
            }
        }
        finally
        {
            if (!temporaryConsumed)
                _ = Native.unlinkat(parent, temporary, 0);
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
            AtomicFile.Write(target, write.Bytes!, write.Mode);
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
            await AtomicFile.WriteAsync(target, write.Bytes!, write.Mode, ct).ConfigureAwait(false);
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

    private void CreateDirectoryTarget(string relative)
    {
        var target = Path.Combine(_root, relative);
        if (OperatingSystem.IsLinux())
        {
            var handle = OpenParent(_root, target);
            _ = Native.close(handle);
            return;
        }
        RefuseLinkedParent(_root, relative);
        RefuseLinkedTarget(target);
        Directory.CreateDirectory(target);
    }

    private static void DeletePortable(string target)
    {
        if (!File.Exists(target) && !Directory.Exists(target))
            return;
        if ((File.GetAttributes(target) & FileAttributes.ReparsePoint) != 0
            || new DirectoryInfo(target).LinkTarget is not null)
        {
            File.Delete(target);
            return;
        }
        if (File.Exists(target))
            File.Delete(target);
    }

    private static void DeleteLinux(string target, string root)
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
        }
        finally
        {
            _ = Native.close(parent);
        }
    }

    private void DeleteTarget(string relative)
    {
        var target = Path.Combine(_root, relative);
        if (OperatingSystem.IsLinux())
            DeleteLinux(target, _root);
        else
            DeletePortable(target);
    }

    private string StageStreamLinux(string relative, Stream source, UnixFileMode? mode)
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

    private async Task<string> StageStreamLinuxAsync(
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
        if (OperatingSystem.IsWindows() || mode is not { } requested)
            return;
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
        if (OperatingSystem.IsLinux())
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

    private static string TemporaryName() =>
        ".re-" + Guid.NewGuid().ToString("n") + ".tmp";

    private static (string Directory, string Name) Split(string target)
    {
        var directory = Path.GetDirectoryName(target)
            ?? throw new PathSafetyException($"'{target}' has no parent directory.");
        return (directory, Path.GetFileName(target));
    }

    private static int OpenParent(string root, string directory, bool create = true)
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

    private static class Native
    {
        internal const int OReadOnly = 0;
        internal const int OWriteOnly = 1;
        internal const int OCreate = 0x40;
        internal const int OExclusive = 0x80;
        internal const int ODirectory = 0x10000;
        internal const int ONoFollow = 0x20000;
        internal const int OCloseOnExec = 0x80000;
        internal const int Mode0600 = 0x180;
        internal const int Mode0755 = 0x1ED;
        internal const int ENoEnt = 2;
        internal const int EExist = 17;

        [DllImport("libc", SetLastError = true)]
        internal static extern int open(string path, int flags);

        [DllImport("libc", SetLastError = true)]
        internal static extern int openat(int dirfd, string path, int flags, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int mkdirat(int dirfd, string path, int mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int renameat(int olddirfd, string oldpath, int newdirfd, string newpath);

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
        internal static extern int fchmod(int fd, uint mode);

        [DllImport("libc", SetLastError = true)]
        internal static extern int close(int fd);

        internal static IOException Error(string message, int? error = null) =>
            new(message, new System.ComponentModel.Win32Exception(
                error ?? Marshal.GetLastPInvokeError()));
    }
}
