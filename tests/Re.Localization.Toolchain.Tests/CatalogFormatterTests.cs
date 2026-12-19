using System.Text;
using FluentAssertions;
using Re.Localization.Toolchain;

namespace Re.Localization.Toolchain.Tests;

public sealed class CatalogFormatterTests
{
    [Fact]
    public void ParsesPrettyAndCanonicalFormsToSameContentHash()
    {
        var prettyBytes = TestCatalogs.ReadFixture("source.en.json");
        var pretty = CatalogFormatter.ParseUtf8(prettyBytes);
        pretty.IsSuccess.Should().BeTrue(TestCatalogs.Describe(pretty.Diagnostics));
        pretty.Value!.ContentHash.Should().Be(
            "sha256:da945e31b7034db73a94af673590332be3234424c99c11388704bed1b85ae0f0");
        pretty.Value.Locale.Should().Be("en");
        pretty.Value.SourceLocale.Should().Be("en");
        pretty.Value.IsSourceCatalog.Should().BeTrue();

        var canonical = CatalogFormatter.FormatUtf8(pretty.Value, CatalogFormat.Canonical);
        Encoding.UTF8.GetString(canonical).Should().NotContain("\n");
        Encoding.UTF8.GetString(canonical).Should().Contain(
            "\"files\":\"{count, plural, one {# file} other {# files}}\",\"greeting\"");

        var reparsed = CatalogFormatter.ParseUtf8(canonical);
        reparsed.IsSuccess.Should().BeTrue(TestCatalogs.Describe(reparsed.Diagnostics));
        reparsed.Value!.ContentHash.Should().Be(pretty.Value.ContentHash);
        reparsed.Value.Messages.Should().Equal(pretty.Value.Messages);
        CatalogFormatter.Format(reparsed.Value, CatalogFormat.Canonical)
            .Should().Be(CatalogFormatter.Format(pretty.Value, CatalogFormat.Canonical));
    }

    [Fact]
    public void ReformatProducesDeterministicSortedPrettyAndCanonicalOutput()
    {
        var source = CatalogFormatter.ParseUtf8(TestCatalogs.ReadFixture("source.en.json"));
        source.IsSuccess.Should().BeTrue(TestCatalogs.Describe(source.Diagnostics));

        var pretty = CatalogFormatter.Reformat(
            CatalogFormatter.FormatUtf8(source.Value!, CatalogFormat.Canonical),
            CatalogFormat.Pretty);
        var canonical = CatalogFormatter.Reformat(pretty.Value!, CatalogFormat.Canonical);
        var prettyAgain = CatalogFormatter.Reformat(canonical.Value!, CatalogFormat.Pretty);

        pretty.IsSuccess.Should().BeTrue(TestCatalogs.Describe(pretty.Diagnostics));
        canonical.IsSuccess.Should().BeTrue(TestCatalogs.Describe(canonical.Diagnostics));
        prettyAgain.IsSuccess.Should().BeTrue(TestCatalogs.Describe(prettyAgain.Diagnostics));
        pretty.Value.Should().Equal(prettyAgain.Value);
        Encoding.UTF8.GetString(pretty.Value!).Should().StartWith("{\n  \"format\": 1,\n  \"locale\": \"en\",\n");
        Encoding.UTF8.GetString(pretty.Value!).Should().EndWith("}\n");
        Encoding.UTF8.GetString(pretty.Value!).Should().NotContain("\r");
        Encoding.UTF8.GetString(pretty.Value!).IndexOf("\"files\"", StringComparison.Ordinal)
            .Should().BeLessThan(Encoding.UTF8.GetString(pretty.Value!).IndexOf("\"role\"", StringComparison.Ordinal));
        Encoding.UTF8.GetString(canonical.Value!).Should().NotContain("\n");
    }

    [Fact]
    public void WriteFileRoundTripsBothFormats()
    {
        var overlay = TestCatalogs.LoadFixture("overlay.de.json");
        var directory = Path.Combine(Path.GetTempPath(), "re-localization-toolchain-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "de.json");
            CatalogFormatter.WriteFile(path, overlay, CatalogFormat.Pretty);
            var first = File.ReadAllBytes(path);
            CatalogFormatter.WriteFile(path, overlay, CatalogFormat.Pretty);
            File.ReadAllBytes(path).Should().Equal(first);
            CatalogFormatter.ParseUtf8(first).Value!.ContentHash.Should().Be(overlay.ContentHash);

            CatalogFormatter.WriteFile(path, overlay, CatalogFormat.Canonical);
            var canonical = File.ReadAllBytes(path);
            Encoding.UTF8.GetString(canonical).Should().NotContain("\n");
            CatalogFormatter.ParseUtf8(canonical).Value!.ContentHash.Should().Be(overlay.ContentHash);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void MalformedAndOversizedCatalogsFailClosedWithCoreCodes()
    {
        var invalidJson = CatalogFormatter.ParseUtf8(Encoding.UTF8.GetBytes("{not json}"));
        invalidJson.IsSuccess.Should().BeFalse();
        invalidJson.Value.Should().BeNull();
        invalidJson.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidCatalog
            && diagnostic.SourceCode == LocalizationDiagnosticCode.InvalidJson);

        var bom = CatalogFormatter.ParseUtf8(Encoding.UTF8.GetPreamble().Concat(TestCatalogs.ReadFixture("source.en.json")).ToArray());
        bom.IsSuccess.Should().BeFalse();
        bom.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidCatalog);

        var markupBytes = Encoding.UTF8.GetBytes(
            "{\"format\":1,\"locale\":\"en\",\"sourceLocale\":\"en\",\"messages\":{\"a\":\"<b>Hello</b>\"}}");
        var markup = CatalogFormatter.ParseUtf8(markupBytes);
        markup.IsSuccess.Should().BeFalse();
        markup.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidCatalog
            && diagnostic.SourceCode == LocalizationDiagnosticCode.InvalidMessage
            && diagnostic.Key == "a");

        var oversized = CatalogFormatter.ParseUtf8(
            TestCatalogs.ReadFixture("source.en.json"),
            new ToolchainLimits
            {
                Localization = new LocalizationLimits { MaxJsonBytes = 16 },
            });
        oversized.IsSuccess.Should().BeFalse();
        oversized.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == ToolchainDiagnosticCode.InvalidCatalog
            && diagnostic.SourceCode == LocalizationDiagnosticCode.JsonTooLarge);
    }
}
