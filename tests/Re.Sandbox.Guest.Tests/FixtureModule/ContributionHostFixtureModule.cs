using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Re.Abi;
using Re.Module.Sdk;
using Re.Platform;
using Re.Product;
using Re.Product.Sharing;

namespace Re.Sandbox.Guest.Fixture;

/// <summary>A module that contributes one share adapter (with a declared payload contract), one
/// server browser with join resolution, one netplay adapter and plugin attachments bound to the
/// browser and netplay registrations, matching the game-module registration shape.</summary>
public sealed class ContributionHostFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-host-contributions";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var pluginId = new PluginId("fixture.host.plugin");
        builder.AddPlugin(pluginId, new FixtureHostPlugin());
        builder.AddShareGame(new FixtureShareGame());

        var browsers = builder.Services.Require<ServerBrowserRegistry>();
        var browserRegistration = browsers.AddWithOwner(new FixtureServerBrowser());
        builder.Attach(pluginId, browserRegistration);

        var netplay = builder.Services.Require<NetplayGameRegistry>();
        var netplayRegistration = netplay.RegisterWithOwner(
            new FixtureNetplayGame(builder.Services.Find<IExternalHandoff>()));
        builder.Attach(pluginId, netplayRegistration);
    }
}

/// <summary>A share contribution that does not implement
/// <see cref="IShareGamePayloadContract"/>, used to verify the host proxy does not invent one.</summary>
public sealed class PlainShareFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-plain-share";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddShareGame(new PlainFixtureShareGame());
    }
}

/// <summary>A module with one plugin and one custom attachment not backed by a provider
/// registration, so tests can exercise the generic attachment lifecycle dispatch.</summary>
public sealed class CustomAttachmentFixtureModule : ILauncherModule
{
    /// <inheritdoc />
    public string Id => "fixture-custom-attachment";

    /// <inheritdoc />
    public IReadOnlyList<ModuleCommandGroup> Groups => [];

    /// <inheritdoc />
    public void Configure(IModuleConfiguration builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var pluginId = new PluginId("fixture.custom.plugin");
        builder.AddPlugin(pluginId, new FixtureHostPlugin());
        builder.Attach(pluginId, new FixtureCustomAttachment());
    }
}

internal sealed class FixtureHostPlugin : IPlugin
{
    public void Configure(IPluginBuilder builder) => ArgumentNullException.ThrowIfNull(builder);

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) => Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed class FixtureCustomAttachment : IPluginAttachment
{
    public bool IsSuspended { get; private set; }

    public void Suspend() => IsSuspended = true;

    public void Resume() => IsSuspended = false;

    public void Dispose() => IsSuspended = false;
}

internal sealed class FixtureShareGame : IShareGame, IShareGamePayloadContract
{
    internal const string Identifier = "eco:fixture-host";
    internal const string PayloadKind = "fixture.share";
    internal const string AttachmentData = "hello";
    private const string AttachmentPath = "fixture/config.json";

    public string GameId => Identifier;

    public string DisplayName => "Fixture Host Game";

    public SharePayloadContract PayloadContract =>
        SharePayloadContract.GameOwned("Fixture payload is game-owned");

    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<ShareLocalTarget>>(
        [
            new ShareLocalTarget(
                GameId,
                DisplayName,
                "fixture-target",
                "Fixture Target",
                "1.0",
                "fixture detail",
                2),
        ]);
    }

    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.Name, "throw", StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.SourcesNotAllowed,
                "fixture capture refused");
        }

        var payload = Encoding.UTF8.GetBytes(AttachmentData);
        var attachment = new ShareAttachment(
            AttachmentPath,
            Convert.ToHexStringLower(SHA256.HashData(payload)),
            payload.LongLength,
            Convert.ToBase64String(payload));
        var source = new ShareSource(
            "fixture",
            "https://example.invalid/",
            "Fixture source");
        var manifest = new ShareContentManifest(
            [
                new ShareContentEntry(
                    "entry-1",
                    "Fixture Entry",
                    ShareContentKinds.Mod,
                    Version: "1.0",
                    Sha256: attachment.Sha256,
                    Size: attachment.Size,
                    Source: source.Prefix,
                    Side: "fixture"),
            ],
            GameVersion: "1.0",
            Loader: "fixture-loader");
        return Task.FromResult(new ShareCapture(
            new ShareGamePayload(
                PayloadKind,
                $"{{\"name\":\"{request.Name}\",\"includeUserFiles\":"
                + $"{(request.IncludeUserFiles ? "true" : "false")}}}"),
            [attachment],
            [source],
            attachment.Size,
            request.IncludeUserFiles ? "fixture user files included" : null)
        {
            Manifest = manifest,
        });
    }

    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.Profile.Name, "throw", StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.InvalidProfile,
                "fixture preview refused");
        }

        var source = new ShareSource(
            "fixture",
            "https://example.invalid/",
            "Fixture source");
        var preview = new SharePreview(
            true,
            "Fixture preview",
            ["step-1", $"replace={request.Replace}"],
            [source],
            5,
            [],
            ["fixture-warning"])
        {
            Files =
            [
                new ShareFileChange(
                    "entry-1",
                    ShareFileChanges.Add,
                    "Fixture Entry",
                    "1.0",
                    5,
                    Required: false,
                    Trusted: true,
                    Reason: "fixture reason"),
            ],
            Stage = new ShareStagePlan(
                GameTargetKind.Global,
                "Fixture Stage",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["mode"] = "fixture",
                }),
        };
        return Task.FromResult(preview);
    }

    public Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.LocalTargetId, "throw", StringComparison.Ordinal))
        {
            throw new ShareException(
                ShareCodes.ApplyFailed,
                "fixture apply refused");
        }

        var detail = string.Join(
            '|',
            request.Profile.Name,
            request.AllowNetwork.ToString(CultureInfo.InvariantCulture),
            request.AllowWrite.ToString(CultureInfo.InvariantCulture),
            request.AllowUserData.ToString(CultureInfo.InvariantCulture),
            request.Replace.ToString(CultureInfo.InvariantCulture),
            request.Force.ToString(CultureInfo.InvariantCulture),
            request.LocalTargetId ?? string.Empty,
            request.LocalTargetName ?? string.Empty,
            request.Sources.AllDeclared.ToString(CultureInfo.InvariantCulture),
            string.Join(',', request.Sources.Prefixes),
            request.Include?.Count.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            request.Exclude?.Count.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
        return Task.FromResult(new ShareApplyResult(
            true,
            request.LocalTargetId ?? "fixture-applied",
            detail,
            ["entry-1"],
            ["fixture-warning"]));
    }

    public Task<string?> FingerprintAsync(
        string localTargetId,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(localTargetId);
        ct.ThrowIfCancellationRequested();
        if (string.Equals(localTargetId, "throw", StringComparison.Ordinal))
            throw new InvalidOperationException("fixture fingerprint boom");
        if (string.Equals(localTargetId, "missing", StringComparison.Ordinal))
            return Task.FromResult<string?>(null);
        return Task.FromResult<string?>("fixture-fp:" + localTargetId);
    }
}

internal sealed class PlainFixtureShareGame : IShareGame
{
    public string GameId => "eco:fixture-plain-share";

    public string DisplayName => "Plain Fixture Share";

    public Task<IReadOnlyList<ShareLocalTarget>> ListTargetsAsync(
        CancellationToken ct = default) => Task.FromResult<IReadOnlyList<ShareLocalTarget>>([]);

    public Task<ShareCapture> CaptureAsync(
        ShareCaptureRequest request,
        CancellationToken ct = default) =>
        Task.FromException<ShareCapture>(
            new ShareException(ShareCodes.InvalidProfile, "plain fixture cannot capture"));

    public Task<SharePreview> PreviewAsync(
        SharePreviewRequest request,
        CancellationToken ct = default) =>
        Task.FromException<SharePreview>(
            new ShareException(ShareCodes.InvalidProfile, "plain fixture cannot preview"));

    public Task<ShareApplyResult> ApplyAsync(
        ShareApplyRequest request,
        CancellationToken ct = default) =>
        Task.FromException<ShareApplyResult>(
            new ShareException(ShareCodes.InvalidProfile, "plain fixture cannot apply"));

    public Task<string?> FingerprintAsync(
        string localTargetId,
        CancellationToken ct = default) => Task.FromResult<string?>(null);
}

internal sealed class FixtureServerBrowser : IServerBrowser, IServerBrowserJoin
{
    internal const string Identifier = "eco:fixture-host";

    public string GameId => Identifier;

    public Task<LauncherServerBrowserList> ListAsync(
        ServerBrowserQuery query,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ct.ThrowIfCancellationRequested();
        if (string.Equals(query.Search, "throw", StringComparison.Ordinal))
            throw new InvalidOperationException("fixture browser boom");
        var facts = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["search"] = query.Search ?? string.Empty,
            ["favorites"] = query.FavoritesOnly.ToString(CultureInfo.InvariantCulture),
        };
        var row = new LauncherServerBrowserView(
            "server-1",
            "Fixture Server",
            "127.0.0.1:25565",
            Identifier,
            Players: 2,
            MaxPlayers: 10,
            PingMs: 12,
            Favorite: query.FavoritesOnly,
            PasswordProtected: false,
            Status: "online",
            Region: query.Search,
            Map: "fixture-map")
        {
            Facts = facts,
            CanJoin = true,
        };
        return Task.FromResult(new LauncherServerBrowserList(
            [row],
            query.Limit.ToString(CultureInfo.InvariantCulture))
        {
            Warnings = string.Equals(query.Search, "warn", StringComparison.Ordinal)
                ? ["fixture-browser-warning"]
                : [],
        });
    }

    public Task<LauncherServerJoin> ResolveJoinAsync(
        ServerBrowserJoinRequest request,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        ct.ThrowIfCancellationRequested();
        if (string.Equals(request.ServerId, "unknown", StringComparison.Ordinal))
        {
            throw new ServerBrowserException(
                ServerBrowserErrorCodes.JoinUnknown,
                "fixture unknown server");
        }
        if (string.Equals(request.Address, "bad", StringComparison.Ordinal))
        {
            throw new ServerBrowserException(
                ServerBrowserErrorCodes.JoinRefused,
                "fixture malformed address");
        }
        if (string.Equals(request.ServerId, "throw", StringComparison.Ordinal))
            throw new InvalidOperationException("fixture join boom");

        var serverId = string.IsNullOrEmpty(request.ServerId) ? "server-1" : request.ServerId;
        return Task.FromResult(new LauncherServerJoin(
            request.GameId,
            serverId,
            "fixture-subject",
            "fixture-subject-1",
            new LauncherNextCommand(
                "fixture play",
                [request.Address ?? "127.0.0.1", "--allow-launch"]),
            $"confirmed={request.Confirmed};download={request.AllowDownload};"
            + $"policy={request.AcceptPolicy}"));
    }
}

internal sealed class FixtureNetplayGame(IExternalHandoff? handoff) : INetplayGame
{
    internal const string Identifier = "eco:fixture-host";

    public string GameId => Identifier;

    public Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<NetplayHostEndpoint?>(
            new NetplayHostEndpoint(25565, "fixture-1"));
    }

    public async Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance,
        string host,
        int port,
        IExecutionContext context,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.Equals(instance, "refuse", StringComparison.Ordinal))
        {
            return new NetplayJoinResult(
                false,
                "fixture netplay refused",
                "rl fixture play");
        }
        if (string.Equals(instance, "throw", StringComparison.Ordinal))
            throw new InvalidOperationException("fixture netplay boom");
        if (instance is "handoff" or "handoff-twice")
        {
            if (handoff is null)
                return new NetplayJoinResult(false, "fixture handoff unavailable", null);
            var request = new ExternalHandoffRequest(
                "steam://run/4000",
                Scheme: "steam",
                Name: "fixture");
            var first = await handoff.HandoffAsync(request, ct).ConfigureAwait(false);
            if (string.Equals(instance, "handoff", StringComparison.Ordinal))
            {
                return new NetplayJoinResult(
                    first.Started,
                    first.Started ? null : first.Error ?? "fixture handoff failed",
                    first.ErrorCode);
            }

            try
            {
                await handoff.HandoffAsync(request, ct).ConfigureAwait(false);
                return new NetplayJoinResult(false, "fixture second handoff unexpectedly allowed");
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return new NetplayJoinResult(false, exception.Message, "second-refused");
            }
        }

        var services = context.Services.GetService(typeof(ShareGameRegistry)) is not null;
        return new NetplayJoinResult(
            true,
            null,
            $"{instance}|{host}|{port.ToString(CultureInfo.InvariantCulture)}|"
            + $"{context.Caller.Value}|{services.ToString(CultureInfo.InvariantCulture)}|"
            + $"{context.Prompt.IsInteractive.ToString(CultureInfo.InvariantCulture)}");
    }
}
