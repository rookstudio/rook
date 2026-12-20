# Releasing Rook

Status: current · Owner: rook · Read next: [key-custody.md](key-custody.md)

## NuGet publication policy

No launcher, module or registry release publishes NuGet. The only publisher is
`.github/workflows/sdk-release.yml`.

Prereleases below the `1.0.1` platform line (`0.x-pre`, `1.0.0-pre`, `1.0.1-pre`) are allowed
unattended. A matching `sdk-v*` tag is enough; there is no approval variable and no reviewer gate
for them. This is the intended pre-stabilization path.

Stable versions, including `1.0.1`, require both repository variables:

1. `NUGET_PUBLISH_APPROVED=true`
2. `PLATFORM_RELEASED=true`

The publish job uses the `production` environment for Trusted Publishing; it has no required
reviewer because prereleases run unattended. The stable variables are the explicit release gate.
Set them only on an explicit platform-release decision, and delete them immediately after:

```bash
gh variable set NUGET_PUBLISH_APPROVED --repo rookstudio/rook --body true
gh variable set PLATFORM_RELEASED --repo rookstudio/rook --body true
gh variable delete NUGET_PUBLISH_APPROVED PLATFORM_RELEASED --repo rookstudio/rook
```

The approval job runs before `publish-sdk.sh`; `scripts/check-nuget-approval.sh` (part of the gate)
fails if the prerelease boundary or either stable variable guard is removed.

A deliberate clean-start reset is a separate, destructive operation. Use the
[release reset runbook](../workspace/history/release-reset.md) and its read-only preflight; do not
reuse an already-published NuGet version.

Two independent release lines exist:

| Line | Tag | Workflow | Artifacts |
|---|---|---|---|
| Launcher | `vX.Y.Z` | `.github/workflows/release.yml` | `rl-linux-x64.tar.gz`, `SHA256SUMS`, `update.json` |
| Module SDK | `sdk-vX.Y.Z` | `.github/workflows/sdk-release.yml` | `Re.Module.Contracts`, `Re.Module.Sdk` and `Re.Module.Testing` NuGet packages |

The launcher release is a tag-triggered release; do not upload a hand-built archive and call it a
release. The workflow checks out `rook-core` and the sibling module/game repositories used by the
gate, runs `./gate.sh` on the tagged commit, signs the checksums, writes the signed update
manifest, and creates one immutable GitHub release. The `rook-core` commit and the pinned
`Respect.CommandLine` package version are recorded as `core_commit=` / `respect_version=` in
`artifacts/BUILD-STAMP`, which travels with the release assets.

## Launcher release

`scripts/release.sh prepare` updates the launcher version carrier in `Directory.Build.props` and
then re-runs the same consistency check as the gate. Commit it:

```bash
cd rook
scripts/release.sh check
scripts/release.sh prepare 0.1.1-pre
git diff -- Directory.Build.props
git add Directory.Build.props
git commit -m "chore(release): prepare v0.1.1-pre"
scripts/release.sh tag --push
```

`scripts/release.sh tag` refuses a dirty tree or an existing tag. The `UPDATE_SIGNING_KEY` and
`MODULE_SIGNING_KEY` secrets must contain the ECDSA P-256 private keys whose public halves are
embedded in `OfficialTrust`; the launcher release workflow checks both public-half SHA-256 values
before it builds.
A release without them is intentionally refused; the gate can still run unsigned on a development
machine. The tag-triggered `rook-registry` path uses `REGISTRY_SIGNING_KEY`, which also signs the
relay documents by default, and verifies the pre-signed `revocations.json`; only the manual path
signs revocations with the offline revocation key. It also consumes `UPDATE_SIGNING_KEY` (and
during an update-anchor rotation `UPDATE_PREVIOUS_SIGNING_KEY` plus
`UPDATE_PREVIOUS_ANCHOR_SHA256`) to build and sign `official-addons/<channel>/<rid>/inventory.v1.json`
with its detached `.sig`/`.sig.next` for `linux-x64` by default; the workflow checks the update
key against the anchor compiled in `rook/src/Re.LauncherHost/OfficialTrust.cs` and publishes the
feed beside the index, child registries and recipe packs. Other RIDs are published with an
explicit `--official-addons-rid` and selected on clients with `RL_OFFICIAL_ADDONS_URL`. The
manual registry script remains available for an offline release.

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
SHA256SUMS
SHA256SUMS.sig
update.json
update.json.sig
BUILD-STAMP
```

`SHA256SUMS` is signed before `update.json` is built. `update.json` names the CLI archive **and its
SHA-256**; the format also permits an optional `desktop` object for a separately packaged desktop
bundle, but no desktop client is packaged in this tree yet. The update service verifies the manifest
digest, the signed sums and the archive before it extracts anything, then runs the staged
`rl --version` before the atomic swap. The stable update source is:

```text
https://github.com/rookstudio/rook/releases/latest/download/update.json
```

The stable source serves the signed manifest for the published launcher. Before the first release the URL was absent
and `rl update check` reported a non-verified, unavailable result rather than pretending an update
existed.

## Version line

The launcher uses the current pre-stabilization version `0.2.0-pre`; the SDK package line and
official module manifests remain on `0.1.0-pre`. `scripts/release.sh prepare` updates the launcher
version carrier only; registry and module manifests are a separate staging step.

## SDK release

The SDK packages have their own version and tag:

```bash
scripts/pack-sdk.sh 0.1.0-pre
scripts/check-sdk-template.sh
scripts/release.sh sdk-tag --push   # publishes through .github/workflows/sdk-release.yml
# or publish locally:
scripts/publish-sdk.sh 0.1.0-pre
```

The GitHub SDK workflow uses **NuGet Trusted Publishing**; it does not store a long-lived
`NUGET_API_KEY`. On nuget.org, add a Trusted Publishing policy for the account or organization that
owns the packages with repository owner `rookstudio`, repository `rook`, and workflow file
`sdk-release.yml`. Then store the NuGet profile name (not the email address) as the repository
secret `NUGET_USER`. If the policy names an Environment, the workflow job must use the same one;
the current workflow uses the dedicated `nuget-production` environment so unattended SDK
publishing never shares the signing `production` environment. `NuGet/login@v1` exchanges the GitHub OIDC token for a
one-hour key immediately before the push. `NUGET_SOURCE` defaults to NuGet.org. A local
`scripts/publish-sdk.sh` invocation still accepts `NUGET_API_KEY`; that key is not used by the
GitHub workflow.

`.github/workflows/sdk-release.yml` runs the gate, packs all four packages and publishes them.
`Re.Module.Contracts`, `Re.Module.Sdk`, `Re.Module.Testing` and `Re.Module.Analyzers` must carry the
same released version.
The testing package carries the CLI/test-host closure the SDK does not bundle, so external authors
can use `ModuleConformance` and the real `ModuleTestHost` without a source checkout.

## Verification before publication

The gate already checks the package consumer and the package-only scaffold. The release workflow
adds the following checks:

```bash
./gate.sh
./scripts/release-checksums.sh artifacts
RL_RELEASE_SIGNING=1 ./scripts/sign-release.sh artifacts "$RL_UPDATE_SIGNING_KEY"
RL_RELEASE_SIGNING=1 ./scripts/build-update-manifest.sh "$VERSION" stable "Rook $VERSION" rl-linux-x64.tar.gz
./scripts/check-linux-package.sh artifacts/rl-linux-x64.tar.gz
```

For a real release, install the published archive into a fresh XDG root, run `rl update check`, then
verify the next release with `rl update apply` and a daemon restart. The Windows package job builds
the unsigned per-user CLI installer and runs a silent install/uninstall lifecycle; publishing a
signed Windows release, a Windows update manifest and a live game journey remain open. macOS is
unverified until its native workflow runs.
