using System.Text;
using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class PrettyJsonTests
{
    [Fact]
    public void PrettySerializationIsSortedIndentedAndDeterministic()
    {
        var catalog = TestCatalogs.Create(
            "de",
            "en",
            ("z.last", "Zuletzt"),
            ("a.first", "Zuerst"),
            ("middle", "Mitte {name}"));
        var withProvenance = LocalizationCatalog.Create(
            "de",
            catalog.Messages,
            "en",
            TestCatalogs.MachineProvenance("sha256:" + new string('a', 64))).Catalog!;

        var pretty = LocalizationCatalogJson.SerializePretty(withProvenance);
        var second = LocalizationCatalogJson.SerializePretty(withProvenance);

        pretty.Should().Be(second);
        pretty.Should().StartWith("{\n  \"format\": 1,\n  \"locale\": \"de\",\n  \"sourceLocale\": \"en\",\n  \"messages\": {\n");
        pretty.Should().EndWith("}\n");
        pretty.Should().NotContain("\r");
        pretty.Should().Contain("\n    \"a.first\": \"Zuerst\",\n");
        pretty.Should().Contain("\n    \"middle\": \"Mitte {name}\",\n");
        pretty.Should().Contain("\n    \"z.last\": \"Zuletzt\"\n");
        pretty.IndexOf("\"a.first\"", StringComparison.Ordinal)
            .Should().BeLessThan(pretty.IndexOf("\"middle\"", StringComparison.Ordinal));
        pretty.IndexOf("\"middle\"", StringComparison.Ordinal)
            .Should().BeLessThan(pretty.IndexOf("\"z.last\"", StringComparison.Ordinal));
        pretty.Should().Contain("\n  \"provenance\": {\n    \"kind\": \"machine-provisional\",\n");
    }

    [Fact]
    public void PrettyAndCompactFormsParseToSameContentAndContentHash()
    {
        var source = TestCatalogs.Create("en", "en", ("greeting", "Hello {name}"), ("rtl", "مرحبا"));
        var catalog = LocalizationCatalog.Create(
            "de",
            TestCatalogs.ToDictionary(
                ("greeting", "Hallo {name}"),
                ("rtl", "مرحبا")),
            "en",
            TestCatalogs.MachineProvenance(source.ContentHash)).Catalog!;

        var compact = LocalizationCatalogJson.Serialize(catalog);
        var compactUtf8 = LocalizationCatalogJson.SerializeUtf8(catalog);
        var pretty = LocalizationCatalogJson.SerializePretty(catalog);
        var prettyUtf8 = LocalizationCatalogJson.SerializePrettyUtf8(catalog);

        compact.Should().NotContain("\n");
        Encoding.UTF8.GetString(compactUtf8).Should().Be(compact);
        Encoding.UTF8.GetString(prettyUtf8).Should().Be(pretty);
        prettyUtf8[^1].Should().Be((byte)'\n');
        prettyUtf8[0].Should().Be((byte)'{');

        var fromCompact = LocalizationCatalogJson.Parse(compact);
        var fromCompactUtf8 = LocalizationCatalogJson.ParseUtf8(compactUtf8);
        var fromPretty = LocalizationCatalogJson.Parse(pretty);
        var fromPrettyUtf8 = LocalizationCatalogJson.ParseUtf8(prettyUtf8);

        foreach (var result in new[] { fromCompact, fromCompactUtf8, fromPretty, fromPrettyUtf8 })
        {
            result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
            result.Catalog!.ContentHash.Should().Be(catalog.ContentHash);
            result.Catalog.Messages.Should().Equal(catalog.Messages);
            result.Catalog.Provenance.Should().Be(catalog.Provenance);
            result.Catalog.SourceHash.Should().Be(source.ContentHash);
            result.Catalog.Locale.Should().Be("de");
            result.Catalog.SourceLocale.Should().Be("en");
        }

        fromPretty.Catalog!.ContentHash.Should().Be(fromCompact.Catalog!.ContentHash);
        LocalizationCatalogJson.Serialize(fromPretty.Catalog).Should().Be(compact);
    }

    [Fact]
    public void WritePrettyFileIsDeterministicAndRoundTrips()
    {
        var catalog = TestCatalogs.Create(
            "fr",
            "en",
            ("b", "Deux"),
            ("a", "Un"));
        var expectedBytes = LocalizationCatalogJson.SerializePrettyUtf8(catalog);
        var directory = Path.Combine(Path.GetTempPath(), "re-localization-tests-" + Guid.NewGuid().ToString("N"));
        var path = Path.Combine(directory, "catalog.json");
        try
        {
            Directory.CreateDirectory(directory);
            LocalizationCatalogJson.WritePrettyFile(path, catalog);
            var first = File.ReadAllBytes(path);
            first.Should().Equal(expectedBytes);
            first[0].Should().Be((byte)'{');

            LocalizationCatalogJson.WritePrettyFile(path, catalog);
            File.ReadAllBytes(path).Should().Equal(first);

            var parsed = LocalizationCatalogJson.ParseUtf8(first);
            parsed.IsSuccess.Should().BeTrue(TestCatalogs.Describe(parsed.Diagnostics));
            parsed.Catalog!.Messages.Should().Equal(catalog.Messages);
            parsed.Catalog.ContentHash.Should().Be(catalog.ContentHash);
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
    public void PrettyOutputPreservesUnicodeAndEscapingDeterministically()
    {
        var catalog = TestCatalogs.Create(
            "en",
            "en",
            ("unicode", "Grüße \u2713 \uD83D\uDE00"),
            ("rtl", "مرحبا"));

        var pretty = LocalizationCatalogJson.SerializePretty(catalog);
        pretty.Should().Contain("Grüße \u2713");
        pretty.Should().Contain("مرحبا");
        LocalizationCatalogJson.Parse(pretty).Catalog!.Messages.Should().Equal(catalog.Messages);
    }
}
