using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Re.Abi;
using Re.Contracts.Commands;
using Re.Application.Operations;
using Re.Module.Sdk;
using Re.Modules;
using Re.Modules.Management;
using Re.Product;
using Re.Testing;

namespace Re.Cli.Tests;

public sealed class ModuleShowTests
{
    [Fact]
    public async Task ShowReturnsTheManifestCatalogWithoutLoadingTheAssembly()
    {
        var directory = Directory.CreateTempSubdirectory("rl-module-show-");
        try
        {
            var module = Path.Combine(directory.FullName, "user-modules", "catalog");
            Directory.CreateDirectory(module);
            await File.WriteAllTextAsync(Path.Combine(module, "Catalog.dll"), "not an assembly");
            await File.WriteAllTextAsync(Path.Combine(module, "module.json"), """
                {
                  "schemaVersion": 5,
                  "packageFormat": 2,
                  "kind": "game",
                  "id": "catalog",
                  "assembly": "Catalog.dll",
                  "entry": "Catalog.Module",
                  "minHostApi": 5,
                  "contributes": {
                    "games": [
                      { "id": "eco:catalog", "name": "Catalog Game" }
                    ]
                  }
                }
                """);
            var deployment = new ModuleDeployment(
                Path.Combine(directory.FullName, "user-modules"),
                ModuleTrustPolicy.Permissive);
            var operations = new ModuleManagementOperations(deployment, new ModuleServices());

            var result = await operations.ExecuteAsync(
                "module.show",
                new ModuleShowInput("catalog"),
                new NoContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeTrue(result.Error?.Message);
            var view = result.Payload.Should().BeOfType<ModuleShowView>().Subject;
            view.Module.Id.Should().Be("catalog");
            view.Games.Should().ContainSingle()
                .Which.Id.Should().Be("eco:catalog");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task ShowRefusesACatalogWhoseSignatureDidNotVerify()
    {
        var directory = Directory.CreateTempSubdirectory("rl-module-show-bad-");
        try
        {
            var module = Path.Combine(directory.FullName, "user-modules", "catalog");
            Directory.CreateDirectory(module);
            var digest = new string('0', 64);
            await File.WriteAllTextAsync(Path.Combine(module, "Catalog.dll"), "not an assembly");
            await File.WriteAllTextAsync(Path.Combine(module, "module.json"), $$"""
                {
                  "schemaVersion": 5,
                  "packageFormat": 2,
                  "kind": "game",
                  "id": "catalog",
                  "assembly": "Catalog.dll",
                  "entry": "Catalog.Module",
                  "minHostApi": 5,
                  "sha256": "{{digest}}",
                  "signature": "AAAA",
                  "signatureAlgorithm": "ecdsa-p256-sha256",
                  "signatureVersion": 6,
                  "files": [{ "path": "Catalog.dll", "sha256": "{{digest}}", "bytes": 1 }],
                  "contributes": {
                    "games": [{ "id": "eco:catalog", "name": "Catalog Game" }]
                  }
                }
                """);
            var deployment = new ModuleDeployment(
                Path.Combine(directory.FullName, "user-modules"),
                ModuleTrustPolicy.Permissive);
            var operations = new ModuleManagementOperations(deployment, new ModuleServices());

            var result = await operations.ExecuteAsync(
                "module.show",
                new ModuleShowInput("catalog"),
                new NoContext(),
                CancellationToken.None);

            result.Succeeded.Should().BeFalse();
            result.Error!.Code.Should().Be("module.untrusted");
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private sealed class NoContext : IExecutionContext
    {
        public PluginId Caller => new("re.cli.tests");
        public Microsoft.Extensions.Logging.ILogger Log => NullLogger.Instance;
        public IJobs Jobs { get; } = new InMemoryJobs();
        public IPrompt Prompt => throw new NotSupportedException();
        public IServiceProvider Services { get; } = new Empty();

        private sealed class Empty : IServiceProvider
        {
            public object? GetService(Type serviceType) => null;
        }
    }
}
