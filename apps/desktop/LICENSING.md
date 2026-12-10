# Desktop licensing

`apps/desktop` is licensed GPL-3.0-only, not MPL-2.0. The GPL-3.0-only `prism_ui` submodule in
`plugins/prism_ui` is compiled into the desktop bundle, so the combined work is distributed under
GPL-3.0-only. The full text is in [`LICENSE`](LICENSE).

The rest of the repository is MPL-2.0, with Apache-2.0 for the module contract package; see
[`../../LICENSING.md`](../../LICENSING.md).

Replacing `prism_ui` with a non-GPL dependency would allow this directory to move to MPL-2.0.
