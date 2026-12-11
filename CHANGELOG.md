# Changelog

All notable changes to SongRequest Desktop are documented here. The release
workflow publishes the section for the current `<Version>` as the GitHub release
body, so this file is the source of truth for user-facing release notes.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and
[Semantic Versioning](https://semver.org/).

## 7.0.1 - 2026-12-11

Patch release for an Android playback glitch around track changes.

### Added

- Regression coverage for crossfade hand-offs: the stall watchdog must rebase
  onto the new track instead of comparing it with the outgoing track's much
  larger position.
- Regression coverage ensuring the media-session bridge never publishes a
  transient `Stopped` state while a track transition is in progress.

### Changed

- Release packaging now downloads FFmpeg from BtbN's per-architecture GitHub
  release assets with retries instead of the unreliable gyan.dev and
  johnvansickle mirrors. The in-app Windows FFmpeg installer uses the same
  source.

### Fixed

- **Audio cutout once per song**: a few seconds after a song change, the
  playback watchdog mistook the new track for a stalled decoder and restarted
  it, producing a small audible gap. The watchdog now rebases on track
  hand-offs and backwards seeks.
- **Android media notification disappearing and reappearing**: starting the
  next track briefly tore down the foreground service and notification.
  Transient `Stopped` states during track transitions are now suppressed, so
  the media card stays visible.
- **Seek backwards while paused**: resuming after seeking backwards no longer
  looks like a stalled decoder and restarts playback.

**Full comparison:** [v7.0.0...v7.0.1](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.0.0...v7.0.1)

## 7.0.0 - 2026-12-10

This is a major playback, stability and library release. It also replaces the
commit-title release notes with proper Markdown changelogs.

### Added

- **In-app changelog display** for the latest release, including when the app is
  already up to date, rendered as GitHub-flavored Markdown.
- **Player Settings → Output quality** with Auto, 44.1 kHz, 48 kHz and 96 kHz
  options. Auto uses the new 48 kHz pipeline.
- **Changelog pipeline**: `CHANGELOG.md` is now the release-notes source used by
  the release workflow, which refuses to publish a version without an entry.
- **Top-bar “More” menu** for the equalizer, sleep timer, song analysis, audio
  visualization, keyboard shortcuts and announcements, keeping the primary
  player bar focused.
- **Bounded queue rendering** with a “Show more” control for very large queues,
  plus incremental artwork delivery.
- **Smart artist credits** that keep names such as “Tyler, The Creator”,
  “Earth, Wind & Fire” and “Williams, John” intact while still splitting
  explicit multi-artist lists.
- **Artist action feedback** on desktop and mobile; Play, Shuffle and Queue now
  report success or the actual error.
- **Android background hardening**: a partial wake lock during playback and a
  player-state resync when the app returns to the foreground.
- **Playback failure injection tests** for outputs that cannot start, missing
  files, unknown durations, stalled UI marshalling and queue scale.

### Changed

- The playback graph now defaults to **48 kHz** and decodes directly from FFmpeg
  into the mixer format, removing the previous 48 → 44.1 → 48 double resample.
- Float audio stays float end-to-end; the PCM16 fallback uses TPDF dithering
  instead of truncation.
- Crossfades use **equal-power curves** instead of linear amplitude ramps.
- Android media-session and notification updates are throttled to at most once
  per second instead of rebuilding ten times per second.
- The interop class is split into domain partial files (queue/artwork, artists,
  settings, interactive audio, library/metadata, auth/tools, lyrics).
- All C# namespaces now use file-scoped declarations, with a shared
  `.editorconfig` style baseline.
- Architecture, testing, mobile-testing and artist documentation now match the
  current implementation.

### Fixed

- **Linux large-queue crashes/freezes**: clearing a queue is batched, queue
  timing no longer spawns synchronous `ffprobe` processes, queue messages are
  bounded, drag/drop listeners no longer accumulate, and background queue/media
  exceptions can no longer terminate the process.
- **“Playing but silent” playback**: transitions no longer wait for a UI
  callback, an output that fails to start no longer reports success, Android
  render/write failures stop cleanly, and a watchdog reopens or advances a
  stalled track.
- **Crossfade 0 / end of track**: decoded EOF now triggers advancement even when
  container/tag duration is wrong or missing.
- **Zero-duration tracks** no longer freeze the player forever.
- **Missing files** are skipped instead of leaving the queue on a dead row.
- **Pause/Next during preparation** now cancels the pending start instead of
  letting it override the user.
- **Artist buttons** no longer trigger a full home-feed reload after every
  command, and stale/missing library entries are skipped with visible feedback.
- **Android media controls**: absolute seek is handled as absolute, transient
  stop states no longer tear down the foreground service between tracks, and
  the session queue/artwork payload is bounded.
- **Equalizer**: disabled EQ is a true sample-accurate bypass, the pumping
  per-sample limiter was replaced by a soft knee, headroom is based on the
  combined response, and bands above Nyquist are bypassed safely.
- **FFmpeg decoder** now carries partial float bytes across pipe reads and caps
  its read-ahead buffer instead of decoding entire long tracks into memory.
- **FFprobe** no longer deadlocks on a full stderr pipe.

### Performance

- Large queue clears no longer produce O(n²) full queue serializations and DOM
  rebuilds.
- Queue artwork is limited to the visible window and sent in small batches;
  the in-memory artwork map is bounded.
- Queue timing updates are O(n) without file/decoder probes.
- Integration broadcasts are skipped when the local API server is disabled.
- Android session-queue updates no longer build a bitmap for every row.

### Developer

- Added a 5,000-song queue clear/reorder soak test.
- Added real FFmpeg/OpenAL coverage for zero-crossfade end-of-track playback.
- Added tests for 48 kHz target conversion, multichannel downmix, equalizer
  bypass/headroom, output-start failure, UI-independent advancement and media
  session throttling.
- Added a feature inventory/deletion guard for commands and critical player
  controls.
- Updated test-count documentation to the current baseline.

**Full comparison:** [v6.53...v7.0.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v6.53...v7.0.0)
