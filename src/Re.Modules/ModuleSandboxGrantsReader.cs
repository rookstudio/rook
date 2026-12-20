using System.Text;
using Re.GameKit;
using Re.Module.Sdk;

namespace Re.Modules;

/// <summary>The single bounded reader for a module's <c>sandbox.grants.json</c> declaration.
/// The file is optional; when present it must be a regular file inside the module directory,
/// within the contract byte limit, strict UTF-8 and valid under the SDK reader.</summary>
internal static class ModuleSandboxGrantsReader
{
    /// <summary>Reads and validates the declaration directly below <paramref name="directory"/>.
    /// An absent file is a successful read with <paramref name="grants"/> null.</summary>
    public static bool TryRead(
        string directory,
        out ModuleSandboxGrants? grants,
        out string? error)
    {
        grants = null;
        error = null;
        var path = Path.Combine(directory, ModuleSandboxGrantsFile.FileName);

        try
        {
            var info = new FileInfo(path);
            try
            {
                if (info.LinkTarget is not null)
                {
                    error = "sandbox grants path is a symbolic link.";
                    return false;
                }
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }

            FileAttributes attributes;
            try
            {
                attributes = File.GetAttributes(path);
            }
            catch (FileNotFoundException)
            {
                return true;
            }
            catch (DirectoryNotFoundException)
            {
                return true;
            }

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                error = "sandbox grants path is a symbolic link.";
                return false;
            }

            if ((attributes & (FileAttributes.Directory | FileAttributes.Device)) != 0)
            {
                error = "sandbox grants path is not a regular file.";
                return false;
            }

            if (info.Length > ModuleSandboxGrantsFile.MaxFileBytes)
            {
                error = $"sandbox grants file exceeds {ModuleSandboxGrantsFile.MaxFileBytes} bytes.";
                return false;
            }

            using var stream = RegularFile.OpenRead(path, ModuleSandboxGrantsFile.MaxFileBytes);
            if (stream.Length > ModuleSandboxGrantsFile.MaxFileBytes)
            {
                error = $"sandbox grants file exceeds {ModuleSandboxGrantsFile.MaxFileBytes} bytes.";
                return false;
            }

            using var reader = new StreamReader(
                stream,
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true),
                detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            return ModuleSandboxGrants.TryParse(text, out grants, out error);
        }
        catch (DecoderFallbackException)
        {
            error = "sandbox grants file is not valid UTF-8.";
            return false;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException)
        {
            error = $"sandbox grants file could not be read: {exception.Message}";
            return false;
        }
    }
}
