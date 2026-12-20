# Key custody and CI-only signing

Status: current · Owner: rook · Read next: [releasing.md](releasing.md), [security.md](security.md)

Rook signs four release roles with separate ECDSA P-256 keys. Public halves live in
`src/Re.LauncherHost/OfficialTrust.cs` (all four) and `rook-registry/keys/` (registry and revocation).
Private halves never enter a checkout, package, registry document, developer home or artifact.
Official updates, modules and registry documents are signed only in tag-triggered workflows;
revocation documents are signed manually with the offline key. Items marked **process** are not
implemented in this repo; the trust boundary is [security.md](security.md).

## What a signature proves

A valid signature proves that the role's key holder signed these exact bytes, so they are
publisher-authored and unmodified since signing. For an update it binds
`SHA256SUMS`/`update.json` and the archive digest; for a module it binds the identity, entry
digest, listed files and (version 3 and later) the declarations the loader acts on, including the
dependency graph in version 4 and declared platforms in version 5.

A signature does **not** prove that code is safe or sandboxed, that the publisher is trustworthy
beyond key possession, or that `install.sh` is authentic; installer substitution is a separate
trust decision. Signed modules still run as trusted code.

Threats include a stolen key, a malicious change reaching a tag, a compromised runner, an
unreviewed insider release, key loss, replay/downgrade and asset replacement. Role separation,
fingerprint checks, pinned verification, signed revocation and immutable releases reduce these;
HSM/KMS and dual control are **process** controls.

## Roles

| Role | Anchor | Signs | Deployment override | Rotation shape |
|---|---|---|---|---|
| update | `OfficialTrust.UpdatePublicKeyPem`, SHA-256 `64f1259f2da2c12e68ea52d6bf5d1b06d99bae6d8e3420ead546b15d2bac8a59` | `SHA256SUMS`, `update.json`, detached `official-addons` inventory signatures (`.sig`/`.sig.next`) | `RL_UPDATE_TRUST_KEY` + `RL_UPDATE_PREVIOUS_TRUST_KEY` | current + previous window, `.sig` / `.sig.next` |
| registry | `rook-registry/keys/official-registry-public.pem`, SHA-256 `a22393037c961f0c3066d21d07c73ad275f1a38e30c1a3b7bdc5b245454e7f6f` | `index.json`, every `registries/*/registry.json`, `relays.json`, `relay-revocations.json` | `RL_REGISTRY_TRUST_KEY` (registry-role anchor only) | single registry-role anchor; one branch signature set |
| module | `OfficialTrust.ModulePublicKeyPem`, fingerprint pinned in `.github/workflows/release.yml` of `rook`, `rook-modules` and `rook-games` | `module.json` v4/v5 signatures over every package file and declarations (v5 adds declared platforms) | `RL_MODULE_TRUST_KEY` / ordered `RL_MODULE_TRUST_KEYS` | ordered key set, no previous variable |
| revocation | `rook-registry/keys/official-revocation-public.pem`, SHA-256 `1531b7d1a51d3df8b67071f4dfff87ff09b58015958d49f3fec1e940febda11e` | `revocations.json` | `RL_REVOCATION_TRUST_KEY` + `RL_REVOCATION_PREVIOUS_TRUST_KEY` | current + previous window |

The launcher, modules and games workflows check `MODULE_SIGNING_KEY` against the pinned module
fingerprint; the launcher and registry workflows check `UPDATE_SIGNING_KEY` against the compiled
update anchor, and the registry verifies its key too. No role key signs another role's artifacts.

### Sandbox-plan ownership gaps (proposed, not implemented)

The isolation plan requires explicit owners before its contract cut. These are design assignments,
not new shipped keys or storage:

- **Protected release inventory:** the `rook` release tooling generates the inventory in the
  verified launcher artifact; the existing update-role key custodian approves the release that
  carries it. No separate inventory key is introduced.
- **Namespace and publisher enrollment:** registry-role signed index/enrollment documents are
  owned by the `rook-registry` custodian; publisher module keys stay under the module-role
  custodian. No new signing role is introduced.
- **Per-domain revocation metadata:** the offline revocation-role custodian owns signed sequence
  and watermark documents for each trust domain; domains do not share sequence state.
- **Shared policy epoch, operation ledger and cross-profile lock:** the `rook` host platform owns
  the per-profile durable storage and order; they are host-local state, never guest storage or
  release-signing material. The [guest protocol](sandbox-protocol.md) states the ordering rules.

## Custody rules

1. **No key material in the tree.** Never commit a private key, paste one into a workflow, or put
   one in `artifacts/`, a package, registry document or test fixture; only public anchors are tracked.
2. **Release environment only.** The update, module and registry keys are GitHub Actions
   repository secrets consumed by the jobs below. Each goes to a `0600` file in the ephemeral
   runner; the registry workflow deletes its file in an `EXIT` trap.
3. **No developer-home copy.** `scripts/build-update-manifest.sh` falls back to
   `~/.config/rook-signing/update-private.pem` for rehearsals; the official key is never there.
4. **Least privilege.** `rook` holds `UPDATE_SIGNING_KEY`/`MODULE_SIGNING_KEY`, `rook-modules`
   and `rook-games` hold `MODULE_SIGNING_KEY`, and `rook-registry` holds `REGISTRY_SIGNING_KEY`
   and consumes the update key for official add-ons; tag rights spend them.
5. **Two-person approval (repository setting + declared workflow).** The launcher, module, games
   and registry signing jobs declare `environment: production`; configure that environment with
   required reviewers and a short wait timer. SDK NuGet publication is separate: `sdk-release.yml`
   declares the dedicated `environment: nuget-production`; configure `nuget-production` in
   repository settings for the Trusted Publishing policy. `production` remains for release signing.
   `scripts/check-release-custody.sh` (one per owning repository) fails the gate if a signing job
   drops the environment, carries a signing secret in another workflow, or calls a release-signing
   script outside its release job; `scripts/check-nuget-approval.sh` fails if the SDK publish job
   drops `nuget-production` or reuses `production`. GitHub applies the reviewers; the checks only
   prove the repository side, so environment protection remains an operator setting.
6. **Offline backup (process).** Keep encrypted offline copies with split custody, outside CI and
   home directories; record and rehearse the public fingerprint. No backup automation exists here.
7. **Audit trail (partly implemented).** `artifacts/BUILD-STAMP` records commit, dirty flag and
   `core_commit=`/`respect_version=`; releases are immutable; `rl module audit` reports a
   signer-change finding without a fingerprint; `revocations.json` is the public withdrawal record.
   Keep an external log of date, operators, role, fingerprint, tag, digests and verification output.

## CI-only signing

| Secret / variable | Workflow | Consumed by |
|---|---|---|
| `UPDATE_SIGNING_KEY` | `.github/workflows/release.yml`, `rook-registry/.github/workflows/release.yml` | `scripts/sign-release.sh`, `scripts/build-update-manifest.sh`; `scripts/official-addons-inventory.sh` via `scripts/release-registry.sh --official-addons` |
| `UPDATE_PREVIOUS_SIGNING_KEY` (secret), `UPDATE_PREVIOUS_ANCHOR_SHA256` (variable) | `.github/workflows/release.yml`, `rook-registry/.github/workflows/release.yml` | transition release / official-addons rotation only |
| `MODULE_SIGNING_KEY` | `.github/workflows/release.yml`, `rook-modules/.github/workflows/release.yml`, `rook-games/.github/workflows/release.yml` | `scripts/publish-modules.sh` via `RL_MODULE_SIGNING_KEY`; `scripts/package-module.sh` / `scripts/sign-module.sh`; `rook-games/scripts/package-game-module.sh` -> `rook/scripts/sign-module.sh` |
| `REGISTRY_SIGNING_KEY` | `rook-registry/.github/workflows/release.yml` | `scripts/release-registry.sh` |
| `NUGET_PUBLISH_APPROVED` (variable) | `rook/.github/workflows/sdk-release.yml` | stable NuGet only; prereleases below 1.0.1 are unattended |
| `PLATFORM_RELEASED` (variable) | `rook/.github/workflows/sdk-release.yml` | stable NuGet only; both variables are required |
| revocation private key | none | manual `rook-registry/scripts/build-revocations.sh --key`, then publish |

A matching tag triggers each workflow (launcher, modules and games accept a dispatch naming an
existing tag). The SDK workflow allows prereleases below 1.0.1 unattended; stable versions require
`NUGET_PUBLISH_APPROVED=true` and `PLATFORM_RELEASED=true`. The launcher job compares the key
with the compiled update anchor or pinned module fingerprint; the modules and games jobs compare
the module key with the pinned module fingerprint; the registry job verifies its key against
`rook-registry/keys/official-registry-public.pem` and `UPDATE_SIGNING_KEY` against the compiled
update anchor (rotation also checks `UPDATE_PREVIOUS_ANCHOR_SHA256`).
Each release job runs `./gate.sh`, signs, and creates one immutable release; `rook-registry` also
requires a signed `revocations.json`. The launcher, module and games release jobs compare their
key's public half with the embedded anchor fingerprint before signing. The feed-signing workflow
also uses the protected environment because it spends the module key. SDK NuGet publishing uses
the dedicated `nuget-production` environment on the `publish` job in `sdk-release.yml`, not the
signing `production` environment; configure `nuget-production` in repository settings for the
Trusted Publishing policy.

A developer gate is unsigned unless a key is supplied. Without `RL_UPDATE_SIGNING_KEY`,
`./gate.sh` prints `release checksums left unsigned: RL_UPDATE_SIGNING_KEY is not set`; base
modules stay unsigned without `RL_MODULE_SIGNING_KEY`. The launcher release sets
`RL_REQUIRE_SIGNED_MODULES=1`, so its gate refuses unsigned releases. Drills use a generated key.

The update and module signing helpers also compare the supplied private key with the official
public fingerprints. An official key outside GitHub Actions is refused unless the operator sets
`RL_RELEASE_SIGNING=1`, which is the explicit manual-release acknowledgement. A generated drill
key is never refused, so the rotation self-test remains local.

Verify a published release with the embedded anchors, from a clean profile where possible:

```bash
rl --help
rl update check
# from the rook-registry checkout
RL_REGISTRY_TRUST_KEY="$PWD/keys/official-registry-public.pem" \
  rl module registry verify --registry ./index.json
# from the rook checkout; substitute the package you published
RL_MODULE_TRUST_MODE=pinned rl module verify ./modules/Re.Module.Sharing
rl module audit
```

`rl module registry verify` downloads no package archives and loads no assembly; with a remote
`--registry` URL it fetches the index and referenced child registries over HTTP. `rl module verify`
is the trust-only package check; pinned mode needs a digest and a matching version-4 signature, or version 5 when the manifest declares `platforms` (versions 2 and 3 remain file integrity under permissive trust).

## Rotation and revocation

### Update anchor

`rl trust rotate OLD.pem NEW.pem --role update --out DIR --yes` validates two public anchors and
writes `current-public.pem`, `next-public.pem` and `rotation.env` (current = new, previous = old);
it never touches a private key or the compiled anchor.

1. Run the command and record both DER fingerprints (it hashes DER SubjectPublicKeyInfo).
   `UPDATE_PREVIOUS_ANCHOR_SHA256` and `OfficialTrust.PublicKeySha256` use the normalized public-PEM
   SHA-256 (`openssl pkey -in KEY.pem -pubout | sha256sum | awk '{print $1}'`); never use DER.
2. Commit the new anchor to `OfficialTrust` (`UpdatePublicKeyPem` and the new public-PEM
   `PublicKeySha256`) and `scripts/install.sh`.
   `scripts/check-trust-anchors.sh` and `.github/workflows/release.yml` read that constant; a stale
   value rejects the tree and key. Bump the version.
3. Set `UPDATE_SIGNING_KEY` to the new key, `UPDATE_PREVIOUS_SIGNING_KEY` to the old key, and
   `UPDATE_PREVIOUS_ANCHOR_SHA256` to the old public-PEM SHA-256 from that command.
4. Tag the transition release. It publishes the old-key `SHA256SUMS.sig`/`update.json.sig` plus
   new-key `.sig.next`; old clients use the primary, new-anchor clients use `.next`.
5. After the window, remove the previous secret and variable; the next normal release signs with
   the new key and removes `.sig.next`. Remove `RL_UPDATE_PREVIOUS_TRUST_KEY` to end the window.

Re-sign: `SHA256SUMS` and `update.json` on the transition release and every later one.

### Module anchor

1. `rl trust rotate OLD.pem NEW.pem --role module --out DIR --yes` stages
   `RL_MODULE_TRUST_KEYS=current=...;next=...`.
2. Deploy both keys, old first; verification tries them in order.
3. Re-sign every package with `scripts/sign-module.sh <dir> NEW.pem` (the default version 5 covers
   every file, declaration, dependency graph and platforms; version 4 covers the same without
   platforms), re-package, update the child registry entry, then publish new tags.
4. In the same commit, embed the new anchor in `OfficialTrust.ModulePublicKeyPem` and replace the
   hard-coded public-PEM SHA-256 in `.github/workflows/release.yml` of `rook`, `rook-modules` and
   `rook-games`, only after re-signed packages exist. Old clients embedding only the old anchor
   reject new-key packages, so keep old assets until they update; remove the old key after the
   window.

Re-sign: every published module package. It keeps id and version, but its archive digest changes,
so republish its registry entry and archive; old immutable assets remain.

### Revocation anchor

1. `rl trust rotate OLD.pem NEW.pem --role revocation --out DIR --yes` stages
   `RL_REVOCATION_TRUST_KEY=new` and `RL_REVOCATION_PREVIOUS_TRUST_KEY=old`.
2. Deploy the new launcher anchor with that window (deployment configuration; a default install
   has no previous anchor). Either anchor accepts the document; the window does not make one
   `revocations.json` carry two signatures.
3. Keep signing with the old key and public file while supported clients embed only the old anchor.
   On the switch, replace `rook-registry/keys/official-revocation-public.pem` and its public-PEM
   SHA-256 in `rook-registry/keys/README.md` (and the role table above), then sign with
   `scripts/build-revocations.sh --key <key>`, verify, and publish with `release-registry.sh`.
   Both scripts verify that file, so no new-key document is published while it is stale.

Re-sign: `revocations.json` on every publication, even an empty set. Relay revocation is separate:
`relay-revocations.json` is signed with the registry key, not the revocation key.

### Registry anchor

The registry anchor has no staged rotation command (`rl trust rotate` refuses it) and verification
does not merge key roles: registry and index documents are verified only with registry-role
anchors, and module keys (`RL_MODULE_TRUST_KEY`/`RL_MODULE_TRUST_KEYS`) never join registry trust
(FR-0145). `RL_REGISTRY_TRUST_KEY` replaces the embedded registry anchor and is the complete
registry-role trust set; it does not extend it with module keys. One branch commit serves one
signature set and a production launcher carries one registry anchor, so registry rotation is a
coordinated change:

- **Staged override check:** point `RL_REGISTRY_TRUST_KEY` at the new registry-role key on test
  clients and verify the new-key documents before replacing the embedded anchor.
- **Flag day:** update every supported client with the new embedded registry-role anchor, then
  publish new-key documents in one window.

Before the `registry-v*` tag, replace `rook-registry/keys/official-registry-public.pem` and its
public-PEM SHA-256 in `rook-registry/keys/README.md`; the tag workflow has no `--public-key`
override. Sign `index.json`, every child registry, `relays.json` and `relay-revocations.json` with
the new key, and publish a new immutable `registry-v*` tag and generated branch.

## Custody drill

`scripts/check-custody-drill.sh` is the executable part of the rotation/revocation runbook. It
reads no official private key and uses throwaway P-256 keys:

```bash
./scripts/check-custody-drill.sh
```

It verifies that the four public anchors agree, exercises the update/manifest rotation window, runs
the registry/revocation/feed publisher end to end, checks the module-feed key refusal, and runs the
module signature and dual-anchor revocation tests. It expects sibling `rook-registry` and
`rook-modules` checkouts; override `RookRegistryRoot`/`RookModulesRoot` for another layout.

The drill proves the scripts and documents, not custody of the official keys. Required reviewers,
the offline encrypted backup and the recorded two-person acknowledgement remain environment and
operator controls.

## Withdrawing a release

Never delete or rewrite a published asset, tag or generated branch document; immutable assets are history.

- Registry discovery: republish the `registry` branch at the previous document commit, or publish corrected documents.
- Official add-on inventory: generate from an explicit package allowlist with
  `Re.ReleaseInventory official-addons build`, sign with the update-role key
  (`official-addons sign`), and publish the snapshot, `.sig` and optional `.sig.next`;
  `verify` checks it against an explicit anchor. Pass `--host-release` to `build`/`sign`/`verify`
  when an add-on pins a bundled release member. No new key or role is introduced; module,
  registry and enrollment keys never authorize the snapshot.
- Module withdrawal: edit the revocation builder to add an entry (`id`, optional
  `version`/`sha256`, `reason`), run it, and publish a new registry release; the package remains,
  the signed feed refuses it.
- Official add-on withdrawal: publish a higher-generation signed inventory snapshot that drops
  the entry; the next generation/startup disables admission, and already-executed code is
  recalled only by process replacement.
- Launcher: no revocation feed and `rl update` never downgrades; publish a higher signed version, and rotate the update anchor on compromise.
- Relay: add the URL to `relays/revoked.json`, rebuild/re-sign `relay-revocations.json`, and publish.

Record the incident, affected ids/digests and verification output in the external signing log.

## Operator checklist

Before signing:
- [ ] Active CI role keys exist only in the release environment; the approved encrypted offline backup is their only other permitted copy, and the revocation key stays offline.
- [ ] Two-person approval recorded; the operator can name the fingerprint and expected anchor.
- [ ] The tagged commit carries the version bump and any anchor change; `scripts/release.sh check`
      and `scripts/check-trust-anchors.sh` pass.
- [ ] CI `./gate.sh` passes with `RL_REQUIRE_SIGNED_MODULES=1`; no intended artifact is unsigned.
- [ ] Registry: `./scripts/gate.sh` passes, archives are staged and `revocations.json` is signed.
- [ ] The offline backup was restorable at its recorded fingerprint during the last drill.

After signing:
- [ ] The workflow finished green; no secret or key path appears in logs; the runner was ephemeral.
- [ ] The release has `SHA256SUMS`, `SHA256SUMS.sig`, `update.json`, `update.json.sig` and
      `BUILD-STAMP`; `.sig.next` exists only for a rotation release.
- [ ] `rl update check` verifies; pinned `rl module verify` and `rl module registry verify` pass;
      `rl module audit` reports no signer-change finding.
- [ ] Tag, fingerprint, digests and verification output are in the external log.
- [ ] The rotation window has an owner and end date; the previous secret/variable/environment is
      removed when it closes, and the retired key is recorded as out of service.
