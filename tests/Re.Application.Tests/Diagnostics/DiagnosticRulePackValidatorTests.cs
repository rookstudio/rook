using FluentAssertions;
using Re.Application.Diagnostics;

namespace Re.Application.Tests.Diagnostics;

public sealed class DiagnosticRulePackValidatorTests
{
    private const string ValidPack = """
        {
          "schemaVersion": 1,
          "kind": "diagnostics-rule-pack",
          "id": "library.diagnostics",
          "version": "1.0.0",
          "displayName": "Library log rules",
          "namespace": "library",
          "gameIds": ["eco:example"],
          "redact": ["secret-token"],
          "rules": [
            {
              "id": "java.incompatible",
              "severity": "error",
              "title": "Java version does not match",
              "detail": "The game or a mod was compiled for a different Java runtime.",
              "confidence": 0.95,
              "filters": {
                "loaders": ["fabric", "forge"],
                "sides": ["client"],
                "os": ["linux", "windows", "macos"],
                "arch": ["x64", "arm64"],
                "gameVersions": ["1.20.*", "1.21"],
                "sourceKinds": ["session-log", "crash-report"],
                "levels": ["error", "fatal"]
              },
              "match": [
                { "all": [
                    { "literal": "UnsupportedClassVersionError", "ignoreCase": true },
                    { "literal": "compiled by a more recent version", "ignoreCase": true }
                ] }
              ],
              "next": { "kind": "view-source", "sourceKind": "session-log" }
            }
          ]
        }
        """;

    [Fact]
    public void ValidPackParsesAllClosedFields()
    {
        var ok = DiagnosticRulePackValidator.TryValidate(ValidPack, out var pack, out var error);

        ok.Should().BeTrue(error);
        pack!.Id.Should().Be("library.diagnostics");
        pack.Version.Should().Be("1.0.0");
        pack.Namespace.Should().Be("library");
        pack.GameIds.Should().Equal("eco:example");
        pack.Redact.Should().Equal("secret-token");
        var rule = pack.Rules.Should().ContainSingle().Subject;
        rule.Code.Should().Be("library.java.incompatible");
        rule.TitleKey.Should().Be("diagnostics.library.java.incompatible.title");
        rule.DetailKey.Should().Be("diagnostics.library.java.incompatible.detail");
        rule.Confidence.Should().Be(0.95);
        rule.Filters!.GameVersions.Should().Equal("1.20.*", "1.21");
        rule.Match.Should().ContainSingle();
        rule.Match[0].All.Should().HaveCount(2);
        rule.Match[0].All[0].IgnoreCase.Should().BeTrue();
        rule.Next.Should().Be(new DiagnosticRuleNext("view-source", "session-log"));
    }

    [Fact]
    public void OptionalFieldsUseClosedDefaults()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "kind": "diagnostics-rule-pack",
              "id": "library.minimal",
              "version": "1.0.0",
              "displayName": "Minimal",
              "namespace": "library",
              "gameIds": ["eco:example"],
              "rules": [
                {
                  "id": "one",
                  "severity": "warning",
                  "title": "One",
                  "detail": "One detail",
                  "match": [{ "all": [{ "literal": "boom" }] }]
                }
              ]
            }
            """;

        var ok = DiagnosticRulePackValidator.TryValidate(json, out var pack, out var error);

        ok.Should().BeTrue(error);
        var rule = pack!.Rules.Single();
        rule.Confidence.Should().Be(1);
        rule.Filters.Should().BeNull();
        rule.Next.Should().BeNull();
        rule.Match[0].All[0].IgnoreCase.Should().BeFalse();
        pack.Redact.Should().BeEmpty();
    }

    public static TheoryData<string, string> RejectedDocuments => new()
    {
        { "unknown top field", ValidPack.Replace("\"id\": \"library.diagnostics\",", "\"id\": \"library.diagnostics\", \"extra\": 1,") },
        { "unknown rule field", ValidPack.Replace("\"severity\": \"error\",", "\"severity\": \"error\", \"shell\": \"rm\",") },
        { "unknown filters key", ValidPack.Replace("\"levels\": [\"error\", \"fatal\"]", "\"levels\": [\"error\", \"fatal\"], \"paths\": [\"logs\"]") },
        { "unknown match key", ValidPack.Replace("{ \"all\": [", "{ \"any\": [") },
        { "unknown atom key", ValidPack.Replace("\"literal\": \"UnsupportedClassVersionError\",", "\"literal\": \"UnsupportedClassVersionError\", \"regex\": true,") },
        { "next carries command", ValidPack.Replace("\"next\": { \"kind\": \"view-source\", \"sourceKind\": \"session-log\" }", "\"next\": { \"kind\": \"view-source\", \"sourceKind\": \"session-log\", \"command\": \"rm -rf\" }") },
        { "duplicate top key", ValidPack.Replace("\"id\": \"library.diagnostics\",", "\"id\": \"library.diagnostics\", \"id\": \"library.other\",") },
        { "comment", "// comment\n" + ValidPack },
        { "trailing comma", """{"schemaVersion":1,"kind":"diagnostics-rule-pack","id":"library.trailing","version":"1.0.0","displayName":"Trailing","namespace":"library","gameIds":["eco:example"],"rules":[{"id":"x","severity":"info","title":"X","detail":"X detail","match":[{"all":[{"literal":"x"}]}]},]}""" },
        { "wrong schemaVersion", ValidPack.Replace("\"schemaVersion\": 1", "\"schemaVersion\": 2") },
        { "wrong kind", ValidPack.Replace("\"kind\": \"diagnostics-rule-pack\"", "\"kind\": \"other\"") },
        { "namespace not enrolled", ValidPack.Replace("\"id\": \"library.diagnostics\"", "\"id\": \"diagnostics.library\"").Replace("\"namespace\": \"library\"", "\"namespace\": \"diagnostics\"") },
        { "namespace does not match id", ValidPack.Replace("\"namespace\": \"library\"", "\"namespace\": \"recipes\"") },
        { "invalid namespace slug", ValidPack.Replace("\"namespace\": \"library\"", "\"namespace\": \"Library\"") },
        { "id missing namespace prefix", ValidPack.Replace("\"id\": \"library.diagnostics\"", "\"id\": \"diagnostics\"") },
        { "bad semver", ValidPack.Replace("\"version\": \"1.0.0\"", "\"version\": \"1.2\"") },
        { "empty gameIds", ValidPack.Replace("\"gameIds\": [\"eco:example\"]", "\"gameIds\": []") },
        { "wildcard gameId", ValidPack.Replace("\"gameIds\": [\"eco:example\"]", "\"gameIds\": [\"eco:*\"]") },
        { "gameId without prefix", ValidPack.Replace("\"gameIds\": [\"eco:example\"]", "\"gameIds\": [\"example\"]") },
        { "displayName control", ValidPack.Replace("\"displayName\": \"Library log rules\"", "\"displayName\": \"Bad\\u0001Name\"") },
        { "redact too short", ValidPack.Replace("\"secret-token\"", "\"abc\"") },
        { "empty rules", """{"schemaVersion":1,"kind":"diagnostics-rule-pack","id":"library.empty","version":"1.0.0","displayName":"Empty","namespace":"library","gameIds":["eco:example"],"rules":[]}""" },
        { "rule id uppercase", ValidPack.Replace("\"id\": \"java.incompatible\"", "\"id\": \"Java.incompatible\"") },
        { "rule severity unknown", ValidPack.Replace("\"severity\": \"error\"", "\"severity\": \"critical\"") },
        { "confidence above one", ValidPack.Replace("\"confidence\": 0.95", "\"confidence\": 1.5") },
        { "confidence negative", ValidPack.Replace("\"confidence\": 0.95", "\"confidence\": -0.1") },
        { "confidence non-finite", ValidPack.Replace("\"confidence\": 0.95", "\"confidence\": 1e400") },
        { "empty filters array", ValidPack.Replace("\"loaders\": [\"fabric\", \"forge\"]", "\"loaders\": []") },
        { "invalid side", ValidPack.Replace("\"sides\": [\"client\"]", "\"sides\": [\"both\"]") },
        { "invalid os", ValidPack.Replace("\"os\": [\"linux\", \"windows\", \"macos\"]", "\"os\": [\"plan9\"]") },
        { "invalid arch", ValidPack.Replace("\"arch\": [\"x64\", \"arm64\"]", "\"arch\": [\"mips\"]") },
        { "general glob game version", ValidPack.Replace("\"gameVersions\": [\"1.20.*\", \"1.21\"]", "\"gameVersions\": [\"1.20.*.1\"]") },
        { "config source kind filter", ValidPack.Replace("\"sourceKinds\": [\"session-log\", \"crash-report\"]", "\"sourceKinds\": [\"config\"]") },
        { "invalid level", ValidPack.Replace("\"levels\": [\"error\", \"fatal\"]", "\"levels\": [\"severe\"]") },
        { "empty match", """{"schemaVersion":1,"kind":"diagnostics-rule-pack","id":"library.nomatch","version":"1.0.0","displayName":"No match","namespace":"library","gameIds":["eco:example"],"rules":[{"id":"x","severity":"info","title":"X","detail":"X detail","match":[{"all":[]}]}]}""" },
        { "empty literal", ValidPack.Replace("\"literal\": \"UnsupportedClassVersionError\"", "\"literal\": \"   \"") },
        { "literal too long", ValidPack.Replace("\"literal\": \"UnsupportedClassVersionError\"", "\"literal\": \"" + new string('a', 65) + "\"") },
        { "literal control", ValidPack.Replace("\"literal\": \"UnsupportedClassVersionError\"", "\"literal\": \"a\\u0000b\"") },
        { "literal non-string", ValidPack.Replace("\"literal\": \"UnsupportedClassVersionError\"", "\"literal\": 1") },
        { "ignoreCase non-boolean", ValidPack.Replace("\"ignoreCase\": true", "\"ignoreCase\": \"yes\"") },
        { "unknown next kind", ValidPack.Replace("\"kind\": \"view-source\"", "\"kind\": \"run-command\"") },
        { "view-source requires source kind", ValidPack.Replace(", \"sourceKind\": \"session-log\"", string.Empty) },
        { "view-source rejects config kind", ValidPack.Replace("\"sourceKind\": \"session-log\"", "\"sourceKind\": \"config\"") },
        { "sourceKind on rerun", ValidPack.Replace("\"kind\": \"view-source\", \"sourceKind\": \"session-log\"", "\"kind\": \"rerun-diagnostics\", \"sourceKind\": \"session-log\"") },
        { "title too long", ValidPack.Replace("\"title\": \"Java version does not match\"", "\"title\": \"" + new string('t', 161) + "\"") },
        { "detail too long", ValidPack.Replace("\"detail\": \"The game or a mod was compiled for a different Java runtime.\"", "\"detail\": \"" + new string('d', 601) + "\"") },
    };

    [Theory]
    [MemberData(nameof(RejectedDocuments))]
    public void InvalidPackIsRejected(string label, string json)
    {
        var ok = DiagnosticRulePackValidator.TryValidate(json, out var pack, out var error);

        ok.Should().BeFalse(label);
        pack.Should().BeNull();
        error.Should().NotBeNullOrWhiteSpace(label);
    }

    [Fact]
    public void MutatedDocumentsNeverThrowAndKeepResultConsistent()
    {
        var random = new Random(20261219);
        for (var index = 0; index < 300; index++)
        {
            string candidate;
            switch (index % 5)
            {
                case 0:
                    candidate = ValidPack[..random.Next(0, ValidPack.Length)];
                    break;
                case 1:
                    candidate = ValidPack.Remove(random.Next(ValidPack.Length), 1);
                    break;
                case 2:
                    candidate = ValidPack.Insert(random.Next(ValidPack.Length), index % 2 == 0 ? "\"" : "\u0001");
                    break;
                case 3:
                    candidate = ValidPack.Replace("\"literal\":", "\"literal\":\"");
                    break;
                default:
                    candidate = ValidPack.Replace("\"all\":", "\"any\":");
                    break;
            }

            var ok = false;
            DiagnosticRulePack? pack = null;
            string? error = null;
            Action act = () => ok = DiagnosticRulePackValidator.TryValidate(candidate, out pack, out error);

            act.Should().NotThrow($"mutation {index} must be refused or accepted, never crash");
            if (ok)
            {
                pack.Should().NotBeNull();
                error.Should().BeNull();
            }
            else
            {
                pack.Should().BeNull();
                error.Should().NotBeNullOrWhiteSpace();
            }
        }
    }

    [Fact]
    public void DuplicateEmittedRuleCodesAreRejected()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "kind": "diagnostics-rule-pack",
              "id": "library.dupes",
              "version": "1.0.0",
              "displayName": "Dupes",
              "namespace": "library",
              "gameIds": ["eco:example"],
              "rules": [
                {
                  "id": "same",
                  "severity": "error",
                  "title": "One",
                  "detail": "One detail",
                  "match": [{ "all": [{ "literal": "boom" }] }]
                },
                {
                  "id": "same",
                  "severity": "warning",
                  "title": "Two",
                  "detail": "Two detail",
                  "match": [{ "all": [{ "literal": "boom" }] }]
                }
              ]
            }
            """;

        var ok = DiagnosticRulePackValidator.TryValidate(json, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("duplicate");
    }

    [Fact]
    public void OversizedDocumentIsRejectedBeforeParsing()
    {
        var json = ValidPack + new string(' ', DiagnosticRulePackConstants.MaxDocumentBytes);

        var ok = DiagnosticRulePackValidator.TryValidate(json, out _, out var error);

        ok.Should().BeFalse();
        error.Should().Contain("byte limit");
    }

    [Fact]
    public void NullAndMalformedJsonAreRejected()
    {
        DiagnosticRulePackValidator.TryValidate(null!, out _, out var nullError).Should().BeFalse();
        nullError.Should().NotBeNullOrWhiteSpace();
        DiagnosticRulePackValidator.TryValidate("{", out _, out var parseError).Should().BeFalse();
        parseError.Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public void ValidMultipleRulesAndNextKindsParse()
    {
        const string json = """
            {
              "schemaVersion": 1,
              "kind": "diagnostics-rule-pack",
              "id": "library.multi",
              "version": "2.1.0-beta.1",
              "displayName": "Multi",
              "namespace": "library",
              "gameIds": ["eco:example", "eco:other"],
              "rules": [
                { "id": "a", "severity": "info", "title": "A", "detail": "A detail", "match": [{ "all": [{ "literal": "a" }] }], "next": { "kind": "rerun-diagnostics" } },
                { "id": "b", "severity": "warning", "title": "B", "detail": "B detail", "match": [{ "all": [{ "literal": "b" }] }], "next": { "kind": "open-instance" } },
                { "id": "c", "severity": "error", "title": "C", "detail": "C detail", "match": [{ "all": [{ "literal": "c" }, { "literal": "d" }] }, { "all": [{ "literal": "e" }] }], "next": { "kind": "inspect-verify" } }
              ]
            }
            """;

        var ok = DiagnosticRulePackValidator.TryValidate(json, out var pack, out var error);

        ok.Should().BeTrue(error);
        pack!.Rules.Select(rule => rule.Code).Should().Equal("library.a", "library.b", "library.c");
        pack.Rules[2].Match.Should().HaveCount(2);
        pack.Version.Should().Be("2.1.0-beta.1");
    }
}
