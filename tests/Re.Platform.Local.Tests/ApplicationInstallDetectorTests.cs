using FluentAssertions;
using Re.Platform;

namespace Re.Platform.Local.Tests;

public sealed class ApplicationInstallDetectorTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void DetectsPresentAndAbsentApplicationsFromOverridePaths()
    {
        var root = TempRoot();
        try
        {
            var steam = Directory.CreateDirectory(Path.Combine(root, "steam")).FullName;
            var discord = Path.Combine(root, "discord.exe");
            File.WriteAllBytes(discord, [1, 2, 3]);
            var epic = Directory.CreateDirectory(Path.Combine(root, "epic")).FullName;
            var environment = new FakeEnvironment();
            environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] = steam;
            environment.Variables[ApplicationInstallDetector.DiscordPathOverrideVariable] = discord;
            environment.Variables[ApplicationInstallDetector.EpicPathOverrideVariable] = epic;
            var detector = new ApplicationInstallDetector(
                environment,
                new FakePaths(root),
                new ManualTimeProvider(Now));

            var detected = detector.Detect();

            detected.FromCache.Should().BeFalse();
            detected.ObservedAt.Should().Be(Now);
            detected.Triggers.Should().BeEquivalentTo(ApplicationTriggerIds.All);
            detected.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeTrue();
            detected.Contains(ApplicationTriggerIds.AppInstalledDiscord).Should().BeTrue();
            detected.Contains(ApplicationTriggerIds.AppInstalledEpic).Should().BeTrue();
            detected.Observations.Should().HaveCount(3)
                .And.OnlyContain(observation => observation.Detected)
                .And.OnlyContain(observation => observation.Detail == "present");

            environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] =
                Path.Combine(root, "missing-steam");
            var steamMissing = detector.Detect(refresh: true);

            steamMissing.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeFalse();
            steamMissing.Contains(ApplicationTriggerIds.AppInstalledDiscord).Should().BeTrue();
            steamMissing.Contains(ApplicationTriggerIds.AppInstalledEpic).Should().BeTrue();
            steamMissing.Observations
                .Single(observation =>
                    observation.TriggerId == ApplicationTriggerIds.AppInstalledSteam)
                .Detail.Should().Be("absent");

            environment.Variables[ApplicationInstallDetector.DiscordPathOverrideVariable] =
                Path.Combine(root, "missing-discord");
            environment.Variables[ApplicationInstallDetector.EpicPathOverrideVariable] =
                Path.Combine(root, "missing-epic");
            var absent = detector.Detect(refresh: true);

            absent.Triggers.Should().BeEmpty();
            absent.Observations.Should().OnlyContain(
                observation => !observation.Detected && observation.Detail == "absent");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void RealEnvironmentOverridesWorkWithoutReadingARealHome()
    {
        var root = TempRoot();
        try
        {
            var marker = Path.Combine(root, "steam");
            Directory.CreateDirectory(marker);
            using var scope = new EnvironmentScope(
                (ApplicationInstallDetector.SteamPathOverrideVariable, marker),
                (ApplicationInstallDetector.DiscordPathOverrideVariable,
                    Path.Combine(root, "missing-discord")),
                (ApplicationInstallDetector.EpicPathOverrideVariable,
                    Path.Combine(root, "missing-epic")));
            var detector = new ApplicationInstallDetector(
                new SystemPlatformEnvironment(),
                new FakePaths(root),
                new ManualTimeProvider(Now));

            var result = detector.Detect();

            result.Triggers.Should().Equal(ApplicationTriggerIds.AppInstalledSteam);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void CacheServesWithinTtlAndReprobesAfterExpiryOrInvalidation()
    {
        var root = TempRoot();
        try
        {
            var steam = Path.Combine(root, "steam");
            Directory.CreateDirectory(steam);
            var environment = new FakeEnvironment();
            environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] = steam;
            environment.Variables[ApplicationInstallDetector.DiscordPathOverrideVariable] =
                Path.Combine(root, "missing-discord");
            environment.Variables[ApplicationInstallDetector.EpicPathOverrideVariable] =
                Path.Combine(root, "missing-epic");
            var time = new ManualTimeProvider(Now);
            var detector = new ApplicationInstallDetector(
                environment,
                new FakePaths(root),
                time,
                cacheTtl: TimeSpan.FromMinutes(1));

            var first = detector.Detect();
            first.FromCache.Should().BeFalse();
            first.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeTrue();

            Directory.Delete(steam);
            var cached = detector.Detect();
            cached.FromCache.Should().BeTrue();
            cached.ObservedAt.Should().Be(first.ObservedAt);
            cached.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeTrue();

            time.Advance(TimeSpan.FromMinutes(2));
            var expired = detector.Detect();
            expired.FromCache.Should().BeFalse();
            expired.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeFalse();

            Directory.CreateDirectory(steam);
            detector.Invalidate();
            var refreshed = detector.Detect();
            refreshed.FromCache.Should().BeFalse();
            refreshed.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeTrue();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void SymlinkAndOversizedOverridePathsAreRefused()
    {
        var root = TempRoot();
        try
        {
            var environment = new FakeEnvironment();
            environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] =
                Path.Combine(root, "missing-steam");
            environment.Variables[ApplicationInstallDetector.DiscordPathOverrideVariable] =
                Path.Combine(root, "missing-discord");
            environment.Variables[ApplicationInstallDetector.EpicPathOverrideVariable] =
                Path.Combine(root, "missing-epic");
            var detector = new ApplicationInstallDetector(
                environment,
                new FakePaths(root),
                new ManualTimeProvider(Now));

            var target = Path.Combine(root, "real-steam");
            Directory.CreateDirectory(target);
            var link = Path.Combine(root, "linked-steam");
            var linkCreated = false;
            try
            {
                Directory.CreateSymbolicLink(link, target);
                linkCreated = true;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException
                or PlatformNotSupportedException)
            {
                // Windows without symlink privilege: the size and path checks below still run.
            }

            if (linkCreated)
            {
                environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] = link;
                var linked = detector.Detect(refresh: true);
                linked.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeFalse();
                linked.Observations
                    .Single(observation =>
                        observation.TriggerId == ApplicationTriggerIds.AppInstalledSteam)
                    .Detail.Should().Be("symlink-refused");
            }

            var oversized = Path.Combine(root, "oversized-steam.exe");
            using (var stream = File.Create(oversized))
                stream.SetLength(ApplicationInstallDetector.MaximumProbeFileBytes + 1);
            environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] = oversized;
            var huge = detector.Detect(refresh: true);
            huge.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeFalse();
            huge.Observations
                .Single(observation =>
                    observation.TriggerId == ApplicationTriggerIds.AppInstalledSteam)
                .Detail.Should().Be("file-too-large");

            var tooLong = Path.Combine(root, new string('x', ApplicationInstallDetector.MaximumPathLength));
            environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] = tooLong;
            var overlong = detector.Detect(refresh: true);
            overlong.Contains(ApplicationTriggerIds.AppInstalledSteam).Should().BeFalse();
            overlong.Observations
                .Single(observation =>
                    observation.TriggerId == ApplicationTriggerIds.AppInstalledSteam)
                .Detail.Should().Be("path-too-long");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void CandidatePathsAreBoundedPerOsAndIgnoreUnknownTriggers()
    {
        var root = TempRoot();
        try
        {
            var linuxEnvironment = new FakeEnvironment { IsLinux = true };
            var linux = new ApplicationInstallDetector(
                linuxEnvironment,
                new FakePaths(root),
                new ManualTimeProvider(Now));
            var windowsEnvironment = new FakeEnvironment { IsWindows = true };
            windowsEnvironment.Folders[Environment.SpecialFolder.ProgramFilesX86] =
                Path.Combine(root, "program-files-x86");
            windowsEnvironment.Folders[Environment.SpecialFolder.ProgramFiles] =
                Path.Combine(root, "program-files");
            windowsEnvironment.Folders[Environment.SpecialFolder.LocalApplicationData] =
                Path.Combine(root, "local-app-data");
            windowsEnvironment.Folders[Environment.SpecialFolder.CommonApplicationData] =
                Path.Combine(root, "program-data");
            var windows = new ApplicationInstallDetector(
                windowsEnvironment,
                new FakePaths(root),
                new ManualTimeProvider(Now));
            var macEnvironment = new FakeEnvironment();
            var mac = new ApplicationInstallDetector(
                macEnvironment,
                new FakePaths(root),
                isMacOs: true,
                timeProvider: new ManualTimeProvider(Now));
            var unsupportedEnvironment = new FakeEnvironment();
            var unsupported = new ApplicationInstallDetector(
                unsupportedEnvironment,
                new FakePaths(root),
                isMacOs: false,
                timeProvider: new ManualTimeProvider(Now));

            foreach (var detector in new[] { linux, windows, mac })
            {
                foreach (var trigger in ApplicationTriggerIds.All)
                {
                    var candidates = detector.CandidatePaths(trigger);
                    candidates.Count.Should().BeLessThanOrEqualTo(
                        ApplicationInstallDetector.MaximumCandidatesPerApplication);
                    foreach (var candidate in candidates)
                    {
                        candidate.Length.Should().BeLessThanOrEqualTo(
                            ApplicationInstallDetector.MaximumPathLength);
                    }
                }

                detector.CandidatePaths("app-installed:unknown").Should().BeEmpty();
            }

            mac.CandidatePaths(ApplicationTriggerIds.AppInstalledSteam)
                .Should().Contain(path => path.EndsWith("Steam.app", StringComparison.Ordinal));
            mac.CandidatePaths(ApplicationTriggerIds.AppInstalledDiscord)
                .Should().Contain(path => path.EndsWith("Discord.app", StringComparison.Ordinal));
            mac.CandidatePaths(ApplicationTriggerIds.AppInstalledEpic)
                .Should().Contain(path => path.EndsWith(
                    "Epic Games Launcher.app", StringComparison.Ordinal));
            foreach (var trigger in ApplicationTriggerIds.All)
            {
                unsupported.CandidatePaths(trigger).Should().BeEmpty(
                    "FreeBSD and other unsupported hosts have no fixed detector paths");
            }

            linux.CandidatePaths(ApplicationTriggerIds.AppInstalledEpic).Should().BeEmpty();
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void UnsupportedHostReturnsNoDefaultCandidatesButStillHonorsOverrides()
    {
        var root = TempRoot();
        try
        {
            var environment = new FakeEnvironment();
            var detector = new ApplicationInstallDetector(
                environment,
                new FakePaths(root),
                isMacOs: false,
                timeProvider: new ManualTimeProvider(Now));
            foreach (var trigger in ApplicationTriggerIds.All)
                detector.CandidatePaths(trigger).Should().BeEmpty();

            var marker = Path.Combine(root, "steam");
            Directory.CreateDirectory(marker);
            environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] = marker;
            detector.CandidatePaths(ApplicationTriggerIds.AppInstalledSteam)
                .Should().Equal(marker);
            detector.Detect().Triggers.Should().Equal(ApplicationTriggerIds.AppInstalledSteam);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void ExhaustedTimeBudgetStopsAllProbing()
    {
        var root = TempRoot();
        try
        {
            var environment = new FakeEnvironment();
            environment.Variables[ApplicationInstallDetector.SteamPathOverrideVariable] =
                Directory.CreateDirectory(Path.Combine(root, "steam")).FullName;
            var detector = new ApplicationInstallDetector(
                environment,
                new FakePaths(root),
                new OverBudgetTimeProvider(Now),
                timeBudget: TimeSpan.FromMilliseconds(1));

            var result = detector.Detect();

            result.Triggers.Should().BeEmpty();
            result.Observations.Should().OnlyContain(
                observation => observation.Detail == "time-budget-exhausted");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void CancellationIsHonoredBeforeProbing()
    {
        var root = TempRoot();
        try
        {
            var detector = new ApplicationInstallDetector(
                new FakeEnvironment(),
                new FakePaths(root),
                new ManualTimeProvider(Now));
            using var cts = new CancellationTokenSource();
            cts.Cancel();

            Action detect = () => detector.Detect(ct: cts.Token);

            detect.Should().Throw<OperationCanceledException>();
        }
        finally
        {
            Delete(root);
        }
    }

    private static string TempRoot()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            "rook-app-detect-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Delete(string root)
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed class FakeEnvironment : IPlatformEnvironment
    {
        public Dictionary<string, string?> Variables { get; } = new(StringComparer.Ordinal);
        public Dictionary<Environment.SpecialFolder, string?> Folders { get; } = new();

        public bool IsWindows { get; init; }
        public bool IsLinux { get; init; }
        public string ExpandEnvironmentVariables(string value) => value;
        public string UserName => "test";

        public string? GetEnvironmentVariable(string name) =>
            Variables.TryGetValue(name, out var value) ? value : null;

        public string GetFolderPath(Environment.SpecialFolder folder) =>
            Folders.TryGetValue(folder, out var value) && value is not null
                ? value
                : string.Empty;
    }

    private sealed record FakePaths(string Home) : IPlatformPaths
    {
        public string DataHome => Path.Combine(Home, "data");
        public string ConfigHome => Path.Combine(Home, "config");
        public string CacheHome => Path.Combine(Home, "cache");
    }

    private sealed class ManualTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now += duration;
    }

    private sealed class OverBudgetTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private long _value;

        public override DateTimeOffset GetUtcNow() => now;

        public override long GetTimestamp() =>
            Interlocked.Add(ref _value, global::System.Diagnostics.Stopwatch.Frequency);
    }

    private sealed class EnvironmentScope : IDisposable
    {
        private readonly (string Name, string? Value)[] _previous;

        public EnvironmentScope(params (string Name, string? Value)[] values)
        {
            _previous = values
                .Select(value => (value.Name, Environment.GetEnvironmentVariable(value.Name)))
                .ToArray();
            foreach (var (name, value) in values)
                Environment.SetEnvironmentVariable(name, value);
        }

        public void Dispose()
        {
            foreach (var (name, value) in _previous)
                Environment.SetEnvironmentVariable(name, value);
        }
    }
}
