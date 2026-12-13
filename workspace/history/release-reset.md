# Release reset runbook

Status: historical · Owner: rook · Read next: ../README.md

This is the deliberate clean-start procedure for the `rook`, `rook-modules` and `rook-registry`
release lines. It is prepared now and executed only when the platform reset is approved. It never
runs from CI.

The reset replaces GitHub releases, tags and the generated `registry` branch. It does **not** rewrite
git history, reset protocol/schema versions, or rotate signing keys unless that is a separate
decision.

## Hard constraints

1. **NuGet is immutable.** `Re.Module.Sdk` and `Re.Module.Contracts` published `1.0.0`, `1.1.0`
   and `2.0.0`. Those versions were unlisted and deprecated on 2026-12-10; exact versions remain
   restorable and none can be republished. The pre-stabilization line is `0.1.0-pre` (or
   `0.1.0-pre.N`); stable versions require an explicit platform release (`PLATFORM_RELEASED=true`).
   This is the one collision that deleting GitHub releases cannot fix. The package version is
   distribution identity, not the contract assembly major.
2. **Do not blindly reuse tag/asset URLs.** GitHub release assets and the raw/jsDelivr registry
   documents are cached. Recreating the same tag and asset name can briefly serve old bytes. If the
   product version must stay `1.0.0`, delete the old release/tag, purge the CDN cache, and verify the
   new URL from a clean profile. A new version line is safer and allows a draft-release cutover;
   an existing tag cannot be held by a draft while the old release still owns it.
3. **The registry version guard is intentionally strict.** It compares the new release with the live
   `registry` branch. A reset to lower module versions is refused until the branch is deleted. Delete
   the branch only as part of this runbook, after its backup is verified.
4. **Keep schema and contract versions independent.** A product reset does not justify resetting
   `ModuleContract.Version`, payload schema versions, protocol versions or public API baselines.
   Bump those only for an actual breaking change.
5. **NuGet publication stays locked for stable versions during and after the reset.** A reset does
   not authorize a stable NuGet publish. Prereleases below the 1.0.1 platform line (`0.x-pre`,
   `1.0.0-pre`, `1.0.1-pre`) publish unattended. Stable versions require both
   `NUGET_PUBLISH_APPROVED=true` and `PLATFORM_RELEASED=true`; delete the variables immediately
   after an approved release. See `docs/releasing.md`.
6. **Keep the signing keys unless rotation is deliberate.** The update, module, registry and
   revocation keys are anchored in the launcher. Rotating them requires a new launcher anchor and a
   sequenced `UPDATE_PREVIOUS_*` window; do not combine that with a version reset unless planned.

## Choose the target line

Run the read-only audit with the proposed product and SDK versions:

```bash
rook/workspace/release-reset-audit.sh 1.0.1 0.1.0-pre
```

It prints current releases/tags, NuGet versions, the registry branch, version carriers and secret
names. It exits non-zero when the SDK version is already on NuGet or a GitHub release is immutable.

Recommended minimum:

| Line | Target | Why |
|---|---|---|
| Launcher | `1.0.1` | Free tag, free NuGet target, and an existing `1.0.0` client can update forward |
| Modules | `1.0.1` | Free package versions; existing `>=1.0.0` ranges still resolve |
| SDK package | `0.1.0-pre` | Pre-stabilization prerelease; stable versions require a platform release |
| Contract assembly | unchanged (`3.0.0.0`) | Package version and contract major are independent |
| Schema/contract | unchanged unless breaking | Do not reset compatibility by accident |

Product and module `1.0.1` is the simplest clean start: it is greater than the current `1.0.0`,
so the updater moves forward without a manual downgrade; it is not published on NuGet; and it does
not imply a fake `3.0.0` platform major. The SDK package stays on `0.1.0-pre` until the platform
release is explicitly approved; its contract assembly remains `3.0.0.0`.

Do not reuse `1.0.0` for the clean launcher tag if avoiding stale asset caches matters. `1.0.1`
has the same public meaning without reusing the old tag; the old `1.0.0` release can be deleted after
the new one is ready. Do not delete a NuGet package and assume it can be republished; unlisting an
old version does not free it. Unlisting does hide it from search and floating resolution, so do it
after the replacement is live, but it is not a clean slate.

## Pre-stabilization NuGet line

Until the platform release is explicitly approved, the SDK package line is `0.1.0-pre` or
`0.1.0-pre.N`. Prereleases below 1.0.1 are allowed unattended; stable versions are rejected unless
both `NUGET_PUBLISH_APPROVED=true` and `PLATFORM_RELEASED=true`. The pre line is intentionally
below the old `1.0.0`/`1.1.0`/`2.0.0` versions, which are unlisted and deprecated but still
restorable by exact version.

The product and module lines are independent; they can be `1.0.1` while the SDK package is
`0.1.0-pre`. Do not reset the contract/API version to match the package version.

Prereleases do not need variables. For a stable platform release, set both gates for that run:

```bash
gh variable set NUGET_PUBLISH_APPROVED --repo rookstudio/rook --body true
gh variable set PLATFORM_RELEASED --repo rookstudio/rook --body true
# publish; no environment reviewer is configured
gh variable delete NUGET_PUBLISH_APPROVED PLATFORM_RELEASED --repo rookstudio/rook
```

Without both variables, only prereleases below 1.0.1 are accepted. Unlisting/deprecating the old
versions did not free those versions and is not a substitute for the new line.

## Preflight

1. Record the current state:
   ```bash
   rook/workspace/release-reset-audit.sh <product> <sdk> | tee /tmp/rook-reset-audit.txt
   git -C rook tag -l
   git -C rook-modules tag -l
   git -C rook-registry tag -l
   gh release list --repo rookstudio/rook --limit 100
   gh release list --repo rookstudio/rook-modules --limit 100
   gh release list --repo rookstudio/rook-registry --limit 100
   ```
2. Back up the repositories and release assets outside the checkout:
   ```bash
   git -C rook bundle create /secure/rook-reset-rook.bundle --all
   git -C rook-modules bundle create /secure/rook-reset-modules.bundle --all
   git -C rook-registry bundle create /secure/rook-reset-registry.bundle --all
   ```
   Download every release asset you may need for rollback. For the registry branch, keep a bundle
   or an archive of the branch commit.
3. Freeze release writes: do not push tags. Disable the release workflows if the freeze will last:
   ```bash
   gh workflow disable release.yml --repo rookstudio/rook
   gh workflow disable release.yml --repo rookstudio/rook-modules
   gh workflow disable release.yml --repo rookstudio/rook-registry
   ```
4. Confirm the signing keys and anchors in the audit output match the launcher's compiled anchors.

## Cutover

Build new artifacts before deleting anything. Create the new GitHub releases as **drafts** where
possible, upload and verify assets, then delete the old releases and publish the drafts. This keeps
the old update endpoint alive until the replacement is ready.

Suggested order:

1. **Modules and feed**
   - Set the new module versions in `rook-modules/modules/*/module.json` and the matching
     `registries/*/modules/*.json` entries; `package-module.sh` checks they agree.
   - Run the modules gate, package and sign.
   - Produce the feed and create a new `feed-v*` release (`--latest=false`).
   - Create the module release with all module archives.
2. **Registry**
   - Put the new feed pin in `rook-registry/feeds/recipes.json`.
   - Stage the new package archives into `registries/*/packages/`.
   - Delete the old `registry` branch **after** its backup is verified. The version guard then has
     no previous baseline.
   - Create the new `registry-v*` release; it builds the signed index, child registries,
     revocations, relays and feed, then creates the new branch.
3. **Launcher**
   - Update every launcher version carrier with `scripts/release.sh prepare <version>`.
   - Run the full launcher gate with the release keys.
   - Create the new `v*` release last so `releases/latest/download/update.json` switches only when
     the rest of the clean set exists.

Deleting old artifacts:

```bash
# Repeat per repository and inspect the list first.
gh release list --repo rookstudio/<repo> --limit 100

# Delete one release and its tag; run only for tags selected by the reset.
gh release delete <tag> --repo rookstudio/<repo> --yes --cleanup-tag

# A tag without a release:
git -C <repo> push origin :refs/tags/<tag>
```

Delete the old registry branch only after the backup:

```bash
git -C rook-registry push origin --delete registry
```

Then purge the jsDelivr copy if it was used:

```bash
curl -fsS 'https://purge.jsdelivr.net/gh/rookstudio/rook-registry@registry/index.json' >/dev/null
```

Clear local launcher state before the clean-profile smoke test:

```bash
rm -rf ~/.local/share/rook ~/.cache/rook
# Do not remove ~/.config/rook-signing; that contains release keys.
```

## Verification

Use a fresh home and XDG directories, not the developer profile:

```bash
rl update check
rl module registry verify --registry https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json
rl module registry list --registry https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json
rl module registry install <small-module> --registry https://raw.githubusercontent.com/rookstudio/rook-registry/registry/index.json
rl feed install --from https://raw.githubusercontent.com/rookstudio/rook-registry/registry/recipe-packs --yes
```

Confirm:

- `gh release list` in all three repositories shows only the new generation.
- `git ls-remote --tags` shows no pre-reset tags.
- `registry` branch has only the new signed index, child registries, revocations, relays and the new
  feed; no old package assets or old feed files.
- Every in-band registry signature and the detached feed signature verify with the official public
  keys.
- The launcher reports the new version and the updater resolves `update.json` from the new latest
  release.
- The registry guard is active again and refuses a downgrade or a same-version changed digest.

## Rollback

Keep the bundles and release-asset backups until the clean set is verified. If the cutover fails:

1. Restore the backed-up tags/releases or create replacement releases from the downloaded assets.
2. Restore the old `registry` branch from the bundle; do not mix old and new feed files.
3. Restore the old `latest` release last, after its update manifest and assets are present.
4. Re-enable the release workflows only after the rollback is verified.

## Post-reset record

Record in the reset ticket:

- operator, date and reason;
- old and new product/SDK/module versions;
- SDK package version and why it was unused before;
- legacy NuGet versions `1.0.0`, `1.1.0` and `2.0.0` unlisted/deprecated on 2026-12-10; exact
  installs remain possible;
- every deleted tag/release and its backup location;
- new release URLs, registry branch commit and feed digest;
- clean-profile verification output.

After the reset, run `rook/workspace/release-reset-audit.sh <new-product> <new-sdk>` again and keep
the output with the ticket. The same script is the post-reset invariant check.
