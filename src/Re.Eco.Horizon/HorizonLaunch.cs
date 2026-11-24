using Re.Abi;
using Re.Kernel.Contracts;
using Re.Vocab.Core;

namespace Re.Eco.Horizon;

/// <summary>Starts Horizon through its own launcher under the platform's process boundary. The
/// launcher owns the game process, authentication and updates; the kernel sees one declared,
/// journalled process and does not pretend to own the launcher's children.</summary>
internal sealed class HorizonLaunch(IHorizonLauncher launcher) : ILaunchable
{
    public async Task<LaunchDescription> DescribeAsync(
        EntityRef subject,
        LaunchRequest request,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HorizonPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Horizon instance.", nameof(subject));

        var instance = await HorizonLauncherClient.ResolveAsync(launcher, subject.Id, ct)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(instance.Home))
            throw new HorizonLauncherException(
                $"Horizon instance '{instance.Id}' has no game folder in the launcher's answer.");

        return new LaunchDescription(
            Executable: launcher.Executable,
            Arguments: ["play", "--instance", instance.Id],
            WorkingArea: instance.Home,
            Areas: new Dictionary<string, string>(StringComparer.Ordinal),
            Secrets: new Dictionary<string, SecretRef>(StringComparer.Ordinal),
            Ownership: ProcessOwnership.Platform,
            Caveat: HorizonPlugin.LaunchCaveat);
    }

    public async Task<ProcessOutcome> StartAsync(
        EntityRef subject,
        LaunchRequest request,
        LaunchDescription approved,
        IProcessStarter starter,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(starter);

        // The approved description is the exact effect a person consented to. Re-resolve only to
        // prove the subject still exists; never rebuild the executable from ambient state.
        await HorizonLauncherClient.ResolveAsync(launcher, subject.Id, ct).ConfigureAwait(false);
        var spec = new ProcessSpec(
            approved.Executable,
            approved.Arguments,
            approved.WorkingArea,
            approved.Areas,
            new Dictionary<string, string>(StringComparer.Ordinal),
            approved.Secrets,
            WaitForExit: true,
            new Dictionary<string, string>(StringComparer.Ordinal),
            ProcessOwnership.Platform);

        return await starter.StartAsync(spec, ct).ConfigureAwait(false);
    }
}
