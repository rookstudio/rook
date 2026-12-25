Status: current · Owner: rook · Read next: [key-custody.md](key-custody.md)

# Releasing Rook

## NuGet publication policy

No launcher, module or registry release publishes NuGet. The only publisher is
`.github/workflows/sdk-release.yml`.

Prereleases below the `1.0.1` platform line (`0.x-pre`, `1.0.0-pre`, `1.0.1-pre`) publish unattended
from a matching `sdk-v*` tag; no approval variable or reviewer gate. Stable versions (including
`1.0.1`) require repository variables `NUGET_PUBLISH_APPROVED=true` and `PLATFORM_RELEASED=true`.
The publish job uses the `production` environment for Trusted Publishing with no required reviewer;
the variables are the release gate. Set only on an explicit platform-release decision, then delete:

```bash
gh variable set NUGET_PUBLISH_APPROVED --repo rookstudio/rook --body true
gh variable set PLATFORM_RELEASED --repo rookstudio/rook --body true
gh variable delete NUGET_PUBLISH_APPROVED PLATFORM_RELEASED --repo rookstudio/rook
```

The approval job runs before `publish-sdk.sh`; `scripts/check-nuget-approval.sh` (in the gate) fails
if the prerelease boundary or either stable guard is removed. A clean-start reset is separate and
destructive: use the [release reset runbook](../workspace/history/release-reset.md) and its read-only
preflight; never reuse a published NuGet version.

Two independent lines:

| Line | Tag | Workflow | Artifacts |
|---|---|---|---|
| Launcher | `vX.Y.Z` | `.github/workflows/release.yml` | `rl-linux-x64.tar.gz`, `SHA256SUMS`, `update.json` |
| Module SDK | `sdk-vX.Y.Z` | `.github/workflows/sdk-release.yml` | `Re.Module.Contracts`, `Re.Module.Sdk`, `Re.Module.Testing` (and `Re.Module.Analyzers`) NuGet packages |

The launcher release is tag-triggered (never hand-built upload): checks out `rook-core` and sibling
module/game repos used by the gate, runs `./gate.sh` on the tag, signs checksums, writes the signed
update manifest and creates one immutable GitHub release. `core_commit=` and `respect_version=` in
`artifacts/BUILD-STAMP` travel with the assets.

## Launcher release

```bash
cd rook
scripts/release.sh check
scripts/release.sh prepare 0.1.1-pre
git diff -- Directory.Build.props
git add Directory.Build.props
git commit -m "chore(release): prepare v0.1.1-pre"
scripts/release.sh tag --push
```

`prepare` updates the version carrier in `Directory.Build.props` and reruns the gate consistency
check. `tag` refuses a dirty tree or existing tag. `UPDATE_SIGNING_KEY` and `MODULE_SIGNING_KEY`
secrets hold ECDSA P-256 private keys whose public halves are embedded in `OfficialTrust`; the
workflow verifies both public-half SHA-256 values before build and refuses without them. The gate
still runs unsigned locally.

The tag-triggered `rook-registry` path uses `REGISTRY_SIGNING_KEY` (also signs relay documents by
default) and verifies pre-signed `revocations.json`; only the manual path signs revocations with the
offline revocation key. It consumes `UPDATE_SIGNING_KEY` (and during anchor rotation
`UPDATE_PREVIOUS_SIGNING_KEY` plus `UPDATE_PREVIOUS_ANCHOR_SHA256`) to build/sign
`official-addons/<channel>/<rid>/inventory.v1.json` with `.sig`/`.sig.next` for `linux-x64` by
default; the workflow checks the key against the anchor in `rook/src/Re.LauncherHost/OfficialTrust.cs`
and publishes the feed beside the index, child registries and recipe packs. Other RIDs use
`--official-addons-rid` and clients set `RL_OFFICIAL_ADDONS_URL`. A manual offline registry script
remains available.

## Key custody and CI-only signing

Update, module and registry keys exist only as release-environment secrets; official signing runs
only in tag-triggered workflows. The launcher workflow validates keys against anchors; the registry
workflow validates `REGISTRY_SIGNING_KEY` against the checked-in public key. The `rook-modules`
workflow only checks `MODULE_SIGNING_KEY` presence and does not compare with the module anchor
(process gap). Revocation documents are signed manually with the offline key. Local `./gate.sh`
stays unsigned unless a key is provided. Full policy, roles, rotation, withdrawal and checklist:
[key-custody.md](key-custody.md).

Release notes may be committed at `.github/release-notes/vX.Y.Z.md`; otherwise the release title is
the manifest note. Published assets:

```text
rl-linux-x64.tar.gz
rl-linux-x64.tar.gz.sha256
SHA256SUMS
SHA256SUMS.sig
update.json
update.json.sig
BUILD-STAMP
```

`SHA256SUMS` is signed before `update.json` is built. `update.json` names the CLI archive and its
SHA-256; the optional `desktop` object is not used for local [Nightly](install.md#rook-nightly). The
update service verifies manifest digest, signed sums and archive before extracting, then runs the
staged `rl --version` before atomic swap. Stable source:
`https://github.com/rookstudio/rook/releases/latest/download/update.json`. Before the first release
the URL was absent and `rl update check` reported unavailable, not a fake update.

## Version line

Launcher is `0.2.0-pre`; SDK package line and official module manifests are `0.1.0-pre`.
`scripts/release.sh prepare` updates only the launcher version carrier; registry/module manifests
are staged separately.

## SDK release

```bash
scripts/pack-sdk.sh 0.1.0-pre
scripts/check-sdk-template.sh
scripts/release.sh sdk-tag --push   # .github/workflows/sdk-release.yml
scripts/publish-sdk.sh 0.1.0-pre    # local
```

The GitHub workflow uses **NuGet Trusted Publishing**, no long-lived `NUGET_API_KEY`. On nuget.org
add a Trusted Publishing policy for the account/organization owning the packages with repository
owner `rookstudio`, repository `rook`, workflow file `sdk-release.yml`; store the NuGet profile name
(not email) as secret `NUGET_USER`. If the policy names an Environment, the job must use it; the
workflow uses `nuget-production` so unattended SDK publishing never shares the signing `production`
environment. `NuGet/login@v1` exchanges the GitHub OIDC token for a one-hour key before push.
`NUGET_SOURCE` defaults to NuGet.org. Local `publish-sdk.sh` still accepts `NUGET_API_KEY`; the
workflow does not use it.

`sdk-release.yml` runs the gate, packs all four packages and publishes them; `Re.Module.Contracts`,
`Re.Module.Sdk`, `Re.Module.Testing` and `Re.Module.Analyzers` must share one released version. The
testing package carries the CLI/test-host closure so external authors can use `ModuleConformance`
and the real `ModuleTestHost` without a source checkout.

## Verification before publication

The gate checks package consumers and the package-only scaffold. The release workflow adds:

```bash
./gate.sh
./scripts/release-checksums.sh artifacts
RL_RELEASE_SIGNING=1 ./scripts/sign-release.sh artifacts "$RL_UPDATE_SIGNING_KEY"
RL_RELEASE_SIGNING=1 ./scripts/build-update-manifest.sh "$VERSION" stable "Rook $VERSION" rl-linux-x64.tar.gz
./scripts/check-linux-package.sh artifacts/rl-linux-x64.tar.gz
```

For a real release, install the published archive into a fresh XDG root, run `rl update check`, then
verify the next release via `rl update apply` and daemon restart. The Windows job builds the unsigned
per-user CLI installer and tests silent install/uninstall; signed Windows release, Windows update
manifest and a live game journey remain open. macOS is unverified until its native workflow runs.
