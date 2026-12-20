using System.Globalization;
using Re.Module.Sdk;
using Re.Modules;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Modules.Management;

internal sealed partial class ModuleManagementOperations
{
    private async Task<ProductCommandResult> CheckAsync(
        ModuleCheckInput input,
        CancellationToken ct)
    {
        var project = ResolvePackProject(input.Project);
        if (project is null)
        {
            return ProductCommandResult.Failure(
                $"No module project found at '{input.Project}'. Pass a module directory or a .csproj.");
        }

        var moduleDirectory = Path.GetDirectoryName(project)!;
        if (!ModuleManifestReader.TryRead(moduleDirectory, out var manifest, out var manifestError))
            return ProductCommandResult.Failure(manifestError!);
        if (!ModuleSandboxGrantsReader.TryRead(moduleDirectory, out var grants, out var grantsError))
        {
            return ProductCommandResult.Failure(
                $"Module '{manifest.Id}' sandbox grants invalid: {grantsError}");
        }
        var grantsText = grants is null
            ? "not declared"
            : $"{grants.Count.ToString(CultureInfo.InvariantCulture)} declared";
        if (!IsSafeModuleId(manifest.Id))
        {
            return ProductCommandResult.Failure(
                $"Module manifest declares id '{manifest.Id}', which is not a safe module id.");
        }

        var commands = new List<string>();
        var target = project;
        if (input.Tests)
        {
            var test = FindTestProject(moduleDirectory);
            if (test is null)
            {
                return ProductCommandResult.Failure(
                    "No test project found under tests/; omit --tests or add one.");
            }
            target = test;
            commands.Add("test");
            commands.Add(target);
            commands.Add("--configuration");
            commands.Add("Release");
            commands.Add("--nologo");
        }
        else
        {
            commands.Add("build");
            commands.Add(target);
            commands.Add("--configuration");
            commands.Add("Release");
            commands.Add("--nologo");
        }

        var build = await RunProcessAsync("dotnet", commands, moduleDirectory, ct)
            .ConfigureAwait(false);
        if (build.ExitCode != 0)
        {
            return ProductCommandResult.Failure(
                $"dotnet {commands[0]} failed with exit {build.ExitCode}.\n{Tail(build.Output)}");
        }

        var assembly = Directory.EnumerateFiles(
                Path.Combine(moduleDirectory, "bin", "Release"),
                manifest.Assembly,
                SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .FirstOrDefault();
        if (assembly is null)
        {
            return ProductCommandResult.Failure(
                $"Build succeeded but '{manifest.Assembly}' is not under bin/Release.");
        }

        var abi = ModuleAbi.Inspect(assembly);
        if (!abi.Admitted)
        {
            return ProductCommandResult.Failure(abi.Describe(manifest.Id) ?? "ABI check failed.");
        }
        var dependencyErrors = ModuleAbi.InspectDependencies(moduleDirectory, assembly);
        if (dependencyErrors.Count > 0)
        {
            return ProductCommandResult.Failure(
                "Dependency ABI check failed:\n"
                + string.Join("\n", dependencyErrors.Select(error => error.Error)));
        }

        if (input.Load)
        {
            var loaded = await VerifyAsync(
                new ModuleVerifyInput(moduleDirectory, Load: true, Tests: false),
                ct).ConfigureAwait(false);
            if (!loaded.Succeeded)
                return loaded;
        }

        return new ProductCommandResult(
            true,
            [
                new ResultField("Module", manifest.Id),
                new ResultField("Project", project),
                new ResultField("Assembly", assembly),
                new ResultField("Grants", grantsText),
                new ResultField("ABI", $"{ModuleAbi.ContractAssembly} {abi.ActualText}"),
                new ResultField("Tests", input.Tests ? "passed" : "not run (pass --tests)"),
                new ResultField("Load", input.Load
                    ? "passed (structural entry metadata; no assembly loaded)"
                    : "not run (pass --load)"),
                new ResultField("Next", $"rl module pack \"{moduleDirectory}\""),
                new ResultField("Warning", TrustWarning),
            ],
            new ModuleCheckView(project, manifest.Id, assembly, abi.ActualText, input.Tests, input.Load)
            {
                Warnings = [TrustWarning],
            });
    }

    private static string? FindTestProject(string moduleDirectory)
    {
        var tests = Path.Combine(moduleDirectory, "tests");
        if (!Directory.Exists(tests))
            return null;
        return Directory.EnumerateFiles(tests, "*.Tests.csproj", SearchOption.AllDirectories)
            .OrderBy(path => path, StringComparer.Ordinal)
            .FirstOrDefault();
    }
}

/// <summary>The typed payload of a successful <c>module check</c>.</summary>
internal sealed record ModuleCheckView(
    string Project,
    string Module,
    string Assembly,
    string Abi,
    bool Tests,
    bool Loaded)
{
    public IReadOnlyList<string> Warnings { get; init; } = [];
}
