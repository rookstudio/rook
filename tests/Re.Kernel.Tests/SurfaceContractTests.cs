using FluentAssertions;
using Re.Kernel.Contracts;

namespace Re.Kernel.Tests;

/// <summary>Invariants 6 and 8 (docs/architecture.md §7.1): the only channel from contributed code to a
/// human is a <see cref="Question"/>, and the only way a surface changes the world is propose then
/// approve.</summary>
public class SurfaceContractTests
{
    private static StepEnvelope Step(string id, Reversibility reversibility) => new(
        new StepId(id),
        new[] { new Effect("fs", $"area/{id}", Write: true) },
        reversibility,
        Interruptible: true,
        new Payload("test/step@1", default));

    // ---- Invariant 6 ----

    [Fact]
    public async Task Inv06_AnUnansweredQuestionEndsWithAReasonRatherThanHanging()
    {
        // The default for an unattended run. A scheduled job that blocks forever on a prompt nobody
        // will see is the normal failure of every platform that treats asking as an afterthought.
        var channel = new QuestionChannel();
        var question = new Question(new QuestionId("q1"), new Payload("test/consent@1", default), Blocking: true);

        var answer = await channel.AskAsync(question, CancellationToken.None);

        answer.Answered.Should().BeFalse();
        answer.Reason.Should().NotBeNullOrWhiteSpace("a refusal must say why, or it is indistinguishable from a hang");
        channel.Pending.Should().ContainSingle("the question stays pending so a surface attaching later sees it");
    }

    [Fact]
    public async Task Inv06_APolicyCanAnswerWithoutAHuman()
    {
        var channel = new QuestionChannel(new AlwaysYes());
        var question = new Question(new QuestionId("q2"), new Payload("test/consent@1", default), Blocking: true);

        var answer = await channel.AskAsync(question, CancellationToken.None);

        answer.Answered.Should().BeTrue("headless runs must be able to decide in advance");
        channel.Pending.Should().BeEmpty();
    }

    [Fact]
    public async Task Inv06_AQuestionSurvivesForASurfaceThatAttachesLater()
    {
        // An operation started over SSH, answered from a GUI: the question is state the kernel owns,
        // not a prompt bound to whoever happened to start the run.
        var channel = new QuestionChannel();
        var id = new QuestionId("q3");
        await channel.AskAsync(new Question(id, new Payload("test/consent@1", default), Blocking: true),
            CancellationToken.None);

        channel.Answer(id, new Payload("test/answer@1", default)).Should().BeTrue();
        channel.Pending.Should().BeEmpty();

        channel.Answer(id, new Payload("test/answer@1", default)).Should().BeFalse(
            "answering twice is not an error: someone else may have answered first, and a surface " +
            "must be able to learn that without an exception");
    }

    [Fact]
    public void Inv06_TheChannelKeepsAnAuditTrail()
    {
        var channel = new QuestionChannel(new AlwaysYes());
        for (var i = 0; i < 3; i++)
            channel.AskAsync(
                new Question(new QuestionId($"a{i}"), new Payload("test/consent@1", default), false),
                CancellationToken.None).GetAwaiter().GetResult();

        channel.Asked.Should().HaveCount(3, "'why did this operation stop' is answered from the trail");
    }

    // ---- Invariant 8 ----

    [Fact]
    public void Inv08_AnIrreversibleStepGetsAStageOfItsOwn()
    {
        var proposal = new Proposal(new OperationId("op1"), new[]
        {
            Step("a", Reversibility.Compensable),
            Step("b", Reversibility.Compensable),
            Step("c", Reversibility.Irreversible),
            Step("d", Reversibility.Compensable),
        });

        proposal.Stages.Should().HaveCount(3);
        proposal.Stages[0].Steps.Select(s => s.Id.Value).Should().Equal("a", "b");
        proposal.Stages[0].Irreversible.Should().BeFalse();
        proposal.Stages[1].Steps.Select(s => s.Id.Value).Should().Equal("c");
        proposal.Stages[1].Irreversible.Should().BeTrue(
            "consent for something that cannot be undone is never bundled with work a user waves through");
        proposal.Stages[2].Steps.Select(s => s.Id.Value).Should().Equal("d");
    }

    [Fact]
    public void Inv08_NothingRunsUntilItsStageIsApproved()
    {
        var proposal = new Proposal(new OperationId("op2"), new[]
        {
            Step("a", Reversibility.Compensable),
            Step("b", Reversibility.Irreversible),
        });

        proposal.ApprovedSteps.Should().BeEmpty("proposing changes nothing by itself");

        // A partially approved proposal applies partially rather than being refused wholesale.
        proposal.Approve(0);
        proposal.ApprovedSteps.Select(s => s.Id.Value).Should().Equal(new[] { "a" });

        proposal.Approve(1);
        proposal.ApprovedSteps.Select(s => s.Id.Value).Should().Equal("a", "b");
    }

    [Fact]
    public void Inv08_TheKernelAuthorsTheConsentText()
    {
        var proposal = new Proposal(new OperationId("op3"), new[]
        {
            Step("a", Reversibility.Compensable),
            Step("b", Reversibility.Irreversible),
        });

        // Consent whose wording the asker controls is not consent: a plugin that wrote its own text
        // could describe an irreversible overwrite as a routine update.
        proposal.ConsentText(0).Should().Contain("reversible").And.NotContain("IRREVERSIBLE");
        proposal.ConsentText(1).Should().Contain("IRREVERSIBLE").And.Contain("cannot be undone");
        proposal.ConsentText(1).Should().Contain("write", "a person is told how much is being touched");
    }

    [Fact]
    public void Inv08_ApprovingAStageThatDoesNotExistIsRefused()
    {
        var proposal = new Proposal(new OperationId("op4"), new[] { Step("a", Reversibility.Compensable) });

        var approveGhost = () => proposal.Approve(7);

        approveGhost.Should().Throw<ArgumentOutOfRangeException>(
            "a surface cannot approve its way past the stages the kernel actually cut");
    }

    /// <summary>An answer policy for an unattended run that has decided in advance.</summary>
    private sealed class AlwaysYes : IAnswerPolicy
    {
        public Task<Answer> AnswerAsync(Question question, CancellationToken ct) =>
            Task.FromResult(Answer.Of(new Payload("test/answer@1", default)));
    }
}
