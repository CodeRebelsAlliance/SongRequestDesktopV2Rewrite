# SongRequest ListenTogether — Milestone Plan

Status: **implemented 2026-12-11 — beta complete (M0–M8)**
Progress: M0–M8 implemented and verified locally: feature flag, protocol/domain
skeleton, machine identity/friends, lobby lifecycle, roles and granular
permissions, shared library catalog, federated search and versioned queue,
host-mixed Ogg/Opus relay with source upload, desktop listening, two-track
prefetch, host-clock/jitter/sequence tracking and 60-second 8-reader soak,
standalone
browser listener page with guest identity, secure library/artwork access and
responsive playback, shared queue provenance, activity feed, presence and
reconnect handling, rate limits, security headers, media validation, token
storage, diagnostics, deployment/user documentation, changelog and version bump.
The Windows/macOS/Android manual acceptance matrix and the 3-hour soak remain
environmental release gates (see `docs/LISTENTOGETHER-ACCEPTANCE.md`).
Feature: **SongRequest ListenTogether** (beta)
Repositories: `SongRequestDesktopV2Rewrite` (desktop/core) and
`../NewSongRequests` (Flask backend + web client)

### Owner decisions

- Identity: **machine identity** (machine name is the user; no account/login
  requirement in v1).
- Audio: **host-mixed relay** (host preserves all playback features and
  publishes one synchronized stream).
- Web client: **separate backend UI** in `NewSongRequests` (same design tokens
  and interaction contract, no shared frontend bundle dependency).
- Host leaves: **end the lobby immediately** (no transfer/grace period in v1).
- Remaining decisions: group-size/quality defaults and whether chat/reactions
  are in v1 or deferred (see §12).

---

## 1. Goal

Let a small group of people listen to one shared, synchronized queue built from
their own libraries, with a host desktop, desktop guests and a browser-only
guest. ListenTogether is a third, optional sharing mode next to the existing
one-way Music Share:

- **Music Share (existing)**: one machine streams audio/metadata to a 6-digit
  receiver. Untouched by this feature.
- **ListenTogether (new)**: a lobby with members, a shared queue, granular
  permissions, a web listener client and host-mixed playback.

### Non-goals for the first release

- No public discovery of lobbies. Lobbies are joined by friend invite or code.
- No cloud library, no upload of permanent files to the backend.
- No attempt to make every listener bit-perfect; the target is stable,
  low-latency synchronized listening.
- No replacement or removal of Music Share or the local API/MCP servers.

---

## 2. Current baseline

### Desktop

- `MusicShareService` (`SongRequest.Core/MusicShareService.cs`) is a one-way,
  6-digit session client using HTTP polling (metadata 500 ms, audio 400 ms).
- `MusicShareAudioPlayer` plays received base64 float chunks through
  `IAudioOutput`.
- `MusicEngine` owns the queue, playback, crossfade, equalizer, normalization,
  prefetch and media-session integration.
- `AppIntegrationServer` + `IntegrationHttpServer` already expose the complete
  app command surface over optional HTTP/WebSocket, including queue/library
  data and live events.
- The Music Share UI is a modal in `newui/musicplayer.html` / `musicplayer.js`.
- There is no identity, friends list, lobby, multi-source queue, permissions,
  clock sync or web listener client.

### Backend (`../NewSongRequests`)

- Flask app with Postgres (`engines/database_engine.py`), Redis and
  `MusicShareManager` (`app/music_share.py`).
- Music Share is an HTTP polling relay with base64 audio chunks.
- `engines/account_engine.py` has a full account/session/2FA/passkey system but
  is not wired into `app/app.py`; the app currently uses a shared bearer token.
- Docker uses **Waitress**, which does not support WebSockets.
- No friend/lobby tables, no avatar storage, no web client for shared listening.

### Consequences

The existing Music Share protocol is a good audio relay prototype but not a
lobby protocol: no membership, no authorization beyond the shared token, no
queue, no clock sync, no multi-source audio and no browser UI.

---

## 3. Product design

### 3.1 Entry points and feature flag

- New config setting `ListenTogetherEnabled` (default **false**) with a
  **Beta** label in Player Settings → Playback (or a dedicated
  “ListenTogether (Beta)” card).
- Listener audio quality is configurable: **320 kbps default**, with 192/256/
  320/510 kbps options (Opus stereo) and a future lossless mode. The setting is
  host-controlled for the lobby but each listener can choose a lower local
  ceiling.
- When disabled, no ListenTogether button, no network calls, no backend
  registration.
- When enabled, a **ListenTogether** action appears in the player’s Share area
  and the existing Share modal gains a third tab/section. The current Music
  Share flow stays exactly as it is.

### 3.2 Lobby UX

One compact modal/side panel, opened from the player:

```
┌ ListenTogether · Beta ─────────────────────────────┐
│ [avatar] Friday Night        code: 7K2M9Q  [Copy] │
│ 4 listeners · Host: Studio-PC        [Invite] [⋮]  │
├────────────────────────────────────────────────────┤
│ Now playing: Song — Artist                          │
│ from Alex’s library · queued by Sam                 │
├────────────────────────────────────────────────────┤
│ Queue                                               │
│ 1  Song A        Alex’s library    queued by Sam    │
│ 2  Song B        Studio-PC         queued by you    │
│ …                                                   │
├────────────────────────────────────────────────────┤
│ [🔊] [⏮] [▶] [⏭] [🔁]        [Members] [Settings]  │
└────────────────────────────────────────────────────┘
```

- `⋮` contains: leave lobby, copy code, lobby settings, permissions, report
  problem, end lobby (host only).
- Members panel: avatars, machine names, online/away state, role badge,
  “invite friend”, “make co-host”, “remove”, permission editor.
- Queue rows show **source machine** and **queued by** with small avatars.
- Activity toast for joins/leaves/skips/permission changes; no persistent
  clutter.
- Motion: panel slide/fade, member presence pulse, queue item insert/remove
  transitions, “now playing” crossfade. Respect `prefers-reduced-motion`.

### 3.3 Roles and permission model

Built-in roles:

| Role | Intent |
|---|---|
| Owner | Created the lobby; full control; ending the lobby ends the session |
| Co-host | Queue/playback/member management except deleting lobby |
| Moderator | Queue moderation and member mute/remove |
| Member | Add songs, control own volume, optional playback controls |
| Guest (web) | Listen, browse host library, queue if granted |
| Listener | Listen only |

Granular capabilities (stored per member, defaulted by role):

`lobby.settings`, `lobby.invite`, `lobby.kick`, `lobby.ban`,
`lobby.end`, `member.role`, `queue.add`, `queue.removeOwn`,
`queue.removeAny`, `queue.reorder`, `queue.clear`, `playback.playPause`,
`playback.skip`, `playback.seek`, `playback.repeat`, `playback.volume`,
`library.browse`, `library.queue`, `chat.send` (if chat is included later).

The **server enforces every command**; the desktop host enforces again before
touching `MusicEngine`. The UI only hides/disables what the server would reject.

### 3.4 Friends and identity

Machine identity is the user identity, as requested:

- First ListenTogether enable creates a local `machineId` (UUID) and
  `machineSecret`; the backend registers a device and returns a revocable
  device token.
- Display name defaults to the machine hostname, editable.
- Avatar: small PNG/WebP/JPEG upload (max 256×256, size-limited, validated).
- Friends list with friend code (stable per machine), friend requests,
  accept/decline/remove/block.
- Presence is derived from an authenticated heartbeat, not exposed IPs.
- Optional “Link account” later; the first release uses machine identity so the
  feature works without changing the existing desktop login model.

---

## 4. Architecture

### 4.1 Components

```
Desktop host ── outbound WSS ──► Backend ListenTogether service ◄── WSS ── Desktop guests
      │                                  │
      │ local MusicEngine                ├── Postgres: identity/friends/lobbies/queue/permissions
      │ AppIntegrationServer             ├── Redis: presence, clocks, audio fan-out
      │                                  └── Web client (Flask routes + static UI)
      │
      └── audio source/mixer ── host-mixed stream ──► backend ──► listeners
```

- **Backend is authoritative for lobby membership, roles, permissions and
  queue ordering.** It is the only public endpoint.
- **Host is authoritative for playback** (current item, position, transport,
  crossfade, EQ, normalization, visualization).
- **Every desktop connects outbound** to the backend over authenticated WSS;
  no inbound ports or local API exposure are required for ListenTogether.
- The existing local API remains optional and unchanged; ListenTogether does
  not depend on it being publicly reachable.

### 4.2 Queue and library model

A lobby queue item contains:

```json
{
  "id": "ltq_...",
  "lobbyId": "...",
  "position": 12,
  "sourceMachineId": "...",
  "sourceMachineName": "Studio-PC",
  "songId": "library-song-id",
  "title": "...",
  "artist": "...",
  "album": "...",
  "durationMs": 245000,
  "artworkUrl": "/api/listentogether/v1/artwork/...",
  "fileKey": "opaque-hash",
  "addedByMachineId": "...",
  "addedByName": "Sam",
  "addedAt": "...",
  "availability": "ready|preparing|missing|offline",
  "version": 7
}
```

- The backend stores **metadata only**; raw file paths and audio bytes are
  never exposed to the web client.
- `fileKey` is an opaque content hash used to match the same recording on
  another member’s machine.
- Search is federated through the host bridge: the host aggregates its own
  library and asks online members for matching metadata. Results are merged by
  normalized title/artist/album/duration/hash.
- If the source machine leaves or its file disappears, the host tries another
  member’s `fileKey` match; otherwise the item is marked unavailable and skipped
  with a visible reason.

### 4.3 Audio topology — host-mixed relay (recommended)

To keep **all playback features** (crossfade, EQ, normalization, repeat,
visualization, future DSP), the host remains the mixer:

1. The host's own library tracks are decoded locally as today.
2. When the next item belongs to another member, the host asks that member for
   a prepared audio stream ahead of time (prefetch window: at least the next
   two items).
3. The source member streams encoded audio (Opus 160–192 kbps, or lossless for
   a future “audiophile” mode) through the backend to the host.
4. The host mixes local + remote sources with the existing `MusicEngine`/
   `MixingSampleProvider`, applies crossfade/EQ/normalization and publishes one
   mixed stereo stream to the backend.
5. The mixed stream is encoded as Opus at the configured listener quality
   (default **320 kbps**; 192/256/320/510 selectable). The host controls the
   lobby quality; listeners may choose a lower local ceiling.
6. Desktop listeners and the web client receive the host-mixed stream over
   binary WSS with a jitter buffer. The host also plays the same mix locally;
   its local output is delayed by the measured relay latency so host and
   listeners stay aligned (or it consumes its own echoed stream if the measured
   path is short enough).

Why this option:

- Preserves every current playback feature without reimplementing the DSP on
  the backend or in the browser.
- One public audio stream per lobby instead of N peer uploads.
- The web client needs no library and no decoder; it only plays the stream.
- Bandwidth is bounded: each remote source uploads one stream, the host
  downloads at most (members − 1) source streams and uploads one mixed stream.

Limits for beta: 2–8 members, one active host, Opus stereo, 48 kHz. A future
mode can switch to “everyone has the file” local playback with relay fallback.

### 4.4 Synchronization

- Backend exposes a monotonic server clock; each client measures RTT and clock
  offset via periodic ping/pong (NTP-style, median of samples).
- The host publishes a `PlaybackTimeline`: current queue item id, start server
  time, position at start, playing/paused, rate, crossfade windows.
- Audio frames carry a server timestamp and sequence number.
- Clients maintain a 250–500 ms jitter buffer, start at the scheduled server
  time, and correct drift by small playback-rate adjustments or frame
  drop/insert; never by an audible seek.
- Join/reconnect: client requests a snapshot + “join at next safe boundary” or
  joins mid-track with a short fade-in.
- Targets: p95 control latency < 150 ms; p95 audio alignment between clients
  < 150 ms; no unbounded drift over a 3-hour soak.

### 4.5 Web client

Implemented in the backend repo:

- Routes: `/listentogether` (join screen), `/listentogether/<code>` (lobby),
  guest bootstrap/login, lobby library/search proxy, queue/control proxy.
- The browser never talks to the host directly. Backend validates the guest
  lobby token + permission, then forwards commands over the host WSS.
- Library search returns sanitized metadata only. Artwork is served through
  backend URLs; no local paths.
- The web UI is implemented independently in the backend repo (owner decision).
  It uses the same design tokens, spacing, player-bar/queue interaction patterns
  and JSON protocol as the desktop, but has its own HTTP/WSS adapter. It must
  not duplicate the playback engine: the browser only renders state and plays
  the relay stream.
- Web guests can listen, browse, queue (if permitted), vote/skip (if
  permitted), see members and “queued by”. They cannot access the host’s local
  API, files or settings.

### 4.6 Transport and backend changes

- Replace Waitress-only deployment for the LT endpoints with a WebSocket-capable
  WSGI stack (Gunicorn + gevent or equivalent), or mount a separate
  WebSocket-capable service behind the same reverse proxy.
- Use Redis pub/sub for cross-worker lobby events and audio fan-out.
- Keep existing Music Share HTTP endpoints and their behavior for backward
  compatibility.
- All new endpoints under `/api/listentogether/v1/`; protocol version in the
  handshake. Reject unsupported versions with a clear upgrade message.

### 4.7 Code organization — no new monoliths

ListenTogether logic must not be added as another large block in `app.py`,
`musicplayer.js` or `YoutubeFormInterop.cs`. The feature gets its own modules in
both repositories; the existing entry points only register/forward to them.

**Backend (`../NewSongRequests`)**

```
app/listentogether/
  __init__.py          # blueprint/package registration only
  config.py            # LT-specific limits/feature flags
  models.py            # dataclasses / table definitions
  schemas.py           # request/response validation and serialization
  devices.py           # machine identity, tokens, avatars, presence
  friends.py           # friend codes, requests, blocks
  lobbies.py           # lifecycle, membership, invites, ownership
  permissions.py       # capability matrix and server-side checks
  queue.py             # ordering, versions, source metadata
  library_proxy.py     # host library search/artwork proxy
  audio_relay.py       # WebSocket audio frames, ring buffers, routing
  protocol.py          # WS message types, versions, validation
  web_client.py        # guest session + web lobby routes
  audit.py             # bounded audit events
app/templates/listentogether/
  join.html
  lobby.html
app/static/listentogether/
  listentogether.css
  listentogether-web.js # independent web client UI + HTTP/WSS adapter
tests/listentogether/
  test_devices.py, test_friends.py, test_lobbies.py, test_permissions.py,
  test_queue.py, test_audio_relay.py, test_web_client.py, test_security.py
```

`app/app.py` only imports the package, registers one blueprint and starts/stops
the service. Existing `music_share.py` remains untouched. Shared helpers
(`database_engine`, `logs_engine`, JWT/account code) are reused, never copied.

**Desktop (`SongRequestDesktopV2Rewrite`)**

```
SongRequest.Core/ListenTogether/
  ListenTogetherModels.cs        # protocol DTOs
  ListenTogetherProtocol.cs      # versions, message validation
  ListenTogetherClient.cs        # authenticated WSS client/state machine
  ListenTogetherHostBridge.cs    # MusicEngine <-> lobby queue/playback
  ListenTogetherAudioRelay.cs    # source upload / host mix / listener buffer
  ListenTogetherPermissions.cs   # client-side mirror of server capabilities
  ListenTogetherFriends.cs       # friends/presence client
  ListenTogetherSync.cs          # clock, jitter, timeline
SongRequest.Core/YoutubeFormInterop.ListenTogether.cs  # command wiring only
SongRequestDesktopV2Rewrite/newui/listentogether/
  listentogether.js              # panel controller (desktop adapter)
  listentogether.css             # scoped styles/animations
  listentogether-ui.js           # desktop-rendering helpers only
```

The desktop and web clients share a **protocol contract and design tokens**, not
a frontend bundle (owner decision). `musicplayer.js` only opens the panel and
forwards host events; it does not grow the feature. The backend web client lives
entirely in `app/static/listentogether/`.

**Rules**

- One responsibility per file; no copy-pasted protocol constants between repos
  (generate JSON schema/TypeScript-like constants from one protocol document).
- All mutations go through service/repository functions, not route handlers.
- Tests live next to the domain they cover; route tests only verify wiring.
- No feature code in `app.py` beyond blueprint registration.
- No new feature code inside the already-large `musicplayer.js` or
  `YoutubeFormInterop.cs` beyond a thin adapter/partial.

---

## 5. Backend data model (additive)

New Postgres tables in `userdata` or `songrequests` (decide in M0; recommendation:
`userdata` for identity/friends, `songrequests` for lobby state):

- `lt_devices`: machine id, hashed secret/token, display name, avatar path,
  last seen, revoked, created.
- `lt_friends`: owner device, friend device, created, status.
- `lt_friend_requests`: from, to, message, status, created.
- `lt_blocks`: owner device, blocked device, reason.
- `lt_lobbies`: id, public code, name, owner device, visibility
  (friends/invite/public-code), max members, created, closed.
- `lt_members`: lobby id, device id, role, joined, last seen, online.
- `lt_permissions`: lobby id, device id, capability, allowed (overrides role).
- `lt_queue_items`: lobby id, position/order key, source device, song metadata,
  added-by, availability, version.
- `lt_invites`: lobby id, code/token, created by, expires, max uses, revoked.
- `lt_audit`: lobby id, actor, action, target, timestamp (bounded retention).

Redis keys: presence (`lt:presence:<device>`), lobby snapshot/version,
server clock, per-lobby audio ring buffer, event stream. Add TTLs and caps for
every key.

Avatars: store under a dedicated data directory with random names, validate
magic bytes, re-encode to WebP/PNG, max 256×256 and 128 KB; never serve user
filenames directly.

---

## 6. API surface (draft)

REST (all authenticated unless marked public):

- `POST /api/listentogether/v1/devices/register` — machine identity.
- `POST /api/listentogether/v1/devices/rotate` — revoke/replace token.
- `GET/PATCH /api/listentogether/v1/me` — display name/avatar.
- `GET /api/listentogether/v1/friends`, `POST .../friends/request`,
  `POST .../friends/accept`, `DELETE .../friends/<id>`,
  `POST .../friends/block`.
- `POST /api/listentogether/v1/lobbies` — create.
- `GET /api/listentogether/v1/lobbies/<code>` — public join preview.
- `POST /api/listentogether/v1/lobbies/<code>/join` — join by code/invite.
- `POST /api/listentogether/v1/lobbies/<id>/leave`, `/end`.
- `GET /api/listentogether/v1/lobbies/<id>/snapshot` — members, queue,
  permissions, playback state, version.
- `POST /api/listentogether/v1/lobbies/<id>/queue` — add/reorder/remove/clear.
- `POST /api/listentogether/v1/lobbies/<id>/playback` — transport commands.
- `POST /api/listentogether/v1/lobbies/<id>/permissions` — grant/revoke.
- `GET /api/listentogether/v1/lobbies/<id>/library/search?q=` — host proxy.
- `GET /api/listentogether/v1/lobbies/<id>/artwork/<key>` — sanitized artwork.
- Web bootstrap: `GET /listentogether/<code>` + guest session cookie.

WebSocket `/api/listentogether/v1/ws`:

- Client→server: `hello`, `clock.ping`, `lobby.join`, `lobby.leave`,
  `queue.add`, `queue.move`, `queue.remove`, `playback.command`,
  `permission.set`, `audio.frame` (source members only), `audio.ack`,
  `presence.ping`.
- Server→client: `hello.ok`, `clock.pong`, `lobby.snapshot`,
  `lobby.member`, `queue.update`, `playback.update`, `permission.update`,
  `audio.frame` (host-mixed binary or source stream), `error`, `lobby.closed`.
- Binary frames for audio; JSON text for control. Max control frame 256 KB;
  max audio frame 64 KB; per-connection rate limits.

---

## 7. Milestones

Each milestone is independently shippable, testable and committed in both repos
where needed. Commit style: `feat(listentogether): Mx <short description>`.
No pushes until the owner asks.

### M0 — Contract, feature flag and skeleton (1–2 days)

**Desktop**
- Add `ListenTogetherEnabled` config (default false) and Beta label in Player
  Settings.
- Add command-catalog/interop placeholders (`listenTogetherGetState`,
  `listenTogetherSetEnabled`) returning disabled state.
- Add protocol DTOs in a new `SongRequest.Core/ListenTogether/` namespace with
  JSON contract tests.
- Add the client/service skeleton files from §4.7; no feature code in
  `YoutubeFormInterop.cs` beyond a new partial command adapter.
- Add no-op service behind the flag; no network when disabled.

**Backend**
- Create the `app/listentogether/` package with the file boundaries in §4.7;
  `app.py` only registers the blueprint.
- Add `/api/listentogether/v1/health` + protocol version handshake.
- Add config block (`LT_ENABLED`, limits, WebSocket URL) and a feature-flag
  gate; default off.
- Add DB/Redis table/key definitions in `models.py`/repository modules (not
  wired into production until M1).
- Add `tests/listentogether/` pytest skeleton + CI target.

**Exit criteria**: flag off is behavior-identical; protocol contract tests
pass; existing Music Share/local API tests unaffected.

### M1 — Machine identity, friends, avatars, presence (3–5 days)

**Backend**
- Device registration/token rotation; machine name/avatar CRUD.
- Friends, requests, blocks, friend codes; presence heartbeat.
- Rate limits, validation, audit events; avatar processing.
- Tests: identity lifecycle, token revocation, friend request races, block
  enforcement, avatar magic-byte rejection, presence expiry.

**Desktop**
- First-enable registration flow; secure token storage in config with
  platform-appropriate protection; display name/avatar settings.
- Friends list UI (compact, in the LT panel), invite/accept/remove/block.
- Presence indicator; offline/retry/backoff; no calls when disabled.
- Tests: registration retry, token rotation, friend state machine, no-op flag.

**Exit criteria**: two machines can become friends and see each other’s online
state; revoked token is rejected; no plaintext secret in logs.

### M2 — Lobby lifecycle, members, roles, permissions (3–5 days)

**Backend**
- Create/join/leave/end lobby; public code, friend invites, expiry, max
  members, bans. Host leaving closes the lobby immediately.
- Roles/capability matrix, per-member overrides, server-side enforcement.
- Snapshot/versioning, optimistic concurrency for queue/member changes.
- Tests: full lifecycle, duplicate join, host-leave close, permission matrix,
  code brute-force limits, kick/ban, reconnect.

**Desktop**
- Lobby create/join/leave UI, code copy/share, member list with avatars/roles,
  invite friends, lobby settings, permission editor.
- State machine with reconnect and clear “lobby ended/removed” handling.
- Tests: every transition, permission-gated buttons, reconnect, host leave.

**Exit criteria**: a lobby can be created, joined by code/friend, members can be
promoted/removed, and every command is denied when the permission is missing.

### M3 — Shared library and queue integration (4–6 days)

**Desktop**
- Host bridge: publish sanitized library catalog (paged) and accept queue
  commands; keep `MusicEngine` authoritative.
- Federated search across local + online member libraries; dedupe/matching.
- Shared queue items with source machine and added-by; versioned mutations.
- Prepare source metadata/artwork ahead of time; unavailable-source fallback.
- Permission checks before `MusicEngine`; conflict handling.
- Tests: merge/dedupe, queue ordering, source offline, permission denial,
  concurrent add/move, 1k-song library pagination, host restart.

**Backend**
- Queue persistence, ordering/versioning, library search proxy, artwork proxy.
- Queue events to all clients; “queued by” and source metadata in payloads.
- Tests: ordering invariants, conflict resolution, large queue, search proxy,
  path/data leakage checks.

**Exit criteria**: 3 members can add songs from different libraries to one
queue, reorder/remove according to permissions, and see who added what; the
host’s existing playback queue remains the source of truth.

### M4 — Audio relay, host mixing, synchronization and prefetch (6–10 days)

**Desktop**
- Source-member audio upload path (encoded, ahead-of-time).
- Host remote-source ingestion into the mixer; local/remote crossfade.
- Host-mixed stream publishing; local playback latency compensation.
- Clock sync, jitter buffer, drift correction, join/reconnect snapshots.
- Prefetch at least two items ahead; pre-open decoders; source handshake.
- Tests: two-source crossfade, late join, packet loss, source drop, host
  reconnect, sync tolerance, 3-hour soak, all playback features (EQ,
  normalization, repeat, visualizer) still active on host.

**Backend**
- WebSocket audio relay, ring buffers, sequence/timestamp validation, fan-out.
- Source→host and host→listener routing; backpressure and disconnect cleanup.
- Tests: frame validation, oversized/duplicate frames, slow consumer, worker
  restart, Redis pub/sub, bandwidth limits, 8-client load.

**Exit criteria**: all clients hear the same track within the sync budget;
crossfade/EQ/normalization remain host-controlled; a dropped source does not
stop the lobby.

### M5 — Web listener client in backend repo (4–6 days)

**Backend**
- `/listentogether` join page and lobby page; guest session/token flow.
- Independent web UI using the same design tokens, spacing and interaction
  contract as the desktop; responsive/mobile layout.
- Secure library/search/artwork proxy; queue/control proxy with permission
  checks; audio WebSocket playback.
- No local library, no host filesystem, no direct host connection.
- Tests: guest join/leave, permission denial, no path leakage, XSS/CSRF,
  reconnect, audio autoplay policy, mobile viewport.

**Desktop**
- Regression tests for the desktop player panel after the web UI contract is
  frozen; no shared frontend bundle dependency.

**Exit criteria**: a browser user can join by code, listen, browse the host
library, queue if allowed, and leave without installing the desktop app.

### M6 — Quality-of-life, presence and reconnection (3–5 days)

- “Queued by X from Y’s library” on queue rows and now-playing.
- Activity feed/toasts: joins, leaves, skips, permission changes, source loss.
- Join/leave animations, presence pulse, reduced-motion support.
- Resume/reconnect after network loss; lobby state catch-up.
- **Host leaving ends the lobby immediately** (owner decision): all clients
  receive a clear `lobby.closed` state, stop playback, and offer “start a new
  lobby” or “join another”.
- Optional reactions/“listening” badges only if they do not clutter the panel.
- Tests: reconnect matrix, host-leave close, stale member cleanup, UI event
  ordering, reduced motion.

### M7 — Security, stability and performance hardening (4–6 days)

- Threat-model review and fixes: lobby-code rate limits, token replay,
  permission escalation, host spoofing, oversized frames, audio injection,
  avatar abuse, CSRF/XSS, SSRF/proxy abuse, log redaction.
- Backpressure, slow-consumer handling, Redis memory caps, connection limits,
  per-device quotas, graceful shutdown.
- Load tests: 8 listeners, 1k library, 3-hour soak, network jitter/loss,
  worker restart; memory/CPU/bandwidth budgets.
- Desktop crash/hang tests for relay stalls and reconnect loops.
- Security checklist and CI gates.

### M8 — Beta rollout, docs and release (2–3 days)

- Feature remains default off and marked Beta.
- Backend deployment config/migration runbook; WS stack verified in Docker.
- Documentation: user guide, host/guest/web troubleshooting, protocol and
  permission reference, privacy notes.
- Telemetry-free diagnostics: local logs + support bundle; no audio/content
  upload beyond the active relay.
- Release notes/changelog entry; version bump.
- Acceptance run on Windows, Linux, macOS + Android host/guest where feasible.

---

## 8. Testing strategy

- **Backend pytest**: identity, friends, lobby, permissions, queue invariants,
  WebSocket protocol, audio validation, rate limits, Redis/Postgres failure
  modes.
- **Desktop xUnit**: DTOs, client state machine, queue merge, source matching,
  permission gating, clock/jitter, reconnect, host migration, no-network flag.
- **JavaScript (Node + DOM harness)**: lobby panel, member/permission UI,
  queue badges, join/leave animations, web client transport adapter. Tests
  must execute production behavior, not only scan source text.
- **End-to-end harness**: Docker backend + 3 desktop instances with fake audio
  sources + browser client; assert queue consistency and sync tolerance.
- **Chaos**: kill source member, restart backend worker, drop packets, revoke
  token mid-session, fill Redis, slow consumer.
- **Security**: unauthorized commands, replayed frames, brute-force codes,
  oversized payloads, path traversal, XSS/CSRF, token leakage in logs.
- **Performance**: budgets in §9, measured in CI where possible.

---

## 9. Performance and reliability budgets

| Metric | Target |
|---|---|
| Join lobby (LAN/typical internet) | < 2 s |
| Control command round-trip p95 | < 150 ms |
| Audio alignment between clients p95 | < 150 ms |
| Drift over 3 h | < 250 ms, corrected continuously |
| Lobby size (beta) | 2–8 members |
| Library search p95 | < 300 ms for 1k songs |
| Audio bitrate | Opus **320 kbps stereo default**; 192/256/320/510 selectable |
| Backend memory per idle lobby | < 5 MB + bounded audio ring |
| Reconnect recovery | < 3 s, no duplicate queue entries |

---

## 10. Security model (summary)

- Machine tokens are random, hashed at rest, revocable; short-lived lobby
  tokens; no shared admin bearer for LT clients.
- Every command is authorized server-side by capability, not by UI state.
- Lobby codes are rate-limited, expire, and can be rotated; public-code lobbies
  can be disabled.
- Audio frames are bounded, sequence/timestamp validated, source-authenticated;
  no arbitrary file access.
- Web client uses HttpOnly/SameSite cookies or bearer tokens, CSRF protection
  for mutations, CSP, escaped metadata, no raw paths.
- Backend never exposes host API tokens; host connects outbound.
- Audit trail is bounded and privacy-aware; no audio retained after the lobby.
- Existing Music Share bearer-token path remains unchanged.

---

## 11. Rollout and compatibility

- `ListenTogetherEnabled` default false; Beta label; server feature flag too.
- New API namespace `/api/listentogether/v1/`; protocol version negotiation.
- Additive DB migrations only; existing tables and Music Share untouched.
- Older desktop clients ignore the feature; older backend returns 404 and the
  UI shows “backend does not support ListenTogether”.
- Web client is opt-in per lobby; no public lobby directory in beta.
- Commit each milestone in both repos; do not push until requested.

---

## 12. Remaining decisions

Resolved by the owner on 2026-12-11: machine identity, host-mixed relay,
separate backend UI, and immediate lobby close when the host leaves.

Still open:

1. **Group size**: is a beta cap of 8 members acceptable?
2. **Chat/reactions**: include in v1 or defer to a later milestone?
