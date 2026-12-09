# Releasing Rook

## NuGet publication is explicit

No launcher, module or registry release publishes NuGet. The only publisher is
`.github/workflows/sdk-release.yml`, and it has three independent gates:

1. the repository variable `NUGET_PUBLISH_APPROVED` must be exactly `true`; the approval job
   refuses otherwise;
2. until the platform release is explicitly approved, the only allowed package version is
   `0.1.0-pre` or `0.1.0-pre.N`; stable versions require `PLATFORM_RELEASED=true`;
3. the publish job uses the protected `production` environment, which requires a reviewer.

A `sdk-v*` tag or a manual dispatch is therefore not enough. For a pre-stabilization
`0.1.0-pre` publish, set only the first variable; for a stable platform release, set both. Delete
them immediately after the release:

```bash
# Pre-stabilization (0.1.0-pre / 0.1.0-pre.N):
gh variable set NUGET_PUBLISH_APPROVED --repo rookstudio/rook --body true

# Stable platform release only:
gh variable set PLATFORM_RELEASED --repo rookstudio/rook --body true

gh variable delete NUGET_PUBLISH_APPROVED PLATFORM_RELEASED --repo rookstudio/rook
```

The `approval` job runs before the protected environment and before `publish-sdk.sh`; a tag by
itself fails the release. `scripts/check-nuget-approval.sh` (part of the gate) fails if either guard
is removed or if another workflow starts calling `publish-sdk.sh`.

## Retired NuGet versions

`Re.Module.Sdk` and `Re.Module.Contracts` versions `1.0.0`, `1.1.0` and `2.0.0` were unlisted and
deprecated on 2026-12-10. Exact versions remain restorable by a pinned consumer, but they are not
searchable or selected by floating ranges and cannot be republished. Before stabilization, the
active NuGet line is `0.1.0-pre` (or `0.1.0-pre.N`).

A deliberate clean-start reset is a separate, destructive operation. Use the
[release reset runbook](../workspace/release-reset.md) and its read-only preflight; do not
reuse an already-published NuGet version.

Two independent release lines exist:

| Line | Tag | Workflow | Artifacts |
|---|---|---|---|
| Launcher | `vX.Y.Z` | `.github/workflows/release.yml` | `rl-linux-x64.tar.gz`, Linux desktop archive, `SHA256SUMS`, `update.json` |
| Module SDK | `sdk-vX.Y.Z` | `.github/workflows/sdk-release.yml` | `Re.Module.Contracts` and `Re.Module.Sdk` NuGet packages |

The launcher release is a tag-triggered release; do not upload a hand-built archive and call it a
release. The workflow checks out current `main` of `rook-core` and `Respect.CommandLine` — the
same train CI tests — runs `./gate.sh` on the tagged commit, signs the checksums, writes the signed
update manifest, and creates one immutable GitHub release. The `rook-core` and
`Respect.CommandLine` commits are recorded as `core_commit=` / `respect_commit=` in
`artifacts/BUILD-STAMP`, which travels with the release assets.

## Launcher release

`scripts/release.sh prepare` writes every version carrier — `Directory.Build.props`,
`apps/desktop/pubspec.yaml`, `daemon/Cargo.toml`/`Cargo.lock`, `apps/desktop/lib/src/version.dart`
and the Windows `Runner.rc` — and then re-runs the same consistency check as the gate. Commit all
of them together:

```bash
cd rook
scripts/release.sh check
scripts/release.sh prepare 1.1.0
git diff -- Directory.Build.props apps/desktop daemon
git add Directory.Build.props apps/desktop daemon
git commit -m "chore(release): prepare v1.1.0"
scripts/release.sh tag --push
```

`scripts/release.sh tag` refuses a dirty tree or an existing tag. The `UPDATE_SIGNING_KEY` and
`MODULE_SIGNING_KEY` secrets must contain the ECDSA P-256 private keys whose public halves are
embedded in `OfficialTrust`; the launcher release workflow checks both public-half SHA-256 values
before it builds.
A release without them is intentionally refused; the gate can still run unsigned on a development
machine. The tag-triggered `rook-registry` path uses `REGISTRY_SIGNING_KEY`, which also signs the
relay documents by default, and verifies the pre-signed `revocations.json`; only the manual path
signs revocations with the offline revocation key. The manual registry script remains available
for an offline release.

## Key custody and CI-only signing

The update, module and registry keys are never developer-held release tools: they exist only as
release-environment secrets, and official release signing runs only in tag-triggered workflows.
The launcher workflow validates both keys against its anchors; the registry workflow validates
`REGISTRY_SIGNING_KEY` against the checked-in public key. The `rook-modules` release workflow only
checks that `MODULE_SIGNING_KEY` is present and does not compare it with the module anchor (process
gap). Revocation documents are signed manually with the offline revocation key. A local `./gate.sh`
stays unsigned unless a key is explicitly provided. The custody policy, role table,
rotation/revocation runbook, withdrawal rules and operator checklist are in
[key-custody.md](key-custody.md).

Release notes may be committed at `.github/release-notes/vX.Y.Z.md`. Without that file the workflow
uses the release title as the manifest note.

The published assets are:

```text
rl-linux-x64.tar.gz
rl-linux-x64.tar.gz.sha256
rook-desktop-linux-x64.tar.gz
rook-desktop-linux-x64.tar.gz.sha256
SHA256SUMS
SHA256SUMS.sig
update.json
update.json.sig
BUILD-STAMP
```

`SHA256SUMS` is signed before `update.json` is built. `update.json` names the CLI archive **and its
SHA-256**, plus an optional `desktop` object naming the desktop archive and digest when
`artifacts/rook-desktop-linux-x64.tar.gz` exists. The update service verifies the manifest digest,
the signed sums and the archive before it extracts anything, then runs the staged `rl --version`
before the atomic swap. The stable update source is:

```text
https://github.com/rookstudio/rook/releases/latest/download/update.json
```

The stable source serves the signed manifest for the published launcher. Before the first release the URL was absent
and `rl update check` reported a non-verified, unavailable result rather than pretending an update
existed.

## Version line

The launcher, SDK and official modules start their public line at `1.0.0`. Earlier `2.x` numbers
were temporary development labels and are not preserved as a compatibility line. All version
carriers are updated together with `scripts/release.sh prepare`; registry and module manifests are
reset in the same pass.

## SDK release

The SDK packages have their own version and tag:

```bash
scripts/pack-sdk.sh 1.0.0
scripts/check-sdk-template.sh
scripts/release.sh sdk-tag --push   # publishes through .github/workflows/sdk-release.yml
# or publish locally:
scripts/publish-sdk.sh 1.0.0
```

The GitHub SDK workflow uses **NuGet Trusted Publishing**; it does not store a long-lived
`NUGET_API_KEY`. On nuget.org, add a Trusted Publishing policy for the account or organization that
owns the packages with repository owner `rookstudio`, repository `rook`, and workflow file
`sdk-release.yml`. Then store the NuGet profile name (not the email address) as the repository
secret `NUGET_USER`. If the policy names an Environment, the workflow job must use the same one;
the current workflow uses `production`. `NuGet/login@v1` exchanges the GitHub OIDC token for a
one-hour key immediately before the push. `NUGET_SOURCE` defaults to NuGet.org. A local
`scripts/publish-sdk.sh` invocation still accepts `NUGET_API_KEY`; that key is not used by the
GitHub workflow.

`.github/workflows/sdk-release.yml` runs the gate, packs both packages and publishes them.
`Re.Module.Contracts` and `Re.Module.Sdk` must carry the same released version. `Re.Module.Testing`
remains a source/project-reference test host, not a NuGet package; external authors use
`ModuleConformance` unless they add that project reference.

## Verification before publication

The gate already checks the package consumer and the package-only scaffold. The release workflow
adds the following checks:

```bash
./gate.sh
./scripts/release-checksums.sh artifacts
./scripts/sign-release.sh artifacts "$RL_UPDATE_SIGNING_KEY"
./scripts/build-update-manifest.sh "$VERSION" stable "Rook $VERSION" rl-linux-x64.tar.gz
./scripts/check-linux-package.sh artifacts/rl-linux-x64.tar.gz
```

For a real release, install the published archive into a fresh XDG root, run `rl update check`, then
verify the next release with `rl update apply` and a daemon restart. Install the desktop bundle once
with `scripts/install-desktop.sh`, then verify `rl update desktop check/apply/rollback`; the Flutter
window and packaged `run.sh` still need a clean VM. Windows and macOS are unverified until their
native workflow runs.
