using Re.Abi;
using Re.Vocab.Core;

namespace Re.Eco.Horizon;

/// <summary>Describes a Horizon instance as data. Every field is read-only here: Horizon's own
/// launcher owns the mutations, and a schema for a form must not imply this surface writes them.</summary>
internal sealed class HorizonSettings(IHorizonLauncher launcher) : IPresentable
{
    public async Task<IReadOnlyList<SettingField>> DescribeAsync(
        EntityRef subject,
        CancellationToken ct)
    {
        if (!string.Equals(subject.Kind, HorizonPlugin.Kind, StringComparison.Ordinal))
            throw new ArgumentException("The subject is not a Horizon instance.", nameof(subject));

        var instance = await HorizonLauncherClient.ResolveAsync(launcher, subject.Id, ct)
            .ConfigureAwait(false);
        var fields = new List<SettingField>
        {
            ReadOnly("name", "string", "Instance name", instance.Name),
            ReadOnly("kind", "string", "Launcher instance kind", instance.Kind),
            ReadOnly("home", "string", "Game folder", instance.Home),
            ReadOnly("horizonVersion", "string", "Horizon version", instance.HorizonVersion),
            ReadOnly("group", "string", "Sidebar group", instance.Group),
            ReadOnly("selected", "bool", "Selected for Play", instance.Selected ? "true" : "false"),
            ReadOnly("icon", "string", "Icon", instance.Icon),
            ReadOnly("playedSeconds", "int", "Seconds played", instance.PlayedSeconds.ToString()),
            ReadOnly("lastPlayed", "string", "Last played", LastPlayed(instance)),
        };

        if (instance.Java is { } java)
        {
            fields.Add(ReadOnly("minecraft", "string", "Minecraft version", java.Minecraft));
            fields.Add(ReadOnly("loader", "string", "Mod loader", java.Loader));
            fields.Add(ReadOnly("javaHome", "string", "Java home", java.Home));
            fields.Add(ReadOnly("memoryMiB", "int", "Maximum JVM heap (MiB)",
                java.MemoryMiB?.ToString()));
            fields.Add(ReadOnly("jvmArgs", "string", "Extra JVM arguments", java.JvmArguments));
            fields.Add(ReadOnly("window", "string", "Game window", java.Window));
        }

        return fields;
    }

    private static string? LastPlayed(HorizonInstance instance) =>
        instance.LastPlayedMilliseconds is { } milliseconds
            ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds)
                .UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'")
            : null;

    private static SettingField ReadOnly(string name, string type, string label, string? value) =>
        new(name, type, label, value, Choices: null, ReadOnly: true);
}
