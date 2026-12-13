# FR-0130: Terminal output could change a quoted command

- **Status:** fixed
- **Severity:** p2
- **Area:** launcher/cli
- **Found:** 2026-12-13
- **Fixed:** 2026-12-13
- **Guard:** test: rook/tests/Re.Cli.Tests/RichRendererTests.cs
- **Guard:** test: rook/tests/Re.Cli.Tests/LauncherHomeBrandTests.cs
- **Source:** `rook/src/Re.Cli.UiKit/WrappedText.cs` and `rook/src/Re.Cli.App/GuideMasthead.cs`

## Symptom

Two spaces inside a quoted profile name became one in a suggested command. A long Unicode token
could break between surrogate halves. The home mark also painted the desktop tile behind the logo.

## Cause

Text layout reconstructed words from non-empty tokens and measured individual UTF-16 code units.
The home screen reused a raster of the whole application icon. Tests checked the page width and
the presence of pixels but missed changes to literal text and background colours.

## Resolution

Keep fitting lines verbatim and split long lines at text element boundaries. Draw the terminal
monogram with foreground blocks.

## Prevention

`NextKeepsLiteralSpacesAndLongTokensKeepUnicodeTextElements` checks the quoted command and wrapped
Unicode token. `TheMarkUsesForegroundOnlyAndEndsBeforeTheMenu` checks the foreground accent, the
absence of background paint and the mark's height.
