# Key custody and CI-only signing

Status: current · Owner: rook · Read next: [releasing.md](releasing.md), [security.md](security.md)

Rook signs four release roles with separate ECDSA P-256 keys. Public halves live in
`src/Re.LauncherHost/OfficialTrust.cs` (all four) and `rook-registry/keys/` (registry, revocation).
Private halves never enter a checkout, package, registry document, developer home or artifact.
Official updates, modules and registry documents are signed only in tag-triggered workflows;
revocation documents are signed manually with the offline key. Items marked **process** are not
implemented here; the trust boundary is [security.md](security.md).

## What a signature proves

A valid signature proves the role key holder signed these exact bytes: publisher-authored and
unmodified since signing. An update binds `SHA256SUMS`/`update.json` and archive digest; a module
binds identity, entry digest, listed files and (v3+) declarations, dependency graph (v4) and
platforms (v5/v6). It does **not** prove code is safe or sandboxed, the publisher trustworthy beyond
key possession, or `install.sh` authentic; signed modules still run as trusted code. Threats include
stolen key, malicious tag change, compromised runner, unreviewed release, key loss and
replay/downgrade. Role separation, fingerprint checks, pinned verification, signed revocation and
immutable releases reduce these; HSM/KMS and dual control are **process**.

## Roles

| Role | Anchor | Signs | Override | Rotation shape |
|---|---|---|---|---|
| update | `OfficialTrust.UpdatePublicKeyPem`, SHA-256 `64f1259f2da2c12e68ea52d6bf5d1b06d99bae6d8e3420ead546b15d2bac8a59` | `SHA256SUMS`, `update.json`, detached official-addon inventory `.sig`/`.sig.next` | `RL_UPDATE_TRUST_KEY` + `RL_UPDATE_PREVIOUS_TRUST_KEY` | current + previous window; `.sig`/`.sig.next` |
| registry | `rook-registry/keys/official-registry-public.pem`, SHA-256 `a22393037c961f0c3066d21d07c73ad275f1a38e30c1a3b7bdc5b245454e7f6f` | `index.json`, `registries/*/registry.json`, `relays.json`, `relay-revocations.json` | `RL_REGISTRY_TRUST_KEY` | single anchor; one branch signature set |
| module | `OfficialTrust.ModulePublicKeyPem`, fingerprint pinned in `.github/workflows/release.yml` of `rook`, `rook-modules`, `rook-games` | `module.json` v4/v5 signatures over files/declarations/platforms | `RL_MODULE_TRUST_KEY` / ordered `RL_MODULE_TRUST_KEYS` | ordered key set |
| revocation | `rook-registry/keys/official-revocation-public.pem`, SHA-256 `1531b7d1a51d3df8b67071f4dfff87ff09b58015958d49f3fec1e940febda11e` | `revocations.json` | `RL_REVOCATION_TRUST_KEY` + `RL_REVOCATION_PREVIOUS_TRUST_KEY` | current + previous window |

Launcher/modules/games workflows check `MODULE_SIGNING_KEY` against the pinned fingerprint; launcher
and registry workflows check `UPDATE_SIGNING_KEY` against the compiled anchor. No role key signs
another role's artifacts.

### Sandbox-plan ownership gaps (proposed, not implemented)

- **Protected release inventory:** `rook` release tooling generates it in the verified launcher artifact; the update-role custodian approves the release. No separate inventory key.
- **Namespace/publisher enrollment:** signed index/enrollment documents belong to the `rook-registry` custodian; publisher module keys stay under module-role custody. No new role.
- **Per-domain revocation metadata:** offline revocation custodian owns signed sequence/watermark docs per trust domain; domains never share sequence state.
- **Shared policy epoch, operation ledger, cross-profile lock:** `rook` host platform owns per-profile durable storage/order; host-local state, never guest storage or signing material. Ordering rules are in [sandbox-protocol.md](sandbox-protocol.md).

## Custody rules

1. **No key material in the tree.** Never commit/paste a private key or put it in `artifacts/`, a package, registry doc or test fixture; only public anchors are tracked.
2. **Release environment only.** Update/module/registry keys are GitHub Actions repository secrets consumed by release jobs; each goes to a `0600` file on an ephemeral runner, and the registry workflow deletes it in an `EXIT` trap.
3. **No developer-home copy.** `scripts/build-update-manifest.sh` falls back to `~/.config/rook-signing/update-private.pem` for rehearsals; the official key is never there.
4. **Least privilege.** `rook` holds update+module keys, `rook-modules`/`rook-games` hold module key, `rook-registry` holds registry key and consumes the update key for add-ons; tag rights spend them.
5. **Two-person approval.** Signing jobs declare `environment: production`; configure required reviewers and a wait timer. SDK NuGet uses dedicated `environment: nuget-production` (configure it for Trusted Publishing); `production` stays for signing. `scripts/check-release-custody.sh` fails the gate if a signing job drops the environment, carries a signing secret in another workflow or calls a signing script outside its release job; `scripts/check-nuget-approval.sh` fails if the SDK job drops `nuget-production` or reuses `production`. GitHub applies reviewers; checks prove only the repository side.
6. **Offline backup (process).** Keep encrypted offline copies with split custody outside CI and home directories; record and rehearse fingerprints. No backup automation here.
7. **Audit trail (partly implemented).** `artifacts/BUILD-STAMP` records commit, dirty flag, `core_commit=`/`respect_version=`; releases are immutable; `rl module audit` reports signer-change without fingerprint; `revocations.json` is the public withdrawal record. Keep an external log of date, operators, role, fingerprint, tag, digests and verification output.

## CI-only signing

| Secret / variable | Workflow | Consumed by |
|---|---|---|
| `UPDATE_SIGNING_KEY` | `rook/.github/workflows/release.yml`, `rook-registry/.github/workflows/release.yml` | `scripts/sign-release.sh`, `build-update-manifest.sh`; `official-addons-inventory.sh` via `release-registry.sh --official-addons` |
| `UPDATE_PREVIOUS_SIGNING_KEY`, `UPDATE_PREVIOUS_ANCHOR_SHA256` | same | transition release / add-on rotation only |
| `MODULE_SIGNING_KEY` | release workflows of `rook`, `rook-modules`, `rook-games` | `publish-modules.sh` via `RL_MODULE_SIGNING_KEY`; `package-module.sh`/`sign-module.sh`; `package-game-module.sh` → `rook/scripts/sign-module.sh` |
| `REGISTRY_SIGNING_KEY` | `rook-registry/.github/workflows/release.yml` | `scripts/release-registry.sh` |
| `NUGET_PUBLISH_APPROVED`, `PLATFORM_RELEASED` (variables) | `rook/.github/workflows/sdk-release.yml` | stable NuGet only (both required); prereleases below 1.0.1 unattended |
| revocation private key | none | manual `rook-registry/scripts/build-revocations.sh --key`, then publish |

A matching tag triggers each workflow (launcher/modules/games also accept a dispatch naming an
existing tag). Each release job runs `./gate.sh`, signs and creates one immutable release;
`rook-registry` requires signed `revocations.json`. SDK publishing uses `nuget-production`, not the
signing `production`. A developer gate is unsigned unless a key is supplied: without
`RL_UPDATE_SIGNING_KEY`, `./gate.sh` prints `release checksums left unsigned: RL_UPDATE_SIGNING_KEY
is not set`; modules stay unsigned without `RL_MODULE_SIGNING_KEY`. The launcher release sets
`RL_REQUIRE_SIGNED_MODULES=1`, so its gate refuses unsigned releases. Drills use generated keys.
Signing helpers compare the private key with official public fingerprints; official keys outside
GitHub Actions are refused unless `RL_RELEASE_SIGNING=1` (manual-release acknowledgement); drill
keys are never refused.

Verify a published release with embedded anchors from a clean profile:

```bash
rl --help
rl update check
RL_REGISTRY_TRUST_KEY="$PWD/keys/official-registry-public.pem" \
  rl module registry verify --registry ./index.json
RL_MODULE_TRUST_MODE=pinned rl module verify ./modules/Re.Module.Sharing
rl module audit
```

`registry verify` downloads no archives and loads no assembly (remote `--registry` fetches index and
child registries over HTTP). `module verify` is trust-only; pinned mode needs a digest and matching
v4 signature, or v5 when the manifest declares `platforms` (v2/v3 are file integrity under
permissive trust).

## Rotation and revocation

### Update anchor

`rl trust rotate OLD.pem NEW.pem --role update --out DIR --yes` validates two public anchors and
writes `current-public.pem`, `next-public.pem` and `rotation.env` (current=new, previous=old); it
never touches private keys or the compiled anchor.

1. Record both DER fingerprints (hashes DER SubjectPublicKeyInfo). `UPDATE_PREVIOUS_ANCHOR_SHA256` and `OfficialTrust.PublicKeySha256` use the normalized public-PEM SHA-256 (`openssl pkey -in KEY.pem -pubout | sha256sum | awk '{print $1}'`), never DER.
2. Commit the new anchor to `OfficialTrust` (`UpdatePublicKeyPem` and `PublicKeySha256`) and `scripts/install.sh`; bump version. `scripts/check-trust-anchors.sh` and `release.yml` read that constant; stale values reject tree/key.
3. Set `UPDATE_SIGNING_KEY` = new key, `UPDATE_PREVIOUS_SIGNING_KEY` = old key, `UPDATE_PREVIOUS_ANCHOR_SHA256` = old public-PEM SHA-256.
4. Tag the transition release: publishes old-signed `.sig` plus new-signed `.sig.next`; old clients use primary, new-anchor clients `.next`.
5. After the window remove the previous secret/variable; next release signs `.sig` with the new key and removes `.sig.next`. Remove `RL_UPDATE_PREVIOUS_TRUST_KEY` to end deployment acceptance.

### Module anchor

1. `rl trust rotate OLD.pem NEW.pem --role module --out DIR --yes` stages `RL_MODULE_TRUST_KEYS=current=...;next=...`.
2. Deploy both keys, old first; verification tries in order.
3. Re-sign every package with `scripts/sign-module.sh <dir> NEW.pem` (default v6 covers files, declarations, dependency graph and platforms; v4 lacks platforms), repackage, update child registry entries and publish new tags.
4. In the same commit embed the new anchor in `OfficialTrust.ModulePublicKeyPem` and replace the pinned public-PEM SHA-256 in `.github/workflows/release.yml` of `rook`, `rook-modules` and `rook-games`, only after re-signed packages exist. Old clients reject new-key packages; keep old assets until they update, then remove the old key.

### Revocation anchor

1. `rl trust rotate OLD.pem NEW.pem --role revocation --out DIR --yes` stages `RL_REVOCATION_TRUST_KEY=new` and `RL_REVOCATION_PREVIOUS_TRUST_KEY=old`.
2. Deploy the new launcher anchor with that window (deployment config; default install has no previous anchor). Either anchor accepts the document; one `revocations.json` never carries two signatures.
3. Keep signing with the old key while supported clients embed only the old anchor. On switch replace `rook-registry/keys/official-revocation-public.pem` and its SHA-256 in `rook-registry/keys/README.md` (and the role table), sign with `scripts/build-revocations.sh --key <key>`, verify and publish with `release-registry.sh`. Relay revocation is separate: `relay-revocations.json` uses the registry key.

### Registry anchor

No staged rotation command (`rl trust rotate` refuses it); verification never merges roles, so
module keys never join registry trust (FR-0145). `RL_REGISTRY_TRUST_KEY` is the complete
registry-role trust set. One branch commit serves one signature set and production launchers embed
one anchor, so rotation is coordinated:

- **Staged override check:** point `RL_REGISTRY_TRUST_KEY` at the new key on test clients and verify new-key documents.
- **Flag day:** update every supported client with the new embedded anchor, then publish new-key documents in one window.

Before a `registry-v*` tag replace `rook-registry/keys/official-registry-public.pem` and its SHA-256
in `keys/README.md` (the tag workflow has no `--public-key` override); sign `index.json`, child
registries, `relays.json` and `relay-revocations.json` with the new key and publish a new immutable tag/branch.

## Custody drill

`scripts/check-custody-drill.sh` is the executable rotation/revocation runbook using throwaway
P-256 keys and no official private key:

```bash
./scripts/check-custody-drill.sh
```

It verifies the four anchors agree, exercises the update/manifest rotation window, runs the
registry/revocation/feed publisher end to end, checks module-feed key refusal and runs module
signature and dual-anchor revocation tests. Expects sibling `rook-registry`/`rook-modules` checkouts
(override `RookRegistryRoot`/`RookModulesRoot`). It proves scripts/documents, not custody of official
keys; reviewers, offline backup and two-person acknowledgement remain operator controls.

## Withdrawing a release

Never delete or rewrite published assets, tags or generated branch documents; immutable assets are history.

- Registry discovery: republish the `registry` branch at the previous document commit, or publish corrected documents.
- Official add-on inventory: build from an explicit package allowlist with `Re.ReleaseInventory official-addons build`, sign with the update-role key (`official-addons sign`) and publish snapshot/`.sig`/optional `.sig.next`; `verify` checks against an explicit anchor. Pass `--host-release` to `build|sign|verify` when an add-on pins a bundled release member. No new key/role; module, registry and enrollment keys never authorize the snapshot.
- Module withdrawal: add an entry (`id`, optional `version`/`sha256`, `reason`) in the revocation builder, publish a new registry release; the package remains but the signed feed refuses it.
- Official add-on withdrawal: publish a higher-generation signed inventory dropping the entry; next generation/startup disables admission; already-executed code is recalled only by process replacement.
- Launcher: no revocation feed and `rl update` never downgrades; publish a higher signed version, rotate the update anchor on compromise.
- Relay: add URL to `relays/revoked.json`, rebuild/re-sign `relay-revocations.json`, publish.

Record incident, affected ids/digests and verification output in the external signing log.

## Operator checklist

Before signing:
- [ ] Active CI role keys exist only in the release environment; the approved encrypted offline backup is the only other copy; revocation key stays offline.
- [ ] Two-person approval recorded; operator can name the fingerprint and expected anchor.
- [ ] Tagged commit carries the version bump/anchor change; `scripts/release.sh check` and `scripts/check-trust-anchors.sh` pass.
- [ ] CI `./gate.sh` passes with `RL_REQUIRE_SIGNED_MODULES=1`; no intended artifact unsigned.
- [ ] Registry: `./scripts/gate.sh` passes, archives staged, `revocations.json` signed.
- [ ] Offline backup was restored at its recorded fingerprint in the last drill.

After signing:
- [ ] Workflow green; no secret/key path in logs; runner was ephemeral.
- [ ] Release has `SHA256SUMS`, `SHA256SUMS.sig`, `update.json`, `update.json.sig`, `BUILD-STAMP`; `.sig.next` only for rotation.
- [ ] `rl update check` verifies; pinned `rl module verify` and `rl module registry verify` pass; `rl module audit` reports no signer-change finding.
- [ ] Tag, fingerprint, digests and verification output are in the external log.
- [ ] Rotation window has an owner/end date; previous secret/variable/environment removed when it closes, retired key recorded as out of service.
