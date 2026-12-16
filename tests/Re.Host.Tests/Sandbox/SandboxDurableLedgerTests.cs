using System.Text.Json;
using Re.Host.Sandbox;

namespace Re.Host.Tests.Sandbox;

public sealed class SandboxDurableLedgerTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly string _directory = Path.Combine(
        Path.GetTempPath(),
        "rook-sandbox-ledger-tests",
        Guid.NewGuid().ToString("N"));

    public SandboxDurableLedgerTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public void IntentSurvivesReloadAndRecoveryBecomesIndeterminateInBothStores()
    {
        var ledgerPath = Path.Combine(_directory, "ledger.json");
        var journalPath = Path.Combine(_directory, "journal.jsonl");
        var invocation = Invocation();
        var plan = Digest('a');
        var input = Digest('1');

        var first = new SandboxBroker(
            new SandboxFileOperationLedger(ledgerPath),
            new SandboxFileOperationJournal(journalPath));
        var ticket = Succeeded(first.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest("recover", "step-1", input, plan, ticket);
        var claimed = first.BeginOperation(invocation, request, Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        Assert.Equal(SandboxLedgerState.Intent, claimed.Value!.Entry.State);

        var reopenedLedger = new SandboxFileOperationLedger(ledgerPath);
        Assert.True(reopenedLedger.TryGetEntry("recover", "step-1", out var stored));
        Assert.Equal(SandboxLedgerState.Intent, stored.State);
        var reopenedJournal = new SandboxFileOperationJournal(journalPath);
        Assert.Equal(SandboxJournalKind.Intent, Assert.Single(reopenedJournal.ReadAll()).Kind);

        var second = new SandboxBroker(reopenedLedger, reopenedJournal);
        var recovered = second.RecoverLedger(Now.AddSeconds(5));
        Assert.Equal(SandboxLedgerState.Indeterminate, Assert.Single(recovered).State);
        var journal = reopenedJournal.ReadAll();
        Assert.Equal(
            new[] { SandboxJournalKind.Intent, SandboxJournalKind.Indeterminate },
            journal.Select(record => record.Kind));

        var duplicate = second.BeginOperation(invocation, request, Now.AddSeconds(6));
        Assert.True(duplicate.Succeeded, duplicate.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, duplicate.Value!.Kind);
        Assert.Equal(SandboxLedgerState.Indeterminate, duplicate.Value.Entry.State);
        Assert.Equal(2, new SandboxFileOperationJournal(journalPath).ReadAll().Count);
    }

    [Fact]
    public void SuccessSurvivesReloadAndBlocksChangedReuse()
    {
        var ledgerPath = Path.Combine(_directory, "ledger.json");
        var journalPath = Path.Combine(_directory, "journal.jsonl");
        var invocation = Invocation();
        var plan = Digest('b');
        var input = Digest('2');
        var first = new SandboxBroker(
            new SandboxFileOperationLedger(ledgerPath),
            new SandboxFileOperationJournal(journalPath));
        var ticket = Succeeded(first.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var request = new SandboxOperationRequest("write", "step-1", input, plan, ticket);
        var claimed = first.BeginOperation(invocation, request, Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        var completed = first.CompleteOperation(claimed.Value!, Now.AddSeconds(1));
        Assert.True(completed.Succeeded, completed.Refusal?.Code);
        Assert.Equal(SandboxLedgerState.Success, completed.Value!.State);
        var journal = new SandboxFileOperationJournal(journalPath).ReadAll();
        Assert.Equal(
            new[] { SandboxJournalKind.Intent, SandboxJournalKind.Success },
            journal.Select(record => record.Kind));

        var second = new SandboxBroker(new SandboxFileOperationLedger(ledgerPath));
        Assert.True(second.TryGetLedgerEntry("write", "step-1", out var stored));
        Assert.Equal(SandboxLedgerState.Success, stored.State);
        var duplicate = second.BeginOperation(invocation, request, Now.AddSeconds(2));
        Assert.True(duplicate.Succeeded, duplicate.Refusal?.Code);
        Assert.Equal(SandboxOperationClaimKind.Existing, duplicate.Value!.Kind);

        var changed = second.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-1", Digest('3'), plan, ticket),
            Now.AddSeconds(2));
        Assert.False(changed.Succeeded);
        Assert.Equal(SandboxRefusalCodes.LedgerReuse, changed.Refusal!.Code);
    }

    [Fact]
    public void DurablePolicyEpochIsSharedAcrossBrokersAndInvalidatesOldInvocation()
    {
        var epochPath = Path.Combine(_directory, "policy-epoch.json");
        var firstStore = new SandboxFilePolicyEpochStore(epochPath);
        var first = new SandboxBroker(policyEpochStore: firstStore);
        var second = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        Assert.Equal(1, first.PolicyEpoch);
        Assert.Equal(1, second.PolicyEpoch);

        Assert.Equal(2, first.AdvancePolicyEpoch());
        Assert.Equal(2, new SandboxFilePolicyEpochStore(epochPath).Read());
        Assert.Equal(3, second.AdvancePolicyEpoch());
        Assert.Equal(3, new SandboxFilePolicyEpochStore(epochPath).Read());
        var third = new SandboxBroker(
            policyEpochStore: new SandboxFilePolicyEpochStore(epochPath));
        Assert.Equal(3, third.PolicyEpoch);
        var stale = first.EvaluateAuthority(
            Invocation(),
            Authority(),
            "worker.echo",
            "fixture:input",
            Now);
        Assert.False(stale.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, stale.Refusal!.Code);
    }

    [Fact]
    public void DurablePolicyEpochRefusesMalformedStateAndBusyLock()
    {
        var epochPath = Path.Combine(_directory, "policy-epoch.json");
        File.WriteAllText(epochPath, "{\"schemaVersion\":1,\"policyEpoch\":0}");
        Assert.Throws<InvalidDataException>(() => new SandboxFilePolicyEpochStore(epochPath));

        File.Delete(epochPath);
        var store = new SandboxFilePolicyEpochStore(epochPath);
        using var held = new FileStream(
            epochPath + ".lock",
            FileMode.OpenOrCreate,
            FileAccess.ReadWrite,
            FileShare.None);
        Assert.Throws<IOException>(() => store.Advance());
        held.Dispose();
        Assert.Equal(2, store.Advance());
    }

    [Fact]
    public void CompletingAClaimAfterPolicyEpochChangeCannotRecordSuccess()
    {
        var journal = new SandboxInMemoryOperationJournal();
        var broker = new SandboxBroker(journal: journal);
        var invocation = Invocation();
        var plan = Digest('c');
        var ticket = Succeeded(broker.IssueApprovalTicket(invocation, plan, Now, TimeSpan.FromSeconds(60)));
        var claimed = broker.BeginOperation(
            invocation,
            new SandboxOperationRequest("write", "step-epoch", Digest('7'), plan, ticket),
            Now);
        Assert.True(claimed.Succeeded, claimed.Refusal?.Code);
        broker.AdvancePolicyEpoch();

        var completed = broker.CompleteOperation(claimed.Value!, Now.AddSeconds(1));
        Assert.False(completed.Succeeded);
        Assert.Equal(SandboxRefusalCodes.PolicyEpoch, completed.Refusal!.Code);
        Assert.True(broker.TryGetLedgerEntry("write", "step-epoch", out var stored));
        Assert.Equal(SandboxLedgerState.Indeterminate, stored.State);
        Assert.Equal(SandboxJournalKind.Indeterminate, journal.Records[^1].Kind);
    }

    [Fact]
    public void MalformedLedgerFailsClosed()
    {
        var path = Path.Combine(_directory, "ledger.json");
        File.WriteAllText(path, "{\"schemaVersion\":1,\"entries\":[],\"bindings\":[]}");
        Assert.False(new SandboxFileOperationLedger(path).TryGetBinding("write", out _));

        File.WriteAllText(path, "{not json");
        Assert.ThrowsAny<JsonException>(() => new SandboxFileOperationLedger(path));

        File.WriteAllText(
            path,
            "{\"schemaVersion\":1,\"entries\":[{\"operation\":\"x\",\"step\":\"s\","
            + "\"inputDigest\":\"" + Digest('1') + "\",\"planDigest\":\"" + Digest('2')
            + "\",\"ticketId\":\"t\",\"principal\":\"p\",\"invocationId\":\"i\","
            + "\"policyEpoch\":1,\"state\":\"intent\"}],\"bindings\":[]}");
        Assert.Throws<InvalidDataException>(() => new SandboxFileOperationLedger(path));
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    private static T Succeeded<T>(SandboxBrokerResult<T> result) where T : class
    {
        Assert.True(result.Succeeded, result.Refusal?.Code);
        Assert.NotNull(result.Value);
        return result.Value!;
    }

    private static SandboxInvocationBinding Invocation() => new(
        "inv-1",
        "ses-1",
        "profile-a/package-a@1",
        "linux-x64-managed",
        1);

    private static SandboxAuthorityLayers Authority() => new(
        SandboxScope.Allowed(new[] { "worker.echo" }, new[] { "fixture:input" }),
        SandboxScope.Allowed(new[] { "worker.echo" }, new[] { "fixture:input" }),
        SandboxScope.Allowed(new[] { "worker.echo" }, new[] { "fixture:input" }),
        SandboxScope.Allowed(new[] { "worker.echo" }, new[] { "fixture:input" }));

    private static string Digest(char value) => new(value, 64);
}
