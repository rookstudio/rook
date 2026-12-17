using System.Text;
using FluentAssertions;

namespace Re.Localization.Tests;

public sealed class CatalogJsonTests
{
    [Fact]
    public void CanonicalRoundTripIsDeterministicAndSorted()
    {
        var result = LocalizationCatalogJson.Parse(
            """
            {
              "messages": {
                "welcome.title": "Willkommen",
                "welcome.body": "Hallo {name}"
              },
              "sourceLocale": "en",
              "locale": "de",
              "format": 1,
              "provenance": {
                "version": "1.0.0",
                "model": "model-v1",
                "provider": "offline-provider",
                "kind": "machine-provisional",
                "sourceHash": "sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
              }
            }
            """);

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        var catalog = result.Catalog!;
        catalog.Locale.Should().Be("de");
        catalog.SourceLocale.Should().Be("en");
        catalog.IsSourceCatalog.Should().BeFalse();
        catalog.ContentHash.Should().MatchRegex("^sha256:[0-9a-f]{64}$");
        catalog.SourceHash.Should().Be("sha256:" + new string('a', 64));
        catalog.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineProvisional);
        catalog.Provenance.SourceHash.Should().Be(catalog.SourceHash);

        var serialized = LocalizationCatalogJson.Serialize(catalog);
        serialized.Should().Be(
            """{"format":1,"locale":"de","sourceLocale":"en","messages":{"welcome.body":"Hallo {name}","welcome.title":"Willkommen"},"provenance":{"kind":"machine-provisional","provider":"offline-provider","model":"model-v1","version":"1.0.0","sourceHash":"sha256:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}""");
        LocalizationCatalogJson.Serialize(catalog).Should().Be(serialized);

        var reparsed = LocalizationCatalogJson.Parse(serialized);
        reparsed.IsSuccess.Should().BeTrue(TestCatalogs.Describe(reparsed.Diagnostics));
        reparsed.Catalog!.ContentHash.Should().Be(catalog.ContentHash);
        reparsed.Catalog.SourceHash.Should().Be(catalog.SourceHash);
        reparsed.Catalog.Messages.Should().Equal(catalog.Messages);
        LocalizationCatalogJson.Serialize(reparsed.Catalog).Should().Be(serialized);
    }

    [Fact]
    public void ParseUtf8AcceptsCanonicalBytesAndRoundTrips()
    {
        var catalog = TestCatalogs.Create(
            "en",
            "en",
            ("greeting", "Hello, {name}!"),
            ("unicode", "Grüße \u2713"));
        var bytes = LocalizationCatalogJson.SerializeUtf8(catalog);

        var parsed = LocalizationCatalogJson.ParseUtf8(bytes);

        parsed.IsSuccess.Should().BeTrue(TestCatalogs.Describe(parsed.Diagnostics));
        parsed.Catalog!.ContentHash.Should().Be(catalog.ContentHash);
        parsed.Catalog.Messages.Should().Equal(catalog.Messages);
        Encoding.UTF8.GetString(bytes).Should().Contain("Grüße \u2713");
    }

    [Fact]
    public void DefaultsSourceLocaleToEnglishAndLocaleToSourceLocale()
    {
        var result = LocalizationCatalogJson.Parse("""{"format":1,"messages":{"welcome":"Hello"}}""");

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Catalog!.Locale.Should().Be("en");
        result.Catalog.SourceLocale.Should().Be("en");
        result.Catalog.IsSourceCatalog.Should().BeTrue();
        result.Catalog.SourceHash.Should().Be(result.Catalog.ContentHash);
        LocalizationCatalogJson.Serialize(result.Catalog)
            .Should().Be("""{"format":1,"locale":"en","sourceLocale":"en","messages":{"welcome":"Hello"}}""");
    }

    [Fact]
    public void NormalizesLocaleTagsWhenParsing()
    {
        var result = LocalizationCatalogJson.Parse(
            """{"format":1,"locale":"zh-hans-cn","sourceLocale":"EN-us","messages":{"a":"A"}}""");

        result.IsSuccess.Should().BeTrue(TestCatalogs.Describe(result.Diagnostics));
        result.Catalog!.Locale.Should().Be("zh-Hans-CN");
        result.Catalog.SourceLocale.Should().Be("en-US");
    }

    [Fact]
    public void ContentHashTracksContentButNotProvenance()
    {
        var first = TestCatalogs.Create("en", "en", ("a", "Alpha"), ("b", "Beta"));
        var reordered = LocalizationCatalog.Create(
            "EN",
            TestCatalogs.ToDictionary(("b", "Beta"), ("a", "Alpha")),
            "en").Catalog!;
        var withProvenance = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(("a", "Alpha"), ("b", "Beta")),
            "en",
            TestCatalogs.HumanProvenance()).Catalog!;
        var changed = TestCatalogs.Create("en", "en", ("a", "Alpha"), ("b", "Beta!"));

        reordered.ContentHash.Should().Be(first.ContentHash);
        withProvenance.ContentHash.Should().Be(first.ContentHash);
        changed.ContentHash.Should().NotBe(first.ContentHash);
        reordered.Locale.Should().Be("en");
    }

    [Fact]
    public void RejectsDuplicateMessageKeys()
    {
        var result = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{"welcome":"Hello","welcome":"Again"}}""");

        result.IsSuccess.Should().BeFalse();
        result.Catalog.Should().BeNull();
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.DuplicateJsonKey
            && diagnostic.Key == "welcome");
    }

    [Fact]
    public void RejectsDuplicateTopLevelAndProvenanceFields()
    {
        var topLevel = LocalizationCatalogJson.Parse(
            """{"format":1,"format":1,"messages":{}}""");
        topLevel.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.DuplicateJsonKey);

        var provenance = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{},"provenance":{"kind":"human","kind":"human"}}""");
        provenance.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.DuplicateJsonKey);
    }

    [Theory]
    [InlineData("""{"format":1,"messages":{},"extra":true}""", LocalizationDiagnosticCode.UnknownField)]
    [InlineData("""{"format":1,"messages":{},"provenance":{"kind":"human","reviewer":"x"}}""", LocalizationDiagnosticCode.UnknownField)]
    [InlineData("""{"messages":{}}""", LocalizationDiagnosticCode.MissingField)]
    [InlineData("""{"format":1}""", LocalizationDiagnosticCode.MissingField)]
    [InlineData("""{"format":1,"messages":{},"provenance":{"provider":"p"}}""", LocalizationDiagnosticCode.MissingField)]
    [InlineData("""{"format":2,"messages":{}}""", LocalizationDiagnosticCode.UnsupportedFormat)]
    [InlineData("""{"format":"1","messages":{}}""", LocalizationDiagnosticCode.UnsupportedFormat)]
    [InlineData("""{"format":1.5,"messages":{}}""", LocalizationDiagnosticCode.UnsupportedFormat)]
    [InlineData("""{"format":1,"messages":[]}""", LocalizationDiagnosticCode.InvalidJson)]
    [InlineData("""[]""", LocalizationDiagnosticCode.InvalidJson)]
    [InlineData("", LocalizationDiagnosticCode.InvalidJson)]
    [InlineData("   ", LocalizationDiagnosticCode.InvalidJson)]
    [InlineData("{", LocalizationDiagnosticCode.InvalidJson)]
    [InlineData("""{"format":1,"messages":{},}""", LocalizationDiagnosticCode.InvalidJson)]
    [InlineData("""{"format":1,"messages":{}} trailing""", LocalizationDiagnosticCode.InvalidJson)]
    public void FailsClosedOnStructuralJsonErrors(string json, LocalizationDiagnosticCode expectedCode)
    {
        var result = LocalizationCatalogJson.Parse(json);

        result.IsSuccess.Should().BeFalse();
        result.Catalog.Should().BeNull();
        result.Diagnostics.Should().Contain(diagnostic => diagnostic.Code == expectedCode);
    }

    [Theory]
    [InlineData("""{"format":1,"locale":"e","messages":{}}""")]
    [InlineData("""{"format":1,"locale":"en--US","messages":{}}""")]
    [InlineData("""{"format":1,"locale":"en US","messages":{}}""")]
    [InlineData("""{"format":1,"locale":"en-1","messages":{}}""")]
    [InlineData("""{"format":1,"sourceLocale":"12","messages":{}}""")]
    [InlineData("""{"format":1,"locale":42,"messages":{}}""")]
    [InlineData("""{"format":1,"sourceLocale":false,"messages":{}}""")]
    public void RejectsInvalidLocaleTags(string json)
    {
        var result = LocalizationCatalogJson.Parse(json);

        result.IsSuccess.Should().BeFalse();
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidLocale);
    }

    [Fact]
    public void RejectsControlCharactersMarkupAndNonStringMessages()
    {
        var control = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{"bad":"before\u0007after"}}""");
        control.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage
            && diagnostic.Key == "bad");

        var carriageReturn = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{"bad":"line1\r\nline2"}}""");
        carriageReturn.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage
            && diagnostic.Key == "bad");

        var markup = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{"bad":"<script>alert(1)</script>"}}""");
        markup.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage
            && diagnostic.Key == "bad");

        var nonString = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{"bad":123}}""");
        nonString.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage
            && diagnostic.Key == "bad");

        var allowedWhitespace = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{"good":"line1\nline2\tindented"}}""");
        allowedWhitespace.IsSuccess.Should().BeTrue(TestCatalogs.Describe(allowedWhitespace.Diagnostics));
        allowedWhitespace.Catalog!.Messages["good"].Should().Be("line1\nline2\tindented");
    }

    [Fact]
    public void RejectsMalformedIcuSyntaxOnLoad()
    {
        var result = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{"good":"Hello {name}","bad":"{count, plural, one {one}}"}}""");

        result.IsSuccess.Should().BeFalse();
        result.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.MissingOtherBranch
            && diagnostic.Key == "bad"
            && diagnostic.Argument == "count");
    }

    [Fact]
    public void EnforcesConfiguredBounds()
    {
        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{"a":"A","b":"B","c":"C"}}""",
                new LocalizationLimits { MaxMessages = 2 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.TooManyMessages);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{"a":"A"}}""",
                new LocalizationLimits { MaxJsonBytes = 10 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.JsonTooLarge);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{"abcdef":"A"}}""",
                new LocalizationLimits { MaxKeyLength = 5 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidKey
                && diagnostic.Key == "abcdef");

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{"a.b.c":"A"}}""",
                new LocalizationLimits { MaxKeySegments = 2 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidKey);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{"abc":"A"}}""",
                new LocalizationLimits { MaxSegmentLength = 2 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidKey);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{"a":"123456"}}""",
                new LocalizationLimits { MaxMessageLength = 5 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.MessageTooLong
                && diagnostic.Key == "a");

        var bytes = Encoding.UTF8.GetBytes("""{"format":1,"messages":{}}""");
        LocalizationCatalogJson.ParseUtf8(bytes, new LocalizationLimits { MaxJsonBytes = 4 })
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.JsonTooLarge);
    }

    [Fact]
    public void ValidatesProvenanceEnvelope()
    {
        var machine = LocalizationCatalogJson.Parse(
            """
            {
              "format": 1,
              "locale": "de",
              "messages": { "a": "A" },
              "provenance": {
                "kind": "machine-reviewed",
                "provider": "offline-provider",
                "model": "model-v1",
                "version": "2",
                "sourceHash": "sha256:ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789"
              }
            }
            """);
        machine.IsSuccess.Should().BeTrue(TestCatalogs.Describe(machine.Diagnostics));
        machine.Catalog!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.MachineReviewed);
        machine.Catalog.Provenance.SourceHash.Should().Be(
            "sha256:abcdef0123456789abcdef0123456789abcdef0123456789abcdef0123456789");

        var human = LocalizationCatalogJson.Parse(
            """{"format":1,"messages":{"a":"A"},"provenance":{"kind":"human"}}""");
        human.IsSuccess.Should().BeTrue(TestCatalogs.Describe(human.Diagnostics));
        human.Catalog!.Provenance!.Kind.Should().Be(TranslationProvenanceKind.Human);
        human.Catalog.SourceHash.Should().Be(human.Catalog.ContentHash);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{},"provenance":{"kind":"machine-provisional","provider":"p","model":"m"}}""")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidProvenance);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{},"provenance":{"kind":"human","provider":""}}""")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidProvenance);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{},"provenance":{"kind":"human","sourceHash":"sha256:xyz"}}""")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidSourceHash);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{},"provenance":{"kind":"robot"}}""")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidProvenance);

        LocalizationCatalogJson.Parse(
                """{"format":1,"messages":{},"provenance":{"kind":"human","provider":5}}""")
            .Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidProvenance);
    }

    [Fact]
    public void SourceCatalogRejectsStaleOwnSourceHash()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var matchingJson =
            $$$"""{"format":1,"messages":{"a":"Alpha"},"provenance":{"kind":"human","sourceHash":"{{{source.ContentHash}}}"}}""";
        var matching = LocalizationCatalogJson.Parse(matchingJson);
        matching.IsSuccess.Should().BeTrue(TestCatalogs.Describe(matching.Diagnostics));
        matching.Catalog!.SourceHash.Should().Be(source.ContentHash);

        var staleJson =
            """{"format":1,"messages":{"a":"Alpha"},"provenance":{"kind":"human","sourceHash":"sha256:0000000000000000000000000000000000000000000000000000000000000000"}}""";
        var stale = LocalizationCatalogJson.Parse(staleJson);
        stale.IsSuccess.Should().BeFalse();
        stale.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.SourceHashMismatch);
    }

    [Fact]
    public void SourceCatalogCreateRejectsStaleOwnSourceHash()
    {
        var source = TestCatalogs.Create("en", "en", ("a", "Alpha"));
        var matching = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash));
        matching.IsSuccess.Should().BeTrue(TestCatalogs.Describe(matching.Diagnostics));
        matching.Catalog!.SourceHash.Should().Be(source.ContentHash);

        var stale = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(("a", "Alpha changed")),
            "en",
            TestCatalogs.HumanProvenance(source.ContentHash));
        stale.IsSuccess.Should().BeFalse();
        stale.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.SourceHashMismatch
            && diagnostic.Locale == "en");
    }

    [Fact]
    public void RejectsMalformedUtf8AndByteOrderMarksWithoutThrowing()
    {
        var malformed = new byte[]
        {
            (byte)'{', (byte)'"', (byte)'a', (byte)'"', (byte)':', (byte)'"', 0xC3, 0x28, (byte)'"', (byte)'}',
        };
        var malformedResult = LocalizationCatalogJson.ParseUtf8(malformed);
        malformedResult.IsSuccess.Should().BeFalse();
        malformedResult.Catalog.Should().BeNull();
        malformedResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidJson);

        var invalidByte = new byte[] { (byte)'{', 0xFF, (byte)'}' };
        var invalidByteResult = LocalizationCatalogJson.ParseUtf8(invalidByte);
        invalidByteResult.IsSuccess.Should().BeFalse();
        invalidByteResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidJson);

        var payload = Encoding.UTF8.GetBytes("""{"format":1,"messages":{}}""");
        var bomBytes = new byte[3 + payload.Length];
        bomBytes[0] = 0xEF;
        bomBytes[1] = 0xBB;
        bomBytes[2] = 0xBF;
        payload.CopyTo(bomBytes, 3);
        var bomResult = LocalizationCatalogJson.ParseUtf8(bomBytes);
        bomResult.IsSuccess.Should().BeFalse();
        bomResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidJson);

        var bomString = "\uFEFF" + """{"format":1,"messages":{}}""";
        var bomStringResult = LocalizationCatalogJson.Parse(bomString);
        bomStringResult.IsSuccess.Should().BeFalse();
        bomStringResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidJson);
    }

    [Fact]
    public void MapsRawAndEscapedUnpairedSurrogatesToInvalidJson()
    {
        var raw = "{\"format\":1,\"messages\":{\"a\":\"bad\uD800\"}}";
        var rawResult = LocalizationCatalogJson.Parse(raw);
        rawResult.IsSuccess.Should().BeFalse();
        rawResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidJson);

        var rawLow = "{\"format\":1,\"messages\":{\"a\":\"bad\uDC00\"}}";
        var rawLowResult = LocalizationCatalogJson.Parse(rawLow);
        rawLowResult.IsSuccess.Should().BeFalse();
        rawLowResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidJson);

        var escaped = new[]
        {
            """{"format":1,"messages":{"a":"bad\uD800"}}""",
            """{"format":1,"messages":{"a":"bad\uDC00"}}""",
            """{"format":1,"messages":{"bad\uD800":"x"}}""",
        };
        foreach (var json in escaped)
        {
            var result = LocalizationCatalogJson.Parse(json);
            result.IsSuccess.Should().BeFalse();
            result.Catalog.Should().BeNull();
            result.Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidJson);
        }
    }

    [Fact]
    public void RejectsUnpairedSurrogatesInInMemoryMessagesAndMetadata()
    {
        var invalidMessages = new[]
        {
            "bad\uD800text",
            "bad\uDC00text",
            "\uD83D",
            "\uDE00",
        };
        foreach (var message in invalidMessages)
        {
            var result = LocalizationCatalog.Create("en", TestCatalogs.ToDictionary(("a", message)));
            result.IsSuccess.Should().BeFalse();
            result.Catalog.Should().BeNull();
            result.Diagnostics.Should().ContainSingle(diagnostic =>
                diagnostic.Code == LocalizationDiagnosticCode.InvalidMessage
                && diagnostic.Key == "a");
        }

        var invalidMetadata = new TranslationProvenance(
            TranslationProvenanceKind.Human,
            "provider\uD800");
        var metadataResult = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en",
            invalidMetadata);
        metadataResult.IsSuccess.Should().BeFalse();
        metadataResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidProvenance);

        var invalidMachineMetadata = new TranslationProvenance(
            TranslationProvenanceKind.MachineReviewed,
            "provider",
            "model\uDC00",
            "1.0.0",
            "sha256:0000000000000000000000000000000000000000000000000000000000000000");
        var machineResult = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(("a", "Alpha")),
            "en",
            invalidMachineMetadata);
        machineResult.IsSuccess.Should().BeFalse();
        machineResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.InvalidProvenance);
    }

    [Fact]
    public void AcceptsValidSurrogatePairsAndRoundTripsContentHash()
    {
        var created = LocalizationCatalog.Create(
            "en",
            TestCatalogs.ToDictionary(("greeting", "Hi \uD83D\uDE00")),
            "en");
        created.IsSuccess.Should().BeTrue(TestCatalogs.Describe(created.Diagnostics));
        var createdCatalog = created.Catalog!;

        var serialized = LocalizationCatalogJson.Serialize(createdCatalog);
        var reparsed = LocalizationCatalogJson.Parse(serialized);
        reparsed.IsSuccess.Should().BeTrue(TestCatalogs.Describe(reparsed.Diagnostics));
        reparsed.Catalog!.Messages.Should().Equal(createdCatalog.Messages);
        reparsed.Catalog.ContentHash.Should().Be(createdCatalog.ContentHash);

        var reparsedUtf8 = LocalizationCatalogJson.ParseUtf8(
            LocalizationCatalogJson.SerializeUtf8(createdCatalog));
        reparsedUtf8.IsSuccess.Should().BeTrue(TestCatalogs.Describe(reparsedUtf8.Diagnostics));
        reparsedUtf8.Catalog!.ContentHash.Should().Be(createdCatalog.ContentHash);
    }

    [Fact]
    public void BoundsDuplicateMessageDiagnosticsAndCountsThemAgainstMaxMessages()
    {
        var builder = new StringBuilder();
        builder.Append("""{"format":1,"messages":{""");
        for (var index = 0; index < 200; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append("\"a\":\"A\"");
        }

        builder.Append("}}");

        var result = LocalizationCatalogJson.Parse(
            builder.ToString(),
            new LocalizationLimits { MaxMessages = 10 });

        result.IsSuccess.Should().BeFalse();
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.DuplicateJsonKey);
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.TooManyMessages);
        result.Diagnostics.Count.Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public void BoundsUnknownRootAndProvenanceDiagnostics()
    {
        var rootBuilder = new StringBuilder();
        rootBuilder.Append('{');
        for (var index = 0; index < 500; index++)
        {
            if (index > 0)
            {
                rootBuilder.Append(',');
            }

            rootBuilder.Append("\"unknown").Append(index).Append("\":1");
        }

        rootBuilder.Append('}');

        var rootResult = LocalizationCatalogJson.Parse(rootBuilder.ToString());
        rootResult.IsSuccess.Should().BeFalse();
        rootResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.UnknownField);

        var provenanceBuilder = new StringBuilder();
        provenanceBuilder.Append("{\"format\":1,\"messages\":{},\"provenance\":{\"kind\":\"human\"");
        for (var index = 0; index < 500; index++)
        {
            provenanceBuilder.Append(",\"unknown").Append(index).Append("\":\"value\"");
        }

        provenanceBuilder.Append("}}");

        var provenanceResult = LocalizationCatalogJson.Parse(provenanceBuilder.ToString());
        provenanceResult.IsSuccess.Should().BeFalse();
        provenanceResult.Diagnostics.Should().ContainSingle(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.UnknownField
            && diagnostic.Locale == "en");
    }

    [Fact]
    public void BoundsMalformedMessageDiagnosticsByMaxMessages()
    {
        var builder = new StringBuilder();
        builder.Append("""{"format":1,"messages":{""");
        for (var index = 0; index < 200; index++)
        {
            if (index > 0)
            {
                builder.Append(',');
            }

            builder.Append("\"k").Append(index).Append("\":1");
        }

        builder.Append("}}");

        var result = LocalizationCatalogJson.Parse(
            builder.ToString(),
            new LocalizationLimits { MaxMessages = 10 });

        result.IsSuccess.Should().BeFalse();
        result.Diagnostics.Should().Contain(diagnostic =>
            diagnostic.Code == LocalizationDiagnosticCode.TooManyMessages);
        result.Diagnostics.Count.Should().BeLessThanOrEqualTo(11);
    }
}
