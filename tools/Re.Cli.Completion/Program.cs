using Respect.CommandLine;

// An explicit --snapshot is for tests and manual diagnosis. The installed script passes only the
// application and the line, so the frontend resolves the same profile (portable root, XDG cache)
// as the live CLI. This is what makes one installed script work across profiles.
var (explicitPath, application, line) = args switch
{
    ["--snapshot", var snapshot, "--app", var app, "--", var text] => (snapshot, app, text),
    ["--app", var app, "--", var text] => (null, app, text),
    _ => (null, null, null),
};

if (application is null || line is null)
{
    return ExitCodes.Failure;
}

string path;
try
{
    path = explicitPath ?? Re.LauncherHost.CompletionProfilePaths.FromEnvironment();
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
    or ArgumentException or InvalidOperationException or NotSupportedException)
{
    return ExitCodes.Failure;
}

if (!CompletionSnapshot.TryComplete(path, application, line, out var response))
{
    return ExitCodes.Failure;
}

Console.Write(response);
return ExitCodes.Success;
