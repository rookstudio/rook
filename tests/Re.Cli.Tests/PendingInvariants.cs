using Re.Abi;

namespace Re.Cli.Tests;

/// <summary>Honest inventory of v0.2 CLI/host promises deliberately not fulfilled yet, kept
/// visible in test output (and greppable) rather than living only in a comment. Removing a
/// promise means removing the corresponding surface first.</summary>
public class PendingInvariants
{
    [Fact(Skip = "IPrompt stays a stub until a GUI layer lands: every intent throws NotSupportedException ('prompt is not available in v0.2'). The ExecutionContext already wires UnavailablePrompt into IExecutionContext.Prompt; rendering a demand channel is a GUI-slice decision.")]
    public void Prompt_IsInteractive() => Assert.Fail("not implemented");
}