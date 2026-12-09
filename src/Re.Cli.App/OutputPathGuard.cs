namespace Re.Cli.App;

/// <summary>A user-directed output directory is the trusted root of a confined write. The
/// confined set opens that root without a no-follow step, so a link in its place would publish the
/// files somewhere else; every user-named output directory is therefore checked before staging.</summary>
internal static class OutputPathGuard
{
    /// <summary>True when <paramref name="directory"/> is a symbolic link or a reparse point.
    /// False for a directory that does not exist yet, which the confined commit creates.</summary>
    internal static bool IsSymbolicDirectory(string directory) =>
        new DirectoryInfo(directory).LinkTarget is not null
        || (Directory.Exists(directory)
            && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0);
}
