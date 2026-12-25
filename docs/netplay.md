Status: current · Owner: rook · Read next: [cli.md](cli.md), [sharing.md](sharing.md)

# Netplay

Implemented: `rl party host|join`, custom relays (`--relay`/`ROOK_NET_RELAY`), daemon
`--background` sessions, `party status|leave`, Rust `rook-net` iroh sidecar, `RLPARTY1` envelope,
optional outer `RLPARTYE1` profile attachment from the desktop companion, Minecraft LAN discovery,
Quick Play, live stats and a native desktop Netplay view (`netplay.status`) with active sessions
first, Join by invite, Host a game, invitation copy, status and stop. Provider:
`rook-modules/modules/Re.Module.Netplay`; base launcher ships no game or netplay provider. The
native view is an optional trusted companion of that module and appears only while the module is
active; otherwise the host-rendered data surface keeps remembered sessions and reviewed host/stop
forms. The Netplay provider is optional in [Nightly](install.md#rook-nightly).

Linux TCP/UDP host/join is proven end to end. Windows x64 sidecar is cross-built with `cargo-xwin`,
packaged beside the Linux binary and exercised by native Windows CI (local echo host/join); native
Windows game-client run is open. Per-guest admission and reconnect are implemented;
`scripts/test-net-live.py` proves admission, drop/reconnect, echo and kick/denial over real iroh
sockets on Linux. Minecraft, Terraria and SS14 adapters have hermetic launch tests; live client runs
unverified. Valheim has no adapter (no join address; Steam `+connect` unproven). A signed relay
directory is published by `rook-registry` (local file or registry URL, verified cache, measured TCP
selection). Live relayed-path proof, relay token brokering, QUIC Datagram and remaining adapters
(RimWorld, Hytale dedicated, Valheim) remain open.

## 1. Decision

Ship a game-neutral **party/session layer**, not a VPN:

- **Data plane:** userspace flow-oriented tunnel over `iroh` — QUIC bidirectional streams for TCP, length-prefixed UDP frames over per-source streams, relay fallback; UDP never relies on QUIC datagram MTU.
- **Room:** short-lived `RLPARTY1:` invite code with session id, host endpoint key, relay hints, declared game port/protocol and TTL (password proof planned). Discovery hint, never a bearer credential.
- **Adapters:** games implement `INetplayGame` to discover the host endpoint and inject the guest join address; base stays game-free.
- **Relay:** self-hosted `iroh-relay` on a small VPS is the product-safe default; iroh Pro is zero-ops upgrade; iroh public relays best-effort hobby infra. `--relay`/`ROOK_NET_RELAY` selects custom.
- **Overlays:** BYO ZeroTier for L2/broadcast, Tailscale/Headscale/NetBird for L3; Rook detects, never bundles drivers/controllers.

Gives up protocol transparency, broadcast and source-IP fidelity; overlays or per-game adapters supply them.

## 2. Why this shape

Production NAT measurement (~4.4M attempts) shows ~70% conditional direct success, symmetric NAT
~40%, TCP/QUIC similar. Plan 65–70% per pair and 30–50% relayed legs; at six players ~83% of
sessions contain a relayed guest. Relay is normal; do not size from vendor "9/10" estimates.
L2/L3 overlays need kernel drivers/admin/signing and widen exposure; the userspace plane needs none
and forwards only declared ports, at the cost of per-game adapters and no broadcast/source IP.
Games reachable only via Steam/EOS lobby or game-owned signaling are non-goals.

| Shape | Buys | Costs | Role |
|---|---|---|---|
| Userspace iroh tunnel | No driver/admin; QUIC streams/UDP framing; E2E; relay fallback | Adapters; no broadcast/source-IP fidelity | **Default** |
| L2 overlay (ZeroTier, n2n) | Real LAN/broadcast/transparent | Virtual adapter/admin; exposure; licensing | Optional BYO |
| L3 overlay (Tailscale/Headscale/NetBird/Nebula) | IP transparency, ACLs | Adapter/admin; no broadcast; control plane | Optional BYO |
| Hosted relay (e4mc/playit/EOS) | Zero-install/game ingress | ToS/limits; game-specific | Fallback/ingress |

Cloudflare Tunnel is TCP/WebSocket only; Spectrum UDP is Enterprise; Steam SDR needs a Steam game +
coordinator; EOS P2P is an SDK transport. None is a generic free relay.

## 3. Product model

**Host and join.** Host starts the game's own host action (Minecraft: Esc → **Open to LAN**) then
`rl party host --game minecraft --yes`. Minecraft reads the LAN beacon (`224.0.2.60:4445`),
validates the port over loopback TCP, and falls back to a bounded status ping of local listeners if
multicast cannot loop back. Foreground unless `--background`; Ctrl+C or `party leave` stops it.

Rook prints an `RLPARTY1:` code. UDP games add `--udp-port` (invite carries both ports, protocol
v2). Relays: `--relay <url>` (comma list), `ROOK_NET_RELAY`, signed local directory
`ROOK_NET_RELAY_DIRECTORY` or `ROOK_NET_RELAY_DIRECTORY_URL`, private relay token
`ROOK_NET_RELAY_TOKEN`. Revocations come from sibling `relay-revocations.json` or
`ROOK_NET_RELAY_REVOCATIONS_URL`; revoked canonical URLs are removed before measurement and from
hints; malformed/untrusted source refuses with no relays. `issuedAt` watermark refuses older/
rolled-back documents.

Guest runs `rl party join <code> --launch --yes`; sidecar connects and Minecraft launches with
`--quickPlayMultiplayer 127.0.0.1:<local-port>`. Without `--launch`, print the address. Relay
precedence: explicit `--relay`, `ROOK_NET_RELAY`, configured signed directory (measured), invite
hints filtered by configured revocation, else iroh public relays. Explicit relay/env bypasses
directory/revocation loading. Guest reconnects by default with exponential backoff (1,2,4,8,16,
then 30 s) until 10 minutes or TTL; `--no-reconnect` restores single attempt.

Only declared TCP/UDP ports are forwarded. Possession of the code is the capability until expiry;
`--admission` holds new endpoints in `pending` and approves/denies by endpoint id with `rl party
approve|deny` or desktop panel; denied/kicked stays blocked until approved or session end. No
password proof.

```mermaid
flowchart LR
  G[Guest game] -->|127.0.0.1:proxy| GP[guest proxy]
  GP <-->|QUIC stream or datagram| HP[host proxy]
  HP -->|127.0.0.1:game port| W[host game]
  C[RLPARTY1 code] --> GP
  C --> HP
```

Promise: one code, one click per player, plus the host's in-game action. A companion mod (`Auto LAN`)
or dedicated autopilot is future opt-in.

**Invite code.** `RLPARTY1:<base64url(gzip(canonical JSON))>`. v1 fields: session id, iroh endpoint
ticket, game id, TCP/UDP ports, expiry, relay hints and per-session tunnel token. Protocol v2 is
required with a UDP port; decoding requires valid UDP port for `udp`/`tcp+udp`, refuses `tcp` with
UDP port and rejects control characters in session/game ids. Roster cap and password proof are
planned/not present. `RLPARTY1` itself is unchanged and carries no profile. Treat the code as a
secret bearer capability until expiry; admission keys on stable endpoint id (approved reconnects;
denied/kicked stays blocked).

**Optional attached profile.** Desktop may carry one sharing profile outside the invite in an
outer `RLPARTYE1:<base64url(gzip(JSON))>` envelope:
`{version:1, party:"RLPARTY1:…", profile:"<self-contained share code>", profileGameId?}`. Bounds
are 196,608 envelope chars, 131,072 decompressed JSON bytes, 65,536 raw party chars, 49,152 profile
chars and 128 chars for the optional game hint. The raw party is embedded and validated unchanged;
the profile must be an opaque self-contained code (no control characters/whitespace, URL scheme,
backslash, absolute/dot/home path or drive path), never a link or file path. The envelope is only
a transport wrapper: it grants no install, network or profile authority, and CLI/daemon still
accept raw `RLPARTY1` only. Desktop attaches a profile only when the user selects an owned Sharing
profile on an active host card (default is No profile) and copies the invitation; it exports only
that selected profile, wraps only after export succeeds, and writes nothing to the clipboard if
export or wrapping fails. A profile code above the envelope bound cannot be attached; the refusal
is shown and nothing is copied. See [Desktop Netplay](#desktop-netplay-netplaystatus).

**Build sync.** Larger builds reuse `rl share` feeds/files outside the party code. The optional
party attachment carries at most one self-contained profile code (bounded as above) and never a
remote URL or file path; large modpack/world transfers stay off the relay (direct/self-hosted),
because 300 MB × six players is ~1.8 GB, more than a day of gameplay egress.

## 4. Game support matrix

| Game | Host mode | Endpoint | Join injection | Phase |
|---|---|---|---|---|
| Minecraft Java | In-game LAN (v1); dedicated autopilot later | TCP; ephemeral port from 4445/log | `--quickPlayMultiplayer host:port` (1.20+); `--server/--port` ≤1.19.4 | 1 |
| Terraria | Host & Play or dedicated | TCP 7777 | `-join host -port port` (Steam args) | 1.5 adapter; live unverified |
| RimWorld | Modded client listen server; no dedicated | TCP | Direct-connect/manual UI | 1.5 |
| Space Station 14 | Launcher-started server | UDP 1212 + TCP status | `ss14://host:1212` via redial/play | 1.5 adapter; live unverified |
| Hytale dedicated | Launcher/host-started | UDP/QUIC 5520 | Direct connect/server list | 1.5 |
| Valheim (Steam) | Dedicated or Steam P2P | UDP 2456–2457 | No adapter; `+connect` unproven | 2; not implemented |
| Hytale friend world | In-game share code | UDP/QUIC + candidates | Rewrite/append candidate to tunnel | 2 experiment |
| Minecraft Bedrock | BDS/Geyser or in-game | TCP signaling + UDP media | `minecraft://connect?serverUrl=…&serverPort=…`; public candidate | 2 |
| DRG (Steam lobby), Valheim Crossplay (PlayFab), Steam/EOS matchmaking | — | — | Game-owned control plane | Non-goal |

## 5. Rook integration

Netplay is a registry provider; adapters implement `INetplayGame` (discover host endpoint, inject
join). CLI/daemon/desktop use typed `NetplayHost/Join/Status/Leave/Peer` payloads. `rook-net` is a
Rust helper packaged per RID beside the launcher (iroh has no official C# FFI); C# talks over a
framed protocol. One sidecar per session bounded by TTL; daemon owns it across UI restarts; a daemon
restart leaves it until TTL/`party leave`; it uses the durable process ledger. Admission control is
loopback-only TCP with a per-session token (`--control-token`/`ROOK_NET_CONTROL_TOKEN`, 4 KiB lines,
short timeouts); host cannot enable admission without a token.

TCP uses QUIC bidirectional streams; UDP uses length-prefixed frames over per-source streams, never
QUIC datagram MTU. Stats events (path, relay, traffic) are aggregated host-side and local.

```bash
rl party host --game minecraft [--admission] [--relay URL] --yes
rl party host 7777 --udp-port 7777 --yes --background
rl party join CODE [--launch] [--instance NAME] [--udp-local-port 0] [--no-reconnect] [--relay URL] --yes
rl party status
rl party approve|deny|kick SESSION GUEST
rl party leave SESSION
```

### Desktop Netplay (`netplay.status`)

The trusted desktop companion from the optional Netplay module (build-time referenced by source
Desktop builds, mounted only while the `netplay.status` surface is live) renders it as a native
view; when the view is absent, disabled or cannot render the current snapshot, the host shows the
data surface's overview and games sections with the same reviewed host and stop/clear forms. The
view is source-built with the launcher; it is not a packaged standalone client. It never starts a
sidecar, opens a listener or scans the network while displaying status.

**Layout and flow.** Active and remembered sessions come first, with live/failed/not-running/unknown
status, role, game, host port/UDP or the joined loopback address, and player count/latency only when
the sidecar or host telemetry reports them. The Netplay sidebar link shows the live-session count as
a badge and activity while initial loading, preview, join, copy or refresh is in flight. A live host
session offers the profile selector (default **No profile**), **Copy invitation**, and the reviewed
**Stop** action; a dead/failed row offers
**Clear record**. With no live session the two front doors are **Join by invite** and **Host a
game**; they stay available in compact form below active sessions so a running party never blocks
starting or joining another. Hosting picks a supported game from the live adapter/status snapshot,
then opens the reviewed host form (port, UDP, lifetime 1–1440 minutes; default port 0 detects the
running world, UDP off, 120 minutes); confirming starts the background tunnel only, never the game
client or admission control. Stop/clear uses the existing reviewed form item. Every read stays
local; no invite code or control token appears in the surface snapshot, session exchange or
status row.

**Join by invite.** Paste a raw `RLPARTY1` invite or an outer `RLPARTYE1` envelope and preview it.
Read-only `previewInvite` returns only session id, game id/name, host label, ports/protocol and
expiry; endpoint tickets, tunnel tokens and raw codes stay out of previews and session lists. The
preview is bound to a revision; joining reuses that exact revision, so a changed code or stale
preview refuses before any provider work. An attached profile's game hint is compared with the
party game (only an optional `eco:` prefix is ignored): a mismatch blocks Join. When Sharing is
available, Join first calls Sharing's trusted receive exchange, which shows the normal Sharing
preview and explicit consent; declining, cancelling or failing that review joins nothing and
imports nothing. When Sharing is disabled or absent, the view warns and labels the button **Join
without profile**, joining the raw party only. Desktop joining starts the background tunnel without
launching a game (`launch=true` is refused as `netplay.launch-unsupported`); launch separately from
the game workspace or CLI. No module or package is installed from an invite.

**Private exchange surface.** `netplay.status` implements the optional private exchange with
declared actions: read-only `previewInvite`, `sessions` (bounded to 64 rows; optional `gameId`
filter), `games` (display names plus the snapshot host item) and `invite` (a sensitive direct reply
with the live host's raw `RLPARTY1` code for explicit copy only); and effectful `join` declaring
`network`, `process` and `write`. The host plans and reviews every effectful action with explicit
consent; `invite`, `previewInvite` and `join` carry bounded inputs/revisions, and stale or
tampered requests are refused. The desktop uses only the scoped `DesktopSurfaceContext.ExchangeAsync`
and `Profiles` delegates, never daemon internals or another module's providers. If an older host
exposes no exchange delegate, the data surface's host and stop/clear forms still work; join preview
and copy report that the backend exchange is unavailable. Session summaries never contain invite
codes or control tokens; only the direct `invite` reply and clipboard write carry the invite, and
only after the user asks to copy.

**Minecraft Quick Play.** Applies to 1.20+ releases/snapshots from `23w14a`, calendar releases
(`26.1`, `26.3`, `26.1.1`) and calendar development builds; earlier 1.20–1.21.11 use
`--server/--port`. ReLib owns version gating; the adapter never inherits an old port.

**Session durability.** Background sessions are daemon-owned: submit, ready record, status,
cancel/leave, cleanup across CLI exit; daemon restart leaves sidecar running until TTL. Foreground
sessions end with Ctrl+C/`party leave`. Only the active host admits/controls peers.

## 6. Relay economics

| Tier | What | Cost | Use |
|---|---|---|---|
| iroh public | Shared, no auth, rate-limited, no SLA | $0 | Hobby/dev |
| iroh Pro | Shared authenticated, 10k concurrent, 5 MB/s, 100 GB egress | $19/mo + $0.09/GB | Zero-ops upgrade |
| iroh Dedicated | Single-tenant, 60k concurrent, no rate limit, 250 GB | +$199/mo/region | SLA/isolation |
| Self-hosted `iroh-relay` | ~€5–6/mo VPS, ~20 TB traffic, rate limiting off by default | ~€0.03–0.11/MC game-hour | **Product default** |

## 7. Security and consent

- `RLPARTY1` is a bearer capability (per-session token checked by host sidecar); treat as secret and let it expire. Admission keys on stable endpoint id.
- Admission control is loopback-only TCP authenticated by a per-session token (`--control-token`/`ROOK_NET_CONTROL_TOKEN`); token never appears in invite/stdout/status and logs censor it. Cannot enable admission without a token.
- Only declared TCP/UDP ports are forwarded: no default route, LAN discovery, filesystem or daemon RPC. UDP framing over QUIC streams avoids a general IP tunnel/amplification surface.
- TTL enforced by invite and sidecar; replay within TTL accepted by design; rotate by restarting host. Password proof planned; admission does not replace code secrecy.
- Attached profiles ride outside `RLPARTY1` in the bounded `RLPARTYE1` envelope and are never applied silently: the recipient must preview and approve the party, then Sharing previews and requires explicit consent for the profile; refusal, cancellation or import failure joins nothing and imports nothing. URL/file-path forms are rejected in the envelope; only Sharing exports/imports under its own plan, source and local-additions rules. A missing game adapter is named, never installed from an invite.
- Desktop status/session exchange replies contain no invite codes or control tokens. Only an explicit **Copy invitation** fetches the live host code through the sensitive read-only `invite` exchange and writes the clipboard after any selected profile exports and wraps successfully; failed export/wrap copies nothing.
- QUIC/TLS is end-to-end; relays see ciphertext/metadata only. `ROOK_NET_RELAY_TOKEN` stays deployment config; invites carry hints, not tokens. Stats are local-operator only.
- L2/L3 overlays are opt-in BYO and broaden exposure; use ACLs/firewall. Do not bundle ZeroTier's nonfree controller or embed iroh's project API key; do not use Steam SDR/EOS P2P for arbitrary apps. Test anti-cheat per game.

## 8. Testing and acceptance

Hermetic: invite round-trip/expiry/tamper/oversize/port validation; game-id alias matching and
Discord join secret; Minecraft LAN beacon/parser/loopback probe/retry and multicast-blocked status
fallback; version-gated args and per-launch join pairing; TCP/UDP proxy partial I/O, half-close,
backpressure/errors; sidecar token bounds/constant-time, `ROOKNET1` refusal; UDP framing boundaries/
zero-length/oversize; background submit/ready/status/cancel/cleanup; typed payloads/telemetry bounds;
netns NAT matrix (full-cone, restricted, port-restricted, symmetric, CGNAT RFC 6598, IPv6); relay
force/fallback/reconnect/ciphertext; relay precedence and signed directory verification (ES256,
expiry, wrong key, tamper); stats aggregation; admission state machine/control protocol; reconnect
backoff/deadline/`--no-reconnect`.

Opt-in/live: two machines same LAN; different NATs; CGNAT/mobile; Minecraft host/guest live join;
Terraria/SS14 live clients and RimWorld/Hytale/Valheim adapters; 2-hour soak with module reload,
daemon restart, network change; `scripts/test-net-live.py` admission/drop/reconnect/echo/kick;
Windows job local host/join; read `party status` per game-hour.

## 9. Roadmap, open questions and ideas

| Phase | Scope |
|---|---|
| 0 | ReLib Quick Play + version gate; launch tests — **implemented** |
| 1 | Provider, `rook-net`, `RLPARTY1`, Minecraft LAN discovery/Quick Play, TCP+UDP CLI host/join, background sessions, status/leave, custom relays, stats, native desktop view (`netplay.status`) with active-session priority, invitation copy and optional `RLPARTYE1` profile attachment, admission/revocation, reconnect — **implemented Linux + Windows CI sidecar; native Windows game run/live relay proof open** |
| 2 | Self-hosted relay + token broker; Terraria/SS14 live proof; Valheim/RimWorld/Hytale dedicated adapters; e4mc/Auto LAN opt-in fallback |
| 3 | Bedrock TCP+UDP forward + candidate advertisement; Hytale share-code rewrite; optional BYO ZeroTier L2; MC dedicated autopilot |

Open: no measured userspace QUIC tunnel benchmark for game traffic (RTT/throughput/>1200-byte
frames); iroh C# FFI undocumented (Rust helper is the plan; Windows sidecar cross-built/packaged,
native signing open); Bedrock NetherNet needs TCP signaling + public UDP candidate; Hytale share-code
candidate rewriting unproven; relay egress for modpack/world transfers must be capped/bypassed.

Signed relay directory (**partially implemented**): v1 ships explicit per-session relays and a
signed `relays.json` via `rook-registry` (jsDelivr mirror, local dir or URL). Anyone can run
`iroh-relay` and submit an entry with region/contact/limits; tickets carry hints so discovery does
not depend on DNS/live directory at join. Relays see ciphertext only but are a bandwidth/abuse
surface—rate-limit and cap. Peer relay is not v1 (iroh has no player-as-relay). Sidecar ownership:
daemon owns command child, sidecar and cancellation; child is an ordinary session, sidecar a
durable process session; one per session bounded by TTL; desktop is only a client. DHT/fake LAN
announcements and declarative game recipes are ideas, not commitments.

## Evidence

- iroh relays/rate limits/pricing: <https://docs.iroh.computer/concepts/relays>, <https://docs.iroh.computer/relays/rate-limiting>, <https://www.iroh.computer/pricing>
- NAT measurement: IMC '26 DCUtR study, "Large-Scale Measurement of NAT Traversal…"
- Minecraft: <https://minecraft.wiki/w/Multiplayer>, <https://minecraft.wiki/w/Quick_Play>, versioning: <https://www.minecraft.net/en-us/article/minecraft-new-version-numbering-system>
- Bedrock/NetherNet: <https://minecraft.wiki/w/NetherNet>, playit support; Hytale: <https://hytalewiki.org/w/Share_code>, server API `IceCandidate`
- Overlays: <https://tailscale.com/pricing>, <https://www.zerotier.com/pricing/>
- Rejected relays: Cloudflare Tunnel/Spectrum protocol matrix, Steam SDR, EOS P2P reference.
