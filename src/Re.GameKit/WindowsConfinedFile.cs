using System.Buffers;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Re.GameKit;

/// <summary>Handle-relative file publication for <see cref="ConfinedFileSet"/> on Windows. The
/// configured root is opened once, every parent segment is opened with
/// <c>FILE_OPEN_REPARSE_POINT</c> and checked for a reparse attribute, and the temporary file,
/// rename and delete run against that parent handle through <c>NtCreateFile</c>,
/// <c>NtSetInformationFile</c> and <c>SetFileInformationByHandle</c>. Swapping a parent path for a
/// symbolic link or junction after it was opened therefore cannot redirect the write outside the
/// original directory. The root itself is trusted and may sit behind a link.</summary>
internal static class WindowsConfinedFile
{
    private const uint FileListDirectory = 0x00000001;
    private const uint FileAddFile = 0x00000002;
    private const uint FileAddSubdirectory = 0x00000004;
    private const uint FileReadEa = 0x00000008;
    private const uint FileWriteEa = 0x00000010;
    private const uint FileTraverse = 0x00000020;
    private const uint FileDeleteChild = 0x00000040;
    private const uint FileReadAttributes = 0x00000080;
    private const uint FileWriteAttributes = 0x00000100;
    private const uint DeleteAccess = 0x00010000;
    private const uint ReadControl = 0x00020000;
    private const uint Synchronize = 0x00100000;

    private const uint DirectoryAccess =
        FileListDirectory | FileAddFile | FileAddSubdirectory | FileReadEa | FileWriteEa
        | FileTraverse | FileDeleteChild | FileReadAttributes | FileWriteAttributes
        | DeleteAccess | ReadControl | Synchronize;

    private const uint FileAccess =
        0x00000001 | 0x00000002 | FileReadEa | FileWriteEa
        | FileReadAttributes | FileWriteAttributes | DeleteAccess | ReadControl | Synchronize;

    private const uint ShareAll = 0x7;
    private const uint FileOpen = 1;
    private const uint FileCreate = 2;

    private const uint FileDirectoryFile = 0x00000001;
    private const uint FileSynchronousIoNonAlert = 0x00000020;
    private const uint FileNonDirectoryFile = 0x00000040;
    private const uint FileOpenForBackupIntent = 0x00004000;
    private const uint FileOpenReparsePoint = 0x00200000;

    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    private const uint OpenExisting = 3;
    private const uint FileFlagBackupSemantics = 0x02000000;
    private const int FileRenameInformation = 10;
    private const int FileDispositionInfo = 4;
    private const int FileAttributeTagInfo = 9;
    private const int FileDirectoryInformation = 1;
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint IoReparseTagSymlink = 0xA000000C;
    private const uint IoReparseTagMountPoint = 0xA0000003;
    private const uint SymlinkFlagRelative = 1;
    private const uint StatusNoMoreFiles = 0x80000006;
    private const int ErrorNotSameDevice = 17;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;
    private const int ErrorFileExists = 80;
    private const int ErrorAlreadyExists = 183;
    private const uint StatusObjectTypeMismatch = 0xC0000024;
    private const uint StatusObjectNameNotFound = 0xC0000034;
    private const uint StatusObjectNameCollision = 0xC0000035;
    private const uint StatusObjectPathNotFound = 0xC000003A;
    private const uint StatusFileIsADirectory = 0xC00000BA;
    private const uint StatusNotADirectory = 0xC0000103;

    internal static void CommitWrite(
        string root,
        string relative,
        byte[]? bytes,
        string? tempName,
        bool replace)
    {
        using var parent = RequireParent(root, relative);
        var name = FileName(relative);
        var temporary = tempName ?? TemporaryName();
        var handle = tempName is null
            ? CreateNewFile(parent, temporary, root, relative)
            : OpenRegularFile(parent, temporary, root, relative);
        var consumed = false;
        try
        {
            if (tempName is null)
            {
                RandomAccess.Write(handle, bytes!, 0);
                Flush(handle, root, relative);
            }
            Rename(handle, parent, name, replace, Path.Combine(root, relative));
            consumed = true;
        }
        finally
        {
            if (!consumed)
                TryMarkDelete(handle);
            handle.Dispose();
            if (!consumed && tempName is null)
                TryDeleteChild(parent, temporary);
        }
    }

    internal static async Task CommitWriteAsync(
        string root,
        string relative,
        byte[]? bytes,
        string? tempName,
        bool replace,
        CancellationToken ct)
    {
        using var parent = RequireParent(root, relative);
        var name = FileName(relative);
        var temporary = tempName ?? TemporaryName();
        var handle = tempName is null
            ? CreateNewFile(parent, temporary, root, relative)
            : OpenRegularFile(parent, temporary, root, relative);
        var consumed = false;
        try
        {
            if (tempName is null)
            {
                ct.ThrowIfCancellationRequested();
                RandomAccess.Write(handle, bytes!, 0);
                Flush(handle, root, relative);
            }
            ct.ThrowIfCancellationRequested();
            Rename(handle, parent, name, replace, Path.Combine(root, relative));
            consumed = true;
        }
        finally
        {
            if (!consumed)
                TryMarkDelete(handle);
            handle.Dispose();
            if (!consumed && tempName is null)
                TryDeleteChild(parent, temporary);
        }
    }

    internal static string StageStream(string root, string relative, Stream source)
    {
        using var parent = RequireParent(root, relative);
        var temporary = TemporaryName();
        var handle = CreateNewFile(parent, temporary, root, relative);
        var kept = false;
        try
        {
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                long offset = 0;
                int read;
                while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
                {
                    RandomAccess.Write(handle, buffer.AsSpan(0, read), offset);
                    offset += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            Flush(handle, root, relative);
            kept = true;
            return temporary;
        }
        finally
        {
            if (!kept)
                TryMarkDelete(handle);
            handle.Dispose();
            if (!kept)
                TryDeleteChild(parent, temporary);
        }
    }

    internal static async Task<string> StageStreamAsync(
        string root,
        string relative,
        Stream source,
        CancellationToken ct)
    {
        using var parent = RequireParent(root, relative);
        var temporary = TemporaryName();
        var handle = CreateNewFile(parent, temporary, root, relative);
        var kept = false;
        try
        {
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                long offset = 0;
                int read;
                while ((read = await source
                    .ReadAsync(buffer.AsMemory(0, buffer.Length), ct)
                    .ConfigureAwait(false)) > 0)
                {
                    ct.ThrowIfCancellationRequested();
                    RandomAccess.Write(handle, buffer.AsSpan(0, read), offset);
                    offset += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            Flush(handle, root, relative);
            kept = true;
            return temporary;
        }
        finally
        {
            if (!kept)
                TryMarkDelete(handle);
            handle.Dispose();
            if (!kept)
                TryDeleteChild(parent, temporary);
        }
    }

    internal static void CommitLink(string root, string relative, string target)
    {
        using var parent = RequireParent(root, relative);
        var name = FileName(relative);
        var temporary = TemporaryName();
        var handle = CreateNewFile(parent, temporary, root, relative);
        var published = false;
        try
        {
            SetRelativeSymlink(handle, target, root, relative);
            Rename(handle, parent, name, replace: true, Path.Combine(root, relative));
            published = true;
        }
        finally
        {
            if (!published)
                TryMarkDelete(handle);
            handle.Dispose();
            if (!published)
                TryDeleteChild(parent, temporary);
        }
    }

    internal static void CreateDirectory(string root, string relative)
    {
        using var parent = RequireParent(root, relative);
        using var directory = OpenChildDirectory(parent, FileName(relative), create: true)
            ?? throw new IOException($"cannot create '{Path.Combine(root, relative)}'");
    }

    internal static void Delete(string root, string relative)
    {
        using var parent = OpenParent(root, ParentRelative(relative), create: false);
        if (parent is null)
            return;
        DeleteChild(parent, FileName(relative));
    }

    internal static void DeleteStagedTemp(string root, string relative, string tempName)
    {
        try
        {
            using var parent = OpenParent(root, ParentRelative(relative), create: false);
            if (parent is null)
                return;
            TryDeleteChild(parent, tempName);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PathSafetyException)
        {
            // Best effort: the original commit failure is the actionable diagnostic.
        }
    }

    internal static bool DeleteFileOrLink(string root, string relative)
    {
        using var parent = OpenParent(root, ParentRelative(relative), create: false);
        if (parent is null)
            return false;
        return DeleteFileOrLinkChild(parent, FileName(relative));
    }

    internal static bool DeleteDirectory(string root, string relative, bool recursive)
    {
        using var parent = OpenParent(root, ParentRelative(relative), create: false);
        if (parent is null)
            return false;
        var name = FileName(relative);
        var label = Path.Combine(root, relative);
        var handle = NtCreate(
            parent,
            name,
            DirectoryAccess,
            FileOpen,
            FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                | FileOpenForBackupIntent,
            FileAttributeDirectory,
            out var status);
        if (handle is null)
        {
            if (IsMissing(status))
                return false;
            if (!IsDirectoryError(status))
                throw Error($"cannot delete '{label}'", status);
            using var file = NtCreate(
                parent,
                name,
                DeleteAccess | FileReadAttributes | Synchronize,
                FileOpen,
                FileNonDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
                0,
                out status);
            if (file is null)
            {
                if (IsMissing(status))
                    return false;
                throw Error($"cannot delete '{label}'", status);
            }
            if ((GetInfo(file).Attributes & FileAttributeReparsePoint) == 0)
                throw new IOException($"'{label}' is not a directory.");
            if (!TryMarkDelete(file))
            {
                throw new IOException(
                    $"cannot delete '{label}'",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
            return true;
        }
        try
        {
            var attributes = GetInfo(handle).Attributes;
            if ((attributes & FileAttributeReparsePoint) != 0)
            {
                if (!TryMarkDelete(handle))
                {
                    throw new IOException(
                        $"cannot delete '{label}'",
                        new Win32Exception(Marshal.GetLastWin32Error()));
                }
                return true;
            }
            if (recursive)
                DeleteDirectoryContents(handle, label);
            else if (HasDirectoryEntries(handle, label))
                throw new IOException($"'{label}' is not empty.");
            if (!TryMarkDelete(handle))
            {
                throw new IOException(
                    $"cannot delete '{label}'",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
            return true;
        }
        finally
        {
            handle.Dispose();
        }
    }

    internal static void Move(
        string sourceRoot,
        string sourceRelative,
        string destinationRoot,
        string destinationRelative,
        bool directory,
        bool replace)
    {
        using var sourceParent = OpenParent(
            sourceRoot, ParentRelative(sourceRelative), create: false);
        var sourceLabel = Path.Combine(sourceRoot, sourceRelative);
        if (sourceParent is null)
            throw new FileNotFoundException($"Source '{sourceLabel}' does not exist.", sourceLabel);
        using var destinationParent = OpenParent(
            destinationRoot, ParentRelative(destinationRelative), create: true)
            ?? throw new IOException(
                $"Cannot open the parent directory of '{Path.Combine(destinationRoot, destinationRelative)}'.");
        var sourceName = FileName(sourceRelative);
        var destinationName = FileName(destinationRelative);
        var destinationLabel = Path.Combine(destinationRoot, destinationRelative);
        var handle = NtCreate(
            sourceParent,
            sourceName,
            directory
                ? DirectoryAccess
                : DeleteAccess | 0x00000001 | FileReadAttributes | Synchronize,
            FileOpen,
            directory
                ? FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                    | FileOpenForBackupIntent
                : FileNonDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
            directory ? FileAttributeDirectory : 0,
            out var status);
        if (handle is null)
        {
            if (IsMissing(status))
                throw new FileNotFoundException($"Source '{sourceLabel}' does not exist.", sourceLabel);
            throw Error($"cannot open '{sourceLabel}'", status);
        }
        try
        {
            var attributes = GetInfo(handle).Attributes;
            if (directory && (attributes & FileAttributeDirectory) == 0)
                throw new IOException($"'{sourceLabel}' is not a directory.");
            if (!directory && (attributes & FileAttributeDirectory) != 0)
                throw new IOException($"'{sourceLabel}' is a directory.");
            try
            {
                Rename(handle, destinationParent, destinationName, replace, destinationLabel);
            }
            catch (IOException exception) when (!directory && IsCrossVolume(exception))
            {
                MoveFileCrossVolume(
                    handle,
                    destinationParent,
                    destinationName,
                    replace,
                    destinationRoot,
                    destinationRelative,
                    destinationLabel);
            }
        }
        finally
        {
            handle.Dispose();
        }
    }

    internal static void CreateLink(
        string root,
        string relative,
        string target,
        bool directory)
    {
        using var parent = RequireParent(root, relative);
        var name = FileName(relative);
        var label = Path.Combine(root, relative);
        RemoveReplaceableChild(parent, name, label);
        var temporary = TemporaryName();
        if (directory)
        {
            var handle = NtCreate(
                parent,
                temporary,
                DirectoryAccess,
                FileCreate,
                FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
                FileAttributeDirectory,
                out var status);
            if (handle is null)
                throw Error($"cannot create directory link '{label}'", status);
            var published = false;
            try
            {
                SetJunction(handle, target, root, relative);
                Rename(handle, parent, name, replace: false, label);
                published = true;
            }
            finally
            {
                if (!published)
                    TryMarkDelete(handle);
                handle.Dispose();
                if (!published)
                    TryDeleteChild(parent, temporary);
            }
            return;
        }

        var fileHandle = CreateNewFile(parent, temporary, root, relative);
        var filePublished = false;
        try
        {
            SetSymlink(
                fileHandle,
                target,
                root,
                relative,
                relativeTarget: !Path.IsPathRooted(target));
            Rename(fileHandle, parent, name, replace: false, label);
            filePublished = true;
        }
        finally
        {
            if (!filePublished)
                TryMarkDelete(fileHandle);
            fileHandle.Dispose();
            if (!filePublished)
                TryDeleteChild(parent, temporary);
        }
    }

    private static SafeFileHandle RequireParent(string root, string relative) =>
        OpenParent(root, ParentRelative(relative), create: true)
        ?? throw new IOException(
            $"Cannot open the parent directory of '{Path.Combine(root, relative)}'.");

    private static SafeFileHandle? OpenParent(
        string root,
        string parentRelative,
        bool create)
    {
        var current = OpenRoot(root, create);
        if (current is null)
            return null;
        try
        {
            if (parentRelative.Length == 0)
            {
                var rootHandle = current;
                current = null;
                return rootHandle;
            }
            foreach (var segment in parentRelative.Split(
                '/', StringSplitOptions.RemoveEmptyEntries))
            {
                var next = OpenChildDirectory(current, segment, create);
                current.Dispose();
                if (next is null)
                {
                    current = null;
                    return null;
                }
                current = next;
            }
            var result = current;
            current = null;
            return result;
        }
        finally
        {
            current?.Dispose();
        }
    }

    private static SafeFileHandle? OpenRoot(string root, bool create)
    {
        var handle = CreateFileW(
            root,
            DirectoryAccess,
            ShareAll,
            IntPtr.Zero,
            OpenExisting,
            FileFlagBackupSemantics,
            IntPtr.Zero);
        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastWin32Error();
            handle.Dispose();
            if (error is ErrorFileNotFound or ErrorPathNotFound)
            {
                if (!create)
                    return null;
            }
            else
            {
                throw new IOException(
                    $"cannot open '{root}'",
                    new Win32Exception(error));
            }
            Directory.CreateDirectory(root);
            handle = CreateFileW(
                root,
                DirectoryAccess,
                ShareAll,
                IntPtr.Zero,
                OpenExisting,
                FileFlagBackupSemantics,
                IntPtr.Zero);
            if (handle.IsInvalid)
            {
                error = Marshal.GetLastWin32Error();
                handle.Dispose();
                throw new IOException($"cannot open '{root}'", new Win32Exception(error));
            }
        }
        if ((GetInfo(handle).Attributes & FileAttributeDirectory) == 0)
        {
            handle.Dispose();
            throw new IOException($"'{root}' is not a directory.");
        }
        return handle;
    }

    private static SafeFileHandle? OpenChildDirectory(
        SafeFileHandle parent,
        string segment,
        bool create)
    {
        var handle = NtCreate(
            parent,
            segment,
            DirectoryAccess,
            FileOpen,
            FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                | FileOpenForBackupIntent,
            FileAttributeDirectory,
            out var status);
        if (handle is null)
        {
            if (IsNotDirectoryError(status))
                throw new IOException(
                    $"cannot open directory '{segment}': it is not a directory.");
            if (!IsMissing(status))
                throw Error($"cannot open directory '{segment}'", status);
            if (!create)
                return null;
            handle = NtCreate(
                parent,
                segment,
                DirectoryAccess,
                FileCreate,
                FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
                FileAttributeDirectory,
                out status);
            if (handle is null)
            {
                if (unchecked((uint)status) != StatusObjectNameCollision)
                    throw Error($"cannot create directory '{segment}'", status);
                handle = NtCreate(
                    parent,
                    segment,
                    DirectoryAccess,
                    FileOpen,
                    FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                        | FileOpenForBackupIntent,
                    FileAttributeDirectory,
                    out status);
                if (handle is null)
                    throw Error($"cannot open directory '{segment}'", status);
            }
        }
        if ((GetInfo(handle).Attributes & FileAttributeReparsePoint) != 0)
        {
            handle.Dispose();
            throw new IOException(
                $"'{segment}' is a symbolic link or reparse point.");
        }
        return handle;
    }

    private static SafeFileHandle CreateNewFile(
        SafeFileHandle parent,
        string name,
        string root,
        string relative)
    {
        var handle = NtCreate(
            parent,
            name,
            FileAccess,
            FileCreate,
            FileNonDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
            0,
            out var status);
        if (handle is null)
            throw Error($"cannot create '{Path.Combine(root, relative)}'", status);
        return handle;
    }

    private static SafeFileHandle OpenRegularFile(
        SafeFileHandle parent,
        string name,
        string root,
        string relative)
    {
        var handle = NtCreate(
            parent,
            name,
            FileAccess,
            FileOpen,
            FileNonDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
            0,
            out var status);
        if (handle is null)
            throw Error($"cannot open staged file for '{Path.Combine(root, relative)}'", status);
        if ((GetInfo(handle).Attributes & FileAttributeReparsePoint) != 0)
        {
            handle.Dispose();
            throw new IOException(
                $"staged file for '{Path.Combine(root, relative)}' is a link or reparse point.");
        }
        return handle;
    }

    private static void DeleteChild(SafeFileHandle parent, string name)
    {
        var handle = NtCreate(
            parent,
            name,
            DeleteAccess | FileReadAttributes | Synchronize,
            FileOpen,
            FileNonDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
            0,
            out var status);
        var directoryLink = false;
        if (handle is null)
        {
            if (IsMissing(status))
                return;
            if (IsDirectoryError(status))
            {
                handle = NtCreate(
                    parent,
                    name,
                    DeleteAccess | FileReadAttributes | FileListDirectory | Synchronize,
                    FileOpen,
                    FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                        | FileOpenForBackupIntent,
                    FileAttributeDirectory,
                    out status);
                if (handle is null)
                {
                    if (IsMissing(status))
                        return;
                    throw Error($"cannot delete '{name}'", status);
                }
                directoryLink = true;
            }
            else
            {
                throw Error($"cannot delete '{name}'", status);
            }
        }
        try
        {
            var attributes = GetInfo(handle).Attributes;
            if (directoryLink && (attributes & FileAttributeReparsePoint) == 0)
                return;
            if (!directoryLink && (attributes & FileAttributeDirectory) != 0
                && (attributes & FileAttributeReparsePoint) == 0)
            {
                return;
            }
            if (!TryMarkDelete(handle))
            {
                throw new IOException(
                    $"cannot delete '{name}'",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
        }
        finally
        {
            handle.Dispose();
        }
    }

    private static void TryDeleteChild(SafeFileHandle parent, string name)
    {
        try
        {
            var handle = NtCreate(
                parent,
                name,
                DeleteAccess | FileReadAttributes | Synchronize,
                FileOpen,
                FileNonDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
                0,
                out var status);
            if (handle is null)
            {
                if (!IsDirectoryError(status))
                    return;
                handle = NtCreate(
                    parent,
                    name,
                    DeleteAccess | FileReadAttributes | FileListDirectory | Synchronize,
                    FileOpen,
                    FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                        | FileOpenForBackupIntent,
                    FileAttributeDirectory,
                    out status);
                if (handle is null)
                    return;
                if ((GetInfo(handle).Attributes & FileAttributeReparsePoint) == 0)
                {
                    handle.Dispose();
                    return;
                }
            }
            TryMarkDelete(handle);
            handle.Dispose();
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            // Best effort cleanup after a failed publication.
        }
    }

    private static bool DeleteFileOrLinkChild(SafeFileHandle parent, string name)
    {
        var handle = NtCreate(
            parent,
            name,
            DeleteAccess | FileReadAttributes | Synchronize,
            FileOpen,
            FileNonDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
            0,
            out var status);
        if (handle is null)
        {
            if (IsMissing(status))
                return false;
            if (!IsDirectoryError(status))
                throw Error($"cannot delete '{name}'", status);
            handle = NtCreate(
                parent,
                name,
                DeleteAccess | FileReadAttributes | FileListDirectory | Synchronize,
                FileOpen,
                FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                    | FileOpenForBackupIntent,
                FileAttributeDirectory,
                out status);
            if (handle is null)
            {
                if (IsMissing(status))
                    return false;
                throw Error($"cannot delete '{name}'", status);
            }
            if ((GetInfo(handle).Attributes & FileAttributeReparsePoint) == 0)
            {
                handle.Dispose();
                throw new IOException($"'{name}' is a directory.");
            }
        }
        try
        {
            if (!TryMarkDelete(handle))
            {
                throw new IOException(
                    $"cannot delete '{name}'",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
            return true;
        }
        finally
        {
            handle.Dispose();
        }
    }

    private static void RemoveReplaceableChild(SafeFileHandle parent, string name, string label)
    {
        var handle = NtCreate(
            parent,
            name,
            DeleteAccess | FileReadAttributes | Synchronize,
            FileOpen,
            FileNonDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert,
            0,
            out var status);
        if (handle is null)
        {
            if (IsMissing(status))
                return;
            if (!IsDirectoryError(status))
                throw Error($"cannot replace '{label}'", status);
            handle = NtCreate(
                parent,
                name,
                DeleteAccess | FileReadAttributes | FileListDirectory | Synchronize,
                FileOpen,
                FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                    | FileOpenForBackupIntent,
                FileAttributeDirectory,
                out status);
            if (handle is null)
            {
                if (IsMissing(status))
                    return;
                throw Error($"cannot replace '{label}'", status);
            }
            if ((GetInfo(handle).Attributes & FileAttributeReparsePoint) == 0)
            {
                handle.Dispose();
                throw new IOException($"'{label}' is a directory.");
            }
        }
        try
        {
            if (!TryMarkDelete(handle))
            {
                throw new IOException(
                    $"cannot replace '{label}'",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
        }
        finally
        {
            handle.Dispose();
        }
    }

    private static void DeleteDirectoryContents(SafeFileHandle directory, string label)
    {
        foreach (var entry in QueryDirectory(directory, label))
        {
            var name = entry.Name;
            if (string.IsNullOrEmpty(name) || name is "." or "..")
                continue;
            var realDirectory = (entry.Attributes & FileAttributeDirectory) != 0
                && (entry.Attributes & FileAttributeReparsePoint) == 0;
            if (!realDirectory)
            {
                _ = DeleteFileOrLinkChild(directory, name);
                continue;
            }
            using var child = NtCreate(
                directory,
                name,
                DirectoryAccess,
                FileOpen,
                FileDirectoryFile | FileOpenReparsePoint | FileSynchronousIoNonAlert
                    | FileOpenForBackupIntent,
                FileAttributeDirectory,
                out var status);
            if (child is null)
            {
                if (IsMissing(status))
                    continue;
                throw Error($"cannot delete '{label}/{name}'", status);
            }
            var attributes = GetInfo(child).Attributes;
            if ((attributes & FileAttributeReparsePoint) != 0
                || (attributes & FileAttributeDirectory) == 0)
            {
                if (!TryMarkDelete(child))
                {
                    throw new IOException(
                        $"cannot delete '{label}/{name}'",
                        new Win32Exception(Marshal.GetLastWin32Error()));
                }
                continue;
            }
            DeleteDirectoryContents(child, label + "/" + name);
            if (!TryMarkDelete(child))
            {
                throw new IOException(
                    $"cannot delete '{label}/{name}'",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
        }
    }

    private static bool HasDirectoryEntries(SafeFileHandle directory, string label)
    {
        foreach (var entry in QueryDirectory(directory, label))
        {
            if (!string.IsNullOrEmpty(entry.Name) && entry.Name is not "." and not "..")
                return true;
        }
        return false;
    }

    private readonly record struct DirectoryEntry(string Name, uint Attributes);

    private static List<DirectoryEntry> QueryDirectory(
        SafeFileHandle directory,
        string label)
    {
        const int bufferSize = 64 * 1024;
        var entries = new List<DirectoryEntry>();
        var buffer = Marshal.AllocHGlobal(bufferSize);
        try
        {
            byte restart = 1;
            while (true)
            {
                var status = NtQueryDirectoryFile(
                    directory.DangerousGetHandle(),
                    IntPtr.Zero,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    out _,
                    buffer,
                    bufferSize,
                    FileDirectoryInformation,
                    0,
                    IntPtr.Zero,
                    restart);
                restart = 0;
                var code = unchecked((uint)status);
                if (code == StatusNoMoreFiles)
                    break;
                if (status < 0)
                {
                    if (IsMissing(status))
                        break;
                    throw Error($"cannot enumerate '{label}'", status);
                }
                var offset = 0;
                while (true)
                {
                    var next = Marshal.ReadInt32(buffer, offset);
                    var attributes = unchecked((uint)Marshal.ReadInt32(buffer, offset + 56));
                    var nameLength = Marshal.ReadInt32(buffer, offset + 60);
                    var name = nameLength > 0
                        ? Marshal.PtrToStringUni(
                            IntPtr.Add(buffer, offset + 64),
                            nameLength / 2) ?? string.Empty
                        : string.Empty;
                    entries.Add(new DirectoryEntry(name, attributes));
                    if (next == 0)
                        break;
                    offset += next;
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
        return entries;
    }

    private static bool IsCrossVolume(IOException exception) =>
        exception.InnerException is Win32Exception
        {
            NativeErrorCode: ErrorNotSameDevice,
        };

    private static void MoveFileCrossVolume(
        SafeFileHandle source,
        SafeFileHandle destinationParent,
        string destinationName,
        bool replace,
        string destinationRoot,
        string destinationRelative,
        string destinationLabel)
    {
        var temporary = TemporaryName();
        var handle = CreateNewFile(destinationParent, temporary, destinationRoot, destinationRelative);
        var published = false;
        try
        {
            var buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                long offset = 0;
                while (true)
                {
                    var read = RandomAccess.Read(
                        source,
                        buffer.AsSpan(0, buffer.Length),
                        offset);
                    if (read == 0)
                        break;
                    RandomAccess.Write(handle, buffer.AsSpan(0, read), offset);
                    offset += read;
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(buffer);
            }
            Flush(handle, destinationRoot, destinationRelative);
            Rename(handle, destinationParent, destinationName, replace, destinationLabel);
            published = true;
        }
        finally
        {
            if (!published)
                TryMarkDelete(handle);
            handle.Dispose();
            if (!published)
                TryDeleteChild(destinationParent, temporary);
        }
        if (!TryMarkDelete(source))
        {
            throw new IOException(
                $"cannot remove moved source for '{destinationLabel}'",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
    }

    private static void Rename(
        SafeFileHandle source,
        SafeFileHandle parent,
        string name,
        bool replace,
        string target)
    {
        var nameBytes = Encoding.Unicode.GetBytes(name);
        var fileNameOffset = Marshal.OffsetOf<FileRenameInfoHeader>(
            nameof(FileRenameInfoHeader.FileNameLength)).ToInt32() + sizeof(uint);
        var total = checked(fileNameOffset + nameBytes.Length);
        var length = checked((uint)(total + sizeof(short)));
        var allocation = Math.Max(Marshal.SizeOf<FileRenameInfoHeader>(), (int)length);
        var buffer = Marshal.AllocHGlobal(allocation);
        try
        {
            var header = new FileRenameInfoHeader
            {
                ReplaceIfExists = replace ? 1u : 0u,
                RootDirectory = parent.DangerousGetHandle(),
                FileNameLength = (uint)nameBytes.Length,
            };
            Marshal.StructureToPtr(header, buffer, false);
            Marshal.Copy(nameBytes, 0, IntPtr.Add(buffer, fileNameOffset), nameBytes.Length);
            Marshal.WriteInt16(buffer, total, 0);
            // SetFileInformationByHandle rejects a non-null RootDirectory with
            // ERROR_INVALID_PARAMETER; NtSetInformationFile renames relative to the anchored
            // parent handle directly.
            var status = NtSetInformationFile(
                source.DangerousGetHandle(),
                out _,
                buffer,
                length,
                FileRenameInformation);
            if (status < 0)
            {
                var error = (int)RtlNtStatusToDosError(status);
                if (!replace && error is ErrorAlreadyExists or ErrorFileExists)
                {
                    throw new IOException(
                        $"'{target}' already exists.",
                        new Win32Exception(error));
                }
                throw new IOException($"cannot publish '{target}'", new Win32Exception(error));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void SetRelativeSymlink(
        SafeFileHandle handle,
        string target,
        string root,
        string relative) =>
        SetSymlink(handle, target, root, relative, relativeTarget: true);

    private static void SetSymlink(
        SafeFileHandle handle,
        string target,
        string root,
        string relative,
        bool relativeTarget)
    {
        string substituteName;
        string printName;
        if (relativeTarget)
        {
            var text = target.Replace('/', '\\');
            substituteName = text;
            printName = text;
        }
        else
        {
            var full = Path.GetFullPath(target);
            substituteName = NtPath(full);
            printName = full;
        }
        var substituteBytes = Encoding.Unicode.GetBytes(substituteName);
        var printBytes = Encoding.Unicode.GetBytes(printName);
        var pathBufferLength = checked(substituteBytes.Length + 2 + printBytes.Length + 2);
        var reparseDataLength = checked(12 + pathBufferLength);
        if (reparseDataLength > ushort.MaxValue)
        {
            throw new PathSafetyException(
                $"Symbolic link '{relative}' has a target that is too long.");
        }
        var total = checked(8 + reparseDataLength);
        var buffer = Marshal.AllocHGlobal(total);
        try
        {
            Marshal.WriteInt32(buffer, 0, unchecked((int)IoReparseTagSymlink));
            Marshal.WriteInt16(buffer, 4, checked((short)reparseDataLength));
            Marshal.WriteInt16(buffer, 6, 0);
            Marshal.WriteInt16(buffer, 8, 0);
            Marshal.WriteInt16(buffer, 10, checked((short)substituteBytes.Length));
            Marshal.WriteInt16(buffer, 12, checked((short)(substituteBytes.Length + 2)));
            Marshal.WriteInt16(buffer, 14, checked((short)printBytes.Length));
            Marshal.WriteInt32(buffer, 16, relativeTarget ? unchecked((int)SymlinkFlagRelative) : 0);
            var pathStart = IntPtr.Add(buffer, 20);
            Marshal.Copy(substituteBytes, 0, pathStart, substituteBytes.Length);
            Marshal.WriteInt16(pathStart, substituteBytes.Length, 0);
            Marshal.Copy(
                printBytes,
                0,
                IntPtr.Add(pathStart, substituteBytes.Length + 2),
                printBytes.Length);
            Marshal.WriteInt16(
                IntPtr.Add(pathStart, substituteBytes.Length + 2 + printBytes.Length),
                0);
            SetReparse(handle, buffer, (uint)total, root, relative);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void SetJunction(
        SafeFileHandle handle,
        string target,
        string root,
        string relative)
    {
        var link = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
        var full = Path.IsPathRooted(target)
            ? Path.GetFullPath(target)
            : Path.GetFullPath(Path.Combine(Path.GetDirectoryName(link)!, target));
        var substituteName = NtPath(full);
        var printName = full;
        var substituteBytes = Encoding.Unicode.GetBytes(substituteName);
        var printBytes = Encoding.Unicode.GetBytes(printName);
        var pathBufferLength = checked(substituteBytes.Length + 2 + printBytes.Length + 2);
        var reparseDataLength = checked(8 + pathBufferLength);
        if (reparseDataLength > ushort.MaxValue)
        {
            throw new PathSafetyException(
                $"Directory link '{relative}' has a target that is too long.");
        }
        var total = checked(8 + reparseDataLength);
        var buffer = Marshal.AllocHGlobal(total);
        try
        {
            Marshal.WriteInt32(buffer, 0, unchecked((int)IoReparseTagMountPoint));
            Marshal.WriteInt16(buffer, 4, checked((short)reparseDataLength));
            Marshal.WriteInt16(buffer, 6, 0);
            Marshal.WriteInt16(buffer, 8, 0);
            Marshal.WriteInt16(buffer, 10, checked((short)substituteBytes.Length));
            Marshal.WriteInt16(buffer, 12, checked((short)(substituteBytes.Length + 2)));
            Marshal.WriteInt16(buffer, 14, checked((short)printBytes.Length));
            var pathStart = IntPtr.Add(buffer, 16);
            Marshal.Copy(substituteBytes, 0, pathStart, substituteBytes.Length);
            Marshal.WriteInt16(pathStart, substituteBytes.Length, 0);
            Marshal.Copy(
                printBytes,
                0,
                IntPtr.Add(pathStart, substituteBytes.Length + 2),
                printBytes.Length);
            Marshal.WriteInt16(
                IntPtr.Add(pathStart, substituteBytes.Length + 2 + printBytes.Length),
                0);
            SetReparse(handle, buffer, (uint)total, root, relative);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static void SetReparse(
        SafeFileHandle handle,
        IntPtr buffer,
        uint size,
        string root,
        string relative)
    {
        if (!DeviceIoControl(
            handle,
            FsctlSetReparsePoint,
            buffer,
            size,
            IntPtr.Zero,
            0,
            out _,
            IntPtr.Zero))
        {
            throw new IOException(
                $"cannot create link '{Path.Combine(root, relative)}'",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
    }

    private static string NtPath(string fullPath)
    {
        if (fullPath.StartsWith(@"\??\", StringComparison.Ordinal))
            return fullPath;
        if (fullPath.StartsWith(@"\\", StringComparison.Ordinal))
            return @"\??\UNC\" + fullPath[2..];
        return @"\??\" + fullPath;
    }

    private static bool TryMarkDelete(SafeFileHandle handle)
    {
        byte delete = 1;
        return SetFileInformationByHandleByte(handle, FileDispositionInfo, ref delete, 1);
    }

    private static void Flush(SafeFileHandle handle, string root, string relative)
    {
        if (!FlushFileBuffers(handle))
        {
            throw new IOException(
                $"cannot flush '{Path.Combine(root, relative)}'",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
    }

    private static SafeFileHandle? NtCreate(
        SafeFileHandle parent,
        string name,
        uint desiredAccess,
        uint disposition,
        uint options,
        uint attributes,
        out int status)
    {
        var namePointer = Marshal.StringToHGlobalUni(name);
        var unicodePointer = Marshal.AllocHGlobal(Marshal.SizeOf<UnicodeString>());
        try
        {
            var unicode = new UnicodeString
            {
                Length = checked((ushort)(name.Length * 2)),
                MaximumLength = checked((ushort)((name.Length + 1) * 2)),
                Buffer = namePointer,
            };
            Marshal.StructureToPtr(unicode, unicodePointer, false);
            var objectAttributes = new ObjectAttributes
            {
                Length = (uint)Marshal.SizeOf<ObjectAttributes>(),
                RootDirectory = parent.DangerousGetHandle(),
                ObjectName = unicodePointer,
                Attributes = 0x40, // OBJ_CASE_INSENSITIVE
            };
            status = NtCreateFile(
                out var raw,
                desiredAccess,
                ref objectAttributes,
                out _,
                IntPtr.Zero,
                attributes,
                ShareAll,
                disposition,
                options,
                IntPtr.Zero,
                0);
            return status < 0 ? null : new SafeFileHandle(raw, ownsHandle: true);
        }
        finally
        {
            Marshal.FreeHGlobal(unicodePointer);
            Marshal.FreeHGlobal(namePointer);
        }
    }

    private static bool IsMissing(int status) =>
        unchecked((uint)status) is StatusObjectNameNotFound or StatusObjectPathNotFound;

    private static bool IsNotDirectoryError(int status) =>
        unchecked((uint)status) is StatusNotADirectory or StatusObjectTypeMismatch;

    private static bool IsDirectoryError(int status) =>
        unchecked((uint)status) is StatusFileIsADirectory or StatusNotADirectory
            or StatusObjectTypeMismatch;

    private static Exception Error(string message, int status) =>
        new IOException(
            message,
            new Win32Exception((int)RtlNtStatusToDosError(status)));

    private static FileAttributesInfo GetInfo(SafeFileHandle handle)
    {
        if (!GetFileInformationByHandleEx(
            handle,
            FileAttributeTagInfo,
            out var info,
            (uint)Marshal.SizeOf<FileAttributesInfo>()))
        {
            throw new IOException(
                "cannot inspect a file handle",
                new Win32Exception(Marshal.GetLastWin32Error()));
        }
        return info;
    }

    private static string ParentRelative(string relative)
    {
        var index = relative.LastIndexOf('/');
        return index < 0 ? string.Empty : relative[..index];
    }

    private static string FileName(string relative)
    {
        var index = relative.LastIndexOf('/');
        return index < 0 ? relative : relative[(index + 1)..];
    }

    private static string TemporaryName() =>
        ".re-" + Guid.NewGuid().ToString("n") + ".tmp";

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        public ushort Length;
        public ushort MaximumLength;
        public IntPtr Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        public uint Length;
        public IntPtr RootDirectory;
        public IntPtr ObjectName;
        public uint Attributes;
        public IntPtr SecurityDescriptor;
        public IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        public IntPtr Status;
        public IntPtr Information;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileRenameInfoHeader
    {
        public uint ReplaceIfExists;
        public IntPtr RootDirectory;
        public uint FileNameLength;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributesInfo
    {
        public uint Attributes;
        public uint ReparseTag;
    }

    [DllImport("ntdll.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int NtCreateFile(
        out IntPtr fileHandle,
        uint desiredAccess,
        ref ObjectAttributes objectAttributes,
        out IoStatusBlock ioStatusBlock,
        IntPtr allocationSize,
        uint fileAttributes,
        uint shareAccess,
        uint createDisposition,
        uint createOptions,
        IntPtr eaBuffer,
        uint eaLength);

    [DllImport("ntdll.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int NtSetInformationFile(
        IntPtr fileHandle,
        out IoStatusBlock ioStatusBlock,
        IntPtr fileInformation,
        uint length,
        int fileInformationClass);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQueryDirectoryFile(
        IntPtr fileHandle,
        IntPtr eventHandle,
        IntPtr apcRoutine,
        IntPtr apcContext,
        out IoStatusBlock ioStatusBlock,
        IntPtr fileInformation,
        uint length,
        int fileInformationClass,
        byte returnSingleEntry,
        IntPtr fileName,
        byte restartScan);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(
        SafeFileHandle file,
        int infoClass,
        out FileAttributesInfo info,
        uint size);

    [DllImport("kernel32.dll", EntryPoint = "SetFileInformationByHandle", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandleByte(
        SafeFileHandle file,
        int infoClass,
        ref byte info,
        uint size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool FlushFileBuffers(SafeFileHandle file);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(
        SafeFileHandle device,
        uint ioControlCode,
        IntPtr inputBuffer,
        uint inputBufferSize,
        IntPtr outputBuffer,
        uint outputBufferSize,
        out uint bytesReturned,
        IntPtr overlapped);
}
