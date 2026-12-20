using System.Text.Json;
using System.Text.Json.Serialization;
using FluentAssertions;
using Re.Sandbox.Guest;

namespace Re.Sandbox.Guest.Tests;

internal sealed record HostCall(string Operation, string? ResourceId, string Arguments);

/// <summary>Deterministic host transport double recording every call and returning scripted
/// reply envelopes.</summary>
internal sealed class FakeHostTransport : IGuestHostTransport
{
    private readonly object _gate = new();
    private readonly List<HostCall> _calls = [];
    private readonly Dictionary<string, Func<string, string>> _handlers = new(StringComparer.Ordinal);

    public IReadOnlyList<HostCall> Calls
    {
        get
        {
            lock (_gate)
                return [.. _calls];
        }
    }

    public FakeHostTransport On(string operation, Func<string, string> handler)
    {
        lock (_gate)
            _handlers[operation] = handler;
        return this;
    }

    public FakeHostTransport Reply(string operation, string valueJson) =>
        On(operation, _ => GuestHostReplyCodec.Serialize(new GuestHostCallReply(
            true,
            JsonDocument.Parse(valueJson).RootElement.Clone())));

    public FakeHostTransport Fail(string operation, string code, string message) =>
        On(operation, _ => GuestHostReplyCodec.Serialize(
            new GuestHostCallReply(false, null, code, message)));

    public ValueTask<string> CallAsync(
        string operation,
        string? resourceId,
        string arguments,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        Func<string, string>? handler;
        lock (_gate)
        {
            _calls.Add(new HostCall(operation, resourceId, arguments));
            _handlers.TryGetValue(operation, out handler);
        }

        if (handler is null)
            throw new InvalidOperationException($"Unexpected host call '{operation}'.");
        return ValueTask.FromResult(handler(arguments));
    }
}

internal sealed class TempRoot : IDisposable
{
    public TempRoot()
    {
        Root = Path.Combine(
            Path.GetTempPath(),
            "re-sandbox-guest-tests",
            Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
        State = Path.Combine(Root, "state");
        Cache = Path.Combine(Root, "cache");
        Directory.CreateDirectory(State);
        Directory.CreateDirectory(Cache);
    }

    public string Root { get; }

    public string State { get; }

    public string Cache { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

internal static class TestSupport
{
    public static readonly JsonSerializerOptions Json = CreateJson();

    private static JsonSerializerOptions CreateJson()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            MaxDepth = 64,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    public static GuestBootstrapConfig Config(
        TempRoot temp,
        string? entry = null,
        string? moduleId = null,
        string? assembly = null,
        string? modulePath = null,
        IReadOnlyDictionary<string, string>? configuration = null,
        IReadOnlyList<string>? declaredSettings = null,
        string? environmentValue = "fixture-env")
    {
        var moduleDir = modulePath ?? AppContext.BaseDirectory;
        return new GuestBootstrapConfig
        {
            ModuleId = moduleId ?? "fixture",
            ModulePath = moduleDir,
            Assembly = assembly ?? "Re.Sandbox.Guest.Fixture.dll",
            Entry = entry ?? "Re.Sandbox.Guest.Fixture.FixtureModule",
            StateRoot = temp.State,
            CacheRoot = temp.Cache,
            ModuleOptions = new GuestModuleOptionsSnapshot
            {
                MachineReadable = true,
                PromptBridge = false,
                IsDaemon = false,
                Configuration = configuration ?? new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["fixture.greeting"] = "hello",
                    ["fixture.undeclared"] = "hidden",
                },
                DeclaredSettings = declaredSettings ?? ["fixture.greeting"],
            },
            Platform = new GuestPlatformSnapshot
            {
                IsWindows = false,
                IsLinux = true,
                SpecialFolders = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    [nameof(Environment.SpecialFolder.UserProfile)] = "/home/fixture",
                },
                EnvironmentVariables = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["FIXTURE_ENV"] = environmentValue ?? "fixture-env",
                },
                UserName = "fixture",
            },
            Paths = new GuestPathsSnapshot
            {
                Home = "/home/fixture",
                DataHome = "/data/fixture",
                ConfigHome = "/config/fixture",
                CacheHome = "/cache/fixture",
            },
            HostInfo = new GuestHostInfoSnapshot
            {
                Executable = "rl",
                BaseDirectory = moduleDir,
                ProductData = "/data/rook",
                ActiveRoot = null,
                DaemonSocket = "/run/rook.sock",
                IsDaemon = false,
            },
            Origin = new GuestOriginSnapshot
            {
                ManifestVersion = "1.0.0",
                SchemaVersion = 5,
                GenerationId = "test-generation",
                Verification = "Signed",
            },
        };
    }

    public static GuestHostCallReply Reply(string json) => GuestHostReplyCodec.Parse(json);

    public static JsonElement SuccessValue(string json)
    {
        var reply = Reply(json);
        reply.Ok.Should().BeTrue(reply.ErrorMessage);
        reply.Value.Should().NotBeNull();
        return reply.Value!.Value;
    }

    public static void ShouldFail(string json, string errorCode)
    {
        var reply = Reply(json);
        reply.Ok.Should().BeFalse();
        reply.ErrorCode.Should().Be(errorCode);
    }
}
