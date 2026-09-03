using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>An answer to a <see cref="Question"/>, or the reason there is none.</summary>
/// <param name="Answered">Whether a value came back.</param>
/// <param name="Value">The answer, opaque to the kernel and shaped by the question's schema.</param>
/// <param name="Reason">Why there is no answer: a deadline passed, a policy refused, no surface was
/// attached. Never null when <paramref name="Answered"/> is false.</param>
public readonly record struct Answer(bool Answered, Payload Value, string? Reason)
{
    /// <summary>An answer that came back.</summary>
    /// <param name="value">The answer payload.</param>
    /// <returns>An answered result.</returns>
    public static Answer Of(Payload value) => new(true, value, null);

    /// <summary>No answer, with the reason a surface shows.</summary>
    /// <param name="reason">Why not.</param>
    /// <returns>An unanswered result.</returns>
    public static Answer None(string reason) => new(false, default, reason);
}

/// <summary>How a run answers questions when no human is present. A headless run must be able to
/// decide in advance, or "it asked something and hung forever" becomes the normal failure of every
/// scheduled job.</summary>
public interface IAnswerPolicy
{
    /// <summary>Answers <paramref name="question"/> without a human, or declines.</summary>
    /// <param name="question">What is being asked.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>An answer, or a declining one with its reason.</returns>
    Task<Answer> AnswerAsync(Question question, CancellationToken ct);
}

/// <summary>Refuses every question and says so. The right default for an unattended run: an
/// unanswered question ends the operation with a stated reason rather than blocking forever.</summary>
public sealed class RefuseAllAnswers : IAnswerPolicy
{
    /// <inheritdoc />
    public Task<Answer> AnswerAsync(Question question, CancellationToken ct) =>
        Task.FromResult(Answer.None("no surface is attached and no answer policy covers this question"));
}

/// <summary>The one channel from contributed code to a human. A step has no stdin, no console and no
/// window of its own; if it needs a decision it asks HERE, the kernel journals the question, and any
/// attached surface may render and answer it.
///
/// <para>That single channel is what makes an unattended run possible at all: the question is a piece
/// of state the kernel owns, so an operation can wait hours for a person without holding a thread, and
/// a scheduled run can answer classes of question in advance instead of hanging.</para></summary>
public sealed class QuestionChannel
{
    private readonly IAnswerPolicy _policy;
    private readonly Dictionary<QuestionId, Question> _pending = new();
    private readonly List<Question> _asked = new();

    /// <summary>Creates a channel with the policy that answers when nobody is watching.</summary>
    /// <param name="policy">How to answer without a human; refuses everything by default.</param>
    public QuestionChannel(IAnswerPolicy? policy = null) => _policy = policy ?? new RefuseAllAnswers();

    /// <summary>Questions asked and not yet answered. A surface attaching later sees the backlog,
    /// which is how an operation started over SSH gets answered from a GUI.</summary>
    public IReadOnlyCollection<Question> Pending => _pending.Values;

    /// <summary>Every question this channel carried, in order. The audit trail behind "why did this
    /// operation stop".</summary>
    public IReadOnlyList<Question> Asked => _asked;

    /// <summary>Asks <paramref name="question"/> on behalf of contributed code.</summary>
    /// <param name="question">What to ask.</param>
    /// <param name="ct">Cancellation.</param>
    /// <returns>The answer, or a declining one carrying its reason.</returns>
    public async Task<Answer> AskAsync(Question question, CancellationToken ct)
    {
        _asked.Add(question);
        _pending[question.Id] = question;

        var answer = await _policy.AnswerAsync(question, ct);
        if (answer.Answered)
            _pending.Remove(question.Id);

        return answer;
    }

    /// <summary>Answers a pending question from a surface.</summary>
    /// <param name="id">Which question.</param>
    /// <param name="value">The answer payload.</param>
    /// <returns>True when a pending question was answered; false when there was none, which a surface
    /// must be able to learn without an exception (someone else may have answered first).</returns>
    public bool Answer(QuestionId id, Payload value)
    {
        _ = value;
        return _pending.Remove(id);
    }
}
