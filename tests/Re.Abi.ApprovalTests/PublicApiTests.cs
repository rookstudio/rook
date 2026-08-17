using System.Reflection;
using System.Text.RegularExpressions;
using PublicApiGenerator;

namespace Re.Abi.ApprovalTests;

/// <summary>Locks the public API of Re.Abi against accidental drift. Any change to the public
/// surface fails a test and requires a deliberate update to its approved file (modeled on
/// Serilog's ApiApprovalTests and ReLib's approval suite).</summary>
public class PublicApiTests
{
    private const string RegenerateEnvVar = "UPDATE_API_APPROVALS";
    private const string ApprovedFileName = "Re.Abi.txt";

    // Budget: <=45 top-level public types (design doc §4). These are the words the ABI must stay
    // agnostic to; case-sensitive — 'IActivationContext.Version' (capital V) is legitimate and
    // must not trigger the lowercase 'version'.
    private const string DomainWordsPattern =
        @"\b(instance|mod|version|game|account|loader|launch|minecraft|terraria)\b";
    private const string DomainWords = "instance, mod, version, game, account, loader, launch, minecraft, terraria";
    private const int TypeBudget = 45;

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

        Assert.True(
            exported.Length <= TypeBudget,
            $"Re.Abi exposes {exported.Length} top-level public types; budget is {TypeBudget}. " +
            "Reduce types before widening the limit.");
    }

    [Fact]
    public void PublicApiIsDomainAgnostic()
    {
        var assembly = Assembly.Load(new AssemblyName("Re.Abi"));
        var api = assembly.GeneratePublicApi();
        var matches = Regex.Matches(api, DomainWordsPattern, RegexOptions.CultureInvariant);

        Assert.True(
            matches.Count == 0,
            $"Re.Abi public API contains {matches.Count} domain word(s) {DomainWords}: " +
            string.Join(", ", matches.Select(m => "'" + m.Value + "'").Distinct()) +
            ". The core must stay game-agnostic; move domain concepts to a contract package.");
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