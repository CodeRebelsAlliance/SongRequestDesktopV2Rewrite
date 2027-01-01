# Changelog

All notable changes to SongRequest Desktop are documented here. The release
workflow publishes the section for the current `<Version>` as the GitHub release
body, so this file is the source of truth for user-facing release notes.

The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and
[Semantic Versioning](https://semver.org/).

## 7.9.0 - 2027-01-01

Mobile settings and library release: the Home/Library settings sheet now matches
the other mobile sheets with help topics, and the Library overview lists
user-created playlists first sorted newest.

### Added

- Added a structured mobile Settings sheet for the Home and Library cog:
  a sheet header with help and close controls, grouped cards for Operating mode,
  Player, Launch, Server, YouTube, Library and API & MCP, an inner scroll area
  and a fixed Save footer.
- Added shared `SongRequestHelp` topics for the mobile Settings sheet
  (`settings.overview`, `settings.mode`, `settings.player`, `settings.launch`,
  `settings.server`, `settings.youtube`, `settings.library`, `settings.api`).
  Question-mark help buttons now appear in the sheet header and every section
  title, replacing inline notes.
- Added `manualFirst` and `sort=newest` options to `getPlaylists`, including the
  first six cards with thumbnails for the Library overview.
- Added a client-side overview playlist order helper that also handles
  `createdUtc`/`lastModifiedUtc` when present.
- Added regression tests for the settings sheet layout/help topics and the
  Library overview newest-first user-playlist ordering.

### Changed

- Refined the Home/Library settings sheet to match the other mobile sheets:
  themed sheet surface, clipped rounded corners, full-height flex layout,
  scrollable cards, safe-area aware footer and consistent field/button spacing.
- Moved settings explanations into help modals with per-section help buttons
  instead of inline sheet notes.
- Library overview now requests user-created playlists first and sorts them by
  creation time newest-first (falling back to last-modified if no creation
  timestamp is available), with auto-generated playlists afterwards.
- Product version bumped to **7.9.0**; Android version code updated to **70900**.

### Fixed

- Fixed the Home/Library settings sheet having inconsistent boundaries and
  content overflowing or clipping oddly against the sheet edges by giving it a
  dedicated flex layout, internal scroller, fixed footer and safe-area padding.
- Fixed the Library overview always showing auto-generated playlists ahead of
  the user's own playlists.

**Full comparison:** [v7.8.1...v7.9.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.8.1...v7.9.0)

## 7.8.1 - 2027-01-01

Mobile chrome hotfix: opening Player settings from the expanded player no longer
reveals the native bottom navigation bar.

### Added

- Added a regression test verifying that transitioning from the expanded player
  into Player settings keeps the `mobilePlayerExpanded` state active and that
  both the back button and swipe-down gesture return to the stored origin tab.
- Added explicit `keepPlayerExpanded` handling in the mobile music tab switcher
  so the native navigation state is only collapsed when actually leaving the
  player/settings flow.

### Changed

- The Player settings view is now treated as a sheet over the expanded player:
  opening it from the full-screen player preserves the hidden bottom navbar,
  while opening it from Home or Library still leaves the navbar visible.
- Returning from Player settings to the player keeps the expanded-player state
  intact, so swiping down afterwards still returns to the original tab.
- Product version bumped to **7.8.1**; Android version code updated to **70801**.

### Fixed

- Fixed the native bottom navigation bar appearing whenever Player settings was
  opened from the expanded player; it now stays hidden until the user leaves the
  player/settings flow or switches tabs.
- Fixed the navigation bar only disappearing again after switching tabs.

**Full comparison:** [v7.8.0...v7.8.1](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.8.0...v7.8.1)

## 7.8.0 - 2027-01-01

Mobile playlist artwork release: big playlist cards on the Home and Library tabs
now show a track-thumbnail mosaic with the playlist icon overlaid, while small
playlist rows stay icon-only.

### Added

- Added track-thumbnail mosaics to big manual-playlist cards on the mobile Home
  tab and the Library overview.
- Added a `thumbnails` array (up to four ordered `{ songId, thumbnail }` tiles)
  to playlist summaries from `getHomeFeed` and opt-in `getPlaylists` responses,
  allowing lazy thumbnail patching through the existing `getThumbnails` flow.
- Added a `+N` tile for playlists with more than four tracks, showing three
  track thumbnails plus how many more tracks remain, with a font size fitted to
  the label length so large counts still fit.
- Added regression tests for the mosaic renderer, icon-only small rows, mosaic
  styles and the playlist-summary thumbnail payload.

### Changed

- Big playlist cards render exactly four track thumbnails when a playlist has
  four tracks, fill the available grid cells for two or three tracks, and use
  the single track's artwork as the full background when there is one track.
- Big playlist cards centre the playlist's icon over the mosaic with a drop
  shadow, matching the requested foreground treatment.
- Auto-generated/dynamic playlists and empty manual playlists remain icon-only
  on big cards.
- Small playlist thumbnails in search results and the Library Playlists list
  are now always icon-only, like auto-generated playlists.
- Library overview requests playlist mosaic data with a six-card limit; other
  `getPlaylists` callers keep the lightweight icon-only payload.
- Product version bumped to **7.8.0**; Android version code updated to **70800**.

### Fixed

- Fixed big playlist cards showing only a single arbitrary track thumbnail (or
  an icon) instead of the requested multi-track artwork layout.
- Fixed small playlist search/list rows displaying artwork images instead of
  the icon-only treatment used by auto-generated playlists.

**Full comparison:** [v7.7.0...v7.8.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.7.0...v7.8.0)

## 7.7.0 - 2027-01-01

Mobile refinement release polishing the music player settings sheet, Requests
search and settings tabs, adding lyrics help topics, and fixing Autopilot
queueing old send-in requests again on every restart.

### Added

- Added a single contextual search bar to the Requests page, positioned above
  the tab selectors and styled like the Home search field. It searches the
  active All Songs, Pending or Blacklist list while preserving the per-list
  search state used by the shared requests logic.
- Added previous/next scroll arrows and edge fade states to the Requests
  settings tab row so it is clear when more tabs are available horizontally.
- Added question-mark help buttons and help-modal topics for the lyrics
  synchronization and lyrics text size controls.
- Added persistent tracking of fetched request ids and a one-time
  `RequestQueued` marker per video so Autopilot remembers which send-ins were
  already handled across app restarts. The marker resets when a request leaves
  the send-in list so a later resubmission can be queued again.
- Added regression tests for the player settings sheet, title typography,
  contextual search, settings tab scroller, lyrics help topics and Autopilot
  queue deduplication.

### Changed

- Player settings now opens as a rounded-top bottom sheet with a grabber handle
  and swipe-down dismissal, matching the other mobile sheets. Removed the
  secondary header subtitle.
- Matched the Home title font size, weight and colour to the Requests title.
- Requests search moved from the per-list toolbars into the shared contextual
  bar; the hidden per-list inputs stay in the DOM to preserve shared state.
- Requests queue and play-next actions are now explicit user actions that apply
  even when Autopilot is off, and they mark the request as handled.
- Lyrics sync and size explanations moved from inline sheet subtitles into the
  shared `SongRequestHelp` modal system.
- Product version bumped to **7.7.0**; Android version code updated to **70700**.

### Fixed

- Fixed Autopilot queueing songs that were not new anymore: persisted fetched
  request ids and the queued marker prevent old send-in entries from being
  auto-added again on later fetches or app restarts, and songs already present
  in the restored queue are skipped instead of duplicated.
- Fixed duplicate queue growth when the same downloaded request was processed
  more than once, including requests already restored from the saved session.

**Full comparison:** [v7.6.0...v7.7.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.6.0...v7.7.0)

## 7.6.0 - 2027-01-01

Mobile refinement release adding a shared help-modal system, redesigning the
Requests experience and its settings sheet, and polishing the visualization
and bottom dock layouts.

### Added

- Added a shared `SongRequestHelp` mobile help system: registered topics render
  small question-mark buttons that open a full-screen modal with a top-right
  close button. Used for Stage panels, player settings and requests settings.
- Added question-mark help buttons to Stage panels (TV/HDMI link, Zoom,
  Operating mode, Source) and moved their explanations into modals.
- Added a **Sort** button to the Requests title bar and a themed sort bottom
  sheet for the All Songs, Pending and Blacklist lists.
- Added live exclusion of the native mini player's top rounding when the
  Requests bottom bar sits above it, so the Requests bar, mini player and
  navbar fuse into one continuous dock.
- Added regression tests for the visualization modes/VU/waveform fixes, help
  system, player settings help, requests settings sheet, sort sheet and dock
  fusion.

### Changed

- Visualization style switchers now fill the full row width; the active style
  grows to fill the remaining space while inactive styles stay icon-only.
- Visualization waveform now renders with horizontal/vertical insets and
  clamped samples on narrow screens; VU meter labels, percentages and peak dots
  are aligned to the meter centers.
- Requests settings are now a themed tabbed bottom sheet matching the app's
  other sheets, with a scrollable tab row, drag handle and top-right close
  button. Inline settings explanations were migrated into help modals.
- Player settings explanations were migrated into help modals, and the Tools
  card (equalizer, sleep timer, analysis, presentation, visualization, Music
  Share, announcements) moved up directly below Playback.
- Requests top area now follows the app's transparent header structure,
  Refresh and Settings icons match the Home tab order, and list selectors are
  icon-only until active in one animated row.
- Requests bottom bar now integrates with the dock: rounded top corners, same
  outer margin, themed panel surface, separator line, hidden status label and
  automatically centered badges.
- Song-derived sheet colours now apply consistently to Requests action, sort
  and settings sheets and the music page bottom sheet/queue panel.
- Product version bumped to **7.6.0**; Android version code updated to **70600**.

### Fixed

- Fixed the Requests status bar looking detached from the mini player/navbar
  and showing a left-aligned status label instead of centered badges.
- Fixed requests settings and player settings showing explanatory text inline
  instead of accessible help modals.
- Fixed visualization waveform clipping and VU meter text/peak-dot misalignment
  on thin mobile screens.

**Full comparison:** [v7.5.0...v7.6.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.5.0...v7.6.0)

## 7.5.0 - 2027-01-01

Mobile navigation and discovery release: better search ordering, Autopilot-aware
music navigation, a reordered home feed and a redesigned mobile visualization
panel.

### Added

- Added the **Requests** destination to the music-mode navigation bar when
  Autopilot is enabled, placed before Stage. Toggling Autopilot updates the tab
  bar live while preserving the active destination.
- Added a mobile **close** button to the visualization panel that stops the
  visualization and restores the Stage tab.
- Added live tab-bar presentation for the shared stage destination: while the
  visualization is open, the bottom navigation shows the Visualization icon and
  label, and switches back to Stage when it closes.
- Added regression tests for mobile search/home ordering, Autopilot navigation,
  the Stage header and the mobile visualization controls.

### Changed

- Mobile search results now list **Tracks → Playlists → Albums → Artists** so
  the most useful matches appear first.
- Reordered the mobile home feed to **Recommended → Playlists → Recently played → New in your library → Albums for you → Albums → Artists for you → Artists**.
- Redesigned the mobile visualization toolbar:
  - Removed the fullscreen button on mobile.
  - Made visualization style switchers icon-only in one row; only the active
    style expands to show its title, with animated width/label transitions.
  - Removed the icon before the Visualization title and matched the Stage title
    typography.
  - Added a top-right close button aligned to the title height.
- Removed the secondary "TV, HDMI and projector" subtitle from the mobile Stage
  header.
- Product version bumped to **7.5.0**; Android version code updated to **70500**.

### Fixed

- Fixed mobile music search burying the most relevant track results below
  artists, albums and playlists.
- Fixed the Stage tab not reflecting that the visualization was open or
  returning to the Stage console when the visualization was closed.

**Full comparison:** [v7.4.3...v7.5.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.4.3...v7.5.0)

## 7.4.3 - 2027-01-01

Mobile stability release fixing the native mini player lagging one track behind
and removing multi-second stalls when resuming the music page or opening the
expanded player from another tab.

### Added

- Added regression coverage for the native mini player's current-song tracking,
  coalesced tab-resume state sync and non-blocking thumbnail resolution.
- Added a fast cached-artwork path to the music page resume event, with missing
  artwork resolved asynchronously.

### Changed

- The native mini player now keeps the last song delivered by
  `NowPlayingChanged`, so play-state updates during a crossfade cannot overwrite
  it with the outgoing track.
- Music page refresh and visibility events are coalesced into a single state
  resync instead of firing duplicate `musicPlayerReady` requests.
- Resuming the music page no longer runs TagLib artwork extraction on the UI
  thread.
- Navigation-bar shape transitions no longer animate layout margins frame by
  frame; margins are applied once and only the corner shape/separator animate.
- Product version bumped to **7.4.3**; Android version code updated to **70403**.

### Fixed

- Fixed the Stage, Requests and Board mini player showing the previous song's
  title, artist, artwork and play state while colours were already current.
- Fixed switching into the maximized player from Stage or switching between
  tabs stalling the app for several seconds before becoming responsive.

**Full comparison:** [v7.4.2...v7.4.3](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.4.2...v7.4.3)

## 7.4.2 - 2027-01-01

Mobile polish release unifying the web and native mini players, fixing their
song-derived colouring and controls, and refining horizontal rows and dynamic
playlist thumbnails.

### Added

- Added regression coverage for the web mini-player controls, panel colour
  mixing, horizontal scroller snapping insets and thumbnail-only dynamic
  playlist gradients.
- Added matching compact icon sizing and white circular play/pause styling to
  the native mini player.

### Changed

- Unified the web and native mini players: both now use compact icons matching
  the music page, with play/pause rendered as the same white circular button as
  the expanded player.
- The web mini player now applies the same animated song-derived surface colour
  as the native mini player and navigation bar by fixing its colour mixing
  fallback.
- Horizontal card rows (playlists, albums, artists and recommendations) now keep
  their left inset when scroll-snap aligns the first item.
- Dynamic/auto playlist gradients are now painted only behind the playlist
  thumbnail instead of across the whole row and its labels.
- Product version bumped to **7.4.2**; Android version code updated to **70402**.

### Fixed

- Fixed the web mini player in Home and Library ignoring the current song's
  colour scheme and staying on the default surface colour.
- Fixed tapping play/pause or next on the web mini player also opening the full
  player because the click event bubbled after the icon was replaced.
- Fixed native mini-player icons appearing oversized on Stage, Requests and
  Board tabs.
- Fixed the web and native mini players drifting out of sync during playback
  preparation and while the song colour transition animates: both now use the
  same preparing-as-playing state, transition curve/duration and exact panel
  colour broadcast from the shell.

**Full comparison:** [v7.4.1...v7.4.2](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.4.1...v7.4.2)

## 7.4.1 - 2027-01-01

Android hotfix for the 7.4.0 release fixing an immediate crash at app startup.

### Added

- Added an animation-readiness guard for the mobile shell so navigation and
  mini-player transitions fall back to their final visual state when the page
  has not been attached to a window handler yet.
- Added regression coverage for the mobile music dock and release metadata.

### Changed

- Mobile chrome transitions now only start MAUI animations once the page has a
  handler and animation manager; startup layout is applied directly instead.
- Product version bumped to **7.4.1**; Android version code updated to **70401**.

### Fixed

- Fixed the Android app crashing instantly on launch with
  `ArgumentException: Unable to find IAnimationManager for
  'SongRequest.Mobile.MainPage'` while the constructor configured the initial
  navigation mode before the MAUI handler existed.
- Fixed the separator fade animation being committed during initial page
  construction, which triggered the crash on Android startup.

**Full comparison:** [v7.4.0...v7.4.1](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.4.0...v7.4.1)

## 7.4.0 - 2027-01-01

Feature release bringing a search shortcut, playlist multi-select, duplicate-add
prompts and a redesigned song-aware mobile dock, plus updated NuGet dependencies.

### Added

- Added a **Search** destination to the mobile music-mode navigation bar. It
  switches to Home and focuses the library search field.
- Added a mobile **select mode** to playlist details, matching the Library and
  Queue views: tap the select button to pick multiple entries, then queue them,
  add them to another playlist, or remove them from the playlist.
- Added a duplicate prompt when adding a song to a playlist that already
  contains it. Desktop asks for confirmation before adding it again; mobile uses
  an in-app confirmation sheet with **Add again** and **Cancel**. Multi-song
  additions warn when any selected songs are already present.
- Added smooth animated transitions for the fused mobile mini player and
  Material navigation bar, including artwork-colour transitions and the
  standalone rounded navigation bar when no mini player is visible.

### Changed

- Redesigned the mobile mini player and bottom navigation bar into one dock:
  the mini player has rounded top corners and a sharp bottom edge, the
  navigation bar has a sharp top edge and rounded bottom corners, both use the
  same outer margin and song-derived surface colour, and only a separator line
  sits between them. When the mini player is hidden, the navigation bar rounds
  all four corners; when the player is expanded, native chrome is hidden and the
  full-screen panel is edge to edge with no margin or rounded corners.
- The web mini player and native navigation bar now derive their panel colour
  from the same animated artwork palette as the expanded player, so track
  changes cross-fade both surfaces together.
- Updated NuGet dependencies to their latest stable releases: `NAudio.Core`
  2.3.0 → 3.4.0, `QRCoder` 1.8.0 → 1.10.0, `YoutubeExplode` and
  `YoutubeExplode.Converter` 6.6.2 → 6.6.5, `org.k2fsa.sherpa.onnx` 2.0.1 →
  2.0.4, `Tmds.DBus` 0.95.1 → 0.95.2, `Microsoft.NET.Test.Sdk` 17.12.0 →
  18.13.0, `xunit` 2.9.2 → 2.9.3, `xunit.runner.visualstudio` 2.8.2 → 4.0.2,
  `coverlet.collector` 6.0.2 → 10.1.1 and `Xunit.SkippableFact` 1.4.13 →
  1.5.85.
- Adapted the audio pipeline to NAudio 3's span-based `ISampleProvider.Read`
  contract across the core sources, Android/OpenAL outputs and test doubles.
- Product version bumped to **7.4.0**; Android version code updated to **70400**.

### Fixed

- Fixed adding a duplicate song silently appending another copy without asking
  on desktop and mobile.
- Fixed the native mini player using a different colour from the navigation bar
  and switching colours abruptly while the expanded player animated.
- Fixed the standalone navigation bar showing square edges when no mini player
  was present.
- Fixed playlist details lacking the multi-select workflow already available in
  the Library and Queue views.

**Full comparison:** [v7.3.4...v7.4.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.3.4...v7.4.0)

## 7.3.4 - 2026-12-23

Patch release fixing freezes at the end of songs during continuous playback and
making communication with the companion server resilient to transient failures.

### Added

- Added regression coverage for blocked mixer reads, slow decoder disposal and
  backend request retries.

### Changed

- Playback uses a lock-free snapshot mixer and disposes old decoders on worker
  threads, so a stalled reader cannot block the playback tick or UI thread.
- Track transitions and recovery work run off the caller thread, and the
  desktop host dispatches background-to-window messages through a dedicated UI
  dispatcher instead of blocking producers on synchronous webview callbacks.
- Backend HTTP requests reuse a pooled connection handler with bounded
  per-attempt timeouts and exponential-backoff retries. Send-in fetches load
  the request database and blacklist in parallel, and blacklist metadata
  enrichment runs in the background with its own timeout.
- The main window keeps the send-in list usable during transient server errors,
  shows "Reconnecting…" with automatic backoff retries, and clears the
  connection state automatically when a request succeeds.
- Product version bumped to **7.3.4**; Android version code updated to **70304**.

### Fixed

- Fixed the app freezing after a song ends when a decoder read/teardown or mixer
  update blocked playback hand-off.
- Fixed FFprobe and thumbnail conversion hangs by draining process output
  asynchronously under their existing timeouts.
- Fixed an OpenAL device-list lock-order deadlock and moved artwork/history work
  off the playback tick thread.
- Fixed the main window showing the blocking yellow "Server Unreachable" message
  after a timeout and requiring a manual Retry to regain access to send-ins.

**Full comparison:** [v7.3.3...v7.3.4](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.3.3...v7.3.4)

## 7.3.3 - 2026-12-22

Patch release fixing the Linux file chooser so audio files are visible again
when adding soundboard sounds or importing music files.

### Added

- Added Linux GTK open-file dialog bindings that register each allowed
  extension as a separate GTK filter pattern and include an "All files"
  fallback filter.
- Added unit coverage for converting picker patterns into individual GTK
  patterns and rejecting malformed extensions.

### Changed

- Linux soundboard, library-import and cover-art file pickers now use the
  in-app GTK dialog implementation instead of Photino's broken multi-extension
  filter path.
- Product version bumped to **7.3.3**; Android version code updated to **70303**.

### Fixed

- Fixed the Linux open-file dialog showing folders only and no selectable
  files when browsing for an audio file for the soundboard or importing music
  files. Photino passed the whole extension list (`*.mp3;*.wav;...`) to GTK as
  a single pattern, which matched every file away; each extension is now a
  proper `*.ext` pattern.
- Fixed the Linux cover-art picker hiding all images for the same reason.
- Double-clicking a file in the new dialog now accepts it like the Open button,
  and multi-select imports return every selected file.

**Full comparison:** [v7.3.2...v7.3.3](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.3.2...v7.3.3)

## 7.3.2 - 2026-12-20

Performance and animation release: reduces playback stalls and UI-thread work on
all platforms, makes Android decoding and mobile state updates smoother, and
replaces repaint-heavy animations with composited transitions.

### Added

- Android playback now decodes and resamples on a dedicated background thread
  with a bounded PCM queue, so the AudioTrack render thread only copies ready
  samples and no longer stalls on MediaCodec work.
- Prefetched tracks now prime their decoder process/thread ahead of automatic
  transitions, keeping zero-crossfade hand-offs responsive.
- Added regression coverage for background seeks, batched local-file queue
  additions and capture-tap listener gating.

### Changed

- Playback preparation, file/decoder probing, output startup/teardown and
  blocking FFmpeg seeks now run off the UI thread; stopping playback releases the
  reader before the audio output.
- OpenAL desktop output no longer polls every 5 ms while idle or holds the global
  audio lock while decoding samples, and zero-crossfade advances reuse the
  running output instead of recreating the device/context.
- The post-EQ capture tap only copies audio while visualization, Music Share or
  ListenTogether is actually listening; flat equalizer bands are skipped.
- Mobile car/Android Auto queue snapshots are debounced, built with an indexed
  library lookup, and only published to the media session while car mode is
  active.
- Mobile native mini-player updates, navigation colour animations, Android media
  notification rebuilds and interop request handling were moved off or throttled
  on the UI thread.
- Queue notifications are coalesced, library path lookups are cached, and local
  file picks are probed in the background and appended in one batch.
- Player session saves use compact JSON and split structure changes from
  throttled position saves; startup restore runs off the UI thread.
- Desktop and presentation gradient animations now use composited transforms
  instead of repainting `background-position`; AI/skeleton/shimmer animations
  avoid continuous backdrop/blur/shadow repaints; mobile player transitions no
  longer animate layout properties, and artwork palettes are cached.
- Hidden or disabled karaoke/visualization loops stop running, visualization
  reuses FFT buffers, and the advanced-audio maintenance timer only runs while a
  sleep timer or pending analysis is active.
- Product version bumped to **7.3.2**; Android version code updated to **70302**.

### Fixed

- Fixed UI freezes and stutter when starting, seeking, switching or stopping
  playback, especially with large queues and real FFmpeg/OpenAL or MediaCodec
  decoders.
- Fixed Android playback CPU/GC churn from per-buffer decoder allocations and
  render-thread resampling.
- Fixed mobile jank caused by rebuilding the car queue on every queue change and
  by repeated main-thread tick/notification work.
- Fixed desktop/mobile ghost animation loops that kept running while panels were
  hidden or playback was idle.
- Fixed redundant full-queue serialization and local-file probe/update storms
  when adding multiple songs.

**Full comparison:** [v7.3.1...v7.3.2](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.3.1...v7.3.2)

## 7.3.1 - 2026-12-19

Patch release fixing Music Share playback pitch and speed on audio devices that
capture at 48 kHz or another non-44.1 kHz sample rate.

### Added

- Music Share playback now supports streams captured at arbitrary sample rates
  and channel counts, configuring the audio output for the received chunk
  format and reconfiguring automatically when that format changes.
- Added a regression test verifying that Music Share playback reconfigures its
  output to a received 48 kHz stereo chunk format.

### Changed

- Music Share now reads the engine's actual capture sample rate and channel
  count and sends 500 ms chunks in that format instead of assuming 44.1 kHz
  stereo.
- Music Share chunk accumulation is calculated in frames from the active
  capture format rather than from a fixed sample count.
- Product version bumped to **7.3.1**.

### Fixed

- Music Share no longer plays back too slowly or at a lower pitch when the
  sender captures at 48 kHz or another sample rate; shared audio now plays at
  the correct pitch and speed.

**Full comparison:** [v7.3.0...v7.3.1](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.3.0...v7.3.1)

## 7.3.0 - 2026-12-16

Feature update turning the song analysis modal into a complete debugging and
visualisation dashboard for the payload consumed by QLC++.

### Added

- Song analysis modal now has dedicated tabs for **Overview**, **Sections**,
  **Rhythm & Beats**, **Timeline**, **Quality** and **Raw JSON**, with a wider
  desktop dashboard layout and a touch-friendly mobile sheet.
- Overview shows all root rhythm metrics with meters (`energy`, `speed`,
  `noteRate`, `fastNoteRate`, `beatStrength`, `beatRegularity`,
  `hasConstantBeat`, `hasBeatAnalysis`) plus complete analysis metadata.
- Sections tab displays every `parts` field, `drops`, `risers` and
  `bpmSegments` in cards and full tables, with a local tempo graph.
- Rhythm & Beats tab plots every beat event (strength/confidence/isolation),
  filters regular versus isolated hits and lists all beat fields.
- Timeline tab plots audio levels and rhythm signals, including `peakDb`,
  `novelty`, `beatStrength`, `noteRate` and `fastNoteRate`, plus the complete
  timeline data table.
- Quality tab shows every quality report field and the decoder pipeline;
  Raw JSON tab shows the exact payload with copy-to-clipboard and top-level
  field chips.

### Changed

- `analyzeSong`, `getSongAnalysis` and `songAnalysisUpdate` now share one
  canonical analysis payload, so the debug view displays exactly the fields
  and values QLC++ receives (`loudnessLufs`, nested metrics, arrays and all).
- Product version bumped to **7.3.0**.

### Fixed

- Opening a cached analysis from the toolbar now shows loudness, peak and the
  full rhythm metrics consistently instead of relying on a differently shaped
  cached model response.
- Large analysis results (beat and timeline tables) are scrollable inside the
  modal without pushing the action buttons out of view.

**Full comparison:** [v7.2.1...v7.3.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.2.1...v7.3.0)

## 7.2.1 - 2026-12-16

Patch release improving drop/riser confidence handling and drop accuracy.

### Changed

- Drop detection is now confidence-aware and uses sustained linear-energy
  windows, 200 ms persistence blocks, last-second retention, absolute
  bass/sub and presence/high gains, recent-context novelty, song-relative
  loudness prominence and tempo confidence. Crashes, short transients and
  choruses that get quieter are rejected; moderate lifts before a much larger
  drop become build-up markers.
- Drop onsets are refined from a local energy-change contrast peak and snapped
  to the detected beat grid when tempo confidence is reliable.
- Riser detection now incorporates tempo confidence, return-to-normal quality
  and stronger evidence thresholds for low-confidence analyses.
- Analysis algorithm bumped to **3.3**; cached analyses from older algorithm
  versions are regenerated automatically.
- Product version bumped to **7.2.1**.

**Full comparison:** [v7.2.0...v7.2.1](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.2.0...v7.2.1)

## 7.2.0 - 2026-12-16

Feature update for more accurate beat synchronisation and live lighting integration.

### Added

- Rich rhythm analysis per section and per timeline frame: normalized energy,
  note/onset rate, fast-note rate, perceived speed, beat strength, beat
  regularity, stable-beat detection and isolated single-beat counts/events.
  Beatless passages keep their individual hits instead of forcing a beat grid.
- Riser detection: accelerating build-up passages that speed up to a fast
  transient peak and then return to the normal song tempo are reported as
  `risers` (`startSeconds`, `peakSeconds`, `endSeconds`, `startBpm`, `peakBpm`,
  `endBpm`, `confidence`).
- API responses now include the new `risers` list alongside `bpmSegments`.

### Changed

- Reworked tempo detection with fractional-period comb/phase scoring, low-band
  beat emphasis and accurate beat phase, fixing tracks that were previously
  detected at 3:2 / half-time aliases or had a drifting beat offset.
- Segmented BPM now uses the same fractional-tempo method over shorter local
  windows and reports reliable per-section tempos with confidence values.
- Analysis algorithm bumped to **3.2**; cached analyses from older algorithm
  versions are regenerated automatically.
- Product version bumped to **7.2.0**.

### Fixed

- YouTube-downloaded / sent-in songs no longer get stuck showing
  "Analyzing": relative download paths and absolute analysis paths are now
  matched consistently in the player UI and path resolver.

**Full comparison:** [v7.1.5...v7.2.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.1.5...v7.2.0)

## 7.1.5 - 2026-12-15

Feature update for richer audio analysis and external lighting integration.

### Added

- Song analysis now exposes additional `bpmSegments` data: timed local BPM
  windows with per-segment confidence, while the existing global `bpm`,
  `bpmConfidence` and `beatOffsetSeconds` fields stay unchanged.

### Changed

- Analysis algorithm bumped to **3.1**; cached analyses from older algorithm
  versions are treated as stale and regenerated automatically.
- Product version bumped to **7.1.5**.

### Fixed

- Android build metadata now uses version code 70105 so 7.1.5 packages upgrade
  over previous installs.

**Full comparison:** [v7.1.4...v7.1.5](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.1.4...v7.1.5)

## 7.1.4 - 2026-12-11

Patch release for ListenTogether relay connectivity and room-library artwork.

### Added

- The desktop host uploads cached artwork for the whole published room library,
  not just songs that are already queued, so browser listeners get thumbnails
  for every visible row.
- Desktop library search and the library view load up to 1000 songs from all
  member catalogs.

### Changed

- HTTPS deployments now carry host audio ingest over the same-origin WSS path
  `/api/listentogether/v1/ws` instead of requiring a publicly exposed port 5001.
- The host relay reconnects automatically after a dropped ingest socket.

### Fixed

- Browser listeners no longer sit on “Buffering…” because the host relay was
  targeting a blocked port.
- Missing artwork/avatar requests in the browser back off and retry instead of
  repeating on every lobby poll.
- Running a developer build no longer replaces the installed app's desktop
  launcher with a `bin/Debug` path that needs a different .NET runtime.

**Full comparison:** [v7.1.3...v7.1.4](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.1.3...v7.1.4)

## 7.1.3 - 2026-12-11

Patch release for the unified ListenTogether room queue and browser player.

### Added

- The browser listener now uses a desktop-player shell: library center, host
  queue sidebar, shared player bar, member list and artwork.
- Desktop library search and the library view merge every member's published
  library while a room is active; remote rows can be queued with the normal
  context actions.

### Changed

- The room queue is now the **host's MusicEngine queue**, published to the
  backend and shared by every client. The separate ListenTogether queue is gone.
- Browser and desktop queue rendering is keyed/reused so periodic lobby polling
  no longer rebuilds unchanged rows.
- HTTPS deployments now carry host audio ingest over the same-origin WSS path,
  so the relay no longer needs a publicly exposed port 5001.

### Fixed

- Browser library search, queueing, artwork and avatar loading.
- The host now uploads cached artwork for the whole published library, not just
  songs that happen to be queued, and the browser can load up to 1000 songs.
- Missing artwork/avatar fetches back off instead of retrying every poll.
- Now-playing metadata and progress are driven by the host relay/queue state.
- Desktop catalogs are published automatically when a room becomes active.
- Running a developer build no longer replaces the installed app's desktop
  launcher with a `bin/Debug` path that needs a different .NET runtime.

**Full comparison:** [v7.1.2...v7.1.3](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.1.2...v7.1.3)

## 7.1.2 - 2026-12-11

Patch release for desktop ListenTogether state recovery.

### Added

- No new feature surface; this is a reliability-only patch for the beta panel
  and machine registration.

### Changed

- Release metadata is now **7.1.2** (Android application version `70102`).

### Fixed

- **Desktop panel state**: transient registration/command errors no longer
  replace the enabled state and flip the panel back to “disabled”; the actual
  error is shown instead.
- **Stale machine tokens**: if the backend rejects a stored ListenTogether
  token, the desktop client clears it and registers the machine again instead of
  leaving the feature stuck.

**Full comparison:** [v7.1.1...v7.1.2](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.1.1...v7.1.2)

## 7.1.1 - 2026-12-11

Patch release for the ListenTogether beta rollout and Windows release packaging.

### Added

- No new user-facing feature surface; this patch focuses on making the existing
  beta toggle, browser page and release pipeline reliable across deployments.

### Fixed

- **ListenTogether web page**: the page now checks the live backend health
  endpoint before showing the disabled notice, so an admin toggle or stale
  server-rendered flag no longer leaves the listener page stuck.
- **Admin toggle authentication**: admin actions no longer send a broken
  `Bearer null` header when no local token exists, and failed toggles revert the
  switch with an error instead of appearing successful.
- **Desktop entry point**: the ListenTogether menu item stays discoverable while
  the local beta is off; opening it shows the explicit enable action instead of
  disappearing.
- **Windows release builds**: FFmpeg ZIPs are extracted with PowerShell
  `Expand-Archive`, fixing the missing `unzip` failure on Windows runners.

**Full comparison:** [v7.1.0...v7.1.1](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.1.0...v7.1.1)

## 7.1.0 - 2026-12-11

Beta release of **SongRequest ListenTogether**: shared listening lobbies with a
host-mixed synchronized stream, mixed queues from every member's library, and a
browser listener page. The feature stays **off by default** and is marked Beta in
Player Settings.

### Added

- **ListenTogether (Beta)** master switch in Player Settings, plus listener
  quality options (192/256/320/510 kbps; default **320 kbps**).
- Machine identity, friend codes, friend requests, blocking and presence, with
  avatars and machine names as the user identity.
- Lobby create/join/leave by code or friend invite, public/private visibility,
  member limits, roles, granular per-member permission overrides and kick.
- Shared queue built from member libraries, federated search with deduplication,
  versioned queue mutations and “Queued by X · from Y’s library” provenance.
- Host-mixed Ogg/Opus relay: the host keeps EQ, normalization, repeat, crossfade
  and visualizer behavior; desktop guests and the web client hear the same
  stream.
- Standalone `/listentogether` browser listener page with guest identity,
  responsive layout, signed stream tokens and permission-gated queue controls.
- Activity feed, presence pulse, reconnect handling, stale-member cleanup and
  host-leave lobby closure.
- Telemetry-free local diagnostics (`listenTogetherGetDiagnostics`).

### Security

- Machine tokens stored outside `config.json` with owner-only permissions on
  Unix; tokens are excluded from config serialization and UI payloads.
- Rate limits on join/register/search/queue/stream endpoints, strict CSP and
  security headers on the web client, size/magic-byte validation for artwork and
  source audio, bounded relay frames, signed short-lived stream/media tokens and
  server-side permission checks for every command.
- Existing Music Share code paths are unchanged.

### Fixed

- ListenTogether relay and queue edge cases: host-leave closes the lobby,
  stale members are pruned, permission overrides are re-checked server-side and
  reconnecting clients recover the latest snapshot.
- Artwork/source uploads reject mismatched magic bytes and oversized payloads
  before they reach the relay.

### Known limitations

- ListenTogether remains a beta: no account system, no host transfer (host
  leaving ends the lobby), and the in-process relay assumes one ingest worker.
- Browser Opus playback depends on browser codec support; use a current
  Chrome/Firefox/Edge build.
- Remote-source playback requires the source member to be online long enough to
  upload encoded audio ahead of playback.

**Full comparison:** [v7.0.1...v7.1.0](https://github.com/CodeRebelsAlliance/SongRequestDesktopV2Rewrite/compare/v7.0.1...v7.1.0)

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
