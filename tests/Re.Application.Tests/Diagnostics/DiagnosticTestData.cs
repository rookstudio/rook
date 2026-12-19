using System.Globalization;
using Re.Application.Diagnostics;
using Re.Product;

namespace Re.Application.Tests.Diagnostics;

internal static class DiagnosticTestData
{
    internal const string GameId = "eco:example";
    internal const string InstanceId = "main";

    internal static string PackJson(
        string id,
        string @namespace,
        string[] gameIds,
        IEnumerable<string> rules) =>
        $$"""
        {
          "schemaVersion": 1,
          "kind": "diagnostics-rule-pack",
          "id": "{{id}}",
          "version": "1.0.0",
          "displayName": "Test rules",
          "namespace": "{{@namespace}}",
          "gameIds": [{{string.Join(", ", gameIds.Select(gameId => $"\"{gameId}\""))}}],
          "rules": [{{string.Join(", ", rules)}}]
        }
        """;

    internal static string RuleJson(
        string id,
        string severity,
        string title,
        string detail,
        string confidence,
        string literal,
        string? next = null,
        string? filters = null,
        string? redact = null)
    {
        var filterText = string.IsNullOrEmpty(filters)
            ? string.Empty
            : $"\n          \"filters\": {filters},";
        var nextText = next is null ? string.Empty : $", \"next\": {next}";
        return $$"""
        {
          "id": "{{id}}",
          "severity": "{{severity}}",
          "title": "{{title}}",
          "detail": "{{detail}}",
          "confidence": {{confidence}},{{filterText}}
          "match": [{ "all": [{ "literal": "{{literal}}" }] }]{{nextText}}
        }
        """;
    }

    internal static string InstallPack(
        string assetRoot,
        string id,
        string version,
        string rulesJson,
        string entry = "rules.json",
        string origin = DiagnosticAssetOrigins.Local,
        string? sha = null,
        bool writeReceipt = true)
    {
        var directory = Path.Combine(assetRoot, id, version);
        Directory.CreateDirectory(directory);
        File.WriteAllText(
            Path.Combine(directory, "assets.json"),
            $$"""
            {"schemaVersion":1,"id":"{{id}}","version":"{{version}}","kind":"diagnostics",
             "displayName":"Test rules","entry":"{{entry}}"}
            """);
        File.WriteAllText(Path.Combine(directory, entry), rulesJson);
        if (writeReceipt)
        {
            DiagnosticAssetReceiptStore.Write(
                assetRoot,
                new DiagnosticAssetReceipt(
                    DiagnosticAssetReceipt.CurrentSchemaVersion,
                    id,
                    version,
                    "diagnostics",
                    sha ?? new string('a', 64),
                    origin,
                    origin == DiagnosticAssetOrigins.Registry,
                    entry));
        }
        return directory;
    }

    internal static string WriteFileUnder(string root, string relative, string content)
    {
        var path = Path.GetFullPath(Path.Combine(root, relative));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }
}

internal sealed class StatusOnlyGame : IGameStatus
{
    private readonly string _id;
    private readonly string _displayName;

    internal StatusOnlyGame(string id, string displayName = "No diagnostics")
    {
        _id = id;
        _displayName = displayName;
    }

    public string Id => _id;

    public string DisplayName => _displayName;

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(_id, _displayName, true, "ready", [], null));
}

internal sealed class DiagnosticTestGame : IGameStatus, IDiagnostics
{
    public string Id { get; init; } = DiagnosticTestData.GameId;

    public string GameId => Id;

    public string DisplayName => "Example";

    public IReadOnlyList<DiagnosticSource> Sources { get; init; } = [];

    public IReadOnlyList<DiagnosticFinding> CompiledFindings { get; init; } = [];

    public IReadOnlyList<string> Warnings { get; init; } = [];

    public string GeneratedUtc { get; init; } = "2026-01-01T00:00:00Z";

    public IReadOnlyList<LauncherInstanceView> Instances { get; init; } =
    [
        new LauncherInstanceView(
            DiagnosticTestData.InstanceId,
            "Main",
            DiagnosticTestData.GameId,
            "1.20.4",
            Selected: true,
            Installed: true,
            PendingInstall: false,
            AccountId: null),
    ];

    public DiagnosticRequest? LastRequest { get; private set; }

    public Func<DiagnosticRequest, CancellationToken, Task>? BeforeDiagnoseAsync { get; init; }

    public Task<GameStatus> InspectAsync(CancellationToken ct = default) =>
        Task.FromResult(new GameStatus(
            Id,
            DisplayName,
            true,
            "ready",
            [],
            null)
        {
            Instances = Instances,
            SelectedInstanceId = Instances.FirstOrDefault(instance => instance.Selected)?.Id,
        });

    public Task<IReadOnlyList<DiagnosticSource>> ListSourcesAsync(
        string instanceId, CancellationToken ct = default) =>
        Task.FromResult(Sources);

    public async Task<DiagnosticReport> DiagnoseAsync(
        DiagnosticRequest request, CancellationToken ct = default)
    {
        LastRequest = request;
        if (BeforeDiagnoseAsync is not null)
            await BeforeDiagnoseAsync(request, ct).ConfigureAwait(false);
        return new DiagnosticReport(
            Id,
            request.InstanceId,
            GeneratedUtc,
            CompiledFindings,
            Warnings)
        {
            Sources = Sources,
        };
    }
}
