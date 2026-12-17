using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxCheckpointStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "rook-sandbox-checkpoint-tests",
        Guid.NewGuid().ToString("N"));

    public SandboxCheckpointStoreTests()
    {
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void CheckpointsAndContinuationsRoundTripWithLabelsAndSourceIdentity()
    {
        var path = Path.Combine(_directory, "checkpoints.json");
        var store = new SandboxFileCheckpointStore(path);
        var checkpoint = Checkpoint(
            "chk-1",
            operation: "write/step",
            sourceIdentity: "fixture:input",
            labels: SandboxFlowLabels.Private,
            sequence: 3,
            recordedAt: Now,
            expiresAt: Now.AddMinutes(10));
        var continuation = Continuation(
            "cont-1",
            "chk-1",
            labels: SandboxFlowLabels.Private,
            policyEpoch: 2,
            createdAt: Now.AddSeconds(5),
            expiresAt: Now.AddMinutes(5),
            operation: "write/step");
        var snapshot = new SandboxCheckpointSnapshot(
            new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal)
            {
                [checkpoint.Handle] = checkpoint,
            },
            new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal)
            {
                [continuation.Handle] = continuation,
            });

        store.Write(snapshot);
        var bytes = File.ReadAllBytes(path);
        var reloaded = new SandboxFileCheckpointStore(path).Read();

        var loadedCheckpoint = Assert.Single(reloaded.Checkpoints).Value;
        Assert.Equal(checkpoint, loadedCheckpoint);
        Assert.Equal(SandboxFlowLabels.Private, loadedCheckpoint.FlowLabels);
        Assert.Equal("fixture:input", loadedCheckpoint.SourceIdentity);
        Assert.Equal("write/step", loadedCheckpoint.Operation);

        var loadedContinuation = Assert.Single(reloaded.Continuations).Value;
        Assert.Equal(continuation, loadedContinuation);
        Assert.Equal(SandboxFlowLabels.Private, loadedContinuation.FlowLabels);
        Assert.False(loadedContinuation.Consumed);
        Assert.False(loadedContinuation.Revoked);

        store.Write(reloaded);
        Assert.Equal(bytes, File.ReadAllBytes(path));
    }

    [Fact]
    public void MissingFileIsEmptyAndWriteIsDeterministicAcrossOrdering()
    {
        var firstPath = Path.Combine(_directory, "first.json");
        var secondPath = Path.Combine(_directory, "second.json");
        var first = new SandboxFileCheckpointStore(firstPath);
        var second = new SandboxFileCheckpointStore(secondPath);

        var empty = first.Read();
        Assert.Empty(empty.Checkpoints);
        Assert.Empty(empty.Continuations);

        var a = Checkpoint("chk-a", recordedAt: Now, expiresAt: Now.AddMinutes(10));
        var b = Checkpoint("chk-b", recordedAt: Now, expiresAt: Now.AddMinutes(10));
        var forward = new SandboxCheckpointSnapshot(
            new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal)
            {
                [a.Handle] = a,
                [b.Handle] = b,
            },
            new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal));
        var reverse = new SandboxCheckpointSnapshot(
            new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal)
            {
                [b.Handle] = b,
                [a.Handle] = a,
            },
            new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal));

        first.Write(forward);
        second.Write(reverse);
        Assert.Equal(File.ReadAllBytes(firstPath), File.ReadAllBytes(secondPath));
    }

    [Fact]
    public void WriteRejectsInvalidCheckpointFieldsAndAccounting()
    {
        var store = new SandboxFileCheckpointStore(Path.Combine(_directory, "invalid-write.json"));
        var valid = Checkpoint("chk-valid", recordedAt: Now, expiresAt: Now.AddMinutes(10));

        AssertRejectedWrite(store, valid with { Sequence = 0 });
        AssertRejectedWrite(store, valid with { ContentDigest = "not-a-digest" });
        AssertRejectedWrite(store, valid with { PayloadBytes = -1 });
        AssertRejectedWrite(store, valid with { PayloadBytes = SandboxFileCheckpointStore.MaxPayloadBytes + 1 });
        AssertRejectedWrite(store, valid with { PolicyEpoch = 0 });
        AssertRejectedWrite(store, valid with { FlowLabels = SandboxFlowLabels.None });
        AssertRejectedWrite(store, valid with { FlowLabels = (SandboxFlowLabels)8 });
        AssertRejectedWrite(store, valid with { ExpiresAt = Now });
        AssertRejectedWrite(store, valid with { Handle = "bad handle" });
        AssertRejectedWrite(store, valid with { SourceIdentity = string.Empty });

        var mismatchedKey = new SandboxCheckpointSnapshot(
            new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal)
            {
                ["other"] = valid,
            },
            new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal));
        Assert.Throws<InvalidDataException>(() => store.Write(mismatchedKey));
        Assert.False(File.Exists(Path.Combine(_directory, "invalid-write.json")));
    }

    [Fact]
    public void WriteRejectsInvalidContinuationBindingScopeAndReplayLinks()
    {
        var store = new SandboxFileCheckpointStore(Path.Combine(_directory, "invalid-continuation.json"));
        var checkpoint = Checkpoint(
            "chk-parent",
            labels: SandboxFlowLabels.Private,
            policyEpoch: 2,
            recordedAt: Now,
            expiresAt: Now.AddMinutes(10));
        var continuation = Continuation(
            "cont-valid",
            "chk-parent",
            labels: SandboxFlowLabels.Private,
            policyEpoch: 2,
            createdAt: Now.AddSeconds(1),
            expiresAt: Now.AddMinutes(5));

        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { FlowLabels = SandboxFlowLabels.Public }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { Operation = "other/step" }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { SourceIdentity = "fixture:other" }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { Principal = "profile-a/other@1" }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { ProfileId = "other-profile" }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { InvocationId = checkpoint.InvocationId }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { SessionId = checkpoint.SessionId }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { PolicyEpoch = 1 }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { CreatedAt = Now.AddSeconds(-1) }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { ExpiresAt = Now.AddMinutes(11) }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { CheckpointHandle = "missing" }));
        AssertRejectedWrite(store, Snapshot(checkpoint, continuation with { Handle = checkpoint.Handle }));

        var duplicateFirst = Continuation(
            "cont-a",
            checkpoint.Handle,
            labels: SandboxFlowLabels.Private,
            policyEpoch: 2,
            createdAt: Now.AddSeconds(1),
            expiresAt: Now.AddMinutes(5));
        var duplicateSecond = duplicateFirst with { Handle = "cont-b" };
        var duplicateSnapshot = new SandboxCheckpointSnapshot(
            new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal)
            {
                [checkpoint.Handle] = checkpoint,
            },
            new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal)
            {
                [duplicateFirst.Handle] = duplicateFirst,
                [duplicateSecond.Handle] = duplicateSecond,
            });
        Assert.Throws<InvalidDataException>(() => store.Write(duplicateSnapshot));
    }

    [Fact]
    public void MalformedOrUnexpectedStoreDocumentsFailClosed()
    {
        var cases = new[]
        {
            "not json",
            "{\"schemaVersion\":2,\"checkpoints\":[],\"continuations\":[]}",
            "{\"schemaVersion\":1,\"checkpoints\":[]}",
            "{\"schemaVersion\":1,\"checkpoints\":[],\"continuations\":[],\"extra\":1}",
            "{\"schemaVersion\":1,\"checkpoints\":{},\"continuations\":[]}",
            "{\"schemaVersion\":1,\"checkpoints\":[{}],\"continuations\":[]}",
            "{\"schemaVersion\":1,\"checkpoints\":[{\"handle\":\"a\",\"handle\":\"b\"}],\"continuations\":[]}",
            "{\"schemaVersion\":1,\"checkpoints\":[],\"continuations\":[{\"handle\":\"c\"}]}",
        };
        for (var index = 0; index < cases.Length; index++)
        {
            var path = Path.Combine(_directory, $"bad-{index}.json");
            File.WriteAllText(path, cases[index]);
            Assert.Throws<InvalidDataException>(() => new SandboxFileCheckpointStore(path).Read());
        }
    }

    [Fact]
    public void ExistingCorruptionIsReturnedTypedOnReadAndWrongShapeOnWrite()
    {
        var path = Path.Combine(_directory, "corrupt.json");
        var store = new SandboxFileCheckpointStore(path);
        var checkpoint = Checkpoint("chk-corrupt");
        store.Write(Snapshot(checkpoint, continuation: null));

        var json = File.ReadAllText(path);
        File.WriteAllText(path, json.Replace(
            "\"contentDigest\":\"" + checkpoint.ContentDigest + "\"",
            "\"contentDigest\":\"bad\"",
            StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => store.Read());

        Assert.Throws<InvalidDataException>(
            () => store.Write(new SandboxCheckpointSnapshot(null!, new Dictionary<string, SandboxStoredContinuation>())));
    }

    private static void AssertRejectedWrite(
        SandboxFileCheckpointStore store,
        SandboxStoredCheckpoint checkpoint) =>
        Assert.Throws<InvalidDataException>(
            () => store.Write(Snapshot(checkpoint, continuation: null)));

    private static void AssertRejectedWrite(
        SandboxFileCheckpointStore store,
        SandboxCheckpointSnapshot snapshot) =>
        Assert.Throws<InvalidDataException>(() => store.Write(snapshot));

    private static SandboxCheckpointSnapshot Snapshot(
        SandboxStoredCheckpoint checkpoint,
        SandboxStoredContinuation? continuation) => new(
            new Dictionary<string, SandboxStoredCheckpoint>(StringComparer.Ordinal)
            {
                [checkpoint.Handle] = checkpoint,
            },
            continuation is null
                ? new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal)
                : new Dictionary<string, SandboxStoredContinuation>(StringComparer.Ordinal)
                {
                    [continuation.Handle] = continuation,
                });

    private static SandboxStoredCheckpoint Checkpoint(
        string handle,
        string operation = "worker.echo/step",
        string sourceIdentity = "fixture:input",
        SandboxFlowLabels? labels = null,
        int sequence = 1,
        long policyEpoch = 1,
        DateTimeOffset? recordedAt = null,
        DateTimeOffset? expiresAt = null) => new(
        handle,
        "inv-parent",
        "ses-parent",
        "profile-a/package-a@1",
        "linux-x64-managed",
        operation,
        sourceIdentity,
        sequence,
        Digest('a'),
        128,
        labels ?? SandboxFlowLabels.Public,
        policyEpoch,
        recordedAt ?? Now,
        expiresAt ?? Now.AddMinutes(10));

    private static SandboxStoredContinuation Continuation(
        string handle,
        string checkpointHandle,
        SandboxFlowLabels? labels = null,
        long policyEpoch = 1,
        DateTimeOffset? createdAt = null,
        DateTimeOffset? expiresAt = null,
        string operation = "worker.echo/step") => new(
        handle,
        checkpointHandle,
        "inv-child",
        "ses-child",
        "profile-a/package-a@1",
        "linux-x64-managed",
        operation,
        "fixture:input",
        labels ?? SandboxFlowLabels.Public,
        policyEpoch,
        createdAt ?? Now.AddSeconds(1),
        expiresAt ?? Now.AddMinutes(5),
        Consumed: false,
        Revoked: false);

    private static string Digest(char value) => new(value, 64);
}
