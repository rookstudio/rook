# Netplay

Status: **implemented (Linux TCP+UDP, foreground and daemon-owned sessions)**. The `rl party
host|join` path, custom relays through `--relay`/`ROOK_NET_RELAY`, daemon-hosted `--background`
sessions, `party status/leave`, the Rust `rook-net` iroh sidecar, the `RLPARTY1` envelope,
Minecraft LAN discovery, Quick Play, live connection stats and the desktop Play together panel are
implemented and tested. The module is a registry provider at
`rook-modules/modules/Re.Module.Netplay`; the base launcher still ships only accounts and sharing.

Linux TCP and UDP host/join are proven end to end. The Windows x64 sidecar is cross-built with
`cargo-xwin`, packaged beside the Linux binary, and exercised by a native `windows-latest` job that
hosts and joins a local echo server; a native Windows game-client run remains open. A signed
community relay directory with measured relay selection, per-guest admission/revocation,
reconnect, QUIC Datagram, and game adapters beyond Minecraft remain open.

## 1. Decision

Rook should ship a game-neutral **party/session layer**, not a VPN:

- **Default data plane:** a userspace, flow-oriented tunnel over `iroh` — QUIC bidirectional
  streams for TCP game flows and length-prefixed UDP frames over per-source QUIC streams, with
  relay fallback. UDP never relies on QUIC datagram MTU.
- **Room model:** a short-lived `RLPARTY1:` invite code that carries a session id, the host's
  endpoint key, relay hints, the declared game port/protocol, a TTL and a password flag. It is a
  discovery hint, never a bearer credential.
- **Game adapters:** each game module implements `INetplayGame` to discover the host endpoint and
  inject the guest's join address. The base launcher stays game-free.
- **Product relay:** a self-hosted `iroh-relay` on a small VPS is the product-safe default; iroh
  Pro is the zero-ops upgrade; iroh public relays are best-effort hobby infrastructure only. A
  host or guest can point at a custom relay with `--relay` or `ROOK_NET_RELAY`; iroh public relays
  stay the default when neither is set.
- **Optional overlays:** BYO ZeroTier for L2/broadcast titles, BYO Tailscale/Headscale/NetBird
  for L3 power users. Rook detects them; it does not bundle their drivers or controllers.

The layer deliberately gives up protocol transparency, broadcast, and source-IP fidelity. Those
are supplied, when needed, by optional overlays or per-game adapters — not by the default tunnel.

## 2. Why this shape

### 2.1 Direct paths are not the default case

The largest public measurement of a production NAT-traversal protocol (IMC '26, 4.4M attempts,
85k+ networks) reports **70% ± 7.1% conditional direct success**; 36% of NAT'd peers never secure
a relay reservation, so end-to-end success is lower. Symmetric NAT succeeds at ~40%. TCP and QUIC
are statistically indistinguishable at ~70%.

For planning, assume **65–70% per pair** and **30–50% of pair-legs relayed**. At six players, even
at 70% per pair, about **83% of sessions contain at least one relayed guest** (`1 - 0.7^5`).
Relay is a normal path, not an exception. iroh's "roughly 9 out of 10" is a vendor estimate, not
a measurement; do not size capacity from it.

### 2.2 A userspace tunnel is the only no-driver default

L2/L3 overlays need a kernel tunnel device (TUN/TAP, Wintun, utun) or a system extension. That
means administrator/root installation, driver or entitlement signing, and a wider exposure
surface. The userspace plane needs none of that and forwards only the declared game port.

The cost is per-game work: a generic TCP/UDP tunnel does not make a game joinable by itself. The
host must expose a forwardable endpoint, and the client must accept an injected address. Games
that only expose a Steam/EOS lobby or a game-owned signaling control plane are not reachable by an
IP tunnel; they are explicit non-goals.

### 2.3 What each shape is for

| Shape | What it buys | What it costs | Role |
|---|---|---|---|
| Userspace `iroh` flow tunnel | No driver/admin; QUIC streams and datagrams; E2E; relay fallback | Per-game adapters; no broadcast; no source-IP fidelity | **Default** |
| L2 overlay (ZeroTier, n2n) | Real LAN, broadcast/multicast, protocol-transparent | Virtual adapter/admin; host exposure; controller licensing | Optional BYO adapter |
| L3 overlay (Tailscale, Headscale, NetBird, Nebula) | IP-level transparency, ACLs, mature ops | Adapter/admin; no broadcast; account/control plane | Optional BYO adapter |
| Hosted relay (e4mc, playit, EOS P2P) | Zero-install or game-specific ingress | Third-party ToS/limits; game-specific; relay latency | Fallback / ingress mode |

Cloudflare Tunnel is TCP/WebSocket only; Spectrum UDP is an Enterprise paid add-on. Steam SDR
requires a game shipping on Steam plus a game coordinator. EOS P2P is an SDK transport for an EOS
product, not a virtual LAN. None is a generic free game relay.

## 3. Product model

### 3.1 Host and join

1. Host starts the game's own host action (for Minecraft: Esc → **Open to LAN**), then runs
   `rl party host --game minecraft --yes`. The Minecraft module first reads the LAN beacon
   (`224.0.2.60:4445`) and validates the advertised port over loopback TCP. If multicast cannot
   loop back on a host with virtual adapters, it falls back to a bounded Minecraft status ping of
   local TCP listeners. The command stays in the foreground unless `--background` gives the
   session to the daemon; Ctrl+C or `party leave` stops it.
2. Rook prints a `RLPARTY1:` code. A UDP game adds `--udp-port`; the invite carries both ports and
   uses protocol v2. Pass `--relay <url>` (a comma-separated list is accepted in the one flag) or
   set `ROOK_NET_RELAY` to seed the relay map; a private relay also needs
   `ROOK_NET_RELAY_TOKEN`. The invite carries the host's relay hints so a guest can reach the same
   relay without local configuration.
3. Guest runs `rl party join <code> --launch --yes`; the sidecar connects, and the Minecraft module
   launches the selected instance with `--quickPlayMultiplayer 127.0.0.1:<local-port>`. Without
   `--launch`, Rook prints the address to enter manually. Relay precedence is explicit `--relay`,
   then `ROOK_NET_RELAY`, then the invite's relay hints; with none of those the join uses iroh's
   public relays.
4. Only the declared TCP/UDP ports are forwarded. There is no admission prompt or password in this
   version: possession of the code is the session capability until it expires.

```mermaid
flowchart LR
  G[Guest game] -->|127.0.0.1:proxy| GP[guest proxy]
  GP <-->|QUIC stream or datagram| HP[host proxy]
  HP -->|127.0.0.1:game port| W[host game]
  C[RLPARTY1 code] --> GP
  C --> HP
```

The honest promise is **one code, one click per player, plus the host's in-game host action**. A
launcher cannot press "Open to LAN" in vanilla Minecraft; a companion mod (`Auto LAN`-style) or a
dedicated-server autopilot is a later opt-in, not the v1 default.

### 3.2 Invite code

```text
RLPARTY1:<base64url(gzip(canonical JSON))>
```

Fields implemented in v1: session id, iroh endpoint ticket, game id, TCP/UDP ports, expiry, relay
hints and a per-session tunnel token. Roster cap, password proof and `shareProfile` are planned,
not present in the current envelope.

Treat the code as a secret: the token is a bearer capability for the tunnel until its expiry. The
host checks it before accepting flows, but there is no account identity or admission prompt in this
version. The long-term design is to keep the code a discovery hint and authorize joins through the
endpoint handshake plus host admission; that is not what ships today.

### 3.3 Build sync

Reuse `rl share`: the party code carries a short reference to a share profile (or a feed URL), not
the whole profile. Guests can import/sync the exact instance build through the existing sharing
machinery. Large modpack/world transfers must bypass the relay (direct path or self-hosted relay);
one 300 MB pack to six players is ~1.8 GB, more than a day of gameplay egress.

## 4. Game support matrix

| Game | Host mode | Endpoint | Join injection | Phase |
|---|---|---|---|---|
| Minecraft Java | In-game LAN world (v1); dedicated autopilot later | TCP; ephemeral LAN port from 4445/log | `--quickPlayMultiplayer host:port` (1.20+); `--server/--port` only ≤1.19.4 | **1** |
| Terraria | Host & Play or dedicated server | TCP 7777 | Direct-connect address; manual UI | 1.5 |
| RimWorld | Modded client listen server; no dedicated server | TCP | Direct-connect address; manual UI | 1.5 |
| Space Station 14 | Launcher-started server | UDP 1212 + TCP 1212 status | `ss14://host:1212` / autojoin | 1.5 |
| Hytale dedicated | Launcher/host-started server | UDP/QUIC 5520 | Direct connect / server list | 1.5 |
| Valheim (Steam backend) | Dedicated server or Steam P2P | UDP 2456–2457 for dedicated | `+connect host:port` (Steam backend) | 1.5 |
| Hytale friend world | In-game share code | UDP/QUIC + candidate list | Rewrite/append a candidate pointing at the tunnel; **test** | 2 (experiment) |
| Minecraft Bedrock | BDS/Geyser or in-game | TCP signaling + one multiplexed UDP media port | `minecraft://connect?serverUrl=…&serverPort=…`; public candidate advertisement | 2 |
| Deep Rock Galactic | Steam lobby | — | Steam lobby only | Non-goal |
| Valheim Crossplay | PlayFab relay | — | PlayFab join; no local/loopback address | Non-goal |
| Steam/EOS matchmaking-only | — | — | Game-owned control plane | Non-goal |

Minecraft Bedrock is not "impossible": current BDS multiplexes players onto one UDP port and
serves HTTP signaling on TCP, so a TCP+UDP forward plus a public candidate advertisement can work.
It is phase 2 because it needs signaling/ICE awareness and a join URI, not a generic UDP tunnel.
Hytale share codes are Base64/compressed JSON with a `Candidates` array, so a candidate rewrite is
plausible; it must be proven against a live client before it is called supported.

## 5. Rook integration

### 5.1 Module and contracts

Ship one first-party provider module, `Re.Module.Netplay`, that owns transport, relay admission and
per-game adapters. Core gains exactly one seam, not a netplay service:

The implemented seam is deliberately smaller than a transport abstraction:

```csharp
public interface INetplayGame
{
    string GameId { get; }
    Task<NetplayHostEndpoint?> DiscoverHostAsync(CancellationToken ct);
    Task<NetplayJoinResult> LaunchJoinAsync(
        string? instance, string host, int port,
        IExecutionContext context, CancellationToken ct);
}
```

`NetplayGameRegistry` is seeded in every `ModuleServices`, so a game module and the provider may
load in either order. A game module registers its adapter during `Register`; the base launcher
still knows nothing about specific games.

`rl party host|join --background` submits an ordinary daemon command session. The daemon owns the
command child; the sidecar it starts is a durable process session in the shared process ledger.
The module writes a private session record with the invite or local address and that process
session id and pid, so a later process can show and stop the session without keeping module code
alive. This is the process ledger, not a second netplay RPC; `rookd` remains a stateless gRPC edge.
`party leave` cancels the daemon operation when it exists and stops the sidecar by process session
id. A foreground command keeps its parent-death watcher and removes its record when it exits.

### 5.2 Transport implementation

A separate Rust helper (`rook-net`) is the lowest-risk path:

- Rook already ships a Rust `rookd`; cargo is in the gate.
- `iroh` is a Rust library; the C# FFI surface is undocumented (`iroh-c-ffi` README is a 50-word
  build stub), while community .NET bindings exist but are unproven for this use.
- A helper isolates QUIC/NAT/relay code and can be packaged per RID like `rookd`.

The helper speaks newline-delimited JSON events on stdout and receives a per-session token through
`ROOK_NET_TOKEN`. The control stream carries `ROOKNET1 <token>` for raw TCP or
`ROOKNET2 <token>` for typed flows; only the declared TCP/UDP ports are forwarded and the sidecar
enforces the session TTL and parent death. A UDP flow is one QUIC bidirectional stream carrying
length-prefixed datagrams, keyed by the local or remote UDP source.

Relays come from `--relay`/`ROOK_NET_RELAY`: the launcher splits a comma/space/semicolon
separated list and passes each URL as a repeated `--relay`, with `ROOK_NET_RELAY_TOKEN` forwarded
only when a private relay is configured; invite hints are supplied by the join code. For a
`--background` session the command child belongs to the daemon, so it inherits the daemon's
environment: export `ROOK_NET_RELAY_TOKEN` before starting the daemon (the CLI never puts the
secret into the submit argv). A foreground session takes the token from the CLI environment. The sidecar
binds its endpoint to that relay map; with no relay configured it uses iroh's public relays. It
emits a `stats` JSON event alongside `hosting`/`joined`/`stopped` carrying `path`, `rttMs`,
`sentBytes`, `receivedBytes`, `lostPackets`, `connections`, `relay` and an `updatedAt` sample
timestamp; the `party status` view exposes that timestamp as `telemetryAt`. Both roles sample
live connections every five seconds; the host aggregates every guest connection into one row.
`party status` reads telemetry from the session record's durable log tail, so a remembered
session still reports its last sample after the command process is gone. Missing samples stay
absent rather than being reported as zero.

### 5.3 CLI and desktop

```text
rl party host --game minecraft --yes
rl party host 7777 --udp-port 7777 --yes --background
rl party host --game minecraft --relay https://relay.example --yes
ROOK_NET_RELAY=https://relay.example ROOK_NET_RELAY_TOKEN=<token> rl party host --game minecraft --yes
rl party join CODE --launch --yes [--instance NAME]
rl party join CODE --udp-local-port 0 --yes --background
rl party join CODE --relay https://relay.example --yes
rl party status
rl party leave SESSION
```

Without `--background` the command stays in the foreground and Ctrl+C stops it. With
`--background` the daemon starts the session and returns the invite or address. `party status`
resolves the record's process session and reports a live sidecar as running even when the daemon
operation is gone; `party leave` stops that sidecar by session id and then removes the record.
Each status row carries `path`, `rttMs`, `sentBytes`, `receivedBytes`, `lostPackets`,
`connections`, `relay` and `telemetryAt` when the sidecar has sampled them. The desktop Play
together panel uses the same four commands and its typed `party status` payload; it has no separate
RPC. It exposes host, join, copy, UDP ports, launch, stop and one compact telemetry line per
session (`direct · 24 ms · 1 peer · 1.2 MB ↑ / 4.5 MB ↓`), with the relay URL and sample time kept in
the detail tooltip. Fields the daemon did not report are omitted.

### 5.4 Prerequisite: Minecraft Quick Play

Rook emits `--quickPlayMultiplayer <host:port>` for Minecraft 1.20+, which replaced the removed
`--server`/`--port` pair, and keeps the legacy pair only for ≤1.19.4. The gate in
`Re.Eco.Minecraft` now recognizes both naming eras:

- legacy releases `1.20`–`1.21.11`, and legacy snapshots from `23w14a`;
- calendar releases `26.1`, `26.3`, `26.1.1` (`YEAR.DROP[.HOTFIX]`);
- calendar development builds `26.4-snapshot-10`, `26.4-pre-3`, `26.4-rc-1` and the first
  `25.4-snapshot-1`.

Minecraft 26.1 requires Java 25 (`java-runtime-epsilon`); ReLib maps that Mojang component and
major 25 so managed Java resolution does not silently fall through to another vendor. Calendar
versions also sort by year/drop/hotfix/stage/revision in the catalog and version-range matcher,
because a dotted string comparison puts `26.4-snapshot-10` before `26.4-snapshot-9`.

### 5.5 Session durability

Modules are trusted in-process code, not a sandbox. A background netplay sidecar is owned by the
durable `IProcessSessions` ledger, not by the daemon command child that started it. The child omits
`ROOK_NET_PARENT_PID`, so the sidecar survives the CLI, the desktop and a daemon restart. Its TTL
and an explicit `party leave` are the lifetime bounds; `party status` resolves the record's process
session id and reports a live sidecar as `running`, an exited or unknown one as `not-running`, and
a recorded failure as `failed`. `party leave` stops the process session (best effort) and cancels
the daemon operation when it still exists, then removes the record. A record written before the
ledger carried the id has no verified process start time, so it is only cleared.

## 6. Relay and economics

| Tier | What it is | Cost | Use |
|---|---|---|---|
| iroh public | Shared, no auth, rate-limited, no SLA | $0 | Hobby/dev only |
| iroh Pro | Shared authenticated relays, 10k concurrent, 5 MB/s, 100 GB egress | $19/mo + $0.09/GB | Zero-ops product upgrade |
| iroh Dedicated | Single-tenant, 60k concurrent, no rate limit, 250 GB | +$199/mo/region | SLA/isolation, not egress |
| Self-hosted `iroh-relay` | €5–6/mo VPS, ~20 TB traffic, rate limiting off by default | ~€0.03–0.11 per MC game-hour amortized | **Product default** |

A six-player Minecraft game-hour is ~0.5–1.5 GB relayed. 100 GB covers ~65–200 fully-relayed MC
hours; direct paths stretch that by an order of magnitude. The 5 MB/s limit is 18 GB/h per
connection and never binds on gameplay. The real egress risk is modpack/world transfer, not play.

Custom relays are already selectable per session: `--relay` (comma-separated in one flag) or
`ROOK_NET_RELAY` points the sidecar at an operator's `iroh-relay`, and `ROOK_NET_RELAY_TOKEN`
authenticates a private one. That is client-side configuration, not the product default: a signed
community relay directory with measured selection and a relay-operated token broker remain
future work.

The product relay is not just a VPS: it needs a token broker. iroh's API key is a project-wide
root credential; it cannot be embedded in a distributed launcher. A Rook-operated relay should use
`DynAccessControl` with short-lived, session-bound tokens minted by a small backend, with live
revocation. The relay's default `AllowAll` is the freeloading bug; public relays are the
zero-config default only because they are rate-limited and unauthenticated.

## 7. Security and consent

- The `RLPARTY1` code is a capability in v1: it carries a per-session token, checked by the host
  sidecar. Treat it as a secret and let it expire. A future version keeps the code a discovery
  hint and adds endpoint authentication plus host admission.
- Only the declared TCP and UDP game ports are forwarded. There is no default route, no LAN peer
  discovery, no filesystem or daemon RPC exposure. UDP is framed over QUIC streams, so the sidecar
  does not expose a general IP tunnel or a datagram amplification surface.
- TTL is enforced by both the invite and the sidecar; code replay within the TTL is accepted by
  design, so rotate the code by restarting the host. Host admission and password proof are planned.
- QUIC/TLS is end-to-end; a relay sees ciphertext and metadata only. `ROOK_NET_RELAY_TOKEN`
  authenticates a private relay and stays deployment configuration; invites carry relay hints, not
  the token. Stats expose path, relay and traffic counters to the local operator only.
- L2/L3 overlays are opt-in and BYO. They expose the host more broadly; use ACLs/firewall and do
  not join a shared L2 with strangers. ZeroTier Free has no flow rules; Tailscale ACLs can
  restrict to the game port.
- Do not bundle ZeroTier's controller: the agent is MPL-2.0, but the controller/nonfree subtree is
  source-available non-commercial. Do not embed iroh's project API key. Do not use Steam SDR or
  EOS P2P for arbitrary apps.
- Test anti-cheat behavior per game; a userspace proxy is less invasive than a virtual adapter but
  is not guaranteed invisible.

## 8. Testing and acceptance

Hermetic:

- Invite envelope round-trip, expiry, tampered/malformed/oversized codes and duplicate-adapter refusal.
- Minecraft `224.0.2.60:4445` parser, local-source filter, loopback TCP probe, port-change retry.
- Multicast-blocked fallback: Minecraft status ping of local TCP listeners, with a bounded reader
  and refusal of unrelated services.
- Version-gated launch args: Quick Play on 1.20+, legacy `--server/--port` on ≤1.19.4.
- Per-launch join address/port pairing; an address from netplay never inherits an instance's old port.
- TCP and UDP proxy: partial reads/writes, half-close, idle timeout, backpressure, max flow size.
- UDP framing: datagram boundaries, zero-length datagrams, oversized-frame refusal and stream
  cancellation without losing a header.
- Daemon background session: submit, ready record, status, cancel and cleanup across CLI exit.
- Netns NAT matrix: full-cone, restricted, port-restricted, symmetric, CGNAT (RFC 6598), IPv6;
  assert direct vs relay and measure setup time.
- Relay fallback: force relay, kill direct path, verify reconnect and ciphertext-only relay.
- Relay resolution: explicit `--relay` beats `ROOK_NET_RELAY`, which beats invite hints; a
  comma-separated list and `ROOK_NET_RELAY_TOKEN` reach the sidecar; default stays public relays.
- Stats: `stats` event parse, absent-field omission, host five-second aggregation, and telemetry
  recovery from the durable log tail after the command process exits.

Live:

- Two machines on the same LAN; two on different NATs; one CGNAT/mobile.
- Minecraft Java: host opens LAN, guest joins by code; check world load, chunk streaming, ping.
- Terraria, RimWorld, SS14, Hytale dedicated, Valheim Steam dedicated as adapters land.
- Soak: 2-hour session, module reload, daemon restart, network change (Wi-Fi → wired).
- Read `party status` stats to compare RTT, throughput, packet loss and relay egress per game-hour
  on direct and relayed paths.

Acceptance for v1: Minecraft Java host/join by one code on Linux and Windows; direct and relayed
paths both work; only the game port is reachable; Quick Play works on 1.20+ and the calendar
scheme; a 2-hour session survives without crashes; `party status` reports the live path, RTT and
traffic counters. Code replay within the TTL is accepted in v1. The Linux TCP and UDP paths are
proven end-to-end through the CLI; the Windows sidecar TCP and UDP host/join is proven by the
native Windows CI job, while a native Windows game run and a relayed path remain open.

## 9. Roadmap

| Phase | Scope | Effort |
|---|---|---|
| 0 | ReLib Quick Play + version gate; fix launch tests — **implemented** | ~1 week |
| 1 | `Re.Module.Netplay` provider package, `rook-net` iroh helper, `RLPARTY1`, Minecraft LAN discovery/status fallback and Quick Play launch, TCP+UDP CLI host/join, daemon-owned background sessions, `party status/leave`, custom relays (`--relay`/`ROOK_NET_RELAY`/token), live stats and desktop telemetry, desktop Play together panel — **implemented on Linux and native-Windows-CI-sidecar-tested**; native Windows game run, signed relay directory/measured selection, admission and reconnect remain | 2–4 weeks |
| 2 | Self-hosted relay + token broker; signed community relay directory with measured selection; per-guest admission/revocation; Terraria/RimWorld/SS14/Hytale dedicated/Valheim Steam; e4mc/Auto LAN opt-in fallback | 2–4 weeks |
| 3 | Bedrock TCP+UDP forward + candidate advertisement; Hytale share-code candidate rewrite; optional BYO ZeroTier L2; MC dedicated autopilot | 3–6 weeks |

Non-goals: DRG (Steam lobby), Valheim Crossplay (PlayFab), Steam/EOS matchmaking-only games, a
generic "all games" badge, and bundling a VPN driver/controller.

## 10. Open questions

- No measured benchmark of a userspace QUIC tunnel for game traffic (RTT, throughput, >1200-byte
  UDP datagrams). This is the main unproven assumption of the default.
- iroh C# FFI is undocumented; the Rust helper is the plan. The Windows x64 sidecar is cross-built,
  statically links the CRT, and passes a native TCP+UDP host/join smoke test; native Windows game launch and
  macOS packaging remain unproven.
- Bedrock's NetherNet path needs a TCP signaling forward plus a public UDP candidate; test with
  BDS/WaterdogPE and a real client before calling it supported.
- Hytale share-code candidate rewriting is plausible but unproven; test against the live client.
- A background sidecar now outlives the daemon command child through the durable process ledger,
  but its TTL is the only bound besides `party leave`. A supervised record from before the ledger
  is only cleared, never stopped by pid.
- Explicit custom relays and live stats are implemented; a signed community relay directory with
  measured relay selection, per-guest admission prompt/revocation, reconnect, QUIC Datagram and
  game adapters beyond Minecraft remain open.
- Relay egress for modpack/world transfers; cap or bypass before a public launch.

## 11. Community relays, sidecar ownership, and adjacent ideas

These are review notes, not v1 requirements; they record what is worth borrowing and what is not.

### 11.1 Signed relay directory

A community relay model fits Rook's registry better than "players are the relays":

**Not implemented yet.** v1 ships explicit per-session relays (`--relay`/`ROOK_NET_RELAY` plus
`ROOK_NET_RELAY_TOKEN`); a signed directory and measured selection are future work.

- Publish a signed `relays.json` through `rook-registry`, using the same jsDelivr mirror and
  offline-grace behavior as the module index. A dedicated relay key, separate from the release
  key, is preferable; it must have its own revocation path.
- Anyone can run `iroh-relay` (binary or Docker) and submit an entry with region, contact and
  capacity. The client picks by measured ping and falls back to the next entry.
- The ticket carries relay hints, so discovery does not depend on DNS or a live directory at join
  time; the directory is for bootstrapping and rotation.
- Relays see ciphertext only. They are still a bandwidth and abuse surface: rate-limit, cap
  sessions, and do not let a relay be used as a general-purpose proxy.

**Peer relay is not a v1 feature.** iroh does not ship player-as-relay out of the box; a
volunteer peer relay adds churn, NAT reachability, bandwidth and abuse problems. Treat it as a
later experiment, not the zero-infrastructure answer. "No infrastructure" still means someone
runs a relay for the hard NAT cases.

### 11.2 Sidecar ownership and IPC

The Rust `rook-net` sidecar is owned by the C# daemon through `IProcessSessions`, not by `rookd`:

- `rookd` stays a stateless gRPC edge; the daemon owns the command child, the sidecar and its
  cancellation.
- The child is an ordinary daemon command session; the sidecar is a durable process session, so
  status and leave resolve it by id instead of needing a second netplay socket.
- The daemon keeps the sidecar alive across UI restarts; the desktop is a client, not the owner.
- One sidecar per session, bounded by its TTL. A daemon restart does not end it; `party leave`
  stops it by process session id and removes the record.

### 11.3 DHT and fake LAN announcements

- A DHT (mainline BitTorrent or iroh's optional lookup) is useful for resolving a short code to a
  host key, but it is not required for ticket-based invites. v1 should be **ticket-only**: no
  lookup latency, no third-party discovery dependency, no privacy leak of who is hosting.
- A synthetic Minecraft LAN announcement (`224.0.2.60:4445`) can make a tunneled world appear in
  the in-game list, but the client also binds that port for its own scanner. It is
  version-sensitive and can conflict; use Quick Play as the primary path and keep synthetic LAN
  as an optional mod/L2 feature, not a transport guarantee.

### 11.4 Declarative game recipes

If Rook adds community-authored declarative game recipes, a `net` block should declare ports,
protocol and join mode (direct address, share code, Steam lobby, non-goal). The netplay layer can
then synthesize a basic `INetplayGame` adapter from the recipe instead of requiring C# for every game. This
is adjacent work, not a dependency: netplay v1 should ship with a hand-written Minecraft adapter
and not wait for the recipe schema.

## Evidence

Primary sources for the claims above:

- iroh: <https://docs.iroh.computer/concepts/relays>, <https://docs.iroh.computer/relays/rate-limiting>, <https://www.iroh.computer/pricing>.
- NAT measurement: IMC '26 DCUtR study, "Large-Scale Measurement of NAT Traversal for the
  Decentralized Web"; Ford et al., USENIX 2005.
- Minecraft: <https://minecraft.wiki/w/Multiplayer>, <https://minecraft.wiki/w/Quick_Play>,
  <https://minecraft.wiki/w/Java_Edition_client_command_line_arguments>.
- Minecraft versioning: <https://www.minecraft.net/en-us/article/minecraft-new-version-numbering-system>,
  <https://minecraft.wiki/w/Version_formats#Release>, <https://minecraft.wiki/w/Java_Edition_26.1>.
- Bedrock: <https://minecraft.wiki/w/NetherNet>, playit Bedrock/NetherNet support page.
- Hytale: <https://hytalewiki.org/w/Share_code>, Hytale server API `IceCandidate`.
- Overlays: <https://tailscale.com/pricing>, <https://www.zerotier.com/pricing/>,
  <https://docs.zerotier.com/bridging/>.
- Rejected relays: Cloudflare Tunnel/Spectrum protocol matrix, Steam SDR, EOS P2P reference.
