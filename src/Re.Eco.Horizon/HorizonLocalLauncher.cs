namespace Re.Eco.Horizon;

/// <summary>The launcher state <c>rl</c> owns itself: installed builds and local instances. No
/// <c>horizon-launcher</c> executable is consulted, and no account token is stored here.</summary>
public sealed class HorizonLocalLauncher(
    HorizonLayout layout,
    HorizonState state,
    HorizonInstaller installer) : IHorizonLauncher
{
    /// <inheritdoc />
    public string Executable => layout.Root;

    /// <inheritdoc />
    public async Task<HorizonStatus> StatusAsync(CancellationToken ct)
    {
        var instances = await InstancesAsync(ct).ConfigureAwait(false);
        var versions = await VersionsAsync(includeAvailable: false, ct).ConfigureAwait(false);
        var accounts = await AccountsAsync(ct).ConfigureAwait(false);
        return new HorizonStatus(
            layout.Root, "rl built-in", instances, versions, accounts, Prepared(versions.Selected));
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<HorizonInstance>> InstancesAsync(CancellationToken ct)
    {
        var local = await state.ListAsync(ct).ConfigureAwait(false);
        return local
            .Select(item => new HorizonInstance(
                item.Id,
                item.Name,
                "own",
                item.Home,
                null,
                null,
                item.Selected,
                null,
                null,
                null,
                0,
                null)
            {
                Kind = item.Kind,
            })
            .ToArray();
    }

    /// <inheritdoc />
    public async Task<HorizonVersions> VersionsAsync(
        bool includeAvailable,
        CancellationToken ct)
    {
        var installed = Installed();
        string? selected = null;
        var selectedPath = Path.Combine(layout.Versions, "selected");
        if (File.Exists(selectedPath))
            selected = (await File.ReadAllTextAsync(selectedPath, ct).ConfigureAwait(false)).Trim();
        selected ??= installed.FirstOrDefault();

        if (!includeAvailable)
        {
            return new HorizonVersions(
                installed.Select(tag => new HorizonVersion(tag, null, null, true, true, false))
                    .ToArray(),
                selected);
        }

        var available = await installer.ReleasesAsync(ct).ConfigureAwait(false);
        var entries = available
            .Select(release => new HorizonVersion(
                release.Tag,
                release.Name,
                release.Published,
                installed.Contains(release.Tag, StringComparer.Ordinal),
                true,
                release.Prerelease))
            .ToArray();
        return new HorizonVersions(entries, selected);
    }

    /// <inheritdoc />
    public Task<HorizonAccounts> AccountsAsync(CancellationToken ct) =>
        Task.FromResult(new HorizonAccounts([], SignInConfigured: false, Owner: false));

    /// <inheritdoc />
    public async Task<IReadOnlyList<HorizonMod>> ModsAsync(
        string instanceId,
        CancellationToken ct)
    {
        var instance = (await state.ListAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(item => string.Equals(item.Id, instanceId, StringComparison.Ordinal)
                || string.Equals(item.Name, instanceId, StringComparison.OrdinalIgnoreCase));
        if (instance is null)
            return [];

        var mods = new List<HorizonMod>();
        foreach (var directory in new[] { "sunrise-mods", "sunrise-native-mods" })
        {
            var path = Path.Combine(instance.Home, directory);
            if (!Directory.Exists(path))
                continue;
            foreach (var file in Directory.EnumerateFiles(path))
            {
                var extension = Path.GetExtension(file);
                if (!extension.Equals(".smod", StringComparison.OrdinalIgnoreCase))
                    continue;
                var name = Path.GetFileNameWithoutExtension(file);
                mods.Add(new HorizonMod(
                    name, string.Empty, "local", name, Path.GetFileName(file), null,
                    extension.TrimStart('.')));
            }
        }
        return mods;
    }

    private bool Prepared(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return false;
        var versionDir = Path.Combine(layout.Versions, tag);
        if (!File.Exists(Path.Combine(versionDir, ".installed"))
            || !File.Exists(Path.Combine(versionDir, "research-lock.json")))
        {
            return false;
        }

        try
        {
            var (minecraft, _) = HorizonInstaller.ReadLock(versionDir);
            return File.Exists(Path.Combine(
                versionDir, ".local", "sunrise-client", minecraft, "sunrise-resources.json"));
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return false;
        }
    }

    private string[] Installed() =>
        Directory.Exists(layout.Versions)
            ? Directory.EnumerateDirectories(layout.Versions)
                .Where(directory => File.Exists(Path.Combine(directory, ".installed")))
                .Select(Path.GetFileName)
                .Where(name => !string.IsNullOrEmpty(name))
                .Select(name => name!)
                .OrderByDescending(name => name, StringComparer.Ordinal)
                .ToArray()
            : [];
}
