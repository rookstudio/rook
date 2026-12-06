using FluentAssertions;
using Re.Modules;

namespace Re.Cli.Tests;

public sealed class ModuleLockStoreTests
{
    [Fact]
    public void Check_AcceptsADependencySatisfiedByABundledModule()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "re-module-lock-tests",
            Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(root);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var receipt = new ModuleReceipt(
                ModuleReceipt.CurrentSchemaVersion,
                "external-sample",
                "1.0.0",
                new string('a', 64),
                "local",
                now,
                [new ModuleReceiptDependency("accounts", ">=1.0.0", "2.0.0")]);
            ModuleLockStore.Write(root, [receipt], now);

            var findings = ModuleLockStore.Check(
                root,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["external-sample"] = "1.0.0",
                    ["accounts"] = "2.0.0",
                });

            findings.Should().BeEmpty();
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
