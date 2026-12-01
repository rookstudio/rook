# Releasing Rook

Two independent release lines exist:

| Line | Tag | Workflow | Artifacts |
|---|---|---|---|
| Launcher | `vX.Y.Z` | `.github/workflows/release.yml` | `rl-linux-x64.tar.gz`, Linux desktop archive, `SHA256SUMS`, `update.json` |
| Module SDK | `sdk-vX.Y.Z` | `.github/workflows/sdk-release.yml` | `Re.Module.Contracts` and `Re.Module.Sdk` NuGet packages |

The launcher release is a tag-triggered release; do not upload a hand-built archive and call it a
release. The workflow checks out the same pinned `rook-core` and `Respect.CommandLine` revisions as
CI, runs `./gate.sh` on the tagged commit, signs the checksums, writes the signed update manifest,
and creates one immutable GitHub release.

## Launcher release

Prepare the version in `Directory.Build.props` and the desktop `pubspec.yaml`, then commit:

```bash
cd rook
scripts/release.sh check
scripts/release.sh prepare 1.1.0
git diff -- Directory.Build.props apps/desktop/pubspec.yaml
git add Directory.Build.props apps/desktop/pubspec.yaml
git commit -m "chore(release): prepare v1.1.0"
scripts/release.sh tag --push
```

`scripts/release.sh tag` refuses a dirty tree or an existing tag. The `RELEASE_SIGNING_KEY` secret
must contain the ECDSA P-256 private key whose public half is embedded in `OfficialTrust`; the
workflow checks the public-half SHA-256 before it builds. A release without that secret is
intentionally refused; the gate can still run unsigned on a development machine.

Release notes may be committed at `.github/release-notes/vX.Y.Z.md`. Without that file the workflow
uses the release title as the manifest note.

The published assets are:

```text
rl-linux-x64.tar.gz
rl-linux-x64.tar.gz.sha256
relauncher-desktop-linux-x64.tar.gz
relauncher-desktop-linux-x64.tar.gz.sha256
SHA256SUMS
SHA256SUMS.sig
update.json
update.json.sig
BUILD-STAMP
```

`SHA256SUMS` is signed before `update.json` is built. `update.json` names the archive but carries no
archive digest of its own; the update service verifies the signed sums before it verifies the
archive. The stable update source is:

```text
https://github.com/rookstudio/rook/releases/latest/download/update.json
```

Before the first release that URL is absent and `rl update check` reports a non-verified,
unavailable result rather than pretending an update exists.

## SDK release

The SDK packages have their own version and tag:

```bash
scripts/pack-sdk.sh 1.1.0
scripts/check-sdk-template.sh
scripts/release.sh sdk-tag --push   # publishes through .github/workflows/sdk-release.yml
# or publish locally:
scripts/publish-sdk.sh 1.1.0
```

`NUGET_API_KEY` is required for publishing; `NUGET_SOURCE` defaults to NuGet.org. The
`.github/workflows/sdk-release.yml` workflow runs the gate, packs both packages and publishes them.
`Re.Module.Contracts` and `Re.Module.Sdk` must carry the same released version. `Re.Module.Testing`
remains a source/project-reference test host, not a NuGet package; external authors use
`ModuleConformance` unless they add that project reference.

## Verification before publication

The gate already checks the package consumer and the package-only scaffold. The release workflow
adds the following checks:

```bash
./gate.sh
./scripts/release-checksums.sh artifacts
./scripts/sign-release.sh artifacts "$RL_RELEASE_SIGNING_KEY"
./scripts/build-update-manifest.sh "$VERSION" stable "Rook $VERSION" rl-linux-x64.tar.gz
./scripts/check-linux-package.sh artifacts/rl-linux-x64.tar.gz
```

For a real release, install the published archive into a fresh XDG root, run `rl update check`, then
verify the next release with `rl update apply` and a daemon restart. The desktop bundle is a separate
install root and must be checked on a clean VM; Windows and macOS are still unverified until their
native workflow runs.
