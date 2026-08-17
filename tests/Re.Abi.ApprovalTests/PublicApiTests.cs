using System.Reflection;
using System.Text.RegularExpressions;
using FluentAssertions;
using PublicApiGenerator;

namespace Re.Abi.ApprovalTests;

/// <summary>Locks the public API of Re.Abi against accidental drift. Any change to the public
/// surface fails a test and requires a deliberate update to its approved file (modeled on
/// Serilog's ApiApprovalTests and ReLib's approval suite).</summary>
public class PublicApiTests
{
    private const string RegenerateEnvVar = "UPDATE_API_APPROVALS";
    private const string ApprovedFileName = "Re.Abi.txt";
    private const string AllowlistFileName = "domain-allowlist.txt";

    // Budget: <=45 top-level public types (design doc §4).
    private const int TypeBudget = 45;

    // The domain words the ABI must stay agnostic to (design law 1, §12.1). Case-insensitive and
    // matched as stems (substrings), so PascalCase identifiers like Instances, IInstanceLayout,
    // ModRef, LaunchPlan, GameKind/Minecraft/Terraria are all caught. Legitimate uppercase uses
    // such as IActivationContext.Version are allowlisted in domain-allowlist.txt — never by case.
    private static readonly Regex DomainRegex = new(
        @"instance|mod|version|game|account|loader|launch|minecraft|terraria",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [Fact]
    public void AssemblyPublicApiIsStable()
    {
        var assembly = Assembly.Load(new AssemblyName("Re.Abi"));
        var api = assembly.GeneratePublicApi();

        if (Environment.GetEnvironmentVariable(RegenerateEnvVar) == "1")
        {
            var projectDir = FindProjectDir();
            Directory.CreateDirectory(Path.Combine(projectDir, "ApprovedApi"));
            File.WriteAllText(Path.Combine(projectDir, "ApprovedApi", ApprovedFileName), api);
            return;
        }

        var approvedPath = Path.Combine(AppContext.BaseDirectory, "ApprovedApi", ApprovedFileName);
        if (!File.Exists(approvedPath))
        {
            var receivedPath = Path.Combine(AppContext.BaseDirectory, "ApprovedApi",
                $"{Path.GetFileNameWithoutExtension(ApprovedFileName)}.received.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(receivedPath)!);
            File.WriteAllText(receivedPath, api);
            Assert.Fail(
                $"No approved API file '{ApprovedFileName}'. Generated '{Path.GetFullPath(receivedPath)}'. " +
                $"Review it, commit it as ApprovedApi/{ApprovedFileName}, or rerun with {RegenerateEnvVar}=1.");
        }

        var approved = File.ReadAllText(approvedPath);
        Assert.Equal(approved, api);
    }

    [Fact]
    public void PublicTypeBudgetIsRespected()
    {
        var exported = Assembly.Load(new AssemblyName("Re.Abi")).GetExportedTypes()
            .Where(t => t.IsNested == false)
            .ToArray();

        FitsBudget(exported.Length).Should().BeTrue(
            $"{exported.Length} top-level public types; budget is {TypeBudget}. " +
            "Reduce types before widening the limit.");
    }

    [Fact]
    public void PublicApiIsDomainAgnostic()
    {
        var assembly = Assembly.Load(new AssemblyName("Re.Abi"));
        var api = assembly.GeneratePublicApi();
        var violations = FindDomainViolations(api, ReadAllowlist());

        violations.Should().BeEmpty(
            $"Re.Abi public API contains domain word(s): {string.Join(", ", violations)}. " +
            "The core must stay game-agnostic; move such concepts to a contract package.");
    }

    // ---- Negative tests: each lock must be provably able to turn red. ----

    [Fact]
    public void DomainProbe_IsCaught()
    {
        // These are exactly the words the lock must reject; if any slips through the check is broken.
        string[] probes =
        {
            "public interface IInstances { Task CreateAsync(); }", // -> instance
            "public sealed record LaunchPlan(string Executable);", // -> launch
            "public readonly record struct ModRef(string Id);", // -> mod
            "public enum GameKind { Minecraft, Terraria }", // -> game, minecraft, terraria
        };

        foreach (var probe in probes)
            FindDomainViolations(probe, Array.Empty<string>())
                .Should().NotBeEmpty($"probe '{probe}' must trip the domain lock");
    }

    [Fact]
    public void BudgetProbe_FortySixTypes_IsRejected() => FitsBudget(46).Should().BeFalse();

    [Fact]
    public void DeadAllowlistEntry_IsRejected()
    {
        Action check = () => FindDomainViolations(
            "public interface IFoo { }", new[] { "Nothing.There" });
        check.Should().Throw<InvalidOperationException>();
    }

    // ---- Shared predicates, so the locks above and the negative tests exercise the same logic. ----

    internal static bool FitsBudget(int topLevelCount) => topLevelCount <= TypeBudget;

    internal static IReadOnlyList<string> FindDomainViolations(
        string apiText, IReadOnlyList<string> allowlistTokens)
    {
        foreach (var token in allowlistTokens)
            if (!apiText.Contains(token, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Dead domain-allowlist token '{token}' is not present in the API; remove it.");

        var remaining = apiText;
        foreach (var token in allowlistTokens)
            remaining = remaining.Replace(token, string.Empty, StringComparison.OrdinalIgnoreCase);

        return DomainRegex.Matches(remaining).Select(m => m.Value).Distinct().ToList();
    }

    private static IReadOnlyList<string> ReadAllowlist()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ApprovedApi", AllowlistFileName);
        if (!File.Exists(path))
            return Array.Empty<string>();

        // One token per line. A line may end with '# justification'; only the token (the part after
        // the last '.') is matched, so qualified lines read like IActivationContext.Version.
        return File.ReadAllLines(path)
            .Select(l => l.Split('#')[0].Trim())
            .Where(l => l.Length > 0)
            .Select(l => l.Split('.').Last().Trim())
            .ToList();
    }

    private static string FindProjectDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Re.Abi.ApprovalTests.csproj")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate Re.Abi.ApprovalTests project directory.");
    }
}