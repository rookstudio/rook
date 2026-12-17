namespace Re.LauncherHost;

/// <summary>The one hidden self-invocation that re-enters this composition root as the daemon
/// instead of running a one-shot command. Standard global switches may precede it, the same
/// spellings the composition already accepts before <c>--</c>.</summary>
internal static class DaemonInvocation
{
    /// <summary>Tells whether the process was started as <c>daemon run</c>.</summary>
    /// <remarks>Bootstrap options are consumed by the shared global scanner, standard switches
    /// are skipped, and only tokens before the first <c>--</c> count: everything after the
    /// terminator is an operand, never a switch that changes which subcommand runs.</remarks>
    public static bool IsRun(string[] args)
    {
        var seen = 0;
        foreach (var token in CliArguments.Scan(args).Remaining)
        {
            var argument = token.Text;
            if (argument == "--")
                break;

            if (argument is "--no-color" or "--json")
                continue;

            if (seen == 0 ? argument != "daemon" : argument != "run")
                return false;

            if (++seen == 2)
                return true;
        }

        return false;
    }
}
