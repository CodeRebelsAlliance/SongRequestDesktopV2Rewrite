# ListenTogether (Beta) — User and Operator Guide

ListenTogether lets a small group share one synchronized queue built from their
own libraries. The desktop host keeps all existing playback features (EQ,
normalization, repeat, crossfade, visualizer) and publishes one host-mixed
Ogg/Opus stream. Desktop guests and browser listeners hear that stream; nobody
else receives the host's files or filesystem paths.

The feature is **off by default**. Enable it in **Player Settings → ListenTogether
(Beta)**. Listener quality is configurable (192/256/320/510 kbps) and defaults
to **320 kbps**.

The relay is one host-mixed stream shared by every listener. That makes
per-client clock sync and drift correction unnecessary: late joiners receive the
recent Ogg header/audio window, and the local decoder buffer absorbs network
jitter. The host remains the only clock/playback authority. The host decodes two
upcoming queue items ahead while a lobby is active, and the client tracks the
published host clock, jitter and relay sequence gaps for diagnostics/reconnect.

## 1. Host a lobby

1. Enable the beta in Player Settings.
2. Open the headphones button in the player's More menu.
3. Create a lobby: name, quality and member limit.
4. Share the six-character lobby code (copy button) or invite a friend from the
   Friends tab.
5. Press **Go live** to publish audio. The host can keep using the player
   normally; the relay taps the post-EQ mix.
6. Leaving as host ends the lobby immediately for everyone. Guests see a clear
   “lobby has ended” state and can start or join another lobby.

## 2. Join as a desktop guest

1. Enable the beta and open the ListenTogether panel.
2. Add the host by friend code, or enter the lobby code under **Join a lobby**.
3. Press **Listen** to play the host stream. Use the volume slider for local
   playback level.
4. Browse **Queue → Search all member libraries**, then add a song if your role
   allows it. Rows show “Queued by X · from Y's library”.

## 3. Join from a browser

Open `https://<backend>/listentogether` and enter the lobby code. The browser
creates a lightweight guest machine identity in `localStorage`; there is no
account and no library upload. Press **Listen** once (browser autoplay policy);
the page then keeps the stream and lobby state in sync. Mobile layouts collapse
the member/queue columns.

## 4. Roles and permissions

| Role | Default capabilities |
|---|---|
| Host (owner) | Everything, including end lobby |
| Co-host | Settings, invites, bans, roles, playback controls, moderation |
| Moderator | Queue remove any/reorder/clear, skip, kick |
| Member | Add songs, remove own songs, browse/queue libraries |
| Guest | Browse libraries |
| Listener | Listen only |

The host can promote/demote members and override individual capabilities in the
permission editor. The backend enforces every command; the desktop/UI checks are
only a convenience.

## 5. Troubleshooting

- **“ListenTogether is disabled on this server”** — the backend has
  `LT_ENABLED=false`. Ask the operator to enable it.
- **No audio on a guest** — press **Listen** again; the host must be live and
  playing. Check that TCP 5001 (relay ingest) and the normal backend port are
  reachable.
- **“Reconnecting…”** — the client keeps polling with backoff. If the host left,
  the lobby is closed and cannot be rejoined.
- **Browser audio does not start** — browsers require a user gesture. Press the
  Listen button; the stream is not autoplayed.
- **FFmpeg missing** — the host needs FFmpeg for Opus encoding and stream
  decoding. Install the bundled `tools` build or put `ffmpeg` on `PATH`.
- **Diagnostics** — the local API command `listenTogetherGetDiagnostics` returns
  a bounded, telemetry-free ring of lifecycle/error lines. It never includes
  tokens, audio or library paths.

## 6. Privacy and security notes

- No telemetry and no analytics are sent. Diagnostics stay in memory.
- Audio is uploaded only while a host is live; source audio is uploaded only for
  songs that a member explicitly queued.
- Library catalogs contain metadata only (title/artist/album/duration); file
  paths never leave the source machine. Artwork and source audio are served
  through short-lived signed tokens.
- Machine tokens are stored outside `config.json` in a user-only file on Unix;
  they are never logged or included in UI state.
- Lobby codes and API commands are rate-limited; media/artwork uploads are size-
  and magic-byte checked; WebSocket ingest is host-only and frame-bounded.
- The browser page uses a strict CSP, `textContent` rendering and bearer-token
  API calls (no ambient cookies), which removes the usual CSRF surface.

## 7. Protocol reference

API prefix: `/api/listentogether/v1`. Control is JSON over HTTPS; audio ingest
is WebSocket on the relay port (default 5001); listeners consume the mixed stream
over HTTP `GET /lobbies/<id>/stream.ogg?token=…`.

Key endpoints: health, device register/me/rotate, friends, lobbies, snapshots,
library publish/search, queue add/remove/move/clear, stream token, stream. See
`docs/LISTENTOGETHER-PLAN.md` §5–§6 and the backend
`docs/LISTENTOGETHER-DEPLOY.md` for the operational contract.
