using System.Collections.Immutable;
using Re.Module.Sdk;
using Re.Platform.Local.Sandbox;

namespace Re.Platform.Local.Tests.Sandbox;

public sealed class SandboxGrantPlannerTests
{
    private static readonly SandboxProfile Profile = SandboxProfiles.LinuxX64ManagedV1;

    [Fact]
    public void EmptyGrantsAreAllowed()
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse(""),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
        Assert.NotNull(result.Plan);
        Assert.Empty(result.Refusals);
    }

    [Fact]
    public void ResolvedReadRootAddsAReadOnlyRoot()
    {
        using var fixture = new SandboxFixture();
        var content = Directory.CreateDirectory(Path.Combine(fixture.Root, "content")).FullName;
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"game-root","role":"game","access":"read"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game-root"] = content },
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        Assert.Contains(content, plan.ReadOnlyRoots);
        Assert.Contains(fixture.RuntimeRoot, plan.ReadOnlyRoots);
        Assert.Contains(fixture.PackageRoot, plan.ReadOnlyRoots);
    }

    [Fact]
    public void ResolvedReadRootIsDeduplicatedAgainstExistingRoots()
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"package","role":"library","access":"read"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["package"] = fixture.PackageRoot,
            },
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        Assert.Equal(
            new[] { fixture.PackageRoot, fixture.RuntimeRoot }
                .OrderBy(path => path, StringComparer.Ordinal),
            plan.ReadOnlyRoots);
    }

    [Fact]
    public void ResolvedWriteRootAddsAConfinedWritableRoot()
    {
        using var fixture = new SandboxFixture();
        var content = Directory.CreateDirectory(Path.Combine(fixture.Root, "content")).FullName;
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"game-root","role":"game","access":"write"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["game-root"] = content },
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        Assert.Contains(content, plan.WritableRoots);
        Assert.DoesNotContain(content, plan.ReadOnlyRoots);
        Assert.Contains(fixture.RuntimeRoot, plan.ReadOnlyRoots);
        Assert.Contains(fixture.PackageRoot, plan.ReadOnlyRoots);
    }

    [Fact]
    public void WriteRootIsDeniedByDefaultCeilingAndAllowedExplicitly()
    {
        using var fixture = new SandboxFixture();
        var content = Directory.CreateDirectory(Path.Combine(fixture.Root, "content")).FullName;
        var grants = Parse("""
            "roots":[{"name":"game-root","role":"game","access":"write"}]
            """);
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["game-root"] = content,
        };

        var denied = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            grants,
            resolved,
            new SandboxGrantCeiling(),
            SandboxTestSupport.AvailableSnapshot());
        AssertDenied(denied);

        var allowed = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            grants,
            resolved,
            new SandboxGrantCeiling(AllowWrite: true),
            SandboxTestSupport.AvailableSnapshot());
        Assert.True(allowed.IsAllowed);
        Assert.Contains(content, Assert.IsType<SandboxLaunchPlan>(allowed.Plan).WritableRoots);
    }

    [Fact]
    public void OptionalMissingRootIsSkipped()
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"missing","role":"game","access":"read","optional":true}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
        Assert.Empty(result.Refusals);
    }

    [Fact]
    public void RequiredMissingRootIsDenied()
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"missing","role":"game","access":"read"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.GrantDenied &&
            refusal.Code == SandboxRefusals.GrantDenied);
    }

    [Fact]
    public void StageRootIsUnsupportedWhenRequiredAndSkippedWhenOptional()
    {
        using var fixture = new SandboxFixture();
        var required = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"stage","role":"library","access":"stage"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());
        Assert.False(required.IsAllowed);
        Assert.Contains(required.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.GrantUnsupported &&
            refusal.Code == SandboxRefusals.GrantUnsupported);

        var optional = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"stage","role":"library","access":"stage","optional":true}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());
        Assert.True(optional.IsAllowed);
    }

    [Theory]
    [InlineData("""
        "origins":[{"name":"api","host":"example.com","optional":true}],
        "credentials":[{"name":"token","origins":["api"],"usage":"launch"}]
        """)]
    [InlineData("""
        "origins":[{"name":"api","host":"example.com"}],
        "credentials":[{"name":"token","origins":["api"],"usage":"tool"}]
        """)]
    [InlineData("""
        "endpoints":[{"name":"library","access":"read"}]
        """)]
    [InlineData("""
        "exports":[{"name":"data","kind":"data","maxBytes":4096}]
        """)]
    public void UnsupportedRequiredGrantsAreRefused(string properties)
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse(properties),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.GrantUnsupported &&
            refusal.Code == SandboxRefusals.GrantUnsupported);
    }

    [Fact]
    public void RequiredOriginGrantIsHostSupported()
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "origins":[{"name":"api","host":"example.com"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
        Assert.NotNull(result.Plan);
    }

    [Fact]
    public void SupportedLaunchableGrantsAreAcceptedWithoutOSPaths()
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "launchables":[
                  {"name":"game","target":"game"},
                  {"name":"tool","target":"tool"},
                  {"name":"store","target":"store-app"},
                  {"name":"steam","target":"external-uri","schemes":["steam","discord"]}
                ]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
        Assert.NotNull(result.Plan);
        Assert.Empty(result.Refusals);
    }

    [Fact]
    public void MalformedLaunchableGrantsAreRefused()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();

        var missingSchemes = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [], [], [],
                [new SandboxLaunchableGrant("steam", "external-uri")], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(missingSchemes);

        var blockedScheme = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [], [], [],
                [new SandboxLaunchableGrant("bad", "external-uri", ["file"])], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(blockedScheme);

        var invalidTarget = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [], [], [],
                [new SandboxLaunchableGrant("bad", "url", null)], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(invalidTarget);

        var unexpectedSchemes = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [], [], [],
                [new SandboxLaunchableGrant("store", "store-app", ["steam"])], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(unexpectedSchemes);
    }

    [Fact]
    public void HttpCredentialGrantsAreAcceptedAndCeilingCanDenyThem()
    {
        using var fixture = new SandboxFixture();
        var grants = Parse("""
            "origins":[{"name":"api","host":"example.com"}],
            "credentials":[
              {"name":"token","origins":["api"],"usage":"http","header":"Authorization","prefix":"Bearer ","setting":"RL_EXAMPLE_TOKEN"}
            ]
            """);

        var allowed = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());
        Assert.True(allowed.IsAllowed);
        Assert.NotNull(allowed.Plan);

        var denied = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling
            {
                AllowedCredentialNames = new HashSet<string>(StringComparer.Ordinal) { "other" },
            },
            SandboxTestSupport.AvailableSnapshot());
        AssertDenied(denied);

        var optionalGrants = Parse("""
            "origins":[{"name":"api","host":"example.com"}],
            "credentials":[
              {"name":"token","origins":["api"],"usage":"http","header":"Authorization","setting":"RL_EXAMPLE_TOKEN","optional":true}
            ]
            """);
        var skipped = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            optionalGrants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling
            {
                AllowedCredentialNames = new HashSet<string>(StringComparer.Ordinal) { "other" },
            },
            SandboxTestSupport.AvailableSnapshot());
        Assert.True(skipped.IsAllowed);
    }

    [Fact]
    public void MalformedHttpCredentialGrantsAreRefused()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();

        var unknownOrigin = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [],
                [new SandboxOriginGrant("api", "example.com")],
                [new SandboxCredentialGrant(
                    "token", ["ghost"], "http", Header: "Authorization", Setting: "RL_API_TOKEN")],
                [], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(unknownOrigin);

        var missingOrigin = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [],
                [new SandboxOriginGrant("api", "example.com")],
                [new SandboxCredentialGrant(
                    "token", ["missing"], "http", Header: "Authorization", Setting: "RL_API_TOKEN")],
                [], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(missingOrigin);

        var missingHeader = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [],
                [new SandboxOriginGrant("api", "example.com")],
                [new SandboxCredentialGrant("token", ["api"], "http", Setting: "RL_API_TOKEN")],
                [], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(missingHeader);

        var missingSetting = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [],
                [new SandboxOriginGrant("api", "example.com")],
                [new SandboxCredentialGrant("token", ["api"], "http", Header: "Authorization")],
                [], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(missingSetting);

        var launchBinding = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            new ModuleSandboxGrants([], [], [],
                [new SandboxOriginGrant("api", "example.com")],
                [new SandboxCredentialGrant(
                    "token", ["api"], "launch", Header: "Authorization", Setting: "RL_API_TOKEN")],
                [], [], []),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertRefusedUnsupported(launchBinding);
    }

    private static void AssertRefusedUnsupported(SandboxPlanResult result)
    {
        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.GrantUnsupported &&
            refusal.Code == SandboxRefusals.GrantUnsupported);
    }

    [Fact]
    public void OptionalUnsupportedGrantsAreSkipped()
    {
        using var fixture = new SandboxFixture();
        var grants = Parse("""
            "roots":[{"name":"stage","role":"library","access":"stage","optional":true}],
            "origins":[{"name":"api","host":"example.com","optional":true}],
            "credentials":[{"name":"token","origins":["api"],"usage":"launch","optional":true}],
            "launchables":[{"name":"tool","target":"tool","optional":true}],
            "endpoints":[{"name":"library","access":"read","optional":true}],
            "exports":[{"name":"data","kind":"data","maxBytes":4096,"optional":true}]
            """);
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
    }

    [Fact]
    public void SymlinkRootIsRefusedByThePlanner()
    {
        using var fixture = new SandboxFixture();
        var link = Path.Combine(fixture.Root, "linked-content");
        try
        {
            Directory.CreateSymbolicLink(link, fixture.PackageRoot);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or PlatformNotSupportedException)
        {
            return;
        }

        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"linked","role":"library","access":"read"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal) { ["linked"] = link },
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.ReadOnlyRootInvalid &&
            refusal.Code == SandboxRefusals.PlanRoot);
    }

    [Fact]
    public void CeilingDeniesRequiredRootRoleHostAndState()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();

        var roleResult = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"config","role":"user-config","access":"read"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling
            {
                AllowedRootRoles = new HashSet<string>(StringComparer.Ordinal) { "game" },
            },
            snapshot);
        AssertDenied(roleResult);

        var nameResult = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"config","role":"user-config","access":"read"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling
            {
                AllowedRootNames = new HashSet<string>(StringComparer.Ordinal) { "game" },
            },
            snapshot);
        AssertDenied(nameResult);

        var hostResult = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "origins":[{"name":"api","host":"example.com"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling
            {
                AllowedOriginHosts = new HashSet<string>(StringComparer.Ordinal) { "allowed.example" },
            },
            snapshot);
        AssertDenied(hostResult);

        var stateResult = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "state":[{"name":"settings","maxBytes":1024}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling(),
            snapshot);
        AssertDenied(stateResult);

        var cacheResult = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "cache":[{"name":"cache","maxBytes":1024}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling(),
            snapshot);
        AssertDenied(cacheResult);

        var stageResult = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "roots":[{"name":"stage","role":"library","access":"stage"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling(),
            snapshot);
        AssertDenied(stageResult);

        var launchableResult = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "launchables":[{"name":"tool","target":"tool"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling
            {
                AllowedLaunchableTargets = new HashSet<string>(StringComparer.Ordinal) { "game" },
            },
            snapshot);
        AssertDenied(launchableResult);

        var endpointResult = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "endpoints":[{"name":"library","access":"read"}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling
            {
                AllowedEndpointNames = new HashSet<string>(StringComparer.Ordinal) { "other" },
            },
            snapshot);
        AssertDenied(endpointResult);
    }

    [Fact]
    public void ResolvedStateAndCacheGrantsAddWritableRoots()
    {
        using var fixture = new SandboxFixture();
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "state")).FullName;
        var cache = Directory.CreateDirectory(Path.Combine(fixture.Root, "cache")).FullName;
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "state":[{"name":"settings","maxBytes":1024}],
                "cache":[{"name":"cache","maxBytes":1024}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot(),
            resolvedWritableRoots: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["settings"] = state,
                ["cache"] = cache,
            });

        Assert.True(result.IsAllowed);
        Assert.Empty(result.Refusals);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        Assert.Equal(
            new[] { cache, state }.OrderBy(path => path, StringComparer.Ordinal),
            plan.WritableRoots);
        Assert.DoesNotContain(state, plan.ReadOnlyRoots);
        Assert.DoesNotContain(cache, plan.ReadOnlyRoots);
    }

    [Fact]
    public void StateAndCacheGrantsRequireResolvedWritablePaths()
    {
        using var fixture = new SandboxFixture();
        var snapshot = SandboxTestSupport.AvailableSnapshot();

        // Missing resolvedWritableRoots fails closed as GrantDenied, not GrantUnsupported.
        var missingMap = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "state":[{"name":"settings","maxBytes":1024}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot);
        AssertDenied(missingMap);

        var missingKey = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "cache":[{"name":"cache","maxBytes":1024}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: snapshot,
            resolvedWritableRoots: new Dictionary<string, string>(StringComparer.Ordinal));
        AssertDenied(missingKey);
    }

    [Fact]
    public void WritableGrantIsDeduplicatedAgainstExistingWritableRoots()
    {
        using var fixture = new SandboxFixture();
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "state")).FullName;
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(writableRoots: ImmutableArray.Create(state)),
            Parse("""
                "state":[{"name":"settings","maxBytes":1024}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot(),
            resolvedWritableRoots: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["settings"] = state,
            });

        Assert.True(result.IsAllowed);
        var plan = Assert.IsType<SandboxLaunchPlan>(result.Plan);
        Assert.Equal(new[] { state }, plan.WritableRoots);
    }

    [Fact]
    public void WritableGrantOverlappingReadOnlyRootIsRefusedByThePlanner()
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            Parse("""
                "state":[{"name":"settings","maxBytes":1024}]
                """),
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot(),
            resolvedWritableRoots: new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["settings"] = fixture.PackageRoot,
            });

        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.WritableRootInvalid &&
            refusal.Code == SandboxRefusals.PlanRoot);
    }

    [Fact]
    public void CeilingAllowsStateAndCacheOnlyWhenExplicitlyEnabled()
    {
        using var fixture = new SandboxFixture();
        var state = Directory.CreateDirectory(Path.Combine(fixture.Root, "state")).FullName;
        var cache = Directory.CreateDirectory(Path.Combine(fixture.Root, "cache")).FullName;
        var grants = Parse("""
            "state":[{"name":"settings","maxBytes":1024}],
            "cache":[{"name":"cache","maxBytes":1024}]
            """);
        var resolved = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["settings"] = state,
            ["cache"] = cache,
        };

        var denied = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling(),
            SandboxTestSupport.AvailableSnapshot(),
            resolved);
        AssertDenied(denied);

        var allowed = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling(AllowState: true, AllowCache: true),
            SandboxTestSupport.AvailableSnapshot(),
            resolved);
        Assert.True(allowed.IsAllowed);
        var plan = Assert.IsType<SandboxLaunchPlan>(allowed.Plan);
        Assert.Equal(
            new[] { cache, state }.OrderBy(path => path, StringComparer.Ordinal),
            plan.WritableRoots);
    }

    [Fact]
    public void CeilingDenialsOnOptionalGrantsAreSkipped()
    {
        using var fixture = new SandboxFixture();
        var grants = Parse("""
            "roots":[{"name":"config","role":"user-config","access":"read","optional":true}],
            "origins":[{"name":"api","host":"example.com","optional":true}],
            "launchables":[{"name":"tool","target":"tool","optional":true}],
            "endpoints":[{"name":"library","access":"read","optional":true}]
            """);
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            grants,
            new Dictionary<string, string>(StringComparer.Ordinal),
            new SandboxGrantCeiling
            {
                AllowedRootNames = new HashSet<string>(StringComparer.Ordinal) { "other" },
                AllowedRootRoles = new HashSet<string>(StringComparer.Ordinal) { "game" },
                AllowedOriginHosts = new HashSet<string>(StringComparer.Ordinal) { "allowed.example" },
                AllowedLaunchableTargets = new HashSet<string>(StringComparer.Ordinal) { "game" },
                AllowedEndpointNames = new HashSet<string>(StringComparer.Ordinal) { "other" },
            },
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.True(result.IsAllowed);
    }

    [Fact]
    public void NullGrantsAreInvalid()
    {
        using var fixture = new SandboxFixture();
        var result = SandboxGrantPlanner.Plan(
            Profile,
            fixture.Request(),
            null!,
            new Dictionary<string, string>(StringComparer.Ordinal),
            snapshot: SandboxTestSupport.AvailableSnapshot());

        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.GrantInvalid &&
            refusal.Code == SandboxRefusals.GrantInvalid);
    }

    private static void AssertDenied(SandboxPlanResult result)
    {
        Assert.False(result.IsAllowed);
        Assert.Null(result.Plan);
        Assert.Contains(result.Refusals, refusal =>
            refusal.Reason == SandboxRefusalReason.GrantDenied &&
            refusal.Code == SandboxRefusals.GrantDenied);
    }

    private static ModuleSandboxGrants Parse(string properties)
    {
        var trimmed = properties.Trim();
        var json = trimmed.Length == 0
            ? """{"schemaVersion":1}"""
            : $"{{\"schemaVersion\":1,{trimmed}}}";
        var ok = ModuleSandboxGrants.TryParse(json, out var grants, out var error);
        Assert.True(ok, error);
        return grants!;
    }
}
