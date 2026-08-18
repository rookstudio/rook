using System.Reflection;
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

    // The domain words the ABI must stay agnostic to (design law 1, §12.1). Identifiers are split
    // into words (PascalCase/camelCase) and matched as WHOLE words, case-insensitively, with
    // plurals spelled out — so Instances, LaunchPlan, ModRef, GameKind/Minecraft/Terraria are all
    // caught, while WireMode ('Mode' is not the token 'mod') and ReLauncher (a product name, not
    // the tokens 'launch'/'loader') are not. Members inside the ABI carry the mechanism's own
    // schema/plugin version legitimately and are allowlisted in domain-allowlist.txt.
    private static readonly string[] DomainWords =
    {
        "instance", "instances",
        "mod", "mods",
        "version",
        "game", "games",
        "account", "accounts",
        "loader", "loaders",
        "launch",
        "minecraft",
        "terraria",
    };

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
        var violations = FindDomainViolations(CollectIdentifiers(assembly), ReadAllowlist());

        violations.Should().BeEmpty(
            $"Re.Abi public API contains domain word(s): {string.Join(", ", violations)}. " +
            "The core must stay game-agnostic; move such concepts to a contract package.");
    }

    // ---- Negative tests: each lock must be provably able to turn red. ----

    [Fact]
    public void DomainProbe_IsCaught()
    {
        // These are exactly the words the lock must reject; if any slips through the check is broken.
        string[][] probes =
        {
            new[] { "IInstances" },                        // instance
            new[] { "IHost.LaunchAsync" },                 // launch (member name, not a parameter)
            new[] { "ModRef" },                            // mod
            new[] { "GameKind", "Minecraft", "Terraria" }, // game, minecraft, terraria
        };

        foreach (var probe in probes)
            FindDomainViolations(probe, Array.Empty<string>())
                .Should().NotBeEmpty($"probe '{string.Join(", ", probe)}' must trip the domain lock");
    }

    [Fact]
    public void DomainProbe_WireModeAndReLauncher_AreNotCaught()
    {
        // Reverse-direction probe: 'WireMode' splits to [Wire, Mode] — the whole word 'Mode' is not
        // the token 'mod' — and 'ReLauncher' is a product name that is neither 'launch' nor 'loader'.
        FindDomainViolations(new[] { "WireMode", "ReLauncher" }, Array.Empty<string>())
            .Should().BeEmpty("wire-transport mode and product name are not domain leaks");
    }

    [Fact]
    public void BudgetProbe_FortySixTypes_IsRejected() => FitsBudget(46).Should().BeFalse();

    [Fact]
    public void DeadAllowlistEntry_IsRejected()
    {
        Action check = () => FindDomainViolations(
            new[] { "IFoo" }, new[] { "Anything.ThatIsNotThere" });
        check.Should().Throw<InvalidOperationException>();
    }

    // ---- Shared predicates, so the locks above and the negative tests exercise the same logic. ----

    internal static bool FitsBudget(int topLevelCount) => topLevelCount <= TypeBudget;

    internal static IReadOnlyList<string> FindDomainViolations(
        IEnumerable<string> identifiers, IReadOnlyList<string> allowlistTokens)
    {
        var identifierList = identifiers.ToList();
        var allowlist = allowlistTokens.ToList();

        // Dead-allowlist check: a token matching no real type-or-member identifier is stale (the
        // API changed or the entry never was legitimate) and must be removed.
        foreach (var token in allowlist)
            if (!identifierList.Contains(token, StringComparer.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"Dead domain-allowlist token '{token}' matches no public type or member; remove it.");

        var violations = new List<string>();
        foreach (var identifier in identifierList)
        {
            if (allowlist.Contains(identifier, StringComparer.OrdinalIgnoreCase))
                continue;

            if (SplitIntoWords(identifier).Any(w => DomainWords.Contains(w, StringComparer.OrdinalIgnoreCase)))
                violations.Add(identifier);
        }

        return violations;
    }

    // Collects every public type (top-level + nested) and its members as qualified identifiers
    // ("Outer.Nested.Member"): properties, methods, fields, events, and generic parameters. Assembly
    // metadata (RepositoryUrl and the like) is not a type/member and is therefore out of scope, and
    // constructor parameter names are deliberately not matched — a parameter is not a domain leak
    // (design doc §12.1), which is why ComponentAttribute's 'version' parameter needs no entry.
    private static IEnumerable<string> CollectIdentifiers(Assembly assembly)
    {
        const BindingFlags memberFlags =
            BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;

        var pending = new Queue<Type>(assembly.GetExportedTypes());
        var seen = new HashSet<Type>();

        while (pending.Count > 0)
        {
            var type = pending.Dequeue();
            if (!seen.Add(type))
                continue;

            var typeName = type.Name;
            for (var declaring = type.DeclaringType; declaring != null; declaring = declaring.DeclaringType)
                typeName = declaring.Name + "." + typeName;
            yield return typeName;

            foreach (var nested in type.GetNestedTypes(BindingFlags.Public))
                pending.Enqueue(nested);

            foreach (var genericParam in type.GetGenericArguments())
                yield return $"{typeName}.{genericParam.Name}";

            foreach (var method in type.GetMethods(memberFlags))
            {
                // Property/event accessors (get_X/set_X/add_X/remove_X) are the property's
                // implementation, not part of the surface; the property itself is collected above.
                if (method.Name.StartsWith("get_", StringComparison.Ordinal)
                    || method.Name.StartsWith("set_", StringComparison.Ordinal)
                    || method.Name.StartsWith("add_", StringComparison.Ordinal)
                    || method.Name.StartsWith("remove_", StringComparison.Ordinal))
                    continue;
                yield return $"{typeName}.{method.Name}";
                foreach (var genericParam in method.GetGenericArguments())
                    yield return $"{typeName}.{method.Name}.{genericParam.Name}";
            }

            foreach (var property in type.GetProperties(memberFlags))
                yield return $"{typeName}.{property.Name}";
            foreach (var field in type.GetFields(memberFlags))
                yield return $"{typeName}.{field.Name}";
            foreach (var @event in type.GetEvents(memberFlags))
                yield return $"{typeName}.{@event.Name}";
        }
    }

    // Splits a PascalCase/camelCase identifier into words: "WireMode" -> [Wire, Mode],
    // "IActivationContext" -> [I, Activation, Context] (a leading acronym is its own word),
    // "schemaVersion" -> [schema, Version]. Non-letters act as word separators.
    private static IEnumerable<string> SplitIntoWords(string identifier)
    {
        for (var i = 0; i < identifier.Length;)
        {
            if (!char.IsLetter(identifier[i]))
            {
                i++;
                continue;
            }

            var start = i++;
            while (i < identifier.Length)
            {
                var c = identifier[i];
                if (!char.IsLetter(c))
                    break;
                if (char.IsUpper(c) && char.IsLower(identifier[i - 1]))
                    break; // camelCase boundary: ...xY
                if (char.IsUpper(c) && i + 1 < identifier.Length &&
                    char.IsLower(identifier[i + 1]) && i > start)
                    break; // acronym boundary: XYZy -> XY, Zy
                i++;
            }

            yield return identifier.Substring(start, i - start);
        }
    }

    private static IReadOnlyList<string> ReadAllowlist()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "ApprovedApi", AllowlistFileName);
        if (!File.Exists(path))
            return Array.Empty<string>();

        // One qualified identifier per line. A line may end with '# justification'; the token is
        // matched verbatim against collected identifiers like IActivationContext.Version.
        return File.ReadAllLines(path)
            .Select(l => l.Split('#')[0].Trim())
            .Where(l => l.Length > 0)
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