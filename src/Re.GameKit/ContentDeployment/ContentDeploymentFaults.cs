namespace Re.GameKit;

/// <summary>A deliberate crash point used only by the deployment crash harness. It is internal and
/// has no environment switch: a production path cannot arm it, and a module cannot reach it. The
/// harness sets <see cref="Hit"/> in its own process and blocks forever at the named point.</summary>
internal static class ContentDeploymentFaults
{
    internal static Action<string, int>? Hit { get; set; }

    internal static void Reach(string point, int index = -1) => Hit?.Invoke(point, index);
}
