using Re.Kernel.Contracts;

namespace Re.Kernel;

/// <summary>An answer to a <see cref="Question"/>, or the reason there is none.</summary>
/// <param name="Answered">Whether a value came back.</param>
/// <param name="Value">The answer, opaque to the kernel and shaped by the question's schema.</param>
/// <param name="Reason">Why there is no answer; never null when <paramref name="Answered"/> is false.</param>
public readonly record struct Answer(bool Answered, Payload Value, string? Reason)
{
    /// <summary>An answer that came back.</summary>
    public static Answer Of(Payload value) => new(true, value, null);

    /// <summary>No answer, with the reason a surface shows.</summary>
    public static Answer None(string reason) => new(false, default, reason);
}

/// <summary>How a run answers questions when no human is present, so a headless run decides in advance instead of hanging.</summary>
public interface IAnswerPolicy
{
    /// <summary>Answers <paramref name="question"/> without a human, or declines.</summary>
    Task<Answer> AnswerAsync(Question question, CancellationToken ct);
}

/// <summary>Refuses every question and says so; an unanswered question ends the operation with a stated reason rather than blocking forever.</summary>
public sealed class RefuseAllAnswers : IAnswerPolicy
{
    /// <inheritdoc />
    public Task<Answer> AnswerAsync(Question question, CancellationToken ct) =>
        Task.FromResult(Answer.None("no surface is attached and no answer policy covers this question"));
}

/// <summary>The one channel from contributed code to a human; questions are kernel-owned state, so a run can wait without holding a thread and an unattended run can answer in advance.</summary>
public sealed class QuestionChannel
{
    private readonly IAnswerPolicy _policy;
    private readonly Dictionary<QuestionId, Question> _pending = new();
    private readonly List<Question> _asked = new();

    /// <summary>Creates a channel with the policy that answers when nobody is watching.</summary>
    public QuestionChannel(IAnswerPolicy? policy = null) => _policy = policy ?? new RefuseAllAnswers();

    /// <summary>Questions asked and not yet answered; a late-attached surface sees the backlog.</summary>
    public IReadOnlyCollection<Question> Pending => _pending.Values;

    /// <summary>Every question this channel carried, in order.</summary>
    public IReadOnlyList<Question> Asked => _asked;

    /// <summary>Asks <paramref name="question"/> on behalf of contributed code.</summary>
    public async Task<Answer> AskAsync(Question question, CancellationToken ct)
    {
        _asked.Add(question);
        _pending[question.Id] = question;

        var answer = await _policy.AnswerAsync(question, ct);
        if (answer.Answered)
            _pending.Remove(question.Id);

        return answer;
    }

    /// <summary>Answers a pending question from a surface; false means none was pending (someone else may have answered first), not an error.</summary>
    public bool Answer(QuestionId id, Payload value)
    {
        _ = value;
        return _pending.Remove(id);
    }
}
