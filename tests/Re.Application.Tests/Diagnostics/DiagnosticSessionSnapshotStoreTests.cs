using System.Text.Json.Nodes;
using FluentAssertions;
using Re.Application.Diagnostics;
using Re.Product.Api;

namespace Re.Application.Tests.Diagnostics;

public sealed class DiagnosticSessionSnapshotStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(), "diag-snap-" + Guid.NewGuid().ToString("n"));

    public DiagnosticSessionSnapshotStoreTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void Write_and_read_roundtrip_is_hashed_user_only_and_pathless()
    {
        var directory = Path.Combine(_root, "data", "diagnostics", "last");
        var store = new DiagnosticSessionSnapshotStore(directory);
        store.Read("eco:example", "main").Should().BeNull();
        Directory.Exists(directory).Should().BeFalse("reading never creates a directory");

        var snapshot = Snapshot(
            "eco:example",
            "main",
            findings:
            [
                Finding(
                    "library.log.boom",
                    "Boom title",
                    "Boom detail",
                    "log",
                    12,
                    "boom excerpt"),
            ],
            warnings: ["Source 'log' was truncated."],
            exitCode: 7);
        store.Write(snapshot);

        var path = store.PathFor("eco:example", "main");
        Path.GetFileName(path).Should().MatchRegex("^[0-9a-f]{32}\\.json$");
        path.Should().NotContain("eco:example").And.NotContain("main");
        File.Exists(path).Should().BeTrue();
        new FileInfo(path).Length.Should().BeLessThanOrEqualTo(
            DiagnosticSessionSnapshotStore.MaximumSnapshotBytes);
        var text = File.ReadAllText(path);
        text.Should().NotContain(_root)
            .And.NotContain("\"path\"");

        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            var mode = File.GetUnixFileMode(path);
            (mode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite | UnixFileMode.GroupExecute
                | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute))
                .Should().Be(0);
            var directoryMode = File.GetUnixFileMode(directory);
            (directoryMode & (UnixFileMode.GroupRead | UnixFileMode.GroupWrite
                | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherWrite
                | UnixFileMode.OtherExecute))
                .Should().Be(0);
        }

        var read = store.Read("eco:example", "main");
        read.Should().NotBeNull();
        read!.SchemaVersion.Should().Be(DiagnosticSessionSnapshotStore.CurrentSchemaVersion);
        read.GameId.Should().Be("eco:example");
        read.InstanceId.Should().Be("main");
        read.SessionId.Should().Be("session-1");
        read.ExitCode.Should().Be(7);
        read.GeneratedAt.Should().Be(snapshot.GeneratedAt);
        read.RuleCatalogDigest.Should().Be(snapshot.RuleCatalogDigest);
        read.Sources.Should().Equal(snapshot.Sources);
        read.Warnings.Should().Equal(snapshot.Warnings);
        read.Truncated.Should().BeFalse();
        read.RulesEvaluated.Should().Be(3);
        read.PacksEvaluated.Should().Be(1);
        read.SourcesRead.Should().Be(1);
        read.Findings.Should().ContainSingle();
        var finding = read.Findings[0];
        finding.Code.Should().Be("library.log.boom");
        finding.TitleKey.Should().Be("diagnostics.library.log.boom.title");
        finding.DetailKey.Should().Be("diagnostics.library.log.boom.detail");
        finding.PackId.Should().Be("library.diagnostics");
        finding.Actions.Should().ContainSingle()
            .Which.Should().Be(new NextAction("view-source", "session-log"));
        finding.Evidence.Should().ContainSingle();
        finding.Evidence[0].Line.Should().Be(12);
        finding.Evidence[0].Excerpt.Should().Be("boom excerpt");

        store.Read("eco:example", "other").Should().BeNull();
        store.Read("", "main").Should().BeNull();
    }

    [Fact]
    public void Write_redacts_secret_shaped_values_before_persisting()
    {
        var store = new DiagnosticSessionSnapshotStore(Path.Combine(_root, "redact"));
        var snapshot = Snapshot(
            "eco:example",
            "main",
            findings:
            [
                Finding(
                    "library.log.boom",
                    "token: supersecretvalue",
                    "password=hunter2",
                    "log",
                    1,
                    "Authorization: Bearer abcdefghijklmnop"),
            ],
            warnings: ["apiKey=leakedvalue"]);

        store.Write(snapshot);

        var text = File.ReadAllText(store.PathFor("eco:example", "main"));
        text.Should().NotContain("supersecretvalue")
            .And.NotContain("hunter2")
            .And.NotContain("abcdefghijklmnop")
            .And.NotContain("leakedvalue");
        var read = store.Read("eco:example", "main");
        read.Should().NotBeNull();
        read!.Findings[0].Title.Should().Contain("***");
        read.Findings[0].Detail.Should().Contain("***");
        read.Findings[0].Evidence[0].Excerpt.Should().Contain("***");
        read.Warnings[0].Should().Contain("***");
    }

    [Fact]
    public void Write_bounds_snapshot_to_64k_and_marks_truncated()
    {
        var store = new DiagnosticSessionSnapshotStore(Path.Combine(_root, "bounded"));
        var findings = new List<InstanceDiagnosticFinding>();
        for (var index = 0; index < 100; index++)
        {
            var evidence = Enumerable.Range(0, 5)
                .Select(line => new InstanceDiagnosticEvidence(
                    $"source-{index % 8}",
                    line + 1,
                    new string('e', 500)))
                .ToArray();
            findings.Add(new InstanceDiagnosticFinding(
                $"library.rule{index:000}",
                ApiSeverity.Warning,
                new string('t', 300),
                $"diagnostics.library.rule{index:000}.title",
                new string('d', 1200),
                $"diagnostics.library.rule{index:000}.detail",
                0.5,
                evidence,
                [new NextAction("rerun-diagnostics")],
                "library.diagnostics"));
        }
        var snapshot = Snapshot("eco:example", "main", findings: findings) with
        {
            Warnings = Enumerable.Range(0, 64).Select(index => $"warning {index}").ToArray(),
        };

        store.Write(snapshot);

        var path = store.PathFor("eco:example", "main");
        new FileInfo(path).Length.Should().BeLessThanOrEqualTo(
            DiagnosticSessionSnapshotStore.MaximumSnapshotBytes);
        var read = store.Read("eco:example", "main");
        read.Should().NotBeNull();
        read!.Truncated.Should().BeTrue();
        read.Findings.Should().NotBeEmpty();
        read.Findings.Count.Should().BeLessThanOrEqualTo(100);
        read.Findings.Should().OnlyContain(finding =>
            finding.Title.Length <= DiagnosticSessionSnapshotStore.MaximumTitleCharacters
            && finding.Detail.Length <= DiagnosticSessionSnapshotStore.MaximumDetailCharacters
            && finding.Evidence.Count <= DiagnosticSessionSnapshotStore.MaximumEvidencePerFinding);
    }

    [Fact]
    public void Write_overwrites_same_identity_and_prunes_above_256_files()
    {
        var store = new DiagnosticSessionSnapshotStore(Path.Combine(_root, "prune"));
        for (var index = 0; index < 258; index++)
        {
            store.Write(Snapshot("eco:example", $"instance-{index:000}"));
        }

        Directory.GetFiles(store.Root, "*.json").Length
            .Should().BeLessThanOrEqualTo(DiagnosticSessionSnapshotStore.MaximumSnapshots);
        store.Read("eco:example", "instance-257").Should().NotBeNull();
        store.Read("eco:example", "instance-000").Should().BeNull();

        store.Write(Snapshot("eco:existing", "main", exitCode: 2));
        store.Write(Snapshot("eco:existing", "main", exitCode: 3));
        var overwritten = store.Read("eco:existing", "main");
        overwritten.Should().NotBeNull();
        overwritten!.ExitCode.Should().Be(3);
        Directory.GetFiles(store.Root, "*.json").Length
            .Should().BeLessThanOrEqualTo(DiagnosticSessionSnapshotStore.MaximumSnapshots);
    }

    [Fact]
    public void Write_releases_per_destination_lock_entries_after_completion()
    {
        var store = new DiagnosticSessionSnapshotStore(Path.Combine(_root, "lock-cleanup"));
        store.Write(Snapshot("eco:example", "main"));
        store.Write(Snapshot("eco:example", "main", exitCode: 2));
        store.Write(Snapshot("eco:example", "other"));

        var locks = (System.Collections.IDictionary)typeof(DiagnosticSessionSnapshotStore)
            .GetField(
                "InstanceWriteLocks",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
            .GetValue(null)!;
        locks.Keys.Cast<string>().Should().NotContain(
            key => key.StartsWith(store.Root, StringComparison.Ordinal));
    }

    [Fact]
    public void Corrupt_oversized_or_mismatched_snapshots_read_as_null()
    {
        var store = new DiagnosticSessionSnapshotStore(Path.Combine(_root, "invalid"));
        Directory.CreateDirectory(store.Root);
        var path = store.PathFor("eco:example", "main");

        File.WriteAllText(path, "{not-json");
        store.Read("eco:example", "main").Should().BeNull();

        File.WriteAllText(path, new string('x', DiagnosticSessionSnapshotStore.MaximumSnapshotBytes + 1));
        store.Read("eco:example", "main").Should().BeNull();

        store.Write(Snapshot("eco:other", "main"));
        File.Copy(store.PathFor("eco:other", "main"), path, overwrite: true);
        store.Read("eco:example", "main").Should().BeNull("the stored identity must match the key");

        store.Write(Snapshot("eco:example", "main"));
        var valid = File.ReadAllText(path);
        File.WriteAllText(
            path,
            valid.Replace("\"schemaVersion\":1", "\"schemaVersion\":99", StringComparison.Ordinal));
        store.Read("eco:example", "main").Should().BeNull("only schema 1 is accepted");
    }

    [Fact]
    public void Malformed_actions_are_rejected_instead_of_throwing_during_projection()
    {
        var store = new DiagnosticSessionSnapshotStore(Path.Combine(_root, "actions"));
        store.Write(Snapshot(
            "eco:example",
            "main",
            findings:
            [
                Finding(
                    "library.log.boom",
                    "Boom title",
                    "Boom detail",
                    "log",
                    1,
                    "excerpt"),
            ]));
        var path = store.PathFor("eco:example", "main");
        store.Read("eco:example", "main").Should().NotBeNull();
        var valid = File.ReadAllText(path);
        var malformedActions = new[]
        {
            "[null]",
            """[{"kind":"bogus","subject":null}]""",
            """[{"kind":"view-source","subject":"not-a-source-kind"}]""",
            """[{"kind":"rerun-diagnostics","subject":"session-log"}]""",
            """[{"kind":"rerun-diagnostics","operationId":"ok","parameters":{"key":null}}]""",
            "[{\"kind\":\"rerun-diagnostics\",\"parameters\":{\"key\":\""
                + new string('v', 129) + "\"}}]",
            "[{\"kind\":\"rerun-diagnostics\",\"parameters\":{"
                + string.Join(
                    ",",
                    Enumerable.Range(0, 9).Select(index => $"\"k{index}\":\"v\""))
                + "}}]",
        };
        foreach (var malformed in malformedActions)
        {
            var root = JsonNode.Parse(valid)!.AsObject();
            var finding = root["findings"]!.AsArray()[0]!.AsObject();
            finding["actions"] = JsonNode.Parse(malformed);
            File.WriteAllText(path, root.ToJsonString());

            store.Read("eco:example", "main").Should().BeNull(
                "malformed action payload '{0}' must be refused", malformed);
        }
    }

    [Fact]
    public void Reserved_ordinal_beats_zero_and_session_id_breaks_equal_ordinal_ties()
    {
        var directory = Path.Combine(_root, "ordinal-tiebreak");
        var store = new DiagnosticSessionSnapshotStore(directory);
        var timestamp = new DateTimeOffset(2026, 12, 19, 16, 0, 0, TimeSpan.Zero);
        store.Write(new InstanceDiagnosticsSnapshot(
            DiagnosticSessionSnapshotStore.CurrentSchemaVersion,
            "eco:example",
            "main",
            "b-session",
            2,
            timestamp,
            new string('a', 64),
            [],
            [],
            [],
            Truncated: false,
            RulesEvaluated: 0,
            PacksEvaluated: 0,
            SourcesRead: 0)
        {
            CapturedAt = timestamp,
            CaptureOrdinal = 5,
        });

        store.Write(new InstanceDiagnosticsSnapshot(
            DiagnosticSessionSnapshotStore.CurrentSchemaVersion,
            "eco:example",
            "main",
            "z-session",
            9,
            timestamp,
            new string('a', 64),
            [],
            [],
            [],
            Truncated: false,
            RulesEvaluated: 0,
            PacksEvaluated: 0,
            SourcesRead: 0)
        {
            CapturedAt = timestamp,
            CaptureOrdinal = 0,
        });
        store.Read("eco:example", "main")!.ExitCode.Should().Be(2,
            "a reserved ordinal beats zero at equal stop time");

        store.Write(new InstanceDiagnosticsSnapshot(
            DiagnosticSessionSnapshotStore.CurrentSchemaVersion,
            "eco:example",
            "main",
            "a-session",
            8,
            timestamp,
            new string('a', 64),
            [],
            [],
            [],
            Truncated: false,
            RulesEvaluated: 0,
            PacksEvaluated: 0,
            SourcesRead: 0)
        {
            CapturedAt = timestamp,
            CaptureOrdinal = 5,
        });
        store.Read("eco:example", "main")!.ExitCode.Should().Be(2,
            "a lower session id loses the deterministic equal-ordinal tie-break");

        store.Write(new InstanceDiagnosticsSnapshot(
            DiagnosticSessionSnapshotStore.CurrentSchemaVersion,
            "eco:example",
            "main",
            "c-session",
            3,
            timestamp,
            new string('a', 64),
            [],
            [],
            [],
            Truncated: false,
            RulesEvaluated: 0,
            PacksEvaluated: 0,
            SourcesRead: 0)
        {
            CapturedAt = timestamp,
            CaptureOrdinal = 5,
        });
        store.Read("eco:example", "main")!.ExitCode.Should().Be(3);
    }

    [Fact]
    public void Older_capture_cannot_overwrite_newer_snapshot_across_store_instances()
    {
        var directory = Path.Combine(_root, "ordering");
        var retiredGenerationStore = new DiagnosticSessionSnapshotStore(directory);
        var activeGenerationStore = new DiagnosticSessionSnapshotStore(directory);
        var earlier = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var later = earlier.AddSeconds(1);

        activeGenerationStore.Write(Snapshot("eco:example", "main", exitCode: 2) with
        {
            CapturedAt = later,
            CaptureOrdinal = 20,
        });
        retiredGenerationStore.Write(Snapshot("eco:example", "main", exitCode: 7) with
        {
            CapturedAt = earlier,
            CaptureOrdinal = 10,
        });
        activeGenerationStore.Read("eco:example", "main")!.ExitCode.Should().Be(2,
            "a retired generation's slower capture must not replace a newer snapshot");

        activeGenerationStore.Write(Snapshot("eco:example", "main", exitCode: 3) with
        {
            CapturedAt = later,
            CaptureOrdinal = 30,
        });
        retiredGenerationStore.Write(Snapshot("eco:example", "main", exitCode: 9) with
        {
            CapturedAt = later,
            CaptureOrdinal = 29,
        });
        activeGenerationStore.Read("eco:example", "main")!.ExitCode.Should().Be(3,
            "equal stop timestamps tie-break by the earlier-allocated ordinal");
    }

    [Fact]
    public void Concurrent_capture_writes_leave_the_highest_ordering_snapshot()
    {
        var directory = Path.Combine(_root, "ordering-concurrent");
        var store = new DiagnosticSessionSnapshotStore(directory);
        var origin = new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero);
        var operations = Enumerable.Range(1, 40)
            .Select(index => Task.Run(() => store.Write(
                Snapshot("eco:example", "main", exitCode: index) with
                {
                    CapturedAt = origin.AddTicks(index),
                    CaptureOrdinal = index,
                })))
            .ToArray();
        Task.WaitAll(operations);

        var read = store.Read("eco:example", "main");
        read.Should().NotBeNull();
        read!.ExitCode.Should().Be(40);
        read.CaptureOrdinal.Should().Be(40);
    }

    [Fact]
    public void Malformed_severity_is_rejected_and_projection_normalizes_it()
    {
        var store = new DiagnosticSessionSnapshotStore(Path.Combine(_root, "severity"));
        store.Write(Snapshot(
            "eco:example",
            "main",
            findings:
            [
                Finding(
                    "library.log.boom",
                    "Boom title",
                    "Boom detail",
                    "log",
                    1,
                    "excerpt"),
            ]));
        var path = store.PathFor("eco:example", "main");
        var root = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        root["findings"]!.AsArray()[0]!.AsObject()["severity"] = 99;
        File.WriteAllText(path, root.ToJsonString());

        store.Read("eco:example", "main").Should().BeNull(
            "an undefined severity enum value must be refused");

        var clipped = false;
        var normalized = DiagnosticProjection.SanitizeFinding(
            Finding(
                "library.log.boom",
                "Boom title",
                "Boom detail",
                "log",
                1,
                "excerpt") with
            {
                Severity = (ApiSeverity)99,
            },
            ref clipped);
        normalized.Severity.Should().Be(ApiSeverity.Info);
        clipped.Should().BeTrue();
    }

    [Fact]
    public void Write_creates_tightens_and_keeps_user_only_permissions()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;
        var directory = Path.Combine(_root, "fresh", "diagnostics", "last");
        var store = new DiagnosticSessionSnapshotStore(directory);

        store.Write(Snapshot("eco:example", "main"));

        var forbidden = UnixFileMode.GroupRead
            | UnixFileMode.GroupWrite
            | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead
            | UnixFileMode.OtherWrite
            | UnixFileMode.OtherExecute;
        (File.GetUnixFileMode(directory) & forbidden).Should().Be(0);
        var path = store.PathFor("eco:example", "main");
        (File.GetUnixFileMode(path) & forbidden).Should().Be(0);
        Directory.GetFiles(directory, "*.json").Should().ContainSingle();
        var lockPath = Path.Combine(directory, ".snapshot.lock");
        File.Exists(lockPath).Should().BeTrue();
        (File.GetUnixFileMode(lockPath) & forbidden).Should().Be(0);
        var ordinalPath = Path.Combine(directory, ".snapshot.ordinal");
        File.Exists(ordinalPath).Should().BeTrue();
        (File.GetUnixFileMode(ordinalPath) & forbidden).Should().Be(0);

        var broad = Path.Combine(_root, "broad");
        Directory.CreateDirectory(broad);
        File.SetUnixFileMode(
            broad,
            UnixFileMode.UserRead
            | UnixFileMode.UserWrite
            | UnixFileMode.UserExecute
            | forbidden);
        var broadStore = new DiagnosticSessionSnapshotStore(broad);
        broadStore.Write(Snapshot("eco:example", "main"));
        (File.GetUnixFileMode(broad) & forbidden).Should().Be(0);
        (File.GetUnixFileMode(Path.Combine(broad, ".snapshot.lock")) & forbidden).Should().Be(0);
        (File.GetUnixFileMode(Path.Combine(broad, ".snapshot.ordinal")) & forbidden).Should().Be(0);
    }

    [Fact]
    public async Task Cross_process_snapshot_lock_and_shared_ordinal_order_equal_timestamps()
    {
        var directory = Path.Combine(_root, "cross-process");
        var first = new DiagnosticSessionSnapshotStore(directory);
        var second = new DiagnosticSessionSnapshotStore(directory);
        var firstOrdinal = first.ReserveCaptureOrdinal();
        var secondOrdinal = second.ReserveCaptureOrdinal();
        secondOrdinal.Should().BeGreaterThan(firstOrdinal);

        var lockPath = Path.Combine(directory, ".snapshot.lock");
        var held = new FileStream(
            lockPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);
        Task<long> waiting;
        try
        {
            waiting = Task.Run(() => first.ReserveCaptureOrdinal(TimeSpan.FromSeconds(5)));
            await Task.Delay(100);
            waiting.IsCompleted.Should().BeFalse(
                "the OS file lock blocks another process-like store while held");
        }
        finally
        {
            held.Dispose();
        }
        var thirdOrdinal = await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        thirdOrdinal.Should().BeGreaterThan(secondOrdinal);
        new FileInfo(lockPath).Length.Should().Be(0, "the mutex file stays empty");
        var ordinalPath = Path.Combine(directory, ".snapshot.ordinal");
        new FileInfo(ordinalPath).Length.Should().BeLessThanOrEqualTo(20,
            "the durable counter holds only the globally monotonic ordinal");

        var timestamp = new DateTimeOffset(2026, 12, 19, 14, 0, 0, TimeSpan.Zero);
        var olderOrdinal = first.ReserveCaptureOrdinal();
        var newerOrdinal = second.ReserveCaptureOrdinal();
        second.Write(Snapshot("eco:example", "main", exitCode: 2) with
        {
            CapturedAt = timestamp,
            CaptureOrdinal = newerOrdinal,
        });
        first.Write(Snapshot("eco:example", "main", exitCode: 7) with
        {
            CapturedAt = timestamp,
            CaptureOrdinal = olderOrdinal,
        });
        second.Read("eco:example", "main")!.ExitCode.Should().Be(2,
            "globally reserved ordinals compare across independent process/store contexts");
    }

    [Fact]
    public void Corrupt_oversized_or_partial_ordinal_counter_fails_closed_without_lowering()
    {
        var directory = Path.Combine(_root, "ordinal-corrupt");
        var store = new DiagnosticSessionSnapshotStore(directory);
        store.ReserveCaptureOrdinal().Should().Be(1);
        var ordinalPath = Path.Combine(directory, ".snapshot.ordinal");
        File.ReadAllText(ordinalPath).Should().Be("1");
        var invalidCounters = new[]
        {
            "",
            "abc",
            "12a",
            " 1",
            "1\n",
            new string('9', 20),
            new string('9', 21),
            "10\t",
        };
        foreach (var invalid in invalidCounters)
        {
            File.WriteAllText(ordinalPath, invalid);
            var act = () => store.ReserveCaptureOrdinal();
            act.Should().Throw<IOException>("counter '{0}' is corrupt or oversized", invalid);
            File.ReadAllText(ordinalPath).Should().Be(invalid,
                "a corrupt counter is refused without truncating or lowering history");
        }

        File.WriteAllText(ordinalPath, "10");
        store.ReserveCaptureOrdinal().Should().Be(11);
        File.ReadAllText(ordinalPath).Should().Be("11");
    }

    [Fact]
    public void Missing_ordinal_file_after_existing_lock_fails_closed()
    {
        var directory = Path.Combine(_root, "ordinal-missing");
        var store = new DiagnosticSessionSnapshotStore(directory);
        store.ReserveCaptureOrdinal().Should().Be(1);
        var ordinalPath = Path.Combine(directory, ".snapshot.ordinal");
        File.Delete(ordinalPath);

        var act = () => store.ReserveCaptureOrdinal();
        act.Should().Throw<IOException>();
        File.Exists(ordinalPath).Should().BeFalse("the partial ordinal state is not silently reset");
    }

    [Fact]
    public void Snapshot_lock_refuses_preexisting_link_and_post_open_validation_rejects_link_swaps()
    {
        if (OperatingSystem.IsWindows())
            return;
        var directory = Path.Combine(_root, "lock-link");
        Directory.CreateDirectory(directory);
        var outside = Path.Combine(_root, "outside.lock");
        File.WriteAllText(outside, "outside");
        var lockPath = Path.Combine(directory, ".snapshot.lock");
        File.CreateSymbolicLink(lockPath, outside);
        var store = new DiagnosticSessionSnapshotStore(directory);

        var reserve = () => store.ReserveCaptureOrdinal();
        reserve.Should().Throw<IOException>();
        File.ReadAllText(outside).Should().Be("outside");

        var write = () => store.Write(Snapshot("eco:example", "main"));
        write.Should().Throw<IOException>();
        File.ReadAllText(outside).Should().Be("outside");

        using var stream = new FileStream(
            lockPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.None);
        var validate = () => DiagnosticSessionSnapshotStore.ValidateOpenedSnapshotLock(
            stream,
            lockPath,
            directory);
        validate.Should().Throw<IOException>(
            "post-open validation must reject a handle opened through a linked path");
    }

    [Fact]
    public void Post_open_lock_validation_detects_path_replacement_after_open()
    {
        if (OperatingSystem.IsWindows())
            return;
        var directory = Path.Combine(_root, "lock-swap");
        Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, ".snapshot.lock");
        File.WriteAllText(lockPath, string.Empty);
        using var stream = new FileStream(
            lockPath,
            FileMode.Open,
            FileAccess.ReadWrite,
            FileShare.ReadWrite);
        var outside = Path.Combine(_root, "swapped-outside.lock");
        File.WriteAllText(outside, "outside");
        File.Delete(lockPath);
        File.CreateSymbolicLink(lockPath, outside);

        var validate = () => DiagnosticSessionSnapshotStore.ValidateOpenedSnapshotLock(
            stream,
            lockPath,
            directory);
        validate.Should().Throw<IOException>(
            "a path replaced after open is refused by post-open validation");
    }

    [Fact]
    public void Linked_snapshot_files_are_refused_on_read_and_write()
    {
        if (OperatingSystem.IsWindows())
            return;
        var store = new DiagnosticSessionSnapshotStore(Path.Combine(_root, "links"));
        Directory.CreateDirectory(store.Root);
        var outside = Path.Combine(_root, "outside.json");
        File.WriteAllText(outside, "{}");
        var path = store.PathFor("eco:example", "main");
        File.CreateSymbolicLink(path, outside);

        store.Read("eco:example", "main").Should().BeNull();
        var write = () => store.Write(Snapshot("eco:example", "main"));
        write.Should().Throw<IOException>();
    }

    private static InstanceDiagnosticsSnapshot Snapshot(
        string gameId,
        string instanceId,
        IReadOnlyList<InstanceDiagnosticFinding>? findings = null,
        IReadOnlyList<string>? warnings = null,
        int? exitCode = 0) =>
        new(
            DiagnosticSessionSnapshotStore.CurrentSchemaVersion,
            gameId,
            instanceId,
            "session-1",
            exitCode,
            new DateTimeOffset(2026, 12, 19, 12, 0, 0, TimeSpan.Zero),
            new string('a', 64),
            [new InstanceDiagnosticSource("log", "session-log", "latest.log")],
            findings ?? [],
            warnings ?? [],
            Truncated: false,
            RulesEvaluated: 3,
            PacksEvaluated: 1,
            SourcesRead: 1);

    private static InstanceDiagnosticFinding Finding(
        string code,
        string title,
        string detail,
        string sourceId,
        int line,
        string excerpt) =>
        new(
            code,
            ApiSeverity.Error,
            title,
            $"diagnostics.{code}.title",
            detail,
            $"diagnostics.{code}.detail",
            0.9,
            [new InstanceDiagnosticEvidence(sourceId, line, excerpt)],
            [new NextAction("view-source", "session-log")],
            "library.diagnostics");
}
