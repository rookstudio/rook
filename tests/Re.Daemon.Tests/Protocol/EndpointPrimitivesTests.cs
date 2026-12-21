using FluentAssertions;
using Re.Daemon.Protocol;
using Re.Product;

namespace Re.Daemon.Tests.Protocol;

public sealed class EndpointPrimitivesTests
{
    [Fact]
    public void Endpoint_record_roundtrips_atomically_is_private_and_delete_if_owned_keeps_a_newer_record()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "nested", "daemon.endpoint");
        var record = new DaemonEndpointRecord(43123, new string('a', 64), 1);

        DaemonEndpointStore.WriteEndpoint(path, record);

        DaemonEndpointStore.ReadEndpoint(path).Should().Be(record);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(path).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
            File.GetUnixFileMode(Path.GetDirectoryName(path)!).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        var newer = new DaemonEndpointRecord(43124, new string('b', 64), 1);
        DaemonEndpointStore.WriteEndpoint(path, newer);
        DaemonEndpointStore.ReadEndpoint(path).Should().Be(newer);
        DaemonEndpointStore.DeleteEndpointIfOwned(path, record);
        DaemonEndpointStore.ReadEndpoint(path).Should().Be(newer);
        DaemonEndpointStore.DeleteEndpointIfOwned(path, newer);
        File.Exists(path).Should().BeFalse();
        DaemonEndpointStore.ReadEndpoint(path).Should().BeNull();

        DaemonEndpointStore.WriteEndpoint(path, newer);
        DaemonEndpointStore.DeleteEndpoint(path);
        File.Exists(path).Should().BeFalse();
        DaemonEndpointStore.DeleteEndpoint(path);
    }

    [Fact]
    public void Endpoint_store_ignores_malformed_or_mismatched_records_and_rejects_invalid_writes()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "daemon.endpoint");

        foreach (var text in new[]
                 {
                     "{\"port\":0,\"token\":\"short\",\"wireVersion\":1}",
                     "{\"port\":43123,\"token\":\"" + new string('z', 64) + "\",\"wireVersion\":1}",
                     "{\"port\":43123,\"token\":\"" + new string('a', 64) + "\",\"wireVersion\":-1}",
                     "{\"port\":43123}",
                     "{\"token\":\"" + new string('a', 64) + "\"}",
                     "{\"port\":null,\"token\":\"" + new string('a', 64) + "\",\"wireVersion\":1}",
                     "{\"port\":43123,\"token\":null,\"wireVersion\":1}",
                     "not json",
                     "",
                 })
        {
            File.WriteAllText(path, text);
            DaemonEndpointStore.ReadEndpoint(path).Should().BeNull("record '{0}'", text);
        }

        var token = new string('a', 64);
        File.WriteAllText(path, "{\"port\":43123,\"token\":\"" + token + "\"}");
        DaemonEndpointStore.ReadEndpoint(path).Should().Be(
            new DaemonEndpointRecord(43123, token, 0),
            "a legacy record without wireVersion must stay visible for skew probing");
        File.WriteAllText(
            path, "{\"port\":43123,\"token\":\"" + token + "\",\"wireVersion\":2}");
        DaemonEndpointStore.ReadEndpoint(path).Should().Be(
            new DaemonEndpointRecord(43123, token, 2));

        File.Delete(path);
        var writePortZero = () =>
            DaemonEndpointStore.WriteEndpoint(path, new DaemonEndpointRecord(0, new string('a', 64), 1));
        writePortZero.Should().Throw<ArgumentException>();
        var writeShortToken = () =>
            DaemonEndpointStore.WriteEndpoint(path, new DaemonEndpointRecord(43123, "short", 1));
        writeShortToken.Should().Throw<ArgumentException>();
        var writeWrongWire = () =>
            DaemonEndpointStore.WriteEndpoint(path, new DaemonEndpointRecord(43123, new string('a', 64), 2));
        writeWrongWire.Should().Throw<ArgumentException>();
        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public void Token_is_generated_private_roundtrips_and_deletes_only_while_owned()
    {
        var token = DaemonEndpointStore.NewToken();
        token.Should().HaveLength(64);
        token.Should().MatchRegex("^[0-9a-f]{64}$");
        DaemonEndpointStore.NewToken().Should().NotBe(token);
        DaemonEndpointStore.IsValidToken(token).Should().BeTrue();
        DaemonEndpointStore.IsValidToken(new string('z', 64)).Should().BeFalse();
        DaemonEndpointStore.IsValidToken("short").Should().BeFalse();

        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "daemon.token");
        DaemonEndpointStore.WriteToken(path, token);
        DaemonEndpointStore.ReadToken(path).Should().Be(token);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(path).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var newer = new string('f', 64);
        DaemonEndpointStore.WriteToken(path, newer);
        DaemonEndpointStore.ReadToken(path).Should().Be(newer);
        DaemonEndpointStore.DeleteTokenIfOwned(path, token);
        DaemonEndpointStore.ReadToken(path).Should().Be(newer);
        DaemonEndpointStore.DeleteTokenIfOwned(path, newer);
        DaemonEndpointStore.ReadToken(path).Should().BeNull();
        DaemonEndpointStore.DeleteToken(path);

        File.WriteAllText(path, new string('z', 64));
        DaemonEndpointStore.ReadToken(path).Should().BeNull();
        var invalidWrite = () => DaemonEndpointStore.WriteToken(path, "short");
        invalidWrite.Should().Throw<ArgumentException>()
            .Which.Message.Should().NotContain("short");
        var invalid64Write = () => DaemonEndpointStore.WriteToken(path, new string('z', 64));
        invalid64Write.Should().Throw<ArgumentException>()
            .Which.Message.Should().NotContain(new string('z', 64));
    }

    [Fact]
    public void Pid_file_identifies_the_current_process_and_refuses_stale_or_reused_identity()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "daemon.pid");
        var record = DaemonPidFile.WriteCurrent(path);

        record.Pid.Should().Be(Environment.ProcessId);
        record.StartedAtUnixMs.Should().NotBeNull();
        DaemonPidFile.Read(path).Should().Be(record);
        DaemonPidFile.Matches(record).Should().BeTrue();
        DaemonPidFile.IsLive(record).Should().BeTrue();
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(path).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var wrongStart = record with
        {
            StartedAtUnixMs = record.StartedAtUnixMs!.Value + 60_000,
        };
        DaemonPidFile.Matches(wrongStart).Should().BeFalse();
        DaemonPidFile.RequestStop(wrongStart).Should().BeFalse();
        DaemonPidFile.KillVerified(wrongStart).Should().BeFalse();

        var unknownPid = record with { Pid = int.MaxValue };
        DaemonPidFile.Matches(unknownPid).Should().BeFalse();
        var noStart = record with { StartedAtUnixMs = null };
        DaemonPidFile.Matches(noStart).Should().BeFalse();

        DaemonPidFile.Write(path, wrongStart);
        DaemonPidFile.Read(path).Should().Be(wrongStart);
        DaemonPidFile.DeleteIfOwned(path, Environment.ProcessId + 1);
        File.Exists(path).Should().BeTrue();
        DaemonPidFile.DeleteIfOwned(path, Environment.ProcessId);
        File.Exists(path).Should().BeFalse();
        DaemonPidFile.Read(path).Should().BeNull();

        File.WriteAllText(path, "{\"pid\":0,\"startedAtUnixMs\":1}");
        DaemonPidFile.Read(path).Should().BeNull();
        File.WriteAllText(path, "{}");
        DaemonPidFile.Read(path).Should().BeNull();
        File.WriteAllText(path, "{\"pid\":42}");
        DaemonPidFile.Read(path).Should().Be(
            new DaemonPidRecord(42, null, null),
            "nullable identity fields remain optional when absent");
        File.WriteAllText(path, "{\"pid\":null}");
        DaemonPidFile.Read(path).Should().BeNull();
        File.WriteAllText(path, "not json");
        DaemonPidFile.Read(path).Should().BeNull();
        var invalidWrite = () => DaemonPidFile.Write(path, new DaemonPidRecord(0, 1, null));
        invalidWrite.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Startup_lock_is_exclusive_until_disposed()
    {
        using var directory = new TempDirectory();
        var lockPath = Path.Combine(directory.Path, "daemon.sock.lock");

        using var first = DaemonLockFile.TryAcquire(lockPath, out var firstError);
        first.Should().NotBeNull(firstError);
        firstError.Should().BeNull();
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(lockPath).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var second = DaemonLockFile.TryAcquire(lockPath, out var secondError);
        second.Should().BeNull();
        secondError.Should().Contain("starting or running");
        second?.Dispose();

        first!.Dispose();
        using var third = DaemonLockFile.TryAcquire(lockPath, out var thirdError);
        third.Should().NotBeNull(thirdError);
    }

    [Fact]
    public void Startup_lock_requires_a_path()
    {
        var empty = () => DaemonLockFile.TryAcquire(" ", out _);
        empty.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Missing_runtime_directories_are_created_private_but_existing_private_directories_are_unchanged()
    {
        using var directory = new TempDirectory();
        var path = Path.Combine(directory.Path, "one", "two", "daemon.token");
        var token = new string('a', 64);

        DaemonEndpointStore.WriteToken(path, token);

        DaemonEndpointStore.ReadToken(path).Should().Be(token);
        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode privateMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.GetUnixFileMode(Path.GetDirectoryName(path)!).Should().Be(privateMode);
            File.GetUnixFileMode(Path.GetDirectoryName(Path.GetDirectoryName(path)!)!).Should().Be(privateMode);
            File.GetUnixFileMode(directory.Path).Should().Be(privateMode);
        }

        var existing = Path.Combine(directory.Path, "existing");
        Directory.CreateDirectory(existing);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                existing,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        var existingToken = Path.Combine(existing, "daemon.token");
        DaemonEndpointStore.WriteToken(existingToken, token);
        if (!OperatingSystem.IsWindows())
        {
            File.GetUnixFileMode(existing).Should().Be(
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void Missing_runtime_directories_below_a_user_owned_shared_anchor_succeed_without_changing_anchor_mode()
    {
        using var directory = new TempDirectory();
        var anchor = Path.Combine(directory.Path, "shared-anchor");
        Directory.CreateDirectory(anchor);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                anchor,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                    | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }

        var token = new string('a', 64);
        var tokenPath = Path.Combine(anchor, "deep", "nested", "daemon.token");
        DaemonEndpointStore.WriteToken(tokenPath, token);
        DaemonEndpointStore.ReadToken(tokenPath).Should().Be(token);

        var endpointPath = Path.Combine(anchor, "endpoint", "daemon.endpoint");
        var endpoint = new DaemonEndpointRecord(43123, new string('b', 64), 1);
        DaemonEndpointStore.WriteEndpoint(endpointPath, endpoint);
        DaemonEndpointStore.ReadEndpoint(endpointPath).Should().Be(endpoint);

        var pidPath = Path.Combine(anchor, "pid", "daemon.pid");
        DaemonPidFile.WriteCurrent(pidPath).Pid.Should().Be(Environment.ProcessId);

        using var lease = DaemonLockFile.TryAcquire(
            Path.Combine(anchor, "lock", "daemon.sock.lock"), out var error);
        lease.Should().NotBeNull(error);
        error.Should().BeNull();

        if (!OperatingSystem.IsWindows())
        {
            const UnixFileMode privateMode =
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
            File.GetUnixFileMode(anchor).Should().Be(
                privateMode | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
                    | UnixFileMode.OtherRead | UnixFileMode.OtherExecute,
                "the pre-existing shared anchor must not be chmodded");
            File.GetUnixFileMode(Path.Combine(anchor, "deep")).Should().Be(privateMode);
            File.GetUnixFileMode(Path.Combine(anchor, "deep", "nested")).Should().Be(privateMode);
            File.GetUnixFileMode(Path.Combine(anchor, "endpoint")).Should().Be(privateMode);
            File.GetUnixFileMode(Path.Combine(anchor, "pid")).Should().Be(privateMode);
            File.GetUnixFileMode(Path.Combine(anchor, "lock")).Should().Be(privateMode);
        }
    }

    [Fact]
    public void Symlinked_runtime_directories_and_shared_anchors_are_refused_without_writing_through_them()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var directory = new TempDirectory();
        var victim = Path.Combine(directory.Path, "victim");
        Directory.CreateDirectory(victim);
        File.SetUnixFileMode(
            victim,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var link = Path.Combine(directory.Path, "link");
        Directory.CreateSymbolicLink(link, victim);
        var token = new string('a', 64);

        Action direct = () => DaemonEndpointStore.WriteToken(
            Path.Combine(link, "daemon.token"), token);
        direct.Should().Throw<UnauthorizedAccessException>();
        Action nested = () => DaemonEndpointStore.WriteToken(
            Path.Combine(link, "nested", "daemon.token"), token);
        nested.Should().Throw<UnauthorizedAccessException>();
        Directory.EnumerateFileSystemEntries(victim).Should().BeEmpty();

        var anchor = Path.Combine(directory.Path, "shared-anchor");
        Directory.CreateDirectory(anchor);
        File.SetUnixFileMode(
            anchor,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupWrite);
        Action underShared = () => DaemonEndpointStore.WriteToken(
            Path.Combine(anchor, "deep", "daemon.token"), token);
        underShared.Should().Throw<UnauthorizedAccessException>();
        Directory.Exists(Path.Combine(anchor, "deep")).Should().BeFalse();
        Directory.EnumerateFileSystemEntries(anchor).Should().BeEmpty();
    }

    [Fact]
    public void Shared_or_insecure_existing_parent_is_refused_without_changing_mode_or_creating_files()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var directory = new TempDirectory();
        foreach (var mode in new[]
                 {
                     UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                         | UnixFileMode.GroupRead | UnixFileMode.GroupExecute,
                     UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                         | UnixFileMode.OtherRead | UnixFileMode.OtherWrite | UnixFileMode.OtherExecute,
                     UnixFileMode.UserRead,
                 })
        {
            var shared = Path.Combine(directory.Path, "shared-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(shared);
            File.SetUnixFileMode(shared, mode);

            var tokenPath = Path.Combine(shared, "daemon.token");
            var writeToken = () => DaemonEndpointStore.WriteToken(tokenPath, new string('a', 64));
            writeToken.Should().Throw<UnauthorizedAccessException>()
                .Which.Message.Should().Contain("daemon runtime directory");

            var endpointPath = Path.Combine(shared, "daemon.endpoint");
            var writeEndpoint = () => DaemonEndpointStore.WriteEndpoint(
                endpointPath,
                new DaemonEndpointRecord(43123, new string('b', 64), 1));
            writeEndpoint.Should().Throw<UnauthorizedAccessException>();

            var pidPath = Path.Combine(shared, "daemon.pid");
            var writePid = () => DaemonPidFile.WriteCurrent(pidPath);
            writePid.Should().Throw<UnauthorizedAccessException>();

            using var lease = DaemonLockFile.TryAcquire(
                Path.Combine(shared, "daemon.sock.lock"), out var error);
            lease.Should().BeNull();
            error.Should().NotBeNullOrEmpty();

            File.GetUnixFileMode(shared).Should().Be(mode);
            Directory.EnumerateFileSystemEntries(shared).Should().BeEmpty();
        }
    }

    [Fact]
    public void Socket_override_under_a_shared_parent_is_refused_without_mutating_the_parent()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var directory = new TempDirectory();
        var shared = Path.Combine(directory.Path, "shared");
        Directory.CreateDirectory(shared);
        File.SetUnixFileMode(
            shared,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
                | UnixFileMode.GroupRead | UnixFileMode.GroupExecute);
        var layout = DaemonEndpointPaths.Resolve(
            windows: false,
            profileRoot: null,
            portableRoot: null,
            socketOverride: Path.Combine(shared, "override.sock"),
            xdgRuntimeDir: null,
            xdgDataHome: null,
            home: null,
            localAppData: null);
        layout.RuntimeRoot.Should().Be(shared);
        layout.TokenFile.Should().Be(Path.Combine(shared, "daemon.token"));
        layout.LockFile.Should().Be(Path.Combine(shared, "override.sock.lock"));
        layout.PidFile.Should().Be(Path.Combine(shared, "daemon.pid"));
        var modeBefore = File.GetUnixFileMode(shared);

        var writeToken = () => DaemonEndpointStore.WriteToken(layout.TokenFile!, new string('a', 64));
        writeToken.Should().Throw<UnauthorizedAccessException>()
            .Which.Message.Should().Contain("shared parent");
        var writePid = () => DaemonPidFile.WriteCurrent(layout.PidFile);
        writePid.Should().Throw<UnauthorizedAccessException>()
            .Which.Message.Should().Contain("shared parent");
        using var lease = DaemonLockFile.TryAcquire(layout.LockFile, out var error);
        lease.Should().BeNull();
        error.Should().Contain("shared parent");

        File.GetUnixFileMode(shared).Should().Be(modeBefore);
        Directory.EnumerateFileSystemEntries(shared).Should().BeEmpty();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(), "re-protocol-" + Guid.NewGuid().ToString("N"));
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(Path);
            }
            else
            {
                Directory.CreateDirectory(
                    Path,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        public string Path { get; }

        public void Dispose()
        {
            if (Directory.Exists(Path))
                TestDirectory.Delete(Path);
        }
    }
}
