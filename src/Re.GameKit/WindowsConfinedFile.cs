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
    private const uint FsctlSetReparsePoint = 0x000900A4;
    private const uint IoReparseTagSymlink = 0xA000000C;
    private const uint SymlinkFlagRelative = 1;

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
        string relative)
    {
        var text = target.Replace('/', '\\');
        var pathBytes = Encoding.Unicode.GetBytes(text);
        var pathLength = checked(pathBytes.Length * 2 + 4);
        var reparseDataLength = checked(12 + pathLength);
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
            Marshal.WriteInt16(buffer, 10, checked((short)pathBytes.Length));
            Marshal.WriteInt16(buffer, 12, checked((short)(pathBytes.Length + 2)));
            Marshal.WriteInt16(buffer, 14, checked((short)pathBytes.Length));
            Marshal.WriteInt32(buffer, 16, unchecked((int)SymlinkFlagRelative));
            var pathStart = IntPtr.Add(buffer, 20);
            Marshal.Copy(pathBytes, 0, pathStart, pathBytes.Length);
            Marshal.WriteInt16(pathStart, pathBytes.Length, 0);
            Marshal.Copy(
                pathBytes,
                0,
                IntPtr.Add(pathStart, pathBytes.Length + 2),
                pathBytes.Length);
            Marshal.WriteInt16(
                pathStart,
                pathBytes.Length + 2 + pathBytes.Length,
                0);
            if (!DeviceIoControl(
                handle,
                FsctlSetReparsePoint,
                buffer,
                (uint)total,
                IntPtr.Zero,
                0,
                out _,
                IntPtr.Zero))
            {
                throw new IOException(
                    $"cannot create symbolic link '{Path.Combine(root, relative)}'",
                    new Win32Exception(Marshal.GetLastWin32Error()));
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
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
