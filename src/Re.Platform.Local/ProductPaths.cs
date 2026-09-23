namespace Re.Platform.Local;

/// <summary>XDG-aware locations for durable product data, configuration and cache.</summary>
public sealed record ProductPaths
{
    private const string ProductDirectory = "relauncher";

    /// <summary>Creates product paths from explicit XDG roots.</summary>
    public ProductPaths(string dataHome, string configHome, string cacheHome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataHome);
        ArgumentException.ThrowIfNullOrWhiteSpace(configHome);
        ArgumentException.ThrowIfNullOrWhiteSpace(cacheHome);

        Data = ProductPath(dataHome);
        Config = ProductPath(configHome);
        Cache = ProductPath(cacheHome);
    }

    /// <summary>Durable product data root.</summary>
    public string Data { get; }

    /// <summary>User configuration root.</summary>
    public string Config { get; }

    /// <summary>Rebuildable cache root.</summary>
    public string Cache { get; }

    /// <summary>Durable product-state database, separate from the kernel effect journal.</summary>
    public string Store => Path.Combine(Data, "product.db");

    /// <summary>Durable kernel workspace containing the journal and converged content.</summary>
    public string KernelWorkspace => Path.Combine(Data, "kernel");

    /// <summary>Rebuildable Minecraft publisher metadata.</summary>
    public string MinecraftMetadataCache => Path.Combine(Cache, "eco.minecraft", "meta");

    /// <summary>Rebuildable account skin textures, cached by profile id for terminal previews.</summary>
    public string AccountSkinCache => Path.Combine(Cache, "accounts", "skins");

    /// <summary>Rebuildable instance icons, keyed by instance id for terminal previews. A pack
    /// import writes the modpack's own icon here; an instance without one gets a procedural icon
    /// synthesized on first read.</summary>
    public string InstanceIconCache => Path.Combine(Cache, "instances", "icons");

    /// <summary>Creates paths from XDG environment variables and the current user's home.</summary>
    public static ProductPaths FromEnvironment()
    {
        var home = Environment.GetEnvironmentVariable("HOME");
        if (string.IsNullOrWhiteSpace(home))
            home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
            throw new InvalidOperationException("The current user's home directory is unavailable.");

        return new ProductPaths(
            Environment.GetEnvironmentVariable("XDG_DATA_HOME")
                ?? Path.Combine(home, ".local", "share"),
            Environment.GetEnvironmentVariable("XDG_CONFIG_HOME")
                ?? Path.Combine(home, ".config"),
            Environment.GetEnvironmentVariable("XDG_CACHE_HOME")
                ?? Path.Combine(home, ".cache"));
    }

    private static string ProductPath(string root) =>
        Path.GetFullPath(Path.Combine(root, ProductDirectory));
}
