using Re.Module.Sdk;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module that contributes one generic launch extension through the ordinary
/// <see cref="IModuleConfiguration.AddLaunchExtension"/> seam. The extension varies its behavior
/// by subject id so tests can exercise valid round-trips, failures, invalid results and oversize
/// results deterministically.</summary>
public sealed class LaunchExtensionFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-launch-extension";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddLaunchExtension(new FixtureLaunchExtension());
    }
}

internal sealed class FixtureLaunchExtension : ILaunchExtension
{
    internal const string ExtensionId = "fixture.launch-extension";

    private bool _prepared;

    public string Id => ExtensionId;

    public Task<LaunchDescription> ExtendAsync(
        LaunchExtensionContext context,
        LaunchDescription description,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        switch (context.Subject.Id)
        {
            case "throw-extend":
                return Task.FromException<LaunchDescription>(
                    new InvalidOperationException("fixture extend boom"));
            case "null-result":
                return Task.FromResult<LaunchDescription>(null!);
            case "invalid-result":
                return Task.FromResult(description with { Executable = string.Empty });
            case "oversize-result":
                return Task.FromResult(description with
                {
                    Arguments = [.. Enumerable.Repeat(new string('a', 4096), 256)],
                });
        }

        var arguments = new List<string>(description.Arguments)
        {
            $"target:{context.Target.Subject}",
            $"kind:{context.Target.Kind ?? "none"}",
            $"subject:{context.Subject.Kind}/{context.Subject.Id}",
            $"game:{context.GameId ?? "none"}",
            $"offline:{context.Request.Offline}",
        };
        if (context.Request.Arguments is { } requested)
            arguments.AddRange(requested);
        if (_prepared)
            arguments.Add("prepared");

        return Task.FromResult(description with
        {
            Arguments = arguments,
            Caveat = string.IsNullOrEmpty(description.Caveat)
                ? "fixture extended"
                : description.Caveat + " | fixture extended",
        });
    }

    public Task PrepareAsync(
        LaunchExtensionContext context,
        LaunchDescription approved,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(context.Subject.Id, "throw-prepare", StringComparison.Ordinal))
        {
            return Task.FromException(
                new InvalidOperationException("fixture prepare boom"));
        }
        _prepared = true;
        return Task.CompletedTask;
    }
}
