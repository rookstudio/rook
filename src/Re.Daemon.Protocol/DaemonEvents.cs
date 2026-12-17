using System.Text.Json.Serialization;
using Re.Product.Api;

namespace Re.Daemon.Protocol;

/// <summary>Event frame payload union. The frame correlation id is the server-assigned stream id;
/// the two derived records keep operation events and state events distinct on the wire.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(OperationStreamEvent), "operation")]
[JsonDerivedType(typeof(StateStreamEvent), "state")]
public abstract record DaemonStreamEvent;

/// <summary>One operation event on an operation watch stream.</summary>
public sealed record OperationStreamEvent(
    [property: JsonRequired] OperationEvent Event) : DaemonStreamEvent;

/// <summary>One state event on a state watch stream.</summary>
public sealed record StateStreamEvent([property: JsonRequired] StateEvent Event) : DaemonStreamEvent;
