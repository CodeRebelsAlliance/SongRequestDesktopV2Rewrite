# MOSAIC in SongRequest

This document says how SongRequest fills the [MOSAIC protocol][spec] 1.0. It is the contract to implement from. General rules are not repeated here; the links lead to them.

| | |
| --- | --- |
| Status | **Nothing of MOSAIC is implemented in this repo yet.** Everything marked *new* must be built |
| Written against | SongRequest 7.3.2, commit `3f8816f` |
| `peer.app` / default port | `songrequest` / 9751 ([SPEC 2.2][s2.2]) |

Paths: `Core/` = `SongRequest.Core/`, `Desk/` = `SongRequestDesktopV2Rewrite/`, `Mob/` = `SongRequest.Mobile/`. A file name without a folder is in `Core/`.

## 1. Role and profiles

SongRequest is a music player with a queue, song requests, a soundboard and an announcement function that ducks the music. It knows the complete current song and the queue, so it is a source with a **long horizon**.

| Profile ([SPEC 16][s16]) | Filled by |
| --- | --- |
| Core, Host | New MOSAIC server on its own port. The app can also connect to other peers (phase 5) |
| Source | Endpoints `music`, `soundboard`, `announcement` |
| Audio sender | Endpoint `music`, from the existing audio tap. The other two get audio in phase 6 |
| Analysis provider | One analysis for the endpoint `music`, made from the existing offline analysis (`SongAnalysis`, algorithm 4.2) of the songs that follow each other |

`peer.purposes`: `player`, `soundboard`, `analyzer`, and `requests` when `Config.OperatingMode` is `SongRequests`.

**Unchanged:** the HTTP/WebSocket API (8730), MCP (8731), Music Share and ListenTogether. MOSAIC neither uses nor replaces their protocols.

| Platform | Phases 1–3 (session, controls, timeline, analysis) | Audio, `live`, connections to others, discovery, internet port |
| --- | --- | --- |
| Desktop | yes | phases 4–6 |
| Android | yes, same code in `Core/` | not before phase 6. `music` is described without `audio`, `live` and `codecs` until then |
| iOS | no: no audio backend is registered, `NullAudioOutput` never reads samples | no |

SongRequest has no microphone input. During an announcement it only ducks the music and plays a chime; the voice reaches the room another way, for example through AudioRouter. It has no video endpoint.

## 2. Integration

### 2.1 New classes (all in `Core/Integration/Mosaic/`)

| Class (*new*) | Task |
| --- | --- |
| `MosaicServer` | Singleton like `AppIntegrationServer.Instance`. Owns the listeners and connections, starts and stops with the settings |
| `MosaicHttpListener` | `TcpListener`, HTTP parser, `WebSocket.CreateFromStream`, polling sessions, scope and origin check |
| `MosaicConnection` | One peer: handshake, rights, subscriptions, send queue with priorities, clock. The same class for host and client side |
| `MosaicClock` | Microseconds from `Stopwatch.GetTimestamp()`. Every `t` comes from here, never from `DateTime` |
| `MosaicPlayRegistry` | Play ids, entry ids, `content` (5.1) |
| `MosaicTimelineBuilder` | Builds `plays`, `timeline`, `queue`, `nowPlaying` (5) |
| `MosaicAudioSender` | Resampling, planar packets, pacing (6) |
| `MosaicAnalysisConverter` | `SongAnalysis` of one song to a content document (7.1). Internal, not sent |
| `MosaicAnalysisBuilder` | Content documents and timeline to the analysis of the endpoint `music` (7.3) |
| `Mfp1Calculator` | Fingerprint (7.2) |
| `MosaicControls` | Control table (9) |

### 2.2 Existing files to change

| File | Change |
| --- | --- |
| `Desk/Program.cs:59`, `Mob/AppHost.cs:122` | Call `MosaicServer.Instance.Initialize(host, interop)` after `AppIntegrationServer.Instance.Initialize` |
| `Desk/Program.cs:78-92` | `MosaicServer.Instance.Shutdown()` first: send `bye` (`shutdown`), wait at most 500 ms. The process ends with `Environment.Exit(0)`, so nothing else would close the connections |
| `CapturingSampleProvider.cs:41` | Count the frames read and publish an anchor for every block (5.2), also when nobody listens to the samples |
| `Audio/IAudioOutput.cs` | New optional interface `IAudioOutputClock`, implemented by `OpenAlAudioOutput`, later `AndroidAudioOutput` (5.2) |
| `MusicEngine.cs` | `SetPlaying(bool)`, event `TransitionStarted`, event `OutputGainChanging`, property `CurrentPlaybackPath`, `LocalOutputFactor`, `GetQueueSnapshot()` |
| `SoundboardEngine.cs` | `Play(pageId,row,col)`, `Stop(...)`, `GetActivePlaybacks()` for all pages |
| `YoutubeFormInterop.InteractiveAudio.cs:27,122` | Internal access to the current `SoundboardEngine` and `AnnouncementEngine`. Ask every time: closing the soundboard window disposes the engine (`:43-52`) |
| `ConfigService.cs`, `Desk/newui/app.js`, `Desk/newui/mobilemusic.js` | Settings (3) |
| `Audio/SongAnalyzer.cs`, `Audio/SongAnalysisModels.cs`, `Audio/SongAnalysisService.cs` | Section 7 and 11 |

`IntegrationHttpServer` is **not** reused. It ignores binary frames (`IntegrationHttpServer.cs:233`), sends `Access-Control-Allow-Origin: *` on every answer (`:307`), gives the request handler no remote address (`:656`), and sets `ReuseAddress` (`:81`). On Windows this option lets two programs listen on the same port without an error; MOSAIC needs `ExclusiveAddressUse` and a visible message ([SPEC 2.2][s2.2]). The parser code may be copied.

Commands of the app are called directly on the engines, not through `YoutubeFormInterop.ExecuteCommandAsync`: its error texts and its 5 minute timeout (`YoutubeFormInterop.cs:494`) do not fit [SPEC 7.1][s7.1]. Exceptions are named in section 9.

### 2.3 Threads

| Thread | Exists | Rule |
| --- | --- | --- |
| Audio feed (`openal-feed`; `SongRequest.AudioTrack` on Android) | yes | It calls the tap synchronously. The MOSAIC handler writes to a preallocated ring and returns. No lock that a network thread holds, no JSON, no logging, no waiting. Ring full: drop the oldest block and set the gap flag |
| Engine tick, 100 ms, runs from the start of playback until stop, also while paused (not in a session restored as paused) | yes | Not used for MOSAIC timing |
| `mosaic-model`, *new*, one | no | Wakes up every 100 ms and on engine events. Takes a snapshot of the engine, builds the model, compares it with the last one, publishes changes. All `revision` numbers come from here |
| `mosaic-audio`, *new*, one, only with open streams or `live` subscribers | no | Resampling, packets, features, pacing |
| Send and receive task per connection, *new* | no | Order of sending: `pong`, `ping`; answers; `plays`, `timeline`, `controls`; audio; the rest, large messages in fragments ([SPEC 2.5][s2.5]) |

JSON uses the existing Newtonsoft.Json. PBKDF2, HMAC, WebSocket and HTTP client come from .NET. New packages are only needed for DNS-SD (phase 5) and Opus (phase 6, for example `Concentus`, which is managed code and runs on Android). The `ffmpeg libopus` process of ListenTogether is not usable: it returns an Ogg stream without a relation to single packets.

## 3. Settings

New properties of `Config`. `ConfigService` stores them in `config.json`. Lists are replaced as a whole, because saving is triggered by `PropertyChanged` (`ConfigService.cs:718-735`).

| Key | Default | Meaning |
| --- | --- | --- |
| `MosaicEnabled` | `false` | Turns MOSAIC on |
| `MosaicPort` | `9751` | Port for `local` and `lan` |
| `MosaicAllowLan` | `false` | `false`: listen on `127.0.0.1` only |
| `MosaicInternetEnabled` | `false` | Opens the internet port ([SPEC 4.2][s4.2]). Desktop only |
| `MosaicInternetPort` | `9761` | For a reverse proxy or tunnel with TLS. SongRequest itself does not offer TLS |
| `MosaicPeerId` | new UUID | Created on first use, lower case |
| `MosaicPeerName` | computer name | Shown to other peers, not sent in `/info` for scope `internet` |
| `MosaicPasswordKey`, `MosaicPasswordSalt`, `MosaicPasswordIterations` | empty, empty, `200000` | The derived key ([SPEC 4.3][s4.3]), never the password. Empty key = no password |
| `MosaicRights` | table of [SPEC 4.5][s4.5] | Rights per scope |
| `MosaicPeerRules` | empty | Per `peer.id`: name, rights, fixed `quality` step, blocked |
| `MosaicInternetHidden` | `library`, analysis part `lyrics` | Endpoints, topics, controls and parts hidden from scope `internet` |
| `MosaicPrivateScopes` | `local` | Scopes that may see topics and plays marked as private |
| `MosaicAllowedOrigins` | empty | Web pages that may connect ([SPEC 4.4][s4.4]). A refused origin is offered here for confirmation |
| `MosaicPeers` | empty | Peers to connect to: address, name, enabled, password key with salt, endpoints to push (`music` to `mosaic_in`) |
| `MosaicAnnounce` | `true` | DNS-SD announcement, only effective with `MosaicAllowLan` |
| `MosaicRestoreLocalOutput` | `true` | Turn the own output on again after 2 s when the stream ends ([SPEC 8.5][s8.5]) |
| `MosaicLatencyOffsetMs` | `0` | Manual correction of the presentation time, -500..2000, for Bluetooth and similar outputs |
| `MosaicAllowDownloads` | `false` | `queue.add` may download songs from YouTube |

The settings page shows running state, errors (port in use), connected peers with scope and rights, and refused origins. It warns when the internet port is on without a password. The password itself is only entered, never shown.

These settings are read and written with two new commands, `mosaicGetSettings` and `mosaicSaveSettings`. They are answered only for the app's own windows and refused for calls from API and MCP (ids that start with `srapi-`, `YoutubeFormInterop.cs:484`). Otherwise an open API port could change the rights of MOSAIC. `GetFullConfig` (`YoutubeFormInterop.Settings.cs:17`) is not extended.

## 4. Describe

### 4.1 Endpoints

| `id` | `role` | `offers` | Remarks |
| --- | --- | --- | --- |
| `music` | `music` | `audio` (phase 4), `timeline`, `analysis` (phase 3), `live` (phase 4) | Always 2 channels: every source is mixed down to stereo (`MusicEngine.cs:627-643`), so surround is not available. `sampleRate` is always `48000` here, because the sender converts (6) |
| `soundboard` | `soundboard` | `timeline` | Each clip has its own output device (`SoundboardEngine.cs:317`), there is no common signal to tap. No `analysis`: nothing is known about clips except their length |
| `announcement` | `voice` | `timeline` | Contains only the chime. Missing if `EnableAnnouncements` is `false` |

`audible` is `true` for all three. For `music` it is `false` while the own output is switched off. The endpoints do not depend on the playback state. Audio received by Music Share or ListenTogether has its own output and is not offered.

### 4.2 Topics

| Topic | Access | Phase | Remarks |
| --- | --- | --- | --- |
| `nowPlaying` | get, subscribe, basic | 1 | Endpoint `music` |
| `controls` | get, subscribe, basic | 1 | Section 9 |
| `plays`, `timeline`, `queue` | get, subscribe | 2 | Section 5, 8 |
| `soundboard` | get, subscribe | 2 | |
| `x-songrequest.announcement` | get, subscribe | 2 | State of the announcement. There is no standard topic for it |
| `songRequests` | get, subscribe, **private** | 2 | Contains messages of guests |
| `library`, `artwork` | get | 2 | |
| `analysis` | get, subscribe | 3 | Only endpoint `music`. Section 7 |
| `live` | subscribe | 4 | |
| `quality` | subscribe, basic | 4 | |

`routing`, `lighting`, `room`, `roomLight` and `ambilight` are not offered.

### 4.3 Example

Complete message for a connection of scope `local`, phase 4, desktop. `requests.accepting` and the request topics are present because a companion server is configured. `transport.volume` is present because normalisation is off.

```json
{
  "type": "describe",
  "revision": 3,
  "endpoints": [
    { "id": "music", "name": "Music", "media": "audio", "direction": "out", "role": "music", "layout": "2.0.0", "channels": [{ "index": 0, "position": "FL" }, { "index": 1, "position": "FR" }], "sampleRate": 48000, "codecs": ["pcm_f32le", "pcm_s16le"], "audible": true, "offers": ["audio", "timeline", "live"] },
    { "id": "soundboard", "name": "Soundboard", "media": "audio", "direction": "out", "role": "soundboard", "layout": "2.0.0", "channels": [{ "index": 0, "position": "FL" }, { "index": 1, "position": "FR" }], "audible": true, "offers": ["timeline"] },
    { "id": "announcement", "name": "Announcement", "media": "audio", "direction": "out", "role": "voice", "layout": "2.0.0", "channels": [{ "index": 0, "position": "FL" }, { "index": 1, "position": "FR" }], "audible": true, "offers": ["timeline"] }
  ],
  "topics": [
    { "name": "nowPlaying", "access": ["get", "subscribe"], "basic": true },
    { "name": "controls", "access": ["get", "subscribe"], "basic": true },
    { "name": "quality", "access": ["subscribe"], "basic": true },
    { "name": "plays", "access": ["get", "subscribe"] },
    { "name": "timeline", "access": ["get", "subscribe"], "params": { "type": "object", "required": ["endpoint"], "properties": { "endpoint": { "type": "string", "enum": ["music", "soundboard", "announcement"] } } } },
    { "name": "live", "access": ["subscribe"], "params": { "type": "object", "required": ["endpoint"], "properties": { "endpoint": { "type": "string", "enum": ["music"] } } } },
    { "name": "analysis", "access": ["get", "subscribe"], "params": { "type": "object", "required": ["endpoint"], "properties": { "endpoint": { "type": "string", "enum": ["music"] }, "parts": { "type": "array", "items": { "type": "string", "enum": ["grid", "sections", "events", "energy", "onsets"] } }, "fromSec": { "type": "number", "maximum": 0 }, "toSec": { "type": "number", "minimum": 0 } } } },
    { "name": "queue", "access": ["get", "subscribe"] },
    { "name": "soundboard", "access": ["get", "subscribe"] },
    { "name": "songRequests", "access": ["get", "subscribe"], "private": true },
    { "name": "library", "access": ["get"], "params": { "type": "object", "properties": { "query": { "type": "string" }, "offset": { "type": "integer", "minimum": 0 }, "limit": { "type": "integer", "minimum": 1, "maximum": 200 } } } },
    { "name": "artwork", "access": ["get"], "params": { "type": "object", "properties": { "play": { "type": "string" }, "content": { "type": "object" }, "maxSize": { "type": "integer" } } } },
    { "name": "x-songrequest.announcement", "access": ["get", "subscribe"] }
  ],
  "controls": [
    { "name": "transport.playing", "kind": "value", "value": { "type": "boolean" }, "right": "control" },
    { "name": "transport.positionSec", "kind": "value", "value": { "type": "number", "minimum": 0 }, "unit": "sec", "right": "control" },
    { "name": "transport.volume", "kind": "value", "value": { "type": "number", "minimum": 0, "maximum": 1 }, "unit": "gain", "right": "control" },
    { "name": "transport.repeat", "kind": "value", "value": { "type": "string", "enum": ["off", "one"] }, "right": "control" },
    { "name": "transport.next", "kind": "action", "right": "control" },
    { "name": "transport.previous", "kind": "action", "right": "control" },
    { "name": "transport.stop", "kind": "action", "right": "control" },
    { "name": "queue.add", "kind": "action", "params": { "type": "object", "required": ["content", "at"], "properties": { "content": { "type": "object" }, "at": { "type": "string", "enum": ["next", "end"] } } }, "right": "control" },
    { "name": "queue.remove", "kind": "action", "params": { "type": "object", "required": ["entry"], "properties": { "entry": { "type": "string" }, "ifRevision": { "type": "integer" } } }, "right": "control" },
    { "name": "queue.move", "kind": "action", "params": { "type": "object", "required": ["entry", "before"], "properties": { "entry": { "type": "string" }, "before": { "type": ["string", "null"] }, "ifRevision": { "type": "integer" } } }, "right": "control" },
    { "name": "requests.setState", "kind": "action", "params": { "type": "object", "required": ["request", "state"], "properties": { "request": { "type": "string" }, "state": { "type": "string", "enum": ["pending", "approved"] } } }, "right": "control", "private": true },
    { "name": "requests.accepting", "kind": "value", "value": { "type": "boolean" }, "right": "control" },
    { "name": "soundboard.play", "kind": "action", "params": { "type": "object", "required": ["sound"], "properties": { "sound": { "type": "string" } } }, "right": "control" },
    { "name": "soundboard.stop", "kind": "action", "params": { "type": "object", "properties": { "sound": { "type": "string" } } }, "right": "control" },
    { "name": "announcement.active", "kind": "momentary", "value": { "type": "boolean" }, "right": "control" },
    { "name": "endpoint.gain", "kind": "value", "value": { "type": "number", "minimum": 0, "maximum": 3 }, "unit": "gain", "targets": [ { "id": "soundboard", "name": "Soundboard" } ], "right": "control" },
    { "name": "endpoint.localOutput", "kind": "value", "value": { "type": "boolean" }, "targets": [ { "id": "music", "name": "Music" } ], "right": "control" },
    { "name": "x-songrequest.crossfadeSec", "kind": "value", "value": { "type": "number", "minimum": 0, "maximum": 10 }, "unit": "sec", "right": "control" },
    { "name": "x-songrequest.announcementDim", "kind": "value", "value": { "type": "number", "minimum": 0, "maximum": 50 }, "unit": "dB", "right": "control" },
    { "name": "x-songrequest.autoplay", "kind": "value", "value": { "type": "boolean" }, "right": "control" }
  ]
}
```

`queue.clear` needs `critical`, which this connection does not have, so it is not described.

## 5. Plays and timeline

### 5.1 Play ids and content

The app has no id for a playback: a `Song` has only title, artist, duration and `songPath` (`Song.cs:11-55`). `MosaicPlayRegistry` gives each `Song` **object** a play id when it first sees it in a queue (`ConditionalWeakTable`). The engine passes the same object from the queue to the playback, so the id announced in `queue` is the id that is played.

| Situation | Play id |
| --- | --- |
| Same file queued twice | Two objects, two ids |
| Pause, resume, seek, change of the output device, recovery of a stalled decoder (`MusicEngine.cs:2045`) | Unchanged |
| An object that was already played starts again: repeat (`:1856`), Previous near the start (`:1670`) | New id |
| Session restored at app start (paused) | New id |
| Soundboard clip, chime | New id for every start |

| `content` field | Source |
| --- | --- |
| `kind` | `song` for `music`, `sound` for clips and chime |
| `ids`, in this order | `mfp1` (from the analysis, 7.2); `isrc` from `LibrarySong.Isrc`, without hyphens, upper case; `youtube` from `LibrarySong.YouTubeId`, or the file name if the file is in `AppPaths.DownloadPath`; `sha256` from `LibrarySong.FileHash` in lower case (stored in upper case, `LibraryService.cs:913`); `x-songrequest:<LibrarySong.Id>` |
| `title`, `artists` | `Song.Title`; `Song.Artist` as **one** entry, left out if it is empty or `Unknown`. The text is not split at commas |
| `album`, `year`, `genres` | `LibrarySong.Album`, `Year` (left out if 0), `Genre` |
| `durationSec` | `IAudioSource.TotalTime` while playing, before that `Song.Duration`; left out if 0 |

The library entry is found by path (`AppPaths.ResolvePortablePath`, ignoring case). The registry keeps an index and rebuilds it on library changes. ListenTogether songs have an `http(s)` address as `songPath`: `ids` is empty, `durationSec` is left out and the address is never sent. SongRequest marks no play as `private`.

When the analysis of a song finishes, `ids` gets the `mfp1`; the play id stays. The analysis itself is not part of `plays`, it belongs to the endpoint (7).

### 5.2 Presentation time

`IAudioSource.CurrentTime` counts what the output has **read**, not what is heard (`Audio/FFmpegAudioSource.cs:127-137`). The desktop output has 4 buffers of 4096 frames (`Desk/Audio/OpenAlAudioOutput.cs:21-22`), about 341 ms at 48 kHz. In normal operation the read position is 256–341 ms ahead of the ear, and it moves in steps of 85 ms. MOSAIC corrects this:

1. `CapturingSampleProvider` counts frames since the start of the pipeline. After each `Read` it publishes an anchor (lock-free, latest wins): `epoch`, `firstFrame`, `frames`, `positionSec` of `CurrentReader` and `NextReader` at the end of the block, and the two track gains. It is the same thread that moves the readers, so the values match. `epoch` grows with every `StartPlayback`, because the pipeline is then rebuilt, and with every change of the output device during playback (`SetOutputDevice`, `MusicEngine.cs:655-693`): there the pipeline stays, but the new output counts its played frames from 0 and the audio queued in the old one is lost. With a new `epoch` both counts start at the first frame that the new output reads.
2. `IAudioOutputClock.TryGetPlayedFrame(out long frame, out long t, out int deviceLatencyUs)` returns the frame that is leaving the output now. **Desktop:** frames in unqueued buffers + `AL_SAMPLE_OFFSET`. Offset and device latency come together from `AL_SAMPLE_OFFSET_LATENCY_SOFT` if the extension `AL_SOFT_source_latency` exists; otherwise the latency is assumed as 25 ms. It is read in `RefillOnce`, which already holds the gate (`:287-298`), at most every 10 ms. **Android:** `AudioTrack.GetTimestamp`; if it fails, `PlaybackHeadPosition` and a latency of 50 ms.
3. Frame `n` is heard at `T(n) = t + (n - frame) * 1000000 / rate + deviceLatencyUs + MosaicLatencyOffsetMs * 1000`. The app smooths the relation between `n` and `T`: deviations up to 20 ms are corrected with 1 ms per second, larger ones at once.
4. While the first buffers are filled the output does not run yet. Blocks are held until the first `TryGetPlayedFrame` succeeds.

`positionSec` at a moment `x` is the anchor position minus `(T(end of block) - x)` at rate 1. All values below use this audible position. With the own output switched off, all times of `music` are 200 ms earlier (6.3).

What happens **in the mixer** (track gains, crossfade, seek, a new song without a pipeline restart) is heard at `T(next frame to be read)`. What happens **at the output** (`IAudioOutput.Volume`, pause, stop) is heard at `now + deviceLatency`.

### 5.3 Current song and queue

Playing order: `CurrentSong`, `Queue[1..]`, `PlaylistQueue`, then `AutoplayQueue` if both are used up. Shuffle is applied once when loading (`MusicEngine.cs:2943`), so the order is final. The timeline contains at most 8 plays, the topic `queue` 200 entries. `Song.EstimatedStart` is not used: it ignores the crossfade (`:2807-2834`).

With `C = min(CrossfadeSeconds, duration)` and `D` = duration of a song:

| Transition | Code | Start of the next play | `end` of the old one |
| --- | --- | --- | --- |
| Crossfade (`C` > 0.02) | tick starts it at `remaining <= C + 0.10` (`:1995`, `:2009`) | position `D - C - 0.05` | start + `C` |
| Hard change | `remaining <= 0.15` (`:2000`) | position `D - 0.10` | the same moment; `accuracyMs` 100 for the next play |
| Pipeline restart (repeat; autoplay without crossfade) | `remaining <= 0.15` (`:2014` for autoplay; `:2002`, `:2016`, `:2022` for repeat); `StopPlayback` throws away the queued audio (`:1743`) | about 0.4 s after the cut, `accuracyMs` 400 | position `D - 0.4`; for repeat with a crossfade and another song waiting `D - C - 0.4` (11.2, no. 4) |
| Nothing follows | `:2020-2031` | – | position `D - 0.4`, `accuracyMs` 100 |

The tick runs every 100 ms. Therefore a planned transition has `accuracyMs` 100 until it starts. When it starts, `TransitionStarted` gives the exact values and the timeline is sent again. If `D` is unknown, `end` is `null` and nothing after it is listed.

| Play | `certainty` |
| --- | --- |
| Current song | `planned` |
| The next song, if it comes from `Queue` or `PlaylistQueue` | `planned` (its decoder is opened in advance, `:1084`) |
| Further songs of `Queue` and `PlaylistQueue` | `likely` |
| Songs of `AutoplayQueue` | `suggested` |
| `RepeatEnabled`: the same content once more, new play id | `planned`. The queue does not appear in the timeline, because the next song does not come |

**Topic `queue` and `timeline` use the same `certainty`.** With repeat on, all `queue` entries are `likely`.

### 5.4 Horizon

| Situation | `state` | `horizonMs` | `plays` |
| --- | --- | --- | --- |
| Song and next song known | `playing` | Until the end of the last `planned` play | All as in 5.3 |
| Next song only `suggested` | `playing` | Until its start | It follows as `suggested` |
| Repeat | `playing` | Until the cut | Current play, then the repetition |
| Last song, autoplay off | `playing` | Its `end` + 1000 ms | Only this one |
| Last song, autoplay on, but no suggestion is there yet | `playing` | Exactly until its `end`, because it is unknown what follows | Only this one |
| Unknown duration (stream address) | `playing` | 0 | One open segment, `end: null` |
| Crossfade running | `playing` | As above, for the incoming song | Both, 5.5 |
| Paused (also: restored session, seek while paused) | `paused` | 0 | One segment with `rate` 0. During a crossfade both plays |
| Start is prepared (`IsPreparingPlayback`, for example a karaoke version is being generated) and nothing is heard | `buffering` | 0 | The new play, `rate` 0, position 0. If the old song is still heard, it is `playing` as before |
| Seek | `playing` | As before | Two segments: old position until `T(next frame)`, then the new one. Sent when the first block after the seek was read. If this takes longer than 300 ms: `buffering` |
| Stopped | `stopped` | 0 | Empty |

**Sleep timer** (`Audio/SleepTimerService.cs`). Its end `E` is a wall-clock time; it is converted once per message.

| Option | Timeline |
| --- | --- |
| Stop at `E` | `outputGain` goes linearly from 1 to 0 between `E` and `E + F`, with `F = min(FadeOutSeconds, max(0.5, remaining seconds of the song heard at E))` (`Audio/SleepTimerService.cs:236-240`). Then the last segment ends. Songs that start later are left out. Horizon: end + 1000 ms |
| Play last song to the end | The song heard at `E` is the last one. Fade in its last `FadeOutSeconds`, later songs are left out, horizon as above |

Both have `accuracyMs` 1000, because the timer checks every 500 ms and the engine accepts changes by the user until then.

**When to send:** [SPEC 9.2][s9.2]. `mosaic-model` recognises changes by comparing its model every 100 ms and is woken by `QueueChanged`, `PlaylistQueueChanged`, `QueuesChanged`, `AutoplayQueueChanged`, `PlayStateChanged`, `TransitionStarted` and `OutputGainChanging`. There are no events for seek, repeat, volume and the length of the crossfade; the comparison finds them (a seek as an anchor that does not continue the last one).

### 5.5 Mix, crossfade and `outputGain`

The track volume `VolumeSampleProvider.Volume` is one number. It is split like this:

| Code | MOSAIC |
| --- | --- |
| Normalisation off: `Volume` (0..1) | `mix.gain` = `Volume`, no `levelGain` |
| Normalisation effective, that is `NormalizeVolume` and `NormalizationActive` are `true`, `DefaultVolume` >= 0 and the loudness of the song is known: `DefaultVolume * 10^((-14 - loudness) / 20)`, limited to 1 (`MusicEngine.cs:747-764`) | `mix.gain` = `DefaultVolume`, `mix.levelGain` = track volume / `DefaultVolume` (`DefaultVolume` 0: `gain` 0, no `levelGain`) |
| Otherwise `Volume` is used, also when only the switch `NormalizeVolume` is on (`:754-757`). Today no code sets `NormalizationActive` to `true`, and `DefaultVolume` is -1 = not set (`ConfigService.cs:22-23`) | `mix.gain` = `Volume`, no `levelGain` |
| Equaliser on (`Audio/Equalizer.cs`): preamp and 10 peak filters at 31 Hz to 16 kHz | `mix.bands` of every play: 10 ranges with the limits 44, 88, 177, 354, 707, 1414, 2828, 5657, 11314 Hz, gain = `10^((PreampDb + GainDb) / 20)`. An approximation of the real curves |
| Equaliser off or completely flat | No `bands` |
| Karaoke version is playing (`CurrentPlaybackPath` is a `KaraokeVersion`) | Separator `ai`: `mix.stems` = `{ "vocals": 0.0 }`. Separator `spectral`: only reduced by an unknown amount, `mix.unknown` = `["stems"]` |
| Speed, key, effects | Do not exist, so they are left out = unchanged |

**Crossfade.** The code changes the two volumes in `clamp(C / 20 ms, 2, 100)` steps with `cos` and `sin`, waiting with `Task.Delay` (`MusicEngine.cs:2222-2252`). They become audible with the next block of 85 ms. MOSAIC describes this staircase as **two plays with one `equal_power` curve each**. The steps are not sent.

- Planned: both curves from the planned start `t0` to `t0 + C`, from the current gain to 0 and from 0 to the target gain.
- At `TransitionStarted`: `t0 = T(next frame to be read)`.
- While it runs: `Task.Delay` is late, on Windows often by up to 15 ms per step, so the real fade is longer. For progress `p` (steps done / all steps) at audible time `x`, the new end is `t0 + (x - t0) / p`. `t0` stays, only the second point moves. The timeline is sent again if the end moves by more than 20 ms. Phase 5 replaces the steps with an exact ramp; then this correction ends.
- Next pressed: the same, but at once, with `C = min(CrossfadeSeconds, remaining)` (`:1651`).

**`outputGain`** = `AnnouncementOutputFactor * SleepFadeFactor` (`:494-499`). Both act after the tap, so they are missing in the stream and must be announced ([SPEC 9.2][s9.2]). `AnnouncementOutputFactor` jumps to the target when a fade starts (`:564`), so the fade itself comes from the new event `OutputGainChanging(start, target, durationMs)`:

| Fade | Automation |
| --- | --- |
| Ducking, 500 ms, down to `max(0.01, 10^(-AnnouncementDimDb / 20))` (`MusicEngine.cs:549`, so at most 40 dB); back, 1000 ms (`AnnouncementEngine.cs`) | The code uses `1 - (1 - x)²`. Sent as 9 points, `linear`, from the start of the fade |
| Sleep timer | 2 points, `linear` |

The value applies to all audio in the room, not to `mix`. Switching off the own output is not part of it.

### 5.6 `soundboard` and `announcement`

| | `soundboard` | `announcement` |
| --- | --- | --- |
| Plays | One per running clip, all pages | The chime while it plays |
| Segment | Start of the output + 25 ms. `end` = start + length. Repeat mode `loop`: `loopSec` = `[0, length]`, `end` `null` | `end` = start + length |
| `mix.gain` | Button volume × master volume (0..3). Fade in and out: 300 ms, `linear` | 1.0 |
| `certainty`, `accuracyMs` | `likely`, 50 | `planned`, 50 |
| `horizonMs` | 0: a button can be pressed at any time | 0 |
| `state` without a clip | `stopped`, empty list | `stopped`, empty list |

`SoundboardEngine.PlaybackUpdated` cannot be used: it reports only the page that is shown (`SoundboardEngine.cs:586`).

### 5.7 Example

Song A is playing. A crossfade of 4 s to song B is planned, and song C follows. Normalisation is on (`DefaultVolume` 0.9), no ducking. C is the last song, so its end is 0.4 s before the end of the file.

```json
{
  "type": "data",
  "topic": "timeline",
  "params": { "endpoint": "music" },
  "revision": 128,
  "data": {
    "t": 912450000000,
    "state": "playing",
    "horizonMs": 188900,
    "plays": [
      {
        "play": "c6b0a7de-2f0e-4a53-9a37-5f1f0a1c7e21",
        "segments": [ { "t": 912450000000, "end": 912461950000, "positionSec": 201.09, "rate": 1.0, "certainty": "planned" } ],
        "mix": { "gain": { "points": [[912457950000, 0.9], [912461950000, 0.0]], "curve": "equal_power" }, "levelGain": 0.71 }
      },
      {
        "play": "3d1c9f52-8c4b-4d0e-8f6a-1b7e6c2d9a44",
        "segments": [ { "t": 912457950000, "end": 912638900000, "positionSec": 0.0, "rate": 1.0, "certainty": "planned", "accuracyMs": 100 } ],
        "mix": { "gain": { "points": [[912457950000, 0.0], [912461950000, 0.9], [912634900000, 0.9], [912638900000, 0.0]], "curve": "equal_power" }, "levelGain": 0.84 }
      },
      {
        "play": "f27e4b18-60d5-4c9b-b1f3-92d0c8a75e63",
        "segments": [ { "t": 912634900000, "end": 912875000000, "positionSec": 0.0, "rate": 1.0, "certainty": "likely", "accuracyMs": 200 } ],
        "mix": { "gain": { "points": [[912634900000, 0.0], [912638900000, 0.9]], "curve": "equal_power" } }
      }
    ],
    "outputGain": 1.0
  }
}
```

`beatClock` is not sent: the beat is in the analysis of the endpoint, and the position in the bar is unknown.

## 6. Audio

Phase 4, desktop, endpoint `music`. Rules: [SPEC 8][s8].

### 6.1 Tap and conversion

- **Tap point:** the existing `MusicEngine.AudioSamplesCaptured` (`MusicEngine.cs:844`), extended by the anchor of 5.2. Interleaved float, stereo, normally 4096 frames per block. It is after track volume, crossfade and equaliser. It does not contain ducking, sleep fade, soundboard, chime and received Music Share audio. The comment at `:1316` ("exactly what leaves the speakers") is wrong in this point.
- **Sample rate:** the engine rate is 48000 by default and can be 8000–192000 (`:120-129`). If it is not 48000, a `WdlResamplingSampleProvider` (NAudio, already used) converts to 48000. Its delay is subtracted from `t`. Only 48000 Hz is offered.
- **Packets:** planar, `packetFrames` 480 by default. The remainder of a block is kept for the next packet.
- **Codecs:** `pcm_f32le`, `pcm_s16le` with dither. `opus` in phase 6.
- `CaptureSampleRate` must not be used while stopped; it then returns 44100 (`:770`).

### 6.2 Packets

| Field | Value |
| --- | --- |
| `t` | `T(n)` of the first frame (5.2), or the time of sending (6.3) |
| `Position` | Continues over songs and pipeline restarts. Only idle time is not counted |
| `Gap` | After a full ring, a dropped packet, or idle |
| `Silence` | All samples of the packet are exactly 0 |
| `Idle` | Pause, stop, `buffering` |

**Pacing.** The engine reads 256–341 ms ahead, at the start four blocks at once. A packet is released 200 ms before its `T(n)`. So the stream flows evenly, the limit of [SPEC 8.4][s8.4] is kept, and a hard stop can still discard the rest. At a pause up to 200 ms are already sent. They belong to the time after the resume; the receiver plays them early, and the stream starts again 200 ms after the resume with the gap flag.

### 6.3 Own output

`endpoint.localOutput@music` = `false` sets the new `LocalOutputFactor` to 0. It is multiplied into every assignment of `IAudioOutput.Volume`. There are five: `MusicEngine.cs:498, 576, 580, 669, 1338`. The output keeps running silently, because it is the clock of the engine. From then on `t` is the moment of release, that is `T(n) - 200 ms` ([SPEC 5.2][s5.2]). `timeline`, `outputGain` and `nowPlaying` use the same shift, `describe` gets `audible: false`, and the timeline is sent again at once. Switching back works the same way. The own output returns 2 s after the end of the stream ([SPEC 8.5][s8.5]), and always when MOSAIC is turned off or the app starts. The state is not saved.

### 6.4 Live features

Topic `live`: 30 messages per second. RMS and peak over 1600 frames, bands from an FFT of 2048, `channels` with RMS. `t` is `T(n)` of the middle, so it is about 200 ms in the future. The values are **multiplied with `outputGain`**, so they show what is heard. `onsets` and `bpm` are not sent, because the app has no real-time detection.

### 6.5 Reductions

[SPEC 13][s13]. Step 4 changes nothing, because there are only two channels. Step 5 sends `Idle` packets and keeps the timeline. Polling starts with `pcm_s16le` and `live` at 15 per second.

## 7. Analysis

Source: `SongAnalysisService.GetFresh` (`Audio/SongAnalysisService.cs:62`). Format: [ANALYSIS.md][ana].

The app analyses **songs**, MOSAIC sends **one analysis for the endpoint `music`** ([SPEC 9.7][s9.7]). So there are two steps: each song becomes a content document (7.1, 7.2), and the documents of the current and the next songs become one moving window (7.3).

### 7.1 From `SongAnalysis` to a content document

All times of `SongAnalysis` are seconds from the first decoded sample, as MOSAIC needs them.

| Code | Part and field | Conversion |
| --- | --- | --- |
| `AlgorithmVersion`, `AnalyzedUtc` | `producers[0]` | `id` `sr`, `app` `songrequest`, `model` `song-analyzer 4.2` |
| `Bpm` | `grid.bpm` | Unrounded value needed (11.2, no. 1). `Bpm <= 0`: no `grid` |
| `BeatOffsetSeconds` | `grid.firstBeatSec` | + 512 / `Quality.SampleRate` (11.2, no. 2) |
| `BpmConfidence` | `grid.confidence` | Unchanged |
| `BpmSegments[]` | `grid.coverage` | Only the ranges whose `Bpm` is within 2 % of the total and whose `Confidence` is at least 0.16. **Not** `tempoChanges`: the segments are single estimates without a phase, the error would add up |
| `Parts[]` | `sections.items` | `startSec`, `endSec`, `label`, `confidence`, `energy` (0..1) unchanged. `pre-chorus` → `pre_chorus`; `intro`, `verse`, `chorus`, `bridge`, `outro` keep their names. A single part of type `full` means "not recognised" (`Audio/SongAnalyzer.cs:2086`): no `sections` |
| `Drops[]` type `drop` | `events` `drop` | `Time` → `sec` |
| `Drops[]` type `build-up` | `sections` type `build` | From its `Time` to the next `drop` (at most 10 s, `:1549`). This range is cut out of the sections it overlaps; remainders below 0.5 s are removed |
| `Risers[]` | `events` `riser` | `StartSeconds` → `sec`, `PeakSeconds` → `endSec`. `EndSeconds` is when the rhythm is normal again and is not sent |
| `Timeline[].RmsDb` | `energy.level`, `measure` `rms` | `hopSec` = last `Time` / (number of points - 1) |
| `Timeline[].LowEnergy`, `MidEnergy`, `HighEnergy` | `energy.bands` `low`, `mid`, `high` | These are **shares** of the power that add up to 1. Level = `RmsDb + 10 * log10(share)`, at least -96. The limits 250 and 4000 Hz are the standard ones; there is no `sub` |
| `Beats[].Time` | `onsets.any` | Detected hits in steps of 10 ms, + 512 / sample rate. They are **not** a beat grid and never become `grid.beats` |
| `AverageRmsDb`, `PeakDb` | `loudness.integratedRmsDb`, `samplePeakDb` | Unchanged. Only in the content document, because `loudness` describes a whole song |

**Not used:** `IntegratedLoudnessLufs` and `LoudnessRangeLu` (no measurement according to BS.1770, `:2552-2559`), `Quality.TruePeakDb` (only the sample peak), `Speed`, `NoteRate`, `BeatStrength`, `Energy` of the song (no matching field), `SongPath`, `Fingerprint` (only file size and date).

**Not available:** first beat of the bar (`beatsPerBar`, `firstBeatInBar` and `inBar` are left out), key, stems, onsets per instrument, character, `patterns`, `spatial`, `themes`. **Phase 6:** `lyrics` from synchronised lyrics (`LyricsService`); word times are calculated, so `estimated: true`.

### 7.2 `mfp1`

Calculated in `SongAnalyzer.Analyze`, because the whole file is decoded there with its own sample rate. Two passes with the same `_open` function are needed: start and end of the audible range are only known at the end of the file.

1. During the existing decoding loop (`Audio/SongAnalyzer.cs:112-152`) also store the RMS of blocks of 10 ms → `start`, `end`.
2. Decode again, run the low-pass filter from the first sample, add up the power of the 129 windows of both signals.

This is exact, needs no memory for the samples and adds only decoding time. Double precision, `Math.Round` in its default mode, like the reference. The result is stored in a new field `SongAnalysis.Mfp1`; the field `startSec` of the content document is the start value in it. Content below 15 s gets none. For a karaoke version the fingerprint of the original is used: the times are the same.

### 7.3 The analysis of the endpoint `music`

`MosaicAnalysisBuilder` follows [ANALYSIS 1.3][a1.3] with the plays, segments and gains of the timeline (5.3 to 5.5). It runs in `mosaic-model`, always after a timeline was sent.

| Aspect | Rule |
| --- | --- |
| Songs in the window | The current song and all following ones that are `planned` or `likely` and already analysed, without a gap. `toSec` is the end of the last one of them. A `suggested` song is never included |
| Song without an analysis | The current one: `parts` stays empty for its time (`coverage`), the next song is included. A later one: the window ends before it |
| Crossfade | The two songs become one: the lead changes **in the middle**, at the same moment as `nowPlaying` (8). `grid`, `sections`, `drop`, `riser` change there. `energy` is the power sum with both `equal_power` curves, `onsets` contain both songs while their `gain` is at least 0.25 |
| `grid` at a change of the song | Entry in `tempoChanges` with `firstBeatSec` of the new song. No `firstBeatInBar`, because the bar is unknown |
| `energy` | Levels of 7.1 + 20 · log10(`gain` × `levelGain` × `outputGain`); with the equaliser on, its gain per band. During ducking at most 4 messages per second |
| Karaoke version | `energy` is that of the original with `estimated: true`. All other parts are unchanged |
| Soundboard, announcement | Not included, they are other endpoints |
| Past | The last 180 s that were really heard, also across song changes and seeks. Kept in memory and lost at a restart |
| Paused, `buffering`, `stopped` | `toSec` 0, only the past |
| Unknown duration, ListenTogether | No analysis of this song |
| Single channels | Not used: both channels carry the same songs |

- **Snapshots.** The converter runs on every event `Analyzed` and, for an analysis that is already stored (then there is no event, `Audio/SongAnalysisService.cs:168-172`), when the song is first needed, with the result of `GetFresh`. It keeps an unchangeable content document per song. It must not read the `SongAnalysis` later, because `RefineWithLyrics` changes this object without a lock (`Audio/SongAnalysisService.cs:228`).
- **Not analysed yet.** A subscription to `analysis` starts `AnalyzeAsync` for the current song. The answer comes at once with what is known, and a new message follows when the song is ready. Without the setting `AutoAnalyzeSongs` and without a subscription nothing is started.
- **In advance.** Today the songs of the queue are not analysed in advance: an analysis starts when a song begins (`YoutubeFormInterop.cs:328`), when a song is added to the library (`:257-265`), or in the background after a new algorithm version (`:285-290`); the two library passes wait while music is playing. With MOSAIC on, the next two songs of the queue are analysed in advance, one at a time. Without this the window would always end with the current song.
- **When to send:** [SPEC 9.7][s9.7]. Pause, seek, skip and a changed queue are sent at once.
- Content documents are not offered to other peers in version 1, neither by song nor as an export for databases.

Example: the moment of 5.7, for a receiver that wants at most 100 s of the future. Song A has 120 BPM, song B 127.964 BPM with its first beat at 0.1526 s. The lead changes at 9.95 s, in the middle of the crossfade. The chorus of B begins at 60.11 s of the file, so it is heard in 68.06 s.

```json
{
  "type": "data",
  "topic": "analysis",
  "params": { "endpoint": "music", "parts": ["grid", "sections", "events"], "fromSec": -60, "toSec": 100 },
  "revision": 31,
  "data": {
    "t": 912450000000,
    "fromSec": -60.0,
    "toSec": 100.0,
    "producers": [ { "id": "sr", "app": "songrequest", "version": "7.4.0", "model": "song-analyzer 4.3", "createdAt": "2026-12-22T18:40:12Z" } ],
    "parts": {
      "grid": {
        "by": "sr", "confidence": 0.81, "coverage": [[-60.0, -6.09], [22.95, 100.0]], "bpm": 120.0, "firstBeatSec": -59.84,
        "tempoChanges": [ { "sec": 9.95, "bpm": 127.964, "firstBeatSec": 9.9781 } ]
      },
      "sections": { "by": "sr", "items": [
        { "startSec": -67.3, "endSec": -29.69, "type": "verse", "label": "Verse 3", "confidence": 0.6, "energy": 0.62 },
        { "startSec": -29.69, "endSec": -8.09, "type": "chorus", "label": "Chorus 3", "confidence": 0.8, "energy": 0.9 },
        { "startSec": -8.09, "endSec": 9.95, "type": "outro", "label": "Outro", "confidence": 0.7, "energy": 0.4 },
        { "startSec": 9.95, "endSec": 23.05, "type": "intro", "label": "Intro", "confidence": 0.74, "energy": 0.41 },
        { "startSec": 23.05, "endSec": 60.56, "type": "verse", "label": "Verse 1", "confidence": 0.62, "energy": 0.63 },
        { "startSec": 60.56, "endSec": 68.06, "type": "build", "label": "Build-up", "confidence": 0.55 },
        { "startSec": 68.06, "endSec": 98.07, "type": "chorus", "label": "Chorus 1", "confidence": 0.83, "energy": 0.88 }
      ] },
      "events": { "by": "sr", "items": [
        { "type": "riser", "sec": 63.97, "endSec": 67.82, "confidence": 0.48 },
        { "type": "drop", "sec": 68.06, "confidence": 0.79 }
      ] }
    }
  }
}
```

## 8. Topics

| Topic | Mapping |
| --- | --- |
| `nowPlaying` | `endpoint` `music`. During a crossfade it changes to the new song in the middle, like the existing `NowPlayingChanged` (`MusicEngine.cs:2245`). `positionSec` and `durationSec` belong to the named song. In phase 1 without `positionSec`, because the correct position needs 5.2 |
| `queue` | `Queue[1..]`, `PlaylistQueue`, `AutoplayQueue` in this order. `entry` = `e` + first 12 hex digits of the play id. `origin`: `playlist`, `automatic`; in `Queue` it is `request` if the YouTube id is in the request list, otherwise left out. `repeat`: `one` or `off` |
| `songRequests` | List of the companion server, as in `FetchSendinListAsync` (`Integration/AppIntegrationServer.Api.cs:739`). `request` = `youtube:<id>`; `state` `approved` or `pending`; `message`; `sentAt`. The app knows no name of a sender. `accepting` comes from `getSendinStatus`. Requested every 30 s while somebody is subscribed, and after `RequestsUpdated`. Server not reachable: `not_available`, the last list stays |
| `soundboard` | All pages, only used buttons. `id` = `<page id>/<row>/<column>`. `color`, `durationSec` = `Length` (left out if 0), `playing`. No file names |
| `library` | `LibraryService.Data.Songs` with `FileStatus.Present`. `query` searches title, artist and album. `content` as in 5.1 |
| `artwork` | `ThumbnailStore` through `GetThumbnailDataUrl` (`YoutubeFormInterop.PresentationQueue.cs:582`): Normally JPEG, at most 320 px wide. Originals are passed through unchanged, so PNG and larger pictures are possible: embedded artwork up to 40 KiB, and on Android everything up to 384 KiB. `mime` is therefore taken from the data URL (the part between `data:` and `;base64,`), the part after `base64,` is `data`. The store returns `null` while it converts: try again for up to 3 s, then `not_available`. Only `variant` `cover` |
| `controls` | Current values of the value controls in section 9, except `transport.positionSec` |
| `x-songrequest.announcement` | `{ "state": "idle", "chime": true }`, `state` is `idle`, `preparing` or `live` (`AnnouncementEngine.cs`) |

A lighting app can use `x-songrequest.announcement` together with `outputGain` to react to speech.

## 9. Controls

"Exists" = the function is in the engine today. All calls are made outside the network task through `host.PostToUi`, as the UI does.

| Control | Range | Calls | Right | Remarks |
| --- | --- | --- | --- | --- |
| `transport.playing` | boolean | *new* `MusicEngine.SetPlaying` | control | Today there is only `TogglePlayPause` (`:1571`). The new method compares with `IsPlayingOrPreparing` first. Empty queue: `not_available` |
| `transport.positionSec` | 0..duration | `Seek(value / TotalTime)` (`:1037`) | control | `not_available` without a song, with an unknown duration, and **during a crossfade**, because `Seek` then moves the outgoing song |
| `transport.volume` | 0..1 | `SetVolume` (`:975`), then `RequestVolumeSliderUpdate` | control | Only offered if `CanControlVolume`. With normalisation on, the engine would overwrite the value with the next song |
| `transport.repeat` | `off`, `one` | `RepeatEnabled` | control | `all` does not exist |
| `transport.next`, `.previous`, `.stop` | – | `Next`, `Previous`, `Stop` | control | `previous` restarts the song if it is past 3 s. `stop` keeps the queue |
| `queue.add` | `content`, `at` | `AddSongExternal`, `AddNextSongExternal` | control | Resolves `x-songrequest`, `isrc`, `sha256`, `mfp1`, `youtube` in the library, then in the download folder. Otherwise `not_found`. With `MosaicAllowDownloads` a `youtube` id is downloaded, answer `"pending": true` |
| `queue.remove` | `entry` | `RemoveQueueItem`, `RemovePlaylistQueueItem`, `RemoveAutoplayItem` | control | The index is looked up from `entry` directly before the call. Unknown entry: `not_found` |
| `queue.move` | `entry`, `before` | `MoveQueueItem`, `MovePlaylistQueueItem`, `MoveAutoplayItem` | control | Only within the same of the three lists, otherwise `bad_request` |
| `queue.clear` | – | `ClearQueue()`, `ClearPlaylistQueue()` | **critical** | The current song continues |
| `requests.setState` | `pending`, `approved` | `approve`, `unapprove` through `ExecuteCommandAsync` | control, private | `rejected` is `out_of_range`: the server can only delete or block, which cannot be undone |
| `requests.accepting` | boolean | `getSendinStatus`, then `toggleSendin` only if different | control | The server only knows "toggle" (`YoutubeFormInterop.AuthTools.cs:24`). The status is read again afterwards |
| `soundboard.play` | `sound` | *new* `SoundboardEngine.Play(pageId,row,col)` | control | `PlayButton` works only on the current page and **stops** a running clip in the modes `none` and `loop` (`SoundboardEngine.cs:261-301`). The new method never stops: a running clip in these modes continues and the answer is `result` |
| `soundboard.stop` | `sound`? | *new* `Stop`, existing `StopAll` | control | With the fade-out of the button |
| `announcement.active` | momentary | `AnnouncementEngine.StartAsync`, `StopAsync` | control | Independent of the push-to-talk setting. Released by lease, `false` or end of the connection. Needs fix 6 in 11.2. Not offered if `EnableAnnouncements` is `false` |
| `endpoint.gain@soundboard` | 0..3 | `SetMasterVolume` | control | Fix 7 in 11.2 |
| `endpoint.localOutput@music` | boolean | *new*, 6.3 | control | Phase 4. Not offered for the other two endpoints as long as they offer no audio: nobody could play it instead |
| `x-songrequest.crossfadeSec` | 0..10 s | `SetCrossfade` (`:530`) | control | |
| `x-songrequest.announcementDim` | 0..50 dB | `Config.AnnouncementDimDb` | control | Applies from the next announcement |
| `x-songrequest.autoplay` | boolean | `setAutoplayEnabled` | control | |

`transport.rate` and `transport.muted` are not offered, the engine has neither. Two sources of ducking must not add up: if a router ducks the music itself, it does not use `announcement.active`.

If a value changes in the app itself, `controls` is sent as well (found by the comparison every 100 ms).

## 10. Privacy and safety

- **No proxy to the existing API.** `getSettings` and `GET /api/v1/settings` return the bearer token, the API and MCP tokens and the provider keys in clear text (`YoutubeFormInterop.Settings.cs:31,52,54,92,96`). MOSAIC has no generic "call command", only the controls of section 9.
- Never sent: `songPath`, `FilePath`, `ThumbnailPath`, `AnalysisPath`, sound file names, stream addresses of ListenTogether (they can contain a token), names of ListenTogether members and machines, playback history, play counts, comments and tags. Every outgoing object is built field by field, never by serialising an app object.
- `songRequests` contains free text by guests. It is private and never logged.
- Texts from outside (`peer.name`, titles in `queue.add`) are shown in web views. They are inserted as text, never as HTML.
- Not offered at any right: settings, cookies, sign-in, downloads of tools, updates, `quit`, deleting or blocking requests, deleting library files, bad-word list.
- `queue.add` with downloads makes this computer load content that another peer selects. Therefore it has its own setting. The rule that nothing is downloaded before the cookie decision (`HeadlessHost.cs:53`) also applies.
- Lyrics are sent only to `local` and `lan` ([ANALYSIS 4.9][a4.9]).
- Android: the server runs only as long as the system keeps the app alive (playback service). It listens on loopback, or in the LAN if the user allows it.

## 11. Work plan

### 11.1 Phases

Each phase can be released alone. Every phase adds unit tests in `tests/SongRequestDesktopV2Rewrite.UnitTests`; every message sent in a test is checked against [mosaic.schema.json][schema].

| Phase | Contents | Accepted when |
| --- | --- | --- |
| **1. Session** (desktop, Android) | Server, WebSocket and polling, `/info`, handshake, password, scopes `local` and `lan`, origins, rights, clock, settings page, `nowPlaying`, `controls`, transport and queue controls | The test vector of [SPEC 4.3][s4.3] gives both proofs. A page with a foreign origin gets 403 on all paths. A wrong password is blocked after 5 attempts in `lan`, not in `local`. Both transports pass the same test list. With port 9751 in use the settings show an error and port 8730 still works. `playing` = `true` sent twice does not pause |
| **2. Timeline** (desktop, Android) | 5.2 clock, `plays`, `timeline` of the three endpoints, `queue`, `soundboard`, `songRequests`, `library`, `artwork`, fixes 3 to 8 | A click track recorded with a microphone or loopback is heard within 20 ms of the predicted time on the desktop, 40 ms on Android, also after pause and seek. A seek appears in a timeline before it is heard. For a crossfade the play id of `queue`, of the plan and of the real playback is the same, and the predicted start is right within 150 ms. All rows of 5.4 are unit tests with a simulated output |
| **3. Analysis** (desktop, Android) | `mfp1`, fixes 1, 2 and 9, converter, builder for the endpoint `music`, topic `analysis`, analysis in advance | The test vector of [ANALYSIS 3][a3] matches exactly. The same song as MP3 and FLAC gives matching `mfp1`. For a 5 minute click track of 127.96 BPM every grid beat is within 10 ms. The analysis of the next song is there before the crossfade. All rows of 7.3 are unit tests: in a crossfade there is one analysis, the announced beats of both songs are within 10 ms of the heard ones, after a seek no message with the old future is sent, and while paused `toSec` is 0 |
| **4. Audio** (desktop) | Stream, pacing, `endpoint.localOutput`, `live`, `quality` | AudioRouter plays the music for one hour without a dropout and without a growing buffer. Own output off: no double sound, and it returns 2 s after the router was killed. A blocked receiver does not disturb the local playback |
| **5. Network** (desktop) | Connections to other peers, pushing `music` to `mosaic_in`, DNS-SD, internet port, exact crossfade ramp as a sample provider | SongRequest reconnects after a restart of AudioRouter without any action. Both connected to each other: one connection remains. The internet port refuses unencrypted public addresses and shows no private topic |
| **6. More audio** | Taps and mixers for `soundboard` and `announcement`, Opus, audio on Android, lyrics | Clips of several pages arrive in one stream with correct times. An Opus stream over a 1 Mbit/s connection runs 10 minutes without an underrun |

### 11.2 Existing defects that affect MOSAIC

| No. | Defect | Consequence | Correction |
| --- | --- | --- | --- |
| 1 | `Bpm` is rounded to 0.1 before it is stored (`Audio/SongAnalyzer.cs:180`), and the estimate itself is 0.02–0.07 BPM too low: the score contains the factor `period` (`:415`), while the coverage in 6 of 48 phase bins hardly changes for a small drift (`:405-414`) | Error up to 0.05 BPM by rounding, that is 0.2 beats (about 95 ms at 125 BPM) after 4 minutes, plus an error of the same size by the estimate (measured with a Python port of the analyser and click tracks, not with the C# code) | New field `BpmExact`: starting from the estimate, fit a straight line (beat number → time) through the detected onset peaks near the grid, first in the 60 s window, then over the whole song. Take `BpmExact` and the first beat from the same fit, unrounded. `Bpm` stays for the UI |
| 2 | Times of frames are the start of the FFT window, not its middle (`:603`, `:2537`) | Beats and hits are 10–13 ms early (calculated with a simulation of the onset formula) | Converter adds half a window, 512 samples |
| 3 | At the end of a song without crossfade the output is stopped at once (`MusicEngine.cs:2024`, `:1956`); queued audio is lost | The last 0.3–0.5 s are never heard | Let the output play its buffers before stopping. Then `D - 0.4` in 5.3 becomes `D` |
| 4 | Repeat with a crossfade above 0 and another song waiting restarts at `remaining <= C + 0.10` without fading (`:1997`, `:2011`) | The last seconds of the song are cut off in every repetition | Check `RepeatEnabled` before the crossfade and restart at 0.15 s. Until then the timeline announces the early cut |
| 5 | `Queue` and the other lists are normal `ObservableCollection`s that several threads change | Reading from `mosaic-model` can fail or give a mixed state | `GetQueueSnapshot()` with a lock that all changing methods also take |
| 6 | `AnnouncementEngine.StopAsync` waits for `_gate` before it cancels (`AnnouncementEngine.cs:116-119`), while `StartAsync` holds it during fade and chime | A released `announcement.active` takes effect only after the chime | Cancel first, then wait |
| 7 | `SetMasterVolume` saves the configuration on every call (`SoundboardEngine.cs:555`) | A moving fader writes the file 60 times per second | Save 1 s after the last change |
| 8 | A failed or late `Task.Delay` in the ducking loop (`MusicEngine.cs:569-578`) makes the fade longer than announced | `outputGain` does not match | Calculate the value from the elapsed time |
| 9 | The analysis store keeps 500 songs (`Audio/SongAnalysisService.cs:297`) and rewrites one file each time | Songs of a large library lose analysis and `mfp1` | Raise the limit to the size of the library or store one file per song |

Changing the analyser raises `CurrentAlgorithmVersion` to `4.3`. All songs are then analysed again in the background (`AutoAnalyzeLibraryOnAlgorithmUpdate`). Therefore fixes 1, 9 and `mfp1` belong into the same release.

## 12. Open decisions

The document already uses the recommended answer.

| Question | Recommended |
| --- | --- |
| `soundboard.play` for a clip that is already running (modes `none` and `loop`): continue, restart or stop as in the app? | Continue. "Play" must not stop anything |
| May a peer reject a request? The companion server only offers deleting and blocking | No, only `approved` and `pending`. A reversible "rejected" would first have to be added to the server |
| Does the soundboard stay usable by MOSAIC when its window is closed? Today closing disposes the engine and stops all clips | Closing still stops all clips. The next MOSAIC request creates the engine again, without a window |

[spec]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md
[s2.2]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#22-ports
[s2.5]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#25-large-messages
[s4.2]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#42-scopes
[s4.3]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#43-password
[s4.4]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#44-web-pages
[s4.5]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#45-rights
[s5.2]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#52-what-a-time-means
[s7.1]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#71-answers
[s8]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#8-audio-streams
[s8.4]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#84-buffering-and-drift
[s8.5]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#85-avoiding-double-sound
[s9.2]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#92-timeline
[s9.7]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#97-analysis
[s13]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#13-reducing-detail-on-slow-connections
[s16]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/SPEC.md#16-conformance
[ana]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/ANALYSIS.md
[a1.3]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/ANALYSIS.md#13-making-the-analysis-of-an-endpoint
[a3]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/ANALYSIS.md#3-simple-fingerprint-mfp1
[a4.9]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/ANALYSIS.md#49-lyrics
[schema]: https://github.com/CodeRebelsAlliance/mosaic_protocol/blob/main/schema/mosaic.schema.json
