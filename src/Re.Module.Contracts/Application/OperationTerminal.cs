using Re.Application;

namespace Re.Application.Operations;

/// <summary>The terminal a submitted operation reaches, carried back to whoever awaits it and, when
/// the operation never published a terminal progress snapshot of its own, used to synthesize one so
/// every attached view still ends.</summary>
public sealed record OperationTerminal(OperationStatus Status, string? Summary = null);
