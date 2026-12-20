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
        "state":[{"name":"settings","maxBytes":1024}]
        """)]
    [InlineData("""
        "cache":[{"name":"cache","maxBytes":1024}]
        """)]
    [InlineData("""
        "origins":[{"name":"api","host":"example.com"}]
        """)]
    [InlineData("""
        "origins":[{"name":"api","host":"example.com","optional":true}],
        "credentials":[{"name":"token","origins":["api"],"usage":"http"}]
        """)]
    [InlineData("""
        "launchables":[{"name":"tool","target":"tool"}]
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
    public void OptionalUnsupportedGrantsAreSkipped()
    {
        using var fixture = new SandboxFixture();
        var grants = Parse("""
            "roots":[{"name":"stage","role":"library","access":"stage","optional":true}],
            "origins":[{"name":"api","host":"example.com","optional":true}],
            "credentials":[{"name":"token","origins":["api"],"usage":"http","optional":true}],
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
