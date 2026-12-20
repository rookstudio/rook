namespace Re.Sandbox.Guest;

/// <summary>Base failure for a guest runtime operation that could not be completed.</summary>
public class GuestRuntimeException : Exception
{
    /// <summary>Creates a failure with a clear diagnostic message.</summary>
    public GuestRuntimeException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The host-supplied bootstrap document is missing, malformed or unsafe.</summary>
public sealed class GuestBootstrapException : GuestRuntimeException
{
    /// <summary>Creates a bootstrap failure.</summary>
    public GuestBootstrapException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>A host-call reply envelope is malformed or violates the bounded protocol.</summary>
public sealed class GuestHostProtocolException : GuestRuntimeException
{
    /// <summary>Creates a protocol failure.</summary>
    public GuestHostProtocolException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>A host-call operation returned a refusal or an invalid value.</summary>
public sealed class GuestHostCallException : GuestRuntimeException
{
    /// <summary>Creates a host-call failure.</summary>
    public GuestHostCallException(
        string operation,
        string errorCode,
        string errorMessage,
        Exception? inner = null)
        : base(
            $"Host call '{operation}' failed ({errorCode}): {errorMessage}",
            inner)
    {
        Operation = operation;
        ErrorCode = errorCode;
        ErrorMessage = errorMessage;
    }

    /// <summary>The operation token sent to the host transport.</summary>
    public string Operation { get; }

    /// <summary>The stable host refusal code.</summary>
    public string ErrorCode { get; }

    /// <summary>The bounded host refusal message.</summary>
    public string ErrorMessage { get; }
}

/// <summary>The module assembly could not be validated, constructed or activated.</summary>
public sealed class GuestModuleLoadException : GuestRuntimeException
{
    /// <summary>Creates a module load failure.</summary>
    public GuestModuleLoadException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}
