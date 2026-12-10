# Operation Plan: Playback Hardening, Queue Stability and Cleanup

Status: **accepted 2026-12-10 — implementation in progress**
Owner decisions:
- Pipeline rate: **48 kHz default, Auto option retained**.
- Artist names: **smart split** (`;`, `|`, `feat.`; commas only when explicit/opt-in).
- Mobile scope: **Android-first, keep iOS compiling**.
- Priority: **playback + queue stability first**.
- Commit after each completed phase; **never push** from the agent.

Date: 2026-12-10
Scope: desktop (Linux/Windows/macOS), shared core, Android; no intentional feature removal.

## Progress log

- **Phase 0/1 — done (`0cc88c6`).** UI-independent track transitions, output-start
  failure reporting/recovery, decoded EOF handling, tick re-entry guard, stall
  watchdog, stale PlaybackStopped filtering, missing-file skipping, decoder
  backpressure/alignment and playback failure-injection tests.
- **Phase 2 — done (`a777e2d`).** 48 kHz (Auto/44.1/96 selectable) single-stage
  FFmpeg conversion, float path preserved, TPDF dither for PCM16, config/UI.
- **Phase 3 — done (`f0ef8c1`).** True EQ bypass, combined-response headroom,
  soft knee instead of the pumping limiter, Nyquist guards and tests.
- **Phases 4–7 — done (`42bfc17`).** Queue clear/probe/payload/DOM/listener
  scaling, Android media throttling/transition guard/wake lock/seek fix, smart
  artist comma handling, artist feedback/missing-file skips, overflow top bar
  and bounded queue rendering.
- **Follow-up hardening (`7158b65`, `405060d`, `2fe089c`).** Media-session queue
  and artwork are bounded; background queue/media exceptions are contained; a
  5000-song clear/reorder soak test guards the scaling fix.
- **Phase 8 — substantially done (`99375d0`, `1716999`, `00ba79a`, `05c85a9`,
  `940df0c`).** File-scoped namespaces completed, `.editorconfig` added, docs
  refreshed, and the interop split into queue/artwork, artists/albums, settings,
  interactive-audio, library/metadata, auth/tools and lyrics partial files. The
  central command dispatcher remains the main follow-up if it needs to shrink
  further.
- Not executed locally: Android build (MAUI workload is not installed on this
  machine); the Android changes must be verified by the Android CI job/device.

This plan is based on a static assessment of the current tree plus executable
checks. The existing suites are green, but they do not currently prove the
behaviour users rely on (see §2). The plan therefore starts with a safety net,
then repairs playback/queue/artist behaviour, then unifies code and docs.

---

## 1. Baseline (measured)

| Check | Command | Result |
|---|---|---|
| Unit | `dotnet test tests/.../UnitTests.csproj` | **731 passed, 0 failed** |
| Integration | `dbus-run-session -- dotnet test tests/.../IntegrationTests.csproj` | **53 passed, 0 failed** |
| JavaScript | `node --test tests/js` | **152 passed, 0 failed** |
| Working tree | `git status` | clean |

Environment note: this machine has .NET SDK 11 with only the 11.0 runtime;
`DOTNET_ROLL_FORWARD=Major` is needed to run the net10 test hosts locally.

---

## 2. Assessment: why green tests do not catch the reported bugs

### 2.1 Test credibility

- **744 `assert.match` calls in the JS suite**, most of which scan source text
  with `fs.readFileSync` (e.g. `tests/js/mobilepages.test.js` has 166 reads).
  The artist test at `tests/js/mobilepages.test.js:883-923` only proves that
  strings such as `function openArtistDetail` exist, not that a click opens the
  page. The queue/player tests are largely the same shape.
- C# unit tests inject `FakeAudioOutput`/`FakeAudioSource` (60 references) and
  never inject the failure modes that matter: output refuses to start, output
  stalls, decoder duration is wrong, UI marshalling is blocked, queue has
  thousands of items.
- Integration tests cover normal playback, but not long queues, process/background
  lifecycle, system-media throttling or the zero-crossfade *end-of-track* path
  with a real decoder.
- Documentation is stale: `docs/TESTING.md` says 362 unit / 39 integration /
  10 JS tests; the tree currently has 731 / 53 / 152.

### 2.2 Reproduced defect: automatic advance depends on the UI thread

`MusicEngine.BeginCrossfadeToNext` (`MusicEngine.cs:1518-1555`) and
`AdvanceToNextImmediate` (`:1683-1745`) perform the queue mutation inside
`RunOnUiThread(...)` and then `await` a completion source. If the host UI thread
is blocked or suspended, the transition never completes; `_transitionBusy` stays
set, further ticks skip transitions, and the mixer keeps padding silence while
the output still reports `Playing`.

Verified with a throw-away test: with `InvokeOnUi = _ => { }`, the engine stayed
on the old queue row, `IsPlaying == true`, and repeated `ProcessTick()` calls did
nothing. This exactly matches “song ends, UI says playing, next song never loads”,
especially on Android in the background.

### 2.3 Reproduced defect: an output that fails to start leaves a stuck player

`AndroidAudioOutput.Play` returns silently when `TryCreateTrack` fails
(`AndroidAudioOutput.cs:105-143`). `MusicEngine.StartPlayback` still raises
`PlayStateChanged(true)` and records the track (`MusicEngine.cs:993-1002`).
`ProcessTick` then returns early forever because the output is not `Playing`
(`:1396-1401`). Verified with a fake output whose `Play()` does nothing: UI was
told “playing”, `IsPlaying` was false, queue never advanced, no retry.

### 2.4 Crossfade = 0 / end-of-track reliability

- End detection is purely `TotalTime - CurrentTime` from metadata
  (`MusicEngine.cs:1385-1394`). `FFmpegAudioSource.TotalTime` comes from
  ffprobe/TagLib (`FFmpegAudioSource.cs:60-69`), while `CurrentTime` comes from
  bytes actually decoded (`:88-96`). A metadata/stream duration mismatch keeps
  `remaining` above the 0.15 s threshold forever; the mixer pads silence
  (`ReadFully = true`, `:950`), so the output never reports EOF either.
- If the output state flips to `Stopped` for any reason before the transition
  window, `ProcessTick` stops scheduling transitions (`:1398-1402`).
- The UI-thread dependency from §2.2 blocks the zero-crossfade immediate path as
  well, especially while a large queue payload is being serialised on the UI
  thread.

### 2.5 Large queue crash/hang candidates (Linux desktop)

1. **Synchronous decoder probing on every queue change.**
   `ComputeQueueTimings` opens a real `IAudioSource` for every zero-duration song
   (`MusicEngine.cs:2046-2058`); the FFmpeg source constructor spawns `ffprobe`
   (`FFmpegAudioSource.cs:60`, `FFmpegProbe.cs:16-73`). This runs on the UI thread
   inside the queue-changed event. Measured: adding 50 zero-duration songs takes
   about 1 s → a 1000-song playlist can freeze the app for ~20 s and spawn
   hundreds of processes.
2. **Full queue JSON with base64 artwork on every update.**
   `YoutubeFormInterop.SendQueueUpdate` (`:2474-2621`) serialises every row,
   including a data-URL thumbnail, and sends it through the webview bridge.
   The desktop queue renderer rebuilds every row with `innerHTML`
   (`musicplayer.js:1388-1451`). A 1000-song queue can push tens of MB per
   update into WebKit.
3. **Unbounded thumbnail memory.** `_queueThumbnailsSent` (`YoutubeFormInterop.cs:145`)
   is only ever added to; it keeps artwork for every path ever queued.
4. **Repeated queue drag listeners.** `renderQueue` adds `dragover`/`dragleave`/
   `drop` listeners to the same `#queue-list` element on every render
   (`musicplayer.js:1521-1560`), so handlers accumulate and stale drop handlers
   can reorder the queue several times.
5. **Unconditional integration serialisation.** `AppIntegrationServer.OnQueueChanged`
   builds the full queue state and serialises it even when the API server is off
   (`AppIntegrationServer.cs:452-453`, `:523-553`).

### 2.6 Desktop/FLAC audio quality

The current graph resamples up to twice:

- engine mixer is hard-fixed to **44.1 kHz stereo float** (`MusicEngine.cs:105-106`);
- every source with another rate is converted with NAudio's WDL resampler
  (`MusicEngine.cs:548-561`);
- OpenAL then converts the 44.1 kHz buffers to the device/context rate
  (`OpenAlAudioOutput.cs:357-372`, `BufferData(..., _sampleRate)`);
- the 16-bit fallback truncates (`(short)(v * 32767f)`, `:344`) without dither.

A 48 kHz FLAC on a 48 kHz device therefore goes 48 → 44.1 → 48; a 96 kHz FLAC
goes 96 → 44.1 → device. This is audible with good material and is avoidable.

### 2.7 Equalizer

`EqualizerProcessor` (`Equalizer.cs:347-479`) is always in the chain. Problems:

- a per-sample peak limiter (`:405-424`) with instant attack and a very slow
  single gain release; it pumps/modulates the whole signal whenever a peak
  crosses 0.98;
- auto headroom is only half of the largest single band gain (`:443-451`);
  measured combined maxima are **+5.9 dB (Rock)** and **+8.4 dB (Bass Boost)**,
  so +3.4…+4.9 dB remains after the heuristic headroom and the limiter works
  constantly;
- the clamp is applied even when the EQ is disabled (`:421-424`), so bypass is
  not bit-transparent;
- pre-amp is applied after the band cascade; gain-staging is therefore only
  accidentally correct.

### 2.8 Mobile/system media

- `MediaSessionBridge.OnNowPlayingTick` pushes state on every 100 ms tick
  (`MediaSessionBridge.cs:77-101`, `:150-160`); on Android
  `UpdatePlayback` rebuilds and `Notify()`s the foreground notification each
  time (`AndroidSystemMediaSession.cs:127-170`, `PlaybackService.cs:115-135`).
  That is 10 notification IPC calls per second, which can be throttled, ANR or
  desynchronise from the engine.
- `AndroidAudioOutput` silently ignores `AudioTrack` creation/write failures
  (§2.3) and its render loop calls `Stop()` from the audio thread, raising
  `PlaybackStopped` there.
- Background lifecycle: session restore/refresh exists (`MainPage.cs:1000-1040`,
  `mobilemusic.js:2715`), but the engine's transition path still requires the UI
  thread (§2.2), and the administration of “playing” state is split between
  JS, engine and media session.

### 2.9 Artists

The artist feature is wired (desktop HTML/JS + `getArtist`/`playArtist`/
`shuffleArtist`/`queueArtist` + `ArtistCatalogService`) but there is no
behavioural test. Two concrete risks found:

- `ArtistNames.Split` treats **every comma as a multi-artist separator**
  (`ArtistNames.cs:25-36`), so “Tyler, The Creator”, “Earth, Wind & Fire” or
  “Crosby, Stills, Nash & Young” become several artists with one-word pages.
- Artist requests can stall on provider lookup (local-first normally avoids
  this) and `HandleMessage` swallows unexpected exceptions (`YoutubeFormInterop.cs:375-429`),
  so a failed request may look like a dead button.

The exact button failure still needs a reproduction against a real library;
the plan includes a behavioural UI harness so the root cause is proven before
changing it.

### 2.10 Code style / structure

- `YoutubeFormInterop.cs` is 8,470 lines with 372 methods in one class.
- The three primary UI scripts are 168 KB / 167 KB / 132 KB; player/queue/lyrics
  logic is duplicated between `musicplayer.js` and `mobilemusic.js`.
- Mixed file-scoped (95) and block-scoped (21) namespaces; several `async void`
  entry points; many silent `catch { }` blocks; stale test/architecture docs.

---

## 3. Principles

1. **No feature removal.** Before code changes, freeze a feature inventory
   (commands, UI controls, settings, docs). Every phase ends with the inventory
   still present and working.
2. **Behaviour over source-text tests.** New tests exercise real objects,
   real FFmpeg fixtures, real DOM events where possible, and inject failures.
3. **Playback never depends on a window/webview.** Audio state transitions are
   owned by the engine; UI updates are best-effort notifications.
4. **One source of truth per state.** Engine owns playback/queue; media session
   and UI mirror it; duplicate JS state machines are reduced to views.
5. **Small, reversible commits.** Each work item has its own tests and can be
   reverted without taking unrelated features with it.
6. **Measure before/after.** Queue size, JSON bytes, notification rate, CPU/RSS,
   resampling chain and EQ response get explicit budgets.

---

## 4. Work plan

### Phase 0 — Safety net and instrumentation (first, no behaviour change)

- Generate and commit a **feature inventory** from `CommandCatalog`, UI markup,
  settings and `docs/REMOVED-FEATURES.md`; add a test that fails if a command or
  a critical control disappears (deletion guard, not a behaviour test).
- Add a structured playback diagnostic log (state, queue index, reader time,
  output state, transition flags, reason) behind an opt-in setting; surface the
  log path in About/Diagnostics.
- Add engine-level invariants/watchdog: detect “output not playing while engine
  says playing”, “no progress for N seconds while playing”, “transition busy too
  long”; log and recover.
- Add test harnesses:
  - real FFmpeg + OpenAL-null end-to-end playback tests (0 crossfade, short
    crossfade, long queue, wrong duration, missing file);
  - injectable failure outputs (Play fails, stalls, raises stopped early);
  - blocked-UI harness (proves transitions no longer depend on it);
  - queue soak (1k/5k items, repeated add/remove/move/shuffle) with time and
    allocation limits;
  - browser/DOM harness for queue/artist buttons that dispatches real clicks
    instead of scanning source text.
- Fix local test ergonomics (roll-forward or explicit runtime note) and update
  `docs/TESTING.md` counts/commands.

Exit: all existing tests still pass; new harnesses exist and currently
demonstrate at least the §2.2/§2.3 failures (marked expected-fail until fixed).

### Phase 1 — Playback state machine and reliability (highest priority)

- Decouple transitions from the UI thread: queue mutations happen on a single
  engine-owned synchronization context/lock; UI notifications are posted
  asynchronously; never `await` a UI callback for playback continuity.
- Make `IAudioOutput.Play()` report success (return bool/throw) and verify
  `PlaybackState` after start. On failure: retry with backoff, re-create output,
  then skip to next playable track and report the error; never leave
  `PlayStateChanged(true)` with a stopped output.
- Add explicit EOF/end-of-stream from `IAudioSource` (decoder finished) instead
  of trusting metadata duration; use max(decoded position, metadata) correctly.
  Treat “reader exhausted + remaining > threshold” as end-of-track.
- Introduce a single `PlaybackState` enum/state machine (`Idle/Preparing/
  Playing/Paused/Crossfading/Error`) with guarded transitions; expose it to UI
  and media bridge. Handle `Next/Previous/Seek/Stop` while preparing.
- Rework prefetch cancellation/ownership (no leaked decoders, stale epoch
  disposal, bounded memory) and make track start/stop idempotent.
- Add watchdog recovery: if no progress for X seconds or output silently stops,
  restart the current decoder at the last position, then advance if that fails.
- Guarantee zero-crossfade semantics: no fade delay, no clipped tail, immediate
  advance at decoded EOF even with wrong metadata; add real-decoder tests.

Exit: injected output/UI/decoder failures recover; 0-crossfade end-of-track
passes 100 consecutive runs with both MP3 and Opus-in-WebM; next/previous/seek
during preparation behave deterministically.

### Phase 2 — Audio quality (desktop first, shared with mobile)

- Single high-quality resampling stage:
  - pick a pipeline rate (default 48 kHz, configurable Auto/44.1/48/96) matching
    the output context/device where possible;
  - decode/resample in FFmpeg with `soxr` when available, otherwise a tested
    fallback, instead of WDL + OpenAL double conversion;
  - set the OpenAL context frequency to the pipeline rate, or query the device
    rate and use it.
- Keep float through the graph; use `AL_EXT_float32` when available. If the
  final device is 16-bit, add TPDF dithering instead of truncation.
- Avoid unnecessary clamping when EQ is bypassed; ensure no hidden gain stage.
- Verify with objective measurements: resampler passband/aliasing, bit-exact
  bypass, output level, no clipping on known FLAC fixtures; add a “high quality”
  mode toggle only if needed.

Exit: 44.1/48/96 kHz FLAC fixtures have exactly one resampling stage (or none
when rates match); bypass path is bit-transparent; no clipping at unity.

### Phase 3 — Equalizer redesign

- Replace the always-on per-sample limiter with:
  - exact auto-headroom based on the combined response (or a proper pre-amp
    slider default), applied before the filters;
  - a look-ahead/soft-knee limiter only when the result would exceed full scale,
    or a documented soft-clip stage; no pumping on normal material.
- Apply pre-amp before the band cascade, use smoothed coefficient changes,
  per-channel state, and a true bypass (no filter, no clamp, no limiter).
- Keep all factory/custom presets, preamp, persistence and API surface.
- Add response/THD/clipping tests across sample rates and presets; measure
  combined gain and verify headroom.

Exit: EQ off is bit-identical; every preset stays below 0 dBFS on full-scale
test tones without pumping; frequency response matches the intended curve
within tolerance; presets/custom persistence unchanged.

### Phase 4 — Queue scaling, crash-proofing and UX

- Remove synchronous probing from `ComputeQueueTimings`: use stored duration,
  cached probe results, or a bounded background duration queue; never spawn
  FFmpeg/ffprobe from the UI thread.
- Send queue updates incrementally:
  - page/virtualise queue rendering (windowed rows) instead of full `innerHTML`;
  - send thumbnails only for visible rows, and prune `_queueThumbnailsSent`;
  - cap per-message size and coalesce updates (drop stale ones);
  - gate integration broadcasts when no clients/server are active.
- Move drag/drop listeners out of `renderQueue` (register once), use stable
  indices/ids and idempotent move commands.
- Make queue mutations thread-safe and batchable; add invariant checks
  (no duplicate current row, playlist refill cannot resize during transition).
- Add queue UX: “and N more” for long playlist queues, jump-to-current, clear
  upcoming without stopping, undo for destructive queue clears (QoL).
- Soak test 1k/5k queues on Linux (RSS, UI latency, JSON bytes, transition
  timing) and fix the actual crash cause with evidence from logs.

Exit: 5k-item queue loads and reorders without freeze/crash; queue payload is
bounded; drag reorder is deterministic; playback transitions unaffected by
queue size.

### Phase 5 — Mobile background and system media

- Remove UI-thread dependency from all playback transitions (Phase 1).
- Make background lifecycle explicit: foreground service starts before playback,
  stop only when idle; verify audio focus, wake lock, notification channel and
  process-death behavior.
- Throttle media-session/notification updates (metadata on change, position at
  ≤1 Hz or on demand), keep playback actions responsive, and clear state on
  stop/error. Set correct playback speed (0 when paused).
- On `AudioTrack` init/write failure: report error to engine, retry/recreate,
  then advance/recover instead of silent stuck state.
- Add Android instrumentation/manual test matrix for background, screen off,
  Bluetooth/headset, audio focus loss, doze, process kill/restart, notification
  actions; add a JS/C# state reconciliation on resume.

Exit: “song ends in background → next starts” passes repeatedly; media widget
never shows a stale playing state; notification rate ≤ 1 Hz; errors surface and
recover.

### Phase 6 — Artists repair and consistency

- Reproduce the reported broken buttons with the new behavioural DOM harness
  against a realistic library; fix the concrete cause (event wiring, payload,
  timeout, error handling).
- Stop splitting comma-only artist names by default; support explicit
  multi-artist separators (`;`, `|`, `feat.`) and an opt-in comma heuristic.
  Keep existing artist pages/library grouping stable for common names; add
  migration/duplicate tests.
- Make artist names actionable everywhere consistently: player bar, queue rows,
  album detail, search results, context menu; add “Go to artist” for queue/local
  songs where it currently doesn’t exist (no removal).
- Never swallow request errors silently: return a visible error/toast with a
  correlation id; add timeouts and retry/backoff for provider lookups.

Exit: clicking artist cards/buttons on desktop and mobile opens the correct
artist page and Play/Shuffle/Queue work; comma names render correctly; failure
paths show an actionable error.

### Phase 7 — UI QoL: player bars and top bar

- Redesign the crowded top bar into primary actions + an overflow menu; keep
  every existing action, with labels/tooltips and keyboard access.
- Consolidate player-bar volume/crossfade/device into compact popovers/sliders;
  make expanded and collapsed layouts consistent; improve hit targets and
  responsive wrapping on narrow windows/mobile.
- Add small QoL improvements with no regressions: clearer transport states,
  buffering/error indicator, queue jump-to-current, keyboard shortcut hints,
  disabled-state explanations (e.g. artist with no local tracks).
- Add visual regression/smoke tests at representative widths plus manual check.

Exit: all controls reachable at 1280/1024/800 px and mobile widths; no clipped
or overlapping buttons; feature inventory intact.

### Phase 8 — Code cleanup and style unification

- Split `YoutubeFormInterop` into partial command modules by domain (library,
  playback/queue, artists/albums, metadata, soundboard, settings, integration)
  with no behaviour change; add command tests per module.
- Extract shared JS modules for playback/queue/lyrics primitives used by desktop
  and mobile; keep page-specific rendering in the pages.
- Unify conventions: file-scoped namespaces, nullable annotations, async
  suffixes, cancellation tokens, no `async void` except event handlers with a
  guarded try/catch, structured logging instead of silent catches, disposal
  patterns.
- Remove proven dead code/files only after the inventory and git history check;
  keep vendored assets.
- Update `docs/ARCHITECTURE.md`, `docs/TESTING.md` and feature docs to match.

Exit: build/tests green; no public command/UI lost; lint/style checks added;
docs accurate.

---

## 5. Verification matrix

Automated (CI + local):

- unit: state machine, queue invariants, EQ math, artist normalization, failure
  injection, session restore;
- integration: real FFmpeg playback (MP3/FLAC/Opus/48k/96k), OpenAL null driver,
  end-of-track at 0/short/long crossfade, long queue soak, media bridge;
- JS/DOM: real event dispatch for queue drag/drop, artist buttons, player
  controls, visibility/background reconciliation;
- performance budgets: queue payload bytes, UI block time, notification rate,
  process/RSS ceilings.

Manual:

- Linux (X11 + Wayland/PipeWire), Windows, macOS: FLAC/MP3 playback, device
  switch, queueing a 1k playlist, crossfade 0, EQ on/off, media widget;
- Android: background/screen-off, Bluetooth/headset, focus loss, doze,
  notification actions, process kill/restart, artist page.

Each phase is only done when its exit criteria and the full existing suite pass,
and the feature inventory diff is empty.

---

## 6. Risks and mitigations

| Risk | Mitigation |
|---|---|
| Refactor changes playback behaviour subtly | Timeline is test-first; keep old path behind a feature flag until new path passes soak tests |
| Feature accidentally removed | Inventory/deletion guard test; review each diff against it |
| Audio quality “fix” breaks device compatibility | Keep Auto mode; test null/real devices, fall back to current 44.1 path |
| Mobile fixes untestable in CI | Add injectable lifecycle/failure seams; manual checklist; verbose opt-in logs |
| Large-queue fix hides data from UI | Virtualise/paginate, keep counts/search/scroll-to-current; verify with 5k queue |
| Provider/artist changes break existing library | Migration tests, stable ids, snapshot old/new grouping for sample libraries |
| Scope creep | Phases ordered by user impact; each phase shippable independently |

---

## 7. Suggested order and checkpoints

1. Phase 0 + Phase 1 (safety net + playback correctness) — first release candidate.
2. Phase 2 + Phase 3 (quality) — verify with FLAC/EQ measurements.
3. Phase 4 + Phase 5 (queue scale + mobile background/media).
4. Phase 6 + Phase 7 (artists + UI QoL).
5. Phase 8 (cleanup/style) continuously, final documentation pass.

Checkpoint after each phase: run full suite, feature inventory, manual smoke;
report evidence before moving on.

---

## 8. Decisions requested from the owner

1. **Pipeline rate**: is 48 kHz as new default acceptable (Auto option kept), or
   should the app stay at 44.1 kHz by default for compatibility?
2. **Artist separators**: change commas to “only split when the result looks
   like separate artists” / opt-in, or keep current comma splitting and only fix
   the broken buttons?
3. **Mobile scope**: prioritize Android (the reported platform) and keep iOS
   compiling, or include iOS background/media work in this operation?
4. **UI direction**: overflow menu + compact popovers acceptable, or do you want
   a specific top-bar layout/mockup?
5. **Priority**: playback + queue first (recommended), or artist/UI first?

Once these are answered and the plan is accepted, implementation starts with
Phase 0/1 and each phase is reported with test evidence.
