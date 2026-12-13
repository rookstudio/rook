using System.Collections.Immutable;
using System.Diagnostics;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Re.Module.Analyzers.Tests;

/// <summary>Compiles a module-shaped source against the real contract assemblies and runs the
/// analyzer. The references mirror what an external consumer compiles against: the framework plus
/// the SDK contract assemblies, never the analyzer package's own host tree.</summary>
internal static class AnalyzerTestHost
{
    private static readonly ImmutableArray<MetadataReference> References = CreateReferences();

    public static ImmutableArray<Diagnostic> Analyze(string source)
    {
        source = "global using System;\n"
            + "global using System.Collections.Generic;\n"
            + "global using System.Threading;\n"
            + "global using System.Threading.Tasks;\n"
            + source;
        var tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.Latest),
            path: "Probe.cs");
        var compilation = CSharpCompilation.Create(
            "AnalyzerProbe",
            new[] { tree },
            References,
            new CSharpCompilationOptions(
                OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableContextOptions.Enable));
        var errors = compilation.GetDiagnostics()
            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
            .ToArray();
        if (errors.Length > 0)
        {
            throw new InvalidOperationException(
                "The probe source did not compile:\n"
                + string.Join("\n", errors.Select(error => error.ToString()))
                + "\nSource:\n"
                + source);
        }

        return compilation
            .WithAnalyzers(ImmutableArray.Create<DiagnosticAnalyzer>(new RookModuleAnalyzer()))
            .GetAnalyzerDiagnosticsAsync()
            .GetAwaiter()
            .GetResult();
    }

    public static ImmutableArray<Diagnostic> AnalyzeCommandId(string id) => Analyze($$"""
        using Re.Abi;

        namespace Probe;

        [Command("{{id}}", Summary = "Probe.")]
        internal sealed class ProbeCommand
        {
        }
        """);

    public static string RepoRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory);
             directory is not null;
             directory = directory.Parent)
        {
            var marker = Path.Combine(
                directory.FullName, "src", "Re.Module.Analyzers", "Re.Module.Analyzers.csproj");
            if (File.Exists(marker))
                return directory.FullName;
        }

        throw new DirectoryNotFoundException(
            "Could not find the rook checkout above " + AppContext.BaseDirectory);
    }

    public static (int ExitCode, string Output) Run(string fileName, string arguments, string workingDirectory)
    {
        var start = new ProcessStartInfo(fileName, arguments)
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Could not start " + fileName);
        var output = new StringBuilder();
        output.Append(process.StandardOutput.ReadToEnd());
        output.Append(process.StandardError.ReadToEnd());
        if (!process.WaitForExit(120_000))
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException(fileName + " " + arguments + " did not finish");
        }

        return (process.ExitCode, output.ToString());
    }

    private static ImmutableArray<MetadataReference> CreateReferences()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string trusted)
        {
            foreach (var path in trusted.Split(Path.PathSeparator))
                paths.Add(path);
        }

        foreach (var assembly in new[]
                 {
                     typeof(Re.Abi.IPluginBuilder).Assembly,
                     typeof(Re.Module.Sdk.ILauncherModule).Assembly,
                     typeof(Re.Product.ProductCommandResult).Assembly,
                     typeof(Re.Contracts.Commands.ArgumentAttribute).Assembly,
                 })
        {
            paths.Add(assembly.Location);
        }

        return paths
            .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
            .ToImmutableArray();
    }
}
