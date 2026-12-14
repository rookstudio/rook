# FR-0149: Argument control was dropped from command declarations

- **Status:** fixed
- **Severity:** p2
- **Area:** sdk/commands
- **Found:** 2026-12-15
- **Fixed:** 2026-12-15
- **Guard:** test: rook/tests/Re.Cli.Tests/CompletionTests.cs
- **Source:** `rook/src/Re.Host/CommandDeclarationBuilder.cs`

## Symptom

A module command that declared `[Argument(..., Control = ParamControl.File)]` or
`ParamControl.Directory` exposed a plain text control to the host. The CLI adapter therefore had no
file or directory completion hint to translate into Respect's built-in shell directives, even
though option controls were preserved.

## Cause

`CommandDeclarationBuilder.BindArgument` constructed `ParamDeclaration` without passing
`argument.Control`. Option flags and surface controls carried the field, so the omission only
affected positional arguments and escaped the binding tests because none of them asserted the
declaration's control metadata.

## Resolution

`BindArgument` now copies `argument.Control` into `ParamDeclaration`. `RespectAdapter` maps
`ParamControl.File` and `ParamControl.Directory` to `CompletionHint` kinds `File` and `Directory`
when no explicit completer is declared, so Respect's completion protocol emits the standard file or
directory directive.

## Prevention

`CompletionTests.Complete_FileAndDirectoryControlsBecomeRespectCompletionDirectives` builds a
command with a directory argument and a file option through the real declaration builder and
asserts the `directories` and `files` directives in the Respect completion trailer.
