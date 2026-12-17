using System.Text.Json.Serialization;
using Re.Product.Api;

namespace Re.Daemon.Protocol;

/// <summary>Stream control frame payload union, correlated by the server-assigned stream id.
/// <see cref="StreamEnd"/> and <see cref="StreamError"/> end a server stream; a client sends
/// <see cref="StreamCancel"/> to stop tailing without cancelling the operation.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(StreamEnd), "end")]
[JsonDerivedType(typeof(StreamError), "error")]
[JsonDerivedType(typeof(StreamCancel), "cancel")]
public abstract record DaemonStreamControl;

/// <summary>The stream ended normally.</summary>
public sealed record StreamEnd() : DaemonStreamControl;

/// <summary>The stream ended with a typed error, such as resync required or overload.</summary>
public sealed record StreamError([property: JsonRequired] ApiError Error) : DaemonStreamControl;

/// <summary>The client stops tailing the stream.</summary>
public sealed record StreamCancel() : DaemonStreamControl;
