using System.ComponentModel;
using System.Diagnostics;

namespace Re.GameKit.Tests;

/// <summary>Creates a directory link for the confinement tests. Unix uses a symbolic link; Windows
/// tries a symbolic link and falls back to a junction, which does not require
/// <c>SeCreateSymbolicLinkPrivilege</c>. A platform that refuses both returns false so the test can
/// report that the environment cannot run the link assertion.</summary>
internal static class LinkedDirectory
{
    public static bool TryCreate(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException
            or IOException
            or PlatformNotSupportedException)
        {
            if (!OperatingSystem.IsWindows())
                return false;
        }

        var start = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        start.ArgumentList.Add("/c");
        start.ArgumentList.Add("mklink");
        start.ArgumentList.Add("/J");
        start.ArgumentList.Add(link);
        start.ArgumentList.Add(target);
        try
        {
            using var process = Process.Start(start);
            if (process is null)
                return false;
            _ = process.StandardOutput.ReadToEnd();
            _ = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0;
        }
        catch (Exception exception) when (exception is IOException or Win32Exception)
        {
            return false;
        }
    }

    public static bool IsLink(string path)
    {
        try
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                return true;
            return new DirectoryInfo(path).LinkTarget is not null
                || new FileInfo(path).LinkTarget is not null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
