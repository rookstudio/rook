; Shipped analyzer releases. One table per release; a rule ID never changes meaning.
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

## Release 0.1.0

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
ROOK1001 | Rook.Module | Error | Command type registered through AddCommand lacks [Command].
ROOK1002 | Rook.Module | Error | Command id fails the host CommandIdRules grammar.
ROOK1010 | Rook.Module | Error | ILauncherModule implementation lacks a matching assembly contract stamp.
