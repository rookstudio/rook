namespace Re.Abi;

/// <summary>Outcome of a hook invocation. Sealed variants: continue, replace the value, or veto
/// with a code and message.</summary>
public abstract record HookResult<T>
{
    private HookResult() { }

    /// <summary>Continue with the current value.</summary>
    public sealed record Continue() : HookResult<T>;

    /// <summary>Replace the value with <paramref name="Value"/>.</summary>
    public sealed record Replace(T Value) : HookResult<T>;

    /// <summary>Reject the operation with <paramref name="Code"/> and <paramref name="Message"/>.</summary>
    public sealed record Veto(string Code, string Message) : HookResult<T>;
}

/// <summary>A hook is an ordinary contribution to an extension point; its ordering and veto
/// semantics come from the point's policy, not the hook itself.</summary>
public interface IHook<T>
{
    /// <summary>Invokes the hook against <paramref name="input"/>.</summary>
    ValueTask<HookResult<T>> InvokeAsync(T input, IExecutionContext context, CancellationToken ct);
}