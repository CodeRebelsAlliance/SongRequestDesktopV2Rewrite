# ListenTogether Beta — Acceptance Checklist

Status at 2026-12-11 (local Linux workstation):

| Area | Status | Evidence |
|---|---|---|
| Desktop solution builds | Pass | `dotnet build SongRequestDesktopV2Rewrite.slnx` |
| Desktop unit tests | Pass | 767 tests |
| Desktop integration tests | Pass | 53 tests |
| Desktop JS tests | Pass | 165 tests |
| Backend ListenTogether tests | Pass | 52 tests (`unittest`) |
| Backend syntax check | Pass | `python3 test_syntax.py` |
| Relay soak / 8 readers | Pass | Accelerated 3h-equivalent: 10,800 simulated s, 534,725 frames, 8 readers, 1% loss, jitter, 35 restarts; `scripts/listentogether_soak.py` |
| Host reconnect / relay reset | Pass | `test_host_reconnect_resets_and_reuses_the_relay` |
| Two-track prefetch ahead | Pass | `PrefetchAhead_TwoOpensTheNextTwoTracks` |
| Clock/jitter/sequence-gap tracking | Pass | `StreamSynchronizer_TracksClockJitterAndSequenceGaps` |
| Docker image with WebSocket dependency | Not run here | Docker CLI is installed but the daemon is unavailable; `Dockerfile` installs `websockets` and exposes 5001 |
| Windows/macOS desktop run | Not run locally | Requires those hosts; CI packaging remains the release gate |
| Android host/guest run | Blocked locally | `dotnet build SongRequest.Mobile` fails with NETSDK1147 (maui-android workload missing); previous release CI validated Android |

## Manual two-machine run

1. Start the backend with `LT_ENABLED=true`, `LT_RELAY_ENABLED=true` and a fixed
   `LT_STREAM_SECRET`; confirm `GET /api/listentogether/v1/health`.
2. On machine A, enable the beta, create a lobby, publish a library and press
   **Go live**.
3. On machine B, add A by friend code (or join by code), press **Listen** and
   confirm audio follows A's play/pause/skip within the relay buffer.
4. Queue a song from each library; confirm both rows show “Queued by … from …
   library” and the host's queue/engine stays authoritative.
5. Promote B to co-host, override `queue.clear`, confirm the button/command is
   denied when off and allowed when on.
6. Open `/listentogether` in a browser, join by code, press Listen and queue a
   song if allowed.
7. Leave as host; confirm both clients stop playback, show the ended state and
   offer a new lobby/join flow.
8. Revoke/rotate a token and confirm the old token is rejected; kill the host
   relay and confirm guests show reconnecting/stream-unavailable rather than
   hanging.

## Performance smoke

- 1,000-song catalog publish/search: covered by backend hardening test.
- Eight concurrent relay readers: covered by backend hardening test.
- 3-hour soak, packet loss and worker restart: still require the staged
  environment described in the plan; not claimed by local tests.
