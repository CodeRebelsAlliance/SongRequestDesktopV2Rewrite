using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace SongRequestDesktopV2Rewrite.Integration;

/// <summary>
/// Machine-readable OpenAPI 3.0 description of the local HTTP API. Served at
/// <c>/openapi.json</c> and mirrored in <c>docs/openapi.json</c>. Keep this file
/// in sync with the route table in <see cref="AppIntegrationServer"/> and with
/// the response objects produced by <see cref="YoutubeFormInterop"/>.
/// </summary>
internal static class OpenApiDocument
{
    private static string? _json;

    public static string BuildJson()
        => _json ??= Build().ToString(Formatting.Indented);

    private static JObject Build()
    {
        var spec = new JObject
        {
            ["openapi"] = "3.0.3",
            ["info"] = new JObject
            {
                ["title"] = "SongRequest local API",
                ["version"] = AppInfo.version,
                ["description"] =
                    "HTTP + WebSocket access to every SongRequest feature and status. " +
                    "Authentication is optional: set a token in Settings > API & MCP and send " +
                    "'Authorization: Bearer <token>', 'X-Api-Token: <token>', or '?token=<token>'. " +
                    "The send-in list and library can be searched with /api/v1/songs and /api/v1/search. " +
                    "Live updates are pushed over /api/v1/ws (WebSocket, JSON messages). " +
                    "There is no TLS in the built-in server; bind to 127.0.0.1 unless LAN access is intended. " +
                    "CORS is enabled for any origin. All timestamps are UTC."
            },
            ["externalDocs"] = new JObject
            {
                ["description"] = "Human-readable API and MCP guide",
                ["url"] = "docs/API-AND-MCP.md"
            },
            ["servers"] = new JArray
            {
                new JObject
                {
                    ["url"] = "http://127.0.0.1:8730",
                    ["description"] = "Default local API (host/port configurable in Settings > API & MCP)"
                }
            },
            ["tags"] = new JArray
            {
                Tag("Status", "Liveness and application status"),
                Tag("Songs", "Send-in list and library song search and metadata"),
                Tag("Requests", "Send-in list moderation, blacklist and bad words"),
                Tag("Playback", "Player transport, volume and audio output devices"),
                Tag("Queue", "Play queue, playlist queue and queue mutations"),
                Tag("Library", "Local music library scanning, listing and analysis"),
                Tag("Advanced Audio", "Equalizer, sleep timer and song analysis"),
                Tag("Karaoke", "On-device instrumental/karaoke versions"),
                Tag("Playlists", "Manual and dynamic playlists"),
                Tag("History", "Local play history and server played-song log"),
                Tag("Settings", "Configuration and soundboard, announcement and Music Share"),
                Tag("Soundboard", "Soundboard state and control"),
                Tag("Announcement", "Microphone announcement ducking"),
                Tag("Music Share", "Music Share hosting and receiving"),
                Tag("Integration", "OpenAPI, capabilities, WebSocket and generic command invocation")
            },
            ["security"] = new JArray
            {
                new JObject { ["bearerAuth"] = new JArray() },
                new JObject { ["apiTokenHeader"] = new JArray() },
                new JObject { ["apiTokenQuery"] = new JArray() },
                new JObject()
            },
            ["paths"] = BuildPaths(),
            ["components"] = BuildComponents()
        };

        spec["x-websocket"] = BuildWebSocketExtension();
        return spec;
    }

    private static JObject BuildComponents() => new()
    {
        ["securitySchemes"] = new JObject
        {
            ["bearerAuth"] = new JObject
            {
                ["type"] = "http",
                ["scheme"] = "bearer",
                ["description"] = "The API token configured in Settings > API & MCP. An empty token disables authentication."
            },
            ["apiTokenHeader"] = new JObject
            {
                ["type"] = "apiKey",
                ["in"] = "header",
                ["name"] = "X-Api-Token",
                ["description"] = "Alternative to Authorization: Bearer <token>."
            },
            ["apiTokenQuery"] = new JObject
            {
                ["type"] = "apiKey",
                ["in"] = "query",
                ["name"] = "token",
                ["description"] = "Query-string token for clients that cannot set headers. 'access_token' is also accepted."
            }
        },
        ["schemas"] = BuildSchemas()
    };

    private static JObject BuildSchemas()
    {
        var schemas = new JObject();

        // ── Common / primitive schemas ───────────────────────────────
        schemas["Error"] = Obj(new JObject
        {
            ["error"] = SString("Human-readable error message."),
            ["message"] = SString("Optional detail for the failure."),
            ["path"] = SString("Request path for a 404 response."),
            ["hint"] = SString("Optional hint for a 404 response."),
            ["success"] = SBool("May be false when a command failed.")
        }, "Error body returned for non-2xx responses.", required: new[] { "error" }, allowAdditional: true);

        schemas["ActionResult"] = Obj(new JObject
        {
            ["success"] = SBool("Command completed successfully.")
        }, "Generic successful command result.", required: new[] { "success" });

        schemas["CommandExternalResult"] = Obj(new JObject
        {
            ["success"] = SBool("Command completed successfully."),
            ["response"] = AnySchema("Raw response body from the companion server (usually text/JSON).")
        }, "Result of a command that forwards to the companion server.", required: new[] { "success" });

        schemas["HealthResponse"] = Obj(new JObject
        {
            ["status"] = SEnum("Liveness status.", "ok"),
            ["service"] = SEnum("Service identifier.", "songrequest-api"),
            ["version"] = SString("Running application version."),
            ["utcNow"] = SDateTime("Current server UTC time.")
        }, "Liveness probe response.", required: new[] { "status", "service", "version", "utcNow" });

        schemas["ApiIndexResponse"] = Obj(new JObject
        {
            ["name"] = SString("API title."),
            ["version"] = SString("Running application version."),
            ["description"] = SString("Short API description."),
            ["authentication"] = SString("Authentication note."),
            ["endpoints"] = Obj(new JObject
            {
                ["status"] = SString("Status endpoint path."),
                ["capabilities"] = SString("Capabilities endpoint path."),
                ["openApi"] = SString("OpenAPI document path."),
                ["songs"] = SString("Song search endpoint path and query hint."),
                ["search"] = SString("Alias search endpoint path."),
                ["requests"] = SString("Send-in list endpoint path."),
                ["library"] = SString("Library songs endpoint path."),
                ["player"] = SString("Player endpoint path."),
                ["queue"] = SString("Queue endpoint path."),
                ["settings"] = SString("Settings endpoint path."),
                ["commands"] = SString("Generic command endpoint path."),
                ["webSocket"] = SString("WebSocket endpoint path.")
            }, "Map of commonly used endpoint paths."),
            ["documentation"] = SString("Relative path to the human-readable documentation.")
        }, "Short index of the API.");

        schemas["VersionResponse"] = Obj(new JObject
        {
            ["version"] = SString("Running application version.")
        }, "Application version.", required: new[] { "version" });

        schemas["CapabilitiesResponse"] = Obj(new JObject
        {
            ["version"] = SString("Running application version."),
            ["protocol"] = Obj(new JObject
            {
                ["api"] = SString("API transport description."),
                ["mcp"] = SString("MCP transport description.")
            }, "Supported integration transports."),
            ["commands"] = SArray(Ref("CommandInfo"), "Every command accepted by the command dispatcher."),
            ["events"] = SArray(SString("Event name."), "WebSocket event names."),
            ["webSocket"] = Obj(new JObject
            {
                ["path"] = SString("WebSocket path."),
                ["authentication"] = SString("Authentication note."),
                ["clientMessages"] = SArray(FreeObject("Example client message."), "Example client-to-server messages."),
                ["serverMessages"] = SArray(SString("Server message type."), "Server-to-client message types.")
            }, "WebSocket protocol summary.")
        }, "Command catalogue and protocol description.");

        schemas["CommandInfo"] = Obj(new JObject
        {
            ["name"] = SString("Command name used with /api/v1/commands/{command}."),
            ["category"] = SString("Catalogue category."),
            ["description"] = SString("Human-readable command description."),
            ["parameters"] = SArray(SString("Parameter name."), "Documented parameter names."),
            ["dangerous"] = SBool("True when the command changes/deletes data, quits, installs or opens pickers.")
        }, "One command from the catalogue.", required: new[] { "name", "category", "description", "parameters", "dangerous" });

        schemas["CommandRequest"] = Obj(new JObject
        {
            ["command"] = SString("Command name from /api/v1/capabilities."),
            ["method"] = SString("Alias for command."),
            ["arguments"] = FreeObject("Command arguments keyed by parameter name."),
            ["params"] = FreeObject("Alias for arguments.")
        }, "Generic command invocation body. Provide command (or method); arguments/params are optional.", allowAdditional: true);
        schemas["CommandRequest"]!["anyOf"] = new JArray(
            new JObject { ["required"] = new JArray("command") },
            new JObject { ["required"] = new JArray("method") });

        // ── Status / player / queue ──────────────────────────────────
        schemas["AppStatus"] = Obj(new JObject
        {
            ["name"] = SString("Application name."),
            ["version"] = SString("Running application version."),
            ["platform"] = SEnum("Operating system.", "android", "ios", "windows", "macos", "linux"),
            ["operatingMode"] = SString("Current operating mode (for example SongRequests or MusicPlayer)."),
            ["setupComplete"] = SBool("Whether the first-run setup flow is complete."),
            ["initialLoadComplete"] = SBool("Whether initial startup loading completed."),
            ["startedUtc"] = SDateTime("When the integration server instance was created."),
            ["utcNow"] = SDateTime("Current UTC time.")
        }, "Application identity and runtime flags.");

        schemas["ApiServerStatus"] = Obj(new JObject
        {
            ["enabled"] = SBool("Whether the HTTP API is enabled in config."),
            ["running"] = SBool("Whether the HTTP listener is currently running."),
            ["bindAddress"] = SString("Configured bind address."),
            ["configuredPort"] = SInt("Configured TCP port."),
            ["port"] = SInt("Effective bound TCP port."),
            ["webSocketClients"] = SInt("Number of connected WebSocket clients."),
            ["startedUtc"] = SDateTime("When the API listener started.", nullable: true),
            ["error"] = SString("Last bind/start error, or null.", nullable: true)
        }, "HTTP API server state.");

        schemas["McpServerStatus"] = Obj(new JObject
        {
            ["enabled"] = SBool("Whether the MCP server is enabled in config."),
            ["running"] = SBool("Whether the MCP listener is currently running."),
            ["bindAddress"] = SString("Configured bind address."),
            ["configuredPort"] = SInt("Configured TCP port."),
            ["port"] = SInt("Effective bound TCP port."),
            ["startedUtc"] = SDateTime("When the MCP listener started.", nullable: true),
            ["error"] = SString("Last bind/start error, or null.", nullable: true)
        }, "MCP server state.");

        schemas["IntegrationStatus"] = Obj(new JObject
        {
            ["api"] = Ref("ApiServerStatus"),
            ["mcp"] = Ref("McpServerStatus"),
            ["documentation"] = Obj(new JObject
            {
                ["human"] = SString("Relative path to the human-readable guide."),
                ["openApi"] = SString("OpenAPI endpoint path."),
                ["capabilities"] = SString("Capabilities endpoint path.")
            }, "Documentation locations.")
        }, "Local API and MCP server status.");

        schemas["AudioQuality"] = Obj(new JObject
        {
            ["format"] = SString("Uppercase audio extension (for example MP3, FLAC); empty when unknown."),
            ["bitrateKbps"] = SInt("Bitrate in kbps, or 0 when unknown."),
            ["lossless"] = SBool("True for FLAC/WAV/ALAC/AIFF/APE/DSF."),
            ["text"] = SString("Badge text shown in the UI."),
            ["tier"] = SEnum("Quality badge tier.", "is-lossless", "is-high", "is-good", "is-low", "is-unknown")
        }, "Audio quality badge data.");

        schemas["PlaybackTrack"] = Obj(new JObject
        {
            ["title"] = SString("Track title."),
            ["artist"] = SString("Track artist."),
            ["duration"] = SNumber("Track duration in seconds."),
            ["durationDisplay"] = SString("Formatted duration (mm:ss)."),
            ["songPath"] = SString("Absolute or portable path of the audio file."),
            ["estimatedStart"] = SString("Human-readable estimated start time in the queue."),
            ["fileType"] = SString("Uppercase file extension when quality is available."),
            ["bitrateKbps"] = SInt("Bitrate in kbps when quality is available."),
            ["lossless"] = SBool("Whether the file is lossless when quality is available.")
        }, "Currently playing track snapshot.", required: new[] { "title", "artist", "duration", "durationDisplay", "songPath", "estimatedStart" });

        schemas["PlayerState"] = Obj(new JObject
        {
            ["isPlaying"] = SBool("Whether playback is running."),
            ["isPlaybackActive"] = SBool("Whether the playback engine is active."),
            ["repeatEnabled"] = SBool("Whether repeat is enabled."),
            ["volume"] = SNumber("Current volume (0..1).", minimum: 0, maximum: 1),
            ["crossfadeSeconds"] = SNumber("Crossfade duration in seconds."),
            ["canControlVolume"] = SBool("Whether the host allows volume control."),
            ["outputDevice"] = SInt("Selected audio output device number; -1 = system default."),
            ["currentTime"] = SNumber("Current playback position in seconds."),
            ["totalTime"] = SNumber("Total duration of the current track in seconds."),
            ["current"] = NullableRef("PlaybackTrack", "Current track, or null when nothing is queued."),
            ["fileType"] = SString("Uppercase audio extension, or null when unavailable.", nullable: true),
            ["bitrateKbps"] = SInt("Bitrate in kbps, or null when unavailable.", nullable: true),
            ["lossless"] = SBool("Whether the current file is lossless, or null when unavailable.", nullable: true),
            ["quality"] = NullableRef("AudioQuality", "Audio quality badge object, or null."),
            ["lyricsProvider"] = SString("Lyrics provider name, or empty string."),
            ["lyricsAvailable"] = SBool("Whether lyrics are currently available."),
            ["queueCount"] = SInt("Number of items in the play queue."),
            ["playlistQueueCount"] = SInt("Number of items in the playlist queue.")
        }, "Current player state.", required: new[]
        {
            "isPlaying", "isPlaybackActive", "repeatEnabled", "volume", "crossfadeSeconds",
            "canControlVolume", "outputDevice", "currentTime", "totalTime", "current",
            "fileType", "bitrateKbps", "lossless", "quality", "lyricsProvider", "lyricsAvailable",
            "queueCount", "playlistQueueCount"
        });

        schemas["QueueItem"] = Obj(new JObject
        {
            ["index"] = SInt("Zero-based queue index."),
            ["title"] = SString("Track title."),
            ["artist"] = SString("Track artist."),
            ["duration"] = SNumber("Track duration in seconds."),
            ["durationDisplay"] = SString("Formatted duration (mm:ss)."),
            ["songPath"] = SString("Path of the audio file."),
            ["estimatedStart"] = SString("Estimated start time display.")
        }, "One play-queue item.", required: new[] { "index", "title", "artist", "duration", "durationDisplay", "songPath", "estimatedStart" });

        schemas["PlaylistQueueItem"] = Obj(new JObject
        {
            ["index"] = SInt("Zero-based playlist-queue index."),
            ["title"] = SString("Track title."),
            ["artist"] = SString("Track artist."),
            ["duration"] = SNumber("Track duration in seconds."),
            ["durationDisplay"] = SString("Formatted duration (mm:ss)."),
            ["songPath"] = SString("Path of the audio file.")
        }, "One playlist-queue item.", required: new[] { "index", "title", "artist", "duration", "durationDisplay", "songPath" });

        schemas["HistoryTrack"] = Obj(new JObject
        {
            ["title"] = SString("Track title."),
            ["artist"] = SString("Track artist."),
            ["duration"] = SNumber("Track duration in seconds."),
            ["durationDisplay"] = SString("Formatted duration (mm:ss)."),
            ["songPath"] = SString("Path of the audio file.")
        }, "One recently played track.", required: new[] { "title", "artist", "duration", "durationDisplay", "songPath" });

        schemas["QueueState"] = Obj(new JObject
        {
            ["queue"] = SArray(Ref("QueueItem"), "Upcoming play queue."),
            ["playlistQueue"] = SArray(Ref("PlaylistQueueItem"), "Playlist queue buffer."),
            ["history"] = SArray(Ref("HistoryTrack"), "Recently played tracks (last up to three)."),
            ["queueCount"] = SInt("Number of play-queue items."),
            ["playlistQueueCount"] = SInt("Number of playlist-queue items."),
            ["historyCount"] = SInt("Number of history items."),
            ["isPlaying"] = SBool("Whether playback is running."),
            ["isPlaybackActive"] = SBool("Whether the playback engine is active."),
            ["repeatEnabled"] = SBool("Whether repeat is enabled."),
            ["error"] = SString("Present only when building the queue snapshot threw an error.")
        }, "Play queue, playlist queue and playback history. Counts/flags are omitted only when the snapshot error branch is returned.", required: new[]
        {
            "queue", "playlistQueue", "history"
        });

        schemas["StatusSettings"] = Obj(new JObject
        {
            ["address"] = SString("Companion server base URL."),
            ["requestUrl"] = SString("Public request page URL."),
            ["fetchingTimer"] = SInt("Request poll interval in seconds."),
            ["threads"] = SInt("Download worker thread count."),
            ["autoEnqueue"] = SBool("Whether approved requests are auto-enqueued."),
            ["operatingMode"] = SString("Operating mode."),
            ["logPlayback"] = SBool("Whether playback is logged to the companion server."),
            ["normalizeVolume"] = SBool("Whether volume normalization is enabled."),
            ["enableAnnouncements"] = SBool("Whether announcements are enabled."),
            ["systemMediaIntegration"] = SBool("Whether OS media controls are enabled.")
        }, "Selected settings included in /api/v1/status.");

        schemas["StatusLibrary"] = Obj(new JObject
        {
            ["totalSongs"] = SInt("Total library songs."),
            ["missingSongs"] = SInt("Library songs whose files are missing."),
            ["playlists"] = SInt("Number of saved playlists."),
            ["playHistoryEntries"] = SInt("Number of local play-history entries."),
            ["lastScanUtc"] = SDateTime("Last library scan time.")
        }, "Library totals; omitted when the library service is not loaded.");

        schemas["StatusResponse"] = Obj(new JObject
        {
            ["app"] = Ref("AppStatus"),
            ["integration"] = Ref("IntegrationStatus"),
            ["player"] = Ref("PlayerState"),
            ["settings"] = Ref("StatusSettings"),
            ["library"] = Ref("StatusLibrary")
        }, "Full application status. The 'library' property is present when the library is loaded.", required: new[]
        {
            "app", "integration", "player", "settings"
        });

        // ── Songs ────────────────────────────────────────────────────
        schemas["SendinSong"] = Obj(new JObject
        {
            ["id"] = SString("YouTube video id (same as ytid)."),
            ["ytid"] = SString("YouTube video id."),
            ["source"] = SEnum("Song source discriminator.", "sendinlist"),
            ["title"] = SString("Video title; falls back to the YouTube id until metadata is cached."),
            ["artist"] = SString("Channel/creator name, or empty string when unknown."),
            ["album"] = SString("Always empty string for send-in entries."),
            ["genre"] = SString("Always empty string for send-in entries."),
            ["duration"] = SNumber("Duration in seconds; 0 when metadata is not cached."),
            ["durationDisplay"] = SString("Duration formatted as mm:ss or hh:mm:ss."),
            ["message"] = SString("Submitter message (empty when none)."),
            ["isApproved"] = SBool("Whether the request is approved."),
            ["sentInTimestamp"] = SNumber("Original Unix timestamp in seconds, or null.", nullable: true),
            ["sentInUtc"] = SDateTime("Request timestamp converted to UTC, or null.", nullable: true),
            ["metadataCached"] = SBool("Whether YouTube metadata was available."),
            ["thumbnailUrl"] = SString("YouTube thumbnail URL, or null when id is empty.", format: "uri", nullable: true),
            ["sourceUrl"] = SString("YouTube watch URL, or null when id is empty.", format: "uri", nullable: true)
        }, "A send-in-list request/song.", required: new[]
        {
            "id", "ytid", "source", "title", "artist", "album", "genre", "duration",
            "durationDisplay", "message", "isApproved", "sentInTimestamp", "sentInUtc",
            "metadataCached", "thumbnailUrl", "sourceUrl"
        });

        schemas["LibrarySong"] = Obj(new JObject
        {
            ["id"] = SString("Stable library song id (GUID, or lt:<machine>:<id> for ListenTogether results)."),
            ["songId"] = SString("Same value as id."),
            ["source"] = SEnum("Song source discriminator.", "library"),
            ["youTubeId"] = SString("YouTube video id when downloaded from YouTube, or null.", nullable: true),
            ["ytid"] = SString("Absent for library songs; use youTubeId.", nullable: true),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["albumArtist"] = SString("Album artist."),
            ["album"] = SString("Album title."),
            ["genre"] = SString("Genre."),
            ["year"] = SInt("Release year (0 when unknown)."),
            ["track"] = SInt("Track number (0 when unknown)."),
            ["disc"] = SInt("Disc number (0 when unknown)."),
            ["bpm"] = SInt("BPM stored in the library metadata (0 when unknown)."),
            ["duration"] = SNumber("Duration in seconds."),
            ["durationDisplay"] = SString("Duration formatted as mm:ss or hh:mm:ss."),
            ["tags"] = SArray(SString("Tag."), "User tags attached to the song."),
            ["filePath"] = SString("Absolute path to the audio file."),
            ["thumbnailPath"] = SString("Cached thumbnail file path, or null.", nullable: true),
            ["artwork"] = SString("Data URL (data:image/...;base64,...) when artwork=true, otherwise null.", nullable: true),
            ["sourceUrl"] = SString("Original YouTube/source URL, or null.", format: "uri", nullable: true),
            ["songSource"] = SEnum("How the library entry originated.", "Local", "Downloaded", "External"),
            ["fileStatus"] = SEnum("File health state.", "Present", "Missing", "Unreadable"),
            ["isMissing"] = SBool("True when fileStatus is not Present."),
            ["playCount"] = SInt("Number of logged plays."),
            ["dateAddedUtc"] = SDateTime("When the song was added to the library."),
            ["lastPlayedUtc"] = SDateTime("Last playback time, or null.", nullable: true),
            ["fileSizeBytes"] = SInt("File size in bytes.", format: "int64"),
            ["bitrateKbps"] = SInt("Bitrate in kbps."),
            ["metadataCached"] = SBool("Always true for library songs.")
        }, "A library song with metadata.", required: new[]
        {
            "id", "songId", "source", "youTubeId", "title", "artist", "albumArtist", "album",
            "genre", "year", "track", "disc", "bpm", "duration", "durationDisplay", "tags",
            "filePath", "thumbnailPath", "artwork", "sourceUrl", "songSource", "fileStatus",
            "isMissing", "playCount", "dateAddedUtc", "lastPlayedUtc", "fileSizeBytes",
            "bitrateKbps", "metadataCached"
        });

        schemas["Song"] = new JObject
        {
            ["description"] = "A send-in-list or library song, discriminated by 'source'.",
            ["oneOf"] = new JArray(Ref("SendinSong"), Ref("LibrarySong")),
            ["discriminator"] = new JObject
            {
                ["propertyName"] = "source",
                ["mapping"] = new JObject
                {
                    ["sendinlist"] = "#/components/schemas/SendinSong",
                    ["library"] = "#/components/schemas/LibrarySong"
                }
            }
        };

        schemas["SongSearchResponse"] = Obj(new JObject
        {
            ["source"] = SEnum("Requested source filter.", "all", "sendinlist", "library"),
            ["query"] = SString("Search query, or empty string."),
            ["total"] = SInt("Total matches before paging."),
            ["offset"] = SInt("Applied offset."),
            ["limit"] = SInt("Applied limit (clamped to 1..1000)."),
            ["songs"] = SArray(Ref("Song"), "Matching songs."),
            ["warning"] = SString("Present when the companion server was unavailable or a fallback snapshot was used.")
        }, "Unified song search response.", required: new[] { "source", "query", "total", "offset", "limit", "songs" });

        schemas["RequestsResponse"] = new JObject
        {
            ["description"] = "Send-in list search response; 'requests' is a copy of 'songs'.",
            ["allOf"] = new JArray(
                Ref("SongSearchResponse"),
                Obj(new JObject
                {
                    ["requests"] = SArray(Ref("SendinSong"), "Same items as songs, provided for convenience.")
                }, required: new[] { "requests" }))
        };

        schemas["BlacklistEntry"] = Obj(new JObject
        {
            ["id"] = SString("YouTube video id."),
            ["ytid"] = SString("YouTube video id."),
            ["title"] = SString("Cached title, or the id when metadata is unavailable."),
            ["artist"] = SString("Cached creator name, or empty string."),
            ["thumbnailUrl"] = SString("YouTube thumbnail URL.", format: "uri")
        }, "One server-blacklisted video.");

        schemas["BlacklistResponse"] = Obj(new JObject
        {
            ["total"] = SInt("Number of blacklist entries."),
            ["blacklist"] = SArray(Ref("BlacklistEntry"), "Blacklisted videos with cached metadata.")
        }, "Server blacklist.", required: new[] { "total", "blacklist" });

        schemas["BadWordsResponse"] = Obj(new JObject
        {
            ["words"] = SArray(SString("Blocked word."), "Blocked words configured on the companion server.")
        }, "Blocked word list.", required: new[] { "words" });

        schemas["SendinStatusResponse"] = Obj(new JObject
        {
            ["sendinAllowed"] = SBool("Whether the companion server accepts new song requests.")
        }, "Send-in permission state.", required: new[] { "sendinAllowed" });

        schemas["WordRequest"] = Obj(new JObject
        {
            ["word"] = SString("Word to add to or remove from the block list.")
        }, "Blocked-word mutation body.", required: new[] { "word" });

        // ── Library ──────────────────────────────────────────────────
        schemas["LibrarySongListItem"] = Obj(new JObject
        {
            ["id"] = SString("Stable library song id."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["albumArtist"] = SString("Album artist."),
            ["album"] = SString("Album title."),
            ["genre"] = SString("Genre."),
            ["year"] = SInt("Release year."),
            ["track"] = SInt("Track number."),
            ["disc"] = SInt("Disc number."),
            ["bpm"] = SInt("Stored BPM value."),
            ["duration"] = SNumber("Duration in seconds."),
            ["durationDisplay"] = SString("Formatted duration."),
            ["thumbnail"] = SString("Artwork data URL (data:image/...;base64,...), or null.", nullable: true),
            ["filePath"] = SString("Absolute path to the audio file."),
            ["source"] = SEnum("Library source.", "Local", "Downloaded", "External"),
            ["fileStatus"] = SEnum("File health state.", "Present", "Missing", "Unreadable"),
            ["isMissing"] = SBool("True when the file is missing or unreadable."),
            ["isHashDuplicate"] = SBool("True when another entry has the same content hash."),
            ["hasMetadataDuplicates"] = SBool("True when metadata duplicates were detected."),
            ["metadataDuplicateCount"] = SInt("Number of metadata duplicates."),
            ["playCount"] = SInt("Number of logged plays."),
            ["dateAdded"] = SDateTime("When the song was added to the library."),
            ["lastPlayed"] = SDateTime("Last playback time, or null.", nullable: true),
            ["fileSizeBytes"] = SInt("File size in bytes.", format: "int64"),
            ["bitrateKbps"] = SInt("Bitrate in kbps."),
            ["youTubeId"] = SString("YouTube video id, or null.", nullable: true),
            ["isRemote"] = SBool("True for a ListenTogether remote library item."),
            ["listenTogetherSourceMachineId"] = SString("Source machine id for remote items, otherwise empty."),
            ["listenTogetherSongId"] = SString("Original song id on the remote machine, otherwise empty."),
            ["sourceMachineName"] = SString("Display name of the remote machine, otherwise empty.")
        }, "One library song row from /api/v1/library/songs.", required: new[]
        {
            "id", "title", "artist", "albumArtist", "album", "genre", "year", "track", "disc",
            "bpm", "duration", "durationDisplay", "thumbnail", "filePath", "source", "fileStatus",
            "isMissing", "isHashDuplicate", "hasMetadataDuplicates", "metadataDuplicateCount",
            "playCount", "dateAdded", "lastPlayed", "fileSizeBytes", "bitrateKbps", "youTubeId",
            "isRemote", "listenTogetherSourceMachineId", "listenTogetherSongId", "sourceMachineName"
        });

        schemas["LibrarySongsResponse"] = Obj(new JObject
        {
            ["total"] = SInt("Total songs after filtering."),
            ["page"] = SInt("Current 1-based page."),
            ["pageSize"] = SInt("Requested page size."),
            ["songs"] = SArray(Ref("LibrarySongListItem"), "Songs on this page.")
        }, "Paged library song list.", required: new[] { "total", "page", "pageSize", "songs" });

        schemas["LibraryStatsResponse"] = Obj(new JObject
        {
            ["totalSongs"] = SInt("Total songs."),
            ["presentSongs"] = SInt("Songs whose files are present."),
            ["missingSongs"] = SInt("Songs whose files are missing."),
            ["hashDuplicates"] = SInt("Hash duplicates."),
            ["metadataDuplicates"] = SInt("Metadata duplicates."),
            ["bySource"] = Obj(new JObject
            {
                ["local"] = SInt("Local files."),
                ["downloaded"] = SInt("Downloaded from YouTube."),
                ["external"] = SInt("External files added by URL.")
            }, "Counts by source."),
            ["totalPlayCount"] = SInt("Sum of play counts."),
            ["lastScanUtc"] = SDateTime("Last scan time."),
            ["scanFolders"] = SInt("Number of configured scan folders.")
        }, "Library totals and duplicate counts.");

        schemas["LibraryStatusResponse"] = Obj(new JObject
        {
            ["totalSongs"] = SInt("Total songs."),
            ["totalMissing"] = SInt("Songs whose files are missing."),
            ["totalHashDuplicates"] = SInt("Songs flagged as hash duplicates."),
            ["totalMetadataDuplicates"] = SInt("Songs flagged as metadata duplicates."),
            ["lastScanUtc"] = SDateTime("Last scan time."),
            ["scanFolders"] = SArray(SString("Absolute folder path."), "Configured scan folders."),
            ["extensions"] = SArray(SString("File extension without dot."), "Configured allowed extensions."),
            ["autoScanOnStartup"] = SBool("Whether the library scans on startup."),
            ["autoAddDownloads"] = SBool("Whether downloads are auto-added to the library."),
            ["removeMissing"] = SBool("Whether missing entries are removed during a scan."),
            ["recommendationsEnabled"] = SBool("Whether library recommendations are enabled.")
        }, "Library scan configuration and status.");

        schemas["LibraryScanResponse"] = Obj(new JObject
        {
            ["success"] = SBool("Whether the scan completed."),
            ["filesFound"] = SInt("Audio files found."),
            ["songsAdded"] = SInt("Songs added."),
            ["songsUpdated"] = SInt("Songs updated."),
            ["songsMissing"] = SInt("Songs marked missing."),
            ["errorCount"] = SInt("Number of scan errors."),
            ["errors"] = SArray(SString("Error message."), "First 20 scan errors.")
        }, "Library scan result.", required: new[] { "success", "filesFound", "songsAdded", "songsUpdated", "songsMissing", "errorCount", "errors" });

        schemas["LibraryAnalysisStatus"] = Obj(new JObject
        {
            ["isRunning"] = SBool("Whether the background worker is running."),
            ["isStopping"] = SBool("Whether a stop was requested."),
            ["pausedForPlayback"] = SBool("Whether analysis is paused while playback is active."),
            ["total"] = SInt("Total songs queued."),
            ["completed"] = SInt("Songs completed."),
            ["analyzed"] = SInt("Songs analyzed."),
            ["failed"] = SInt("Songs that failed."),
            ["skipped"] = SInt("Songs skipped because current analyses existed."),
            ["progress"] = SNumber("Overall progress (0..1).", minimum: 0, maximum: 1),
            ["currentSongProgress"] = SNumber("Current song progress (0..1).", minimum: 0, maximum: 1),
            ["currentSong"] = SString("Current song title/path, or empty string."),
            ["status"] = SEnum("Worker status.", "idle", "running", "stopping", "stopped", "completed"),
            ["startedUtc"] = SDateTime("When the run started, or null.", nullable: true),
            ["completedUtc"] = SDateTime("When the run finished, or null.", nullable: true)
        }, "Background library analysis progress.");

        schemas["PlaylistSummary"] = new JObject
        {
            ["description"] = "Either a built-in dynamic playlist or a user playlist.",
            ["oneOf"] = new JArray(Ref("DynamicPlaylistSummary"), Ref("UserPlaylistSummary"))
        };

        schemas["DynamicPlaylistSummary"] = Obj(new JObject
        {
            ["id"] = SEnum("Built-in dynamic playlist id.", "dynamic:random-mix", "dynamic:most-played", "dynamic:recently-added"),
            ["name"] = SString("Display name."),
            ["icon"] = SString("Font Awesome class."),
            ["description"] = SString("Playlist description."),
            ["songCount"] = SInt("Song count (capped at 100)."),
            ["createdUtc"] = SString("Always an empty string for dynamic playlists."),
            ["lastModifiedUtc"] = SString("Always an empty string for dynamic playlists."),
            ["lastPlayedUtc"] = SString("Always an empty string for dynamic playlists."),
            ["isDynamic"] = SBool("Always true.")
        }, "Built-in dynamic playlist summary.", required: new[]
        {
            "id", "name", "icon", "description", "songCount", "createdUtc",
            "lastModifiedUtc", "lastPlayedUtc", "isDynamic"
        });

        schemas["UserPlaylistSummary"] = Obj(new JObject
        {
            ["id"] = SString("Playlist GUID."),
            ["name"] = SString("Playlist name."),
            ["emoji"] = SString("Legacy emoji, or empty string."),
            ["icon"] = SString("Font Awesome icon class, or empty string."),
            ["songCount"] = SInt("Number of entries."),
            ["createdUtc"] = SDateTime("Creation time."),
            ["lastModifiedUtc"] = SDateTime("Last modification time."),
            ["lastPlayedUtc"] = SString("ISO 8601 date-time, or empty string when never played."),
            ["isDynamic"] = SBool("Always false.")
        }, "User-created playlist summary.", required: new[]
        {
            "id", "name", "emoji", "icon", "songCount", "createdUtc",
            "lastModifiedUtc", "lastPlayedUtc", "isDynamic"
        });

        schemas["PlaylistsResponse"] = Obj(new JObject
        {
            ["playlists"] = SArray(Ref("PlaylistSummary"), "Dynamic playlists followed by user playlists.")
        }, "Playlist list.", required: new[] { "playlists" });

        schemas["PlaylistSong"] = Obj(new JObject
        {
            ["entryId"] = SString("Entry id (for dynamic playlists: 'dynamic:<songId>')."),
            ["songId"] = SString("Library song id."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["duration"] = SNumber("Duration in seconds."),
            ["durationDisplay"] = SString("Formatted duration."),
            ["thumbnail"] = SString("Artwork data URL, or null.", nullable: true),
            ["filePath"] = SString("Audio file path."),
            ["isMissing"] = SBool("True when the file is missing.")
        }, "Song entry inside a playlist.");

        schemas["PlaylistDetail"] = Obj(new JObject
        {
            ["id"] = SString("Playlist id."),
            ["name"] = SString("Playlist name."),
            ["icon"] = SString("Font Awesome icon class, or empty string."),
            ["description"] = SString("Description (dynamic playlists only)."),
            ["songCount"] = SInt("Number of songs."),
            ["songs"] = SArray(Ref("PlaylistSong"), "Songs in playlist order."),
            ["isDynamic"] = SBool("True for built-in dynamic playlists."),
            ["canModify"] = SBool("True for user playlists, false for dynamic playlists.")
        }, "Playlist details.", required: new[] { "id", "name", "icon", "songCount", "songs", "isDynamic", "canModify" });

        schemas["CreatePlaylistRequest"] = Obj(new JObject
        {
            ["name"] = SString("Playlist name (defaults to 'Untitled Playlist')."),
            ["icon"] = SString("Font Awesome class such as fa-list."),
            ["emoji"] = SString("Legacy emoji, still accepted for compatibility.")
        }, "Create-playlist body.");

        schemas["CreatePlaylistResponse"] = Obj(new JObject
        {
            ["success"] = SBool("Always true."),
            ["id"] = SString("New playlist id."),
            ["name"] = SString("Created playlist name."),
            ["icon"] = SString("Icon class, or empty string."),
            ["songCount"] = SInt("Always 0 on creation.")
        }, "Created playlist summary.", required: new[] { "success", "id", "name", "icon", "songCount" });

        schemas["UpdatePlaylistRequest"] = Obj(new JObject
        {
            ["name"] = SString("New playlist name."),
            ["icon"] = SString("New Font Awesome icon class."),
            ["emoji"] = SString("Legacy emoji, still accepted for compatibility.")
        }, "Playlist update body (all fields optional).");

        schemas["AddPlaylistSongRequest"] = Obj(new JObject
        {
            ["songId"] = SString("Library song id to add.")
        }, "Add-song-to-playlist body.", required: new[] { "songId" });

        schemas["AddPlaylistSongResponse"] = Obj(new JObject
        {
            ["success"] = SBool("Always true on success."),
            ["songCount"] = SInt("Playlist entry count after adding.")
        }, "Add-song result.", required: new[] { "success", "songCount" });

        schemas["PlaylistActionResult"] = Obj(new JObject
        {
            ["success"] = SBool("Always true on success."),
            ["count"] = SInt("Number of songs queued/played.")
        }, "Play or queue playlist result.", required: new[] { "success", "count" });

        // ── History ──────────────────────────────────────────────────
        schemas["HistoryEntry"] = Obj(new JObject
        {
            ["entryId"] = SString("Play history entry id."),
            ["songId"] = SString("Library song id."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["thumbnailPath"] = SString("Cached thumbnail path, or empty string."),
            ["filePath"] = SString("Audio file path."),
            ["duration"] = SNumber("Duration in seconds."),
            ["durationDisplay"] = SString("Formatted duration."),
            ["playedUtc"] = SDateTime("When the song was played."),
            ["completed"] = SBool("Whether playback reached the end."),
            ["trigger"] = SEnum("What caused playback.", "queue", "playlist", "recommendation", "autopilot"),
            ["thumbnail"] = SString("Artwork data URL; present only when artwork is available.")
        }, "One local play-history entry.", required: new[] { "entryId", "songId", "title", "artist", "thumbnailPath", "filePath", "duration", "durationDisplay", "playedUtc", "completed", "trigger" });

        schemas["HistoryResponse"] = Obj(new JObject
        {
            ["history"] = SArray(Ref("HistoryEntry"), "Most recent entries first.")
        }, "Local play history.", required: new[] { "history" });

        schemas["PlayedSongsResponse"] = Obj(new JObject
        {
            ["success"] = SBool("True when the companion server request succeeded."),
            ["songs"] = SArray(new JObject
            {
                ["type"] = "array",
                ["description"] = "Tuple [title, artist, unixTimestampSeconds, platform].",
                ["minItems"] = 4,
                ["maxItems"] = 4,
                ["items"] = new JObject { ["oneOf"] = new JArray(SString(null), SNumber(null)) }
            }, "Server played-song tuples.")
        }, "Server-side played-songs history.", required: new[] { "success", "songs" });

        schemas["ClearPlayedSongsResponse"] = Obj(new JObject
        {
            ["success"] = SBool("Whether clearing succeeded.")
        }, "Clear played-songs result.", required: new[] { "success" });

        // ── Devices, equalizer, sleep timer ──────────────────────────
        schemas["AudioDevice"] = Obj(new JObject
        {
            ["number"] = SInt("Device number; -1 = system default."),
            ["name"] = SString("Device name.")
        }, "One audio output device.", required: new[] { "number", "name" });

        schemas["AudioDevicesResponse"] = Obj(new JObject
        {
            ["devices"] = SArray(Ref("AudioDevice"), "Available output devices (first entry is system default -1)."),
            ["selected"] = SInt("Currently selected device number.")
        }, "Audio output devices.", required: new[] { "devices", "selected" });

        schemas["AudioDeviceRequest"] = Obj(new JObject
        {
            ["deviceNumber"] = SInt("Device number to select (-1 = system default).", @default: -1)
        }, "Select output device body.");

        schemas["AudioDeviceSelectResponse"] = Obj(new JObject
        {
            ["success"] = SBool("Whether the device change succeeded."),
            ["selected"] = SInt("Selected device number.")
        }, "Device selection result.");

        schemas["EqualizerBand"] = Obj(new JObject
        {
            ["index"] = SInt("Zero-based band index (0..9)."),
            ["frequencyHz"] = SNumber("Centre frequency in Hz."),
            ["label"] = SString("Display label (for example 1k)."),
            ["gainDb"] = SNumber("Band gain in dB (-12..12).", minimum: -12, maximum: 12)
        }, "One equalizer band.", required: new[] { "index", "frequencyHz", "label", "gainDb" });

        schemas["EqualizerPreset"] = Obj(new JObject
        {
            ["name"] = SString("Preset name."),
            ["builtIn"] = SBool("True for immutable factory presets."),
            ["gains"] = SArray(SNumber("Gain in dB for this band.", minimum: -12, maximum: 12), "Ten band gains in dB.")
        }, "Named equalizer curve.", required: new[] { "name", "builtIn", "gains" });

        schemas["EqualizerConfiguration"] = Obj(new JObject
        {
            ["enabled"] = SBool("Whether the equalizer is enabled."),
            ["preampDb"] = SNumber("Pre-amp gain in dB (-12..12).", minimum: -12, maximum: 12),
            ["preset"] = SString("Selected preset name or Custom."),
            ["gains"] = SArray(SNumber("Gain in dB.", minimum: -12, maximum: 12), "Ten band gains in dB."),
            ["customPresets"] = SArray(Ref("EqualizerPreset"), "User presets.")
        }, "Persisted equalizer configuration shown inside settings.");

        schemas["EqualizerState"] = Obj(new JObject
        {
            ["enabled"] = SBool("Whether the equalizer is enabled."),
            ["preampDb"] = SNumber("Pre-amp gain in dB.", minimum: -12, maximum: 12),
            ["preset"] = SString("Selected preset name or Custom."),
            ["bands"] = SArray(Ref("EqualizerBand"), "Current 10-band curve."),
            ["presets"] = SArray(Ref("EqualizerPreset"), "All factory and user presets."),
            ["revision"] = SInt("Monotonic revision incremented on every change.", format: "int64")
        }, "Equalizer state returned by equalizer endpoints.", required: new[] { "enabled", "preampDb", "preset", "bands", "presets", "revision" });

        schemas["EqualizerUpdateRequest"] = Obj(new JObject
        {
            ["enabled"] = SBool("Enable or bypass the equalizer."),
            ["preampDb"] = SNumber("Pre-amp gain in dB (-12..12).", minimum: -12, maximum: 12),
            ["preamp"] = SNumber("Alias for preampDb.", minimum: -12, maximum: 12),
            ["preset"] = SString("Preset name to apply."),
            ["gains"] = SArray(SNumber("Gain in dB.", minimum: -12, maximum: 12), "Ten band gains in dB (index 0 = 31 Hz ... index 9 = 16 kHz).", minItems: 10, maxItems: 10)
        }, "Equalizer update body; all fields optional.");

        schemas["PresetNameRequest"] = Obj(new JObject
        {
            ["name"] = SString("User preset name (max 48 characters).")
        }, "Named preset body.", required: new[] { "name" });

        schemas["SleepTimerState"] = Obj(new JObject
        {
            ["isActive"] = SBool("Whether the timer is active."),
            ["isFading"] = SBool("Whether the timer is currently fading out."),
            ["waitingForTrackEnd"] = SBool("Whether playback is waiting for the last song to finish."),
            ["endsAtUtc"] = SDateTime("Scheduled end time, or null when inactive.", nullable: true),
            ["durationSeconds"] = SNumber("Total timer duration in seconds (0 when inactive)."),
            ["remainingSeconds"] = SNumber("Seconds remaining (0 when inactive)."),
            ["fadeOutSeconds"] = SNumber("Fade-out duration in seconds (0..60)."),
            ["playLastSongToEnd"] = SBool("Whether the current track plays to the end before stopping."),
            ["phase"] = SEnum("Current timer phase.", "idle", "counting", "fading", "finishing-track")
        }, "Sleep-timer state.", required: new[]
        {
            "isActive", "isFading", "waitingForTrackEnd", "endsAtUtc", "durationSeconds",
            "remainingSeconds", "fadeOutSeconds", "playLastSongToEnd", "phase"
        });

        schemas["StartSleepTimerRequest"] = Obj(new JObject
        {
            ["minutes"] = SNumber("Timer duration in minutes (default 30; minimum 0.05). Also accepts durationMinutes, or seconds/durationSeconds.", minimum: 0.05, @default: 30),
            ["fadeOutSeconds"] = SNumber("Fade-out duration in seconds (0..60). Also accepts fadeSeconds.", minimum: 0, maximum: 60),
            ["playLastSongToEnd"] = SBool("Play the current track to the end before stopping. Also accepts playToEnd.")
        }, "Start sleep-timer body; all fields optional.");

        schemas["ExtendSleepTimerRequest"] = Obj(new JObject
        {
            ["minutes"] = SNumber("Minutes to add (default 5).", @default: 5)
        }, "Extend sleep-timer body.");

        schemas["SleepTimerOptionsRequest"] = Obj(new JObject
        {
            ["fadeOutSeconds"] = SNumber("Fade-out duration in seconds (0..60). Also accepts fadeSeconds.", minimum: 0, maximum: 60),
            ["playLastSongToEnd"] = SBool("Play the current track to the end before stopping. Also accepts playToEnd.")
        }, "Change sleep-timer options body; all fields optional.");

        // ── Song analysis ────────────────────────────────────────────
        schemas["SongAnalysisQuality"] = Obj(new JObject
        {
            ["sampleRate"] = SInt("Sample rate in Hz."),
            ["channels"] = SInt("Channel count."),
            ["codec"] = SString("Codec/format name."),
            ["lossless"] = SBool("Whether the codec is lossless."),
            ["bitrateKbps"] = SInt("Bitrate in kbps (0 for lossless)."),
            ["dynamicRangeDb"] = SNumber("Dynamic range in dB."),
            ["truePeakDb"] = SNumber("Peak level in dB."),
            ["clipping"] = SBool("Whether clipping was detected."),
            ["clippingPercent"] = SNumber("Clipped sample percentage."),
            ["score"] = SNumber("Composite quality score (1..100).", minimum: 1, maximum: 100),
            ["tier"] = SEnum("Quality tier.", "is-lossless", "is-high", "is-good", "is-low"),
            ["summary"] = SString("Human-readable quality summary.")
        }, "Audio quality facts gathered while analyzing.");

        schemas["SongAnalysisDrop"] = Obj(new JObject
        {
            ["time"] = SNumber("Drop/build/breakdown time in seconds."),
            ["confidence"] = SNumber("Confidence (0..1).", minimum: 0, maximum: 1),
            ["type"] = SEnum("Detected event kind.", "drop", "build-up", "breakdown"),
            ["label"] = SString("Display label.")
        }, "Detected drop, build-up or breakdown.");

        schemas["SongAnalysisPart"] = Obj(new JObject
        {
            ["startSeconds"] = SNumber("Section start in seconds."),
            ["endSeconds"] = SNumber("Section end in seconds."),
            ["durationSeconds"] = SNumber("Section duration in seconds."),
            ["type"] = SEnum("Machine-readable section kind.", "intro", "verse", "pre-chorus", "chorus", "bridge", "outro"),
            ["label"] = SString("Display label such as Chorus 1."),
            ["confidence"] = SNumber("Recognition confidence (0..1).", minimum: 0, maximum: 1),
            ["energyDb"] = SNumber("Section RMS/energy in dB."),
            ["energy"] = SNumber("Normalized section energy (0..1).", minimum: 0, maximum: 1),
            ["lowEnergy"] = SNumber("Low-frequency energy share (0..1).", minimum: 0, maximum: 1),
            ["brightness"] = SNumber("High-frequency/brightness rating (0..1).", minimum: 0, maximum: 1),
            ["bpm"] = SNumber("Local tempo estimate in BPM."),
            ["noteRate"] = SNumber("Note/onset rate in notes per second."),
            ["fastNoteRate"] = SNumber("Fast/high-frequency note rate per second."),
            ["speed"] = SNumber("Perceived speed rating (0..1).", minimum: 0, maximum: 1),
            ["beatStrength"] = SNumber("Average beat pulse strength (0..1).", minimum: 0, maximum: 1),
            ["beatRegularity"] = SNumber("Beat regularity (0..1).", minimum: 0, maximum: 1),
            ["hasConstantBeat"] = SBool("Whether the section has a stable beat pulse."),
            ["isolatedBeats"] = SInt("Number of isolated beat hits.")
        }, "Detected structural song section.");

        schemas["SongAnalysisFrame"] = Obj(new JObject
        {
            ["time"] = SNumber("Frame time in seconds."),
            ["rmsDb"] = SNumber("RMS level in dB."),
            ["peakDb"] = SNumber("Peak level in dB."),
            ["lowEnergy"] = SNumber("Low-band energy."),
            ["midEnergy"] = SNumber("Mid-band energy."),
            ["highEnergy"] = SNumber("High-band energy."),
            ["novelty"] = SNumber("Spectral novelty."),
            ["beatStrength"] = SNumber("Local beat pulse strength (0..1).", minimum: 0, maximum: 1),
            ["noteRate"] = SNumber("Local note rate in notes per second."),
            ["fastNoteRate"] = SNumber("Local fast-note rate per second.")
        }, "One analysis timeline frame.");

        schemas["SongAnalysisBeat"] = Obj(new JObject
        {
            ["time"] = SNumber("Hit time in seconds."),
            ["strength"] = SNumber("Normalized hit strength (0..1).", minimum: 0, maximum: 1),
            ["confidence"] = SNumber("Hit confidence (0..1).", minimum: 0, maximum: 1),
            ["isolated"] = SBool("True for a sparse hit outside a stable beat grid.")
        }, "One detected beat/hit event.");

        schemas["SongAnalysisBpmSegment"] = Obj(new JObject
        {
            ["startSeconds"] = SNumber("Window start in seconds."),
            ["endSeconds"] = SNumber("Window end in seconds."),
            ["bpm"] = SNumber("Local BPM estimate."),
            ["confidence"] = SNumber("Local tempo confidence (0..1).", minimum: 0, maximum: 1)
        }, "Local tempo estimate for one window.");

        schemas["SongAnalysisRiser"] = Obj(new JObject
        {
            ["startSeconds"] = SNumber("Riser start in seconds."),
            ["peakSeconds"] = SNumber("Time of peak tempo in seconds."),
            ["endSeconds"] = SNumber("Riser end in seconds."),
            ["startBpm"] = SNumber("Starting local BPM."),
            ["peakBpm"] = SNumber("Peak local BPM."),
            ["endBpm"] = SNumber("Returning local BPM."),
            ["confidence"] = SNumber("Riser confidence (0..1).", minimum: 0, maximum: 1)
        }, "Accelerating riser/build-up that returns to the song tempo.");

        schemas["SongAnalysisResult"] = Obj(new JObject
        {
            ["success"] = SBool("True for a successful analysis read/run."),
            ["key"] = SString("Stable analysis cache key for this song path."),
            ["songPath"] = SString("Analyzed file path."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["bpm"] = SNumber("Global BPM estimate."),
            ["bpmConfidence"] = SNumber("Global BPM confidence (0..1).", minimum: 0, maximum: 1),
            ["bpmSegments"] = SArray(Ref("SongAnalysisBpmSegment"), "Timed local tempo windows."),
            ["risers"] = SArray(Ref("SongAnalysisRiser"), "Detected accelerating risers."),
            ["beatOffsetSeconds"] = SNumber("Beat grid offset in seconds."),
            ["loudnessLufs"] = SNumber("Integrated loudness in LUFS."),
            ["loudnessRangeLu"] = SNumber("Loudness range in LU."),
            ["peakDb"] = SNumber("Peak level in dB."),
            ["dynamicRangeDb"] = SNumber("Dynamic range in dB."),
            ["durationSeconds"] = SNumber("Decoded duration in seconds."),
            ["isLowConfidence"] = SBool("True when BPM/metadata confidence is low."),
            ["quality"] = Ref("SongAnalysisQuality"),
            ["drops"] = SArray(Ref("SongAnalysisDrop"), "Detected drops/build-ups/breakdowns."),
            ["parts"] = SArray(Ref("SongAnalysisPart"), "Detected structural sections."),
            ["timeline"] = SArray(Ref("SongAnalysisFrame"), "Per-window timeline frames."),
            ["beats"] = SArray(Ref("SongAnalysisBeat"), "Detected beat/hit events."),
            ["energy"] = SNumber("Whole-song normalized energy (0..1).", minimum: 0, maximum: 1),
            ["noteRate"] = SNumber("Whole-song note rate (notes/second)."),
            ["fastNoteRate"] = SNumber("Whole-song fast-note rate (events/second)."),
            ["speed"] = SNumber("Whole-song perceived speed (0..1).", minimum: 0, maximum: 1),
            ["beatStrength"] = SNumber("Whole-song beat strength (0..1).", minimum: 0, maximum: 1),
            ["beatRegularity"] = SNumber("Whole-song beat regularity (0..1).", minimum: 0, maximum: 1),
            ["hasConstantBeat"] = SBool("True when the main body has a stable beat pulse."),
            ["hasBeatAnalysis"] = SBool("True when rhythm/part metrics are included."),
            ["analysisPath"] = SString("Path of the file used for decoded analysis (may be a temporary PCM/WAV file)."),
            ["analyzedUtc"] = SDateTime("When the analysis completed."),
            ["algorithmVersion"] = SString("Analyzer algorithm version."),
            ["lyricsUsedForParts"] = SBool("True when timed non-caption lyrics refined the sections.")
        }, "BPM/loudness/quality/drop analysis result.", required: new[]
        {
            "success", "key", "songPath", "title", "artist", "bpm", "bpmConfidence",
            "bpmSegments", "risers", "beatOffsetSeconds", "loudnessLufs", "loudnessRangeLu",
            "peakDb", "dynamicRangeDb", "durationSeconds", "isLowConfidence", "quality",
            "drops", "parts", "timeline", "beats", "energy", "noteRate", "fastNoteRate",
            "speed", "beatStrength", "beatRegularity", "hasConstantBeat", "hasBeatAnalysis",
            "analysisPath", "analyzedUtc", "algorithmVersion", "lyricsUsedForParts"
        });

        schemas["SongAnalysisCacheEntry"] = Obj(new JObject
        {
            ["songPath"] = SString("Analyzed file path."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["fingerprint"] = SString("File fingerprint."),
            ["fileSizeBytes"] = SInt("File size in bytes.", format: "int64"),
            ["fileModifiedUtc"] = SDateTime("File modification time."),
            ["analyzedUtc"] = SDateTime("Analysis time."),
            ["algorithmVersion"] = SString("Analyzer algorithm version."),
            ["durationSeconds"] = SNumber("Duration in seconds."),
            ["bpm"] = SNumber("Global BPM estimate."),
            ["bpmConfidence"] = SNumber("BPM confidence (0..1).", minimum: 0, maximum: 1),
            ["beatOffsetSeconds"] = SNumber("Beat grid offset in seconds."),
            ["beatsDetected"] = SInt("Number of beats detected."),
            ["integratedLoudnessLufs"] = SNumber("Integrated loudness in LUFS."),
            ["loudnessRangeLu"] = SNumber("Loudness range in LU."),
            ["peakDb"] = SNumber("Peak level in dB."),
            ["averageRmsDb"] = SNumber("Average RMS level in dB."),
            ["dynamicRangeDb"] = SNumber("Dynamic range in dB."),
            ["isLowConfidence"] = SBool("True when confidence is low."),
            ["analysisPath"] = SString("Decoded analysis path."),
            ["lyricsUsedForParts"] = SBool("Whether timed lyrics refined sections."),
            ["quality"] = Ref("SongAnalysisQuality"),
            ["drops"] = SArray(Ref("SongAnalysisDrop"), "Detected drops."),
            ["parts"] = SArray(Ref("SongAnalysisPart"), "Detected sections."),
            ["timeline"] = SArray(Ref("SongAnalysisFrame"), "Timeline frames."),
            ["beats"] = SArray(Ref("SongAnalysisBeat"), "Detected beats."),
            ["energy"] = SNumber("Normalized energy (0..1).", minimum: 0, maximum: 1),
            ["noteRate"] = SNumber("Note rate."),
            ["fastNoteRate"] = SNumber("Fast note rate."),
            ["speed"] = SNumber("Perceived speed (0..1).", minimum: 0, maximum: 1),
            ["beatStrength"] = SNumber("Beat strength (0..1).", minimum: 0, maximum: 1),
            ["beatRegularity"] = SNumber("Beat regularity (0..1).", minimum: 0, maximum: 1),
            ["hasConstantBeat"] = SBool("Whether a constant beat exists."),
            ["hasBeatAnalysis"] = SBool("Whether beat analysis is included."),
            ["bpmSegments"] = SArray(Ref("SongAnalysisBpmSegment"), "Timed local tempo windows."),
            ["risers"] = SArray(Ref("SongAnalysisRiser"), "Detected risers."),
            ["displayBpm"] = SString("Formatted BPM (for example '128'), or an em dash when unknown."),
            ["displayLoudness"] = SString("Formatted loudness (for example '−8.5 LUFS'), or an em dash when unknown.")
        }, "Raw cached SongAnalysis entry returned by /api/v1/analysis/cache (note integratedLoudnessLufs instead of loudnessLufs).");

        schemas["SongAnalysisCacheResponse"] = Obj(new JObject
        {
            ["analyses"] = SArray(Ref("SongAnalysisCacheEntry"), "All current-algorithm cached analyses.")
        }, "Cached analyses response.", required: new[] { "analyses" });

        schemas["SongAnalysisRequest"] = Obj(new JObject
        {
            ["songId"] = SString("Library song id (alias: id)."),
            ["songPath"] = SString("Audio file path (aliases: path, filePath)."),
            ["analysisKey"] = SString("Analysis cache key from a previous result."),
            ["title"] = SString("Optional title override when analysing by path."),
            ["artist"] = SString("Optional artist override when analysing by path."),
            ["force"] = SBool("Re-analyze even when a fresh cached result exists (default false).", @default: false)
        }, "Analyse-song body. Provide songId, songPath or analysisKey, or have a track playing.");

        schemas["AnalysisCacheClearResponse"] = Obj(new JObject
        {
            ["success"] = SBool("Always true."),
            ["removed"] = SInt("Number of cache entries removed.")
        }, "Analysis cache clear result.", required: new[] { "success", "removed" });

        schemas["StartLibraryAnalysisRequest"] = Obj(new JObject
        {
            ["force"] = SBool("Re-analyze songs even when a current analysis exists (default false).", @default: false)
        }, "Start library analysis body.");

        // ── Karaoke ──────────────────────────────────────────────────
        schemas["KaraokeVersion"] = Obj(new JObject
        {
            ["sourcePath"] = SString("Original audio file path."),
            ["karaokePath"] = SString("Generated instrumental/karaoke file path."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["version"] = SString("Separator/algorithm version string."),
            ["sourceSize"] = SInt("Source file size in bytes.", format: "int64"),
            ["sourceModifiedUtc"] = SDateTime("Source file modification time."),
            ["createdUtc"] = SDateTime("Generation time."),
            ["sampleRate"] = SInt("Output sample rate in Hz."),
            ["separator"] = SEnum("Separator that generated the file.", "spectral", "ai"),
            ["modelId"] = SString("AI model id, or empty string for spectral separation."),
            ["modelName"] = SString("AI model display name, or empty string."),
            ["modelVersion"] = SString("AI model version, or empty string."),
            ["modelSizeBytes"] = SInt("AI model size in bytes.", format: "int64"),
            ["instrumentalStemIndex"] = SInt("Instrumental stem index (-1 for default/spectral)."),
            ["generationSeconds"] = SNumber("Generation duration in seconds."),
            ["fallbackFromAi"] = SBool("True when AI failed and the spectral separator was used."),
            ["fallbackModelId"] = SString("AI model id that failed before fallback, or empty string."),
            ["aiError"] = SString("AI error message, or empty string.")
        }, "Linked karaoke version metadata.");

        schemas["KaraokeVersionsResponse"] = Obj(new JObject
        {
            ["versions"] = SArray(Ref("KaraokeVersion"), "All linked karaoke versions.")
        }, "Karaoke version list.", required: new[] { "versions" });

        schemas["KaraokeGenerateRequest"] = Obj(new JObject
        {
            ["songId"] = SString("Library song id (alias: id)."),
            ["songPath"] = SString("Audio file path (aliases: path, filePath)."),
            ["force"] = SBool("Regenerate even when a current version exists (default false).", @default: false)
        }, "Generate-karaoke body. Provide songId or songPath.");

        schemas["KaraokeGenerationResponse"] = Obj(new JObject
        {
            ["success"] = SBool("Always true on success."),
            ["sourcePath"] = SString("Original audio file path."),
            ["karaokePath"] = SString("Generated karaoke file path."),
            ["version"] = SString("Algorithm/model version string."),
            ["separator"] = SEnum("Separator used.", "spectral", "ai"),
            ["modelId"] = SString("AI model id, or empty string."),
            ["modelName"] = SString("AI model display name, or empty string."),
            ["instrumentalStemIndex"] = SInt("Instrumental stem index."),
            ["fallbackFromAi"] = SBool("True when spectral fallback was used."),
            ["generationSeconds"] = SNumber("Generation time in seconds."),
            ["createdUtc"] = SDateTime("Generation time.")
        }, "Karaoke generation result.", required: new[]
        {
            "success", "sourcePath", "karaokePath", "version", "separator", "modelId",
            "modelName", "instrumentalStemIndex", "fallbackFromAi", "generationSeconds", "createdUtc"
        });

        schemas["DeleteKaraokeResponse"] = Obj(new JObject
        {
            ["success"] = SBool("True when a linked karaoke file was deleted.")
        }, "Karaoke deletion result.", required: new[] { "success" });

        // ── Home feed ────────────────────────────────────────────────
        schemas["HomeRecommendedSong"] = Obj(new JObject
        {
            ["songId"] = SString("Library song id."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["album"] = SString("Album title."),
            ["genre"] = SString("Genre."),
            ["duration"] = SNumber("Duration in seconds."),
            ["durationDisplay"] = SString("Formatted duration."),
            ["thumbnail"] = SString("Artwork data URL, or null.", nullable: true),
            ["filePath"] = SString("Audio file path."),
            ["score"] = SNumber("Recommendation score."),
            ["reason"] = SString("Human-readable explanation."),
            ["signal"] = SEnum("Dominant recommendation signal.", "artist_affinity", "genre_affinity", "collaborative", "fresh_discovery", "recently_enjoyed")
        }, "Recommended library song.");

        schemas["HomeRecentlyPlayed"] = Obj(new JObject
        {
            ["songId"] = SString("Library song id."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["durationDisplay"] = SString("Formatted duration."),
            ["playedUtc"] = SDateTime("When it was played."),
            ["thumbnail"] = SString("Artwork data URL, or null.", nullable: true)
        }, "Recently played library song.");

        schemas["HomeNewlyAdded"] = Obj(new JObject
        {
            ["songId"] = SString("Library song id."),
            ["title"] = SString("Song title."),
            ["artist"] = SString("Song artist."),
            ["album"] = SString("Album title."),
            ["durationDisplay"] = SString("Formatted duration."),
            ["thumbnail"] = SString("Artwork data URL, or null.", nullable: true),
            ["filePath"] = SString("Audio file path."),
            ["dateAddedUtc"] = SDateTime("When added to the library."),
            ["playCount"] = SInt("Play count.")
        }, "Newly added library song.");

        schemas["HomeAlbum"] = Obj(new JObject
        {
            ["id"] = SString("Album id."),
            ["title"] = SString("Album title."),
            ["artist"] = SString("Album artist."),
            ["albumArtist"] = SString("Album artist tag."),
            ["year"] = SInt("Release year."),
            ["genre"] = SString("Genre."),
            ["artwork"] = SString("Artwork data URL, or null.", nullable: true),
            ["localTrackCount"] = SInt("Local track count."),
            ["missingTrackCount"] = SInt("Missing track count."),
            ["isComplete"] = SBool("Whether all tracks are present."),
            ["provider"] = SString("Metadata provider name, or empty string."),
            ["lastPlayedUtc"] = SDateTime("Last played time, or null.", nullable: true),
            ["dateAddedUtc"] = SDateTime("When the album was added."),
            ["score"] = SNumber("Recommendation score."),
            ["reason"] = SString("Recommendation reason.")
        }, "Album summary in the home feed.");

        schemas["HomeArtist"] = Obj(new JObject
        {
            ["id"] = SString("Artist id."),
            ["name"] = SString("Artist name."),
            ["sortName"] = SString("Sort name."),
            ["genre"] = SString("Genre."),
            ["country"] = SString("Country."),
            ["artwork"] = SString("Artwork data URL, or null.", nullable: true),
            ["localTrackCount"] = SInt("Local track count."),
            ["albumCount"] = SInt("Album count."),
            ["playCount"] = SInt("Play count."),
            ["provider"] = SString("Metadata provider name, or empty string."),
            ["lastPlayedUtc"] = SDateTime("Last played time, or null.", nullable: true),
            ["dateAddedUtc"] = SDateTime("When the artist was added."),
            ["score"] = SNumber("Recommendation score."),
            ["reason"] = SString("Recommendation reason.")
        }, "Artist summary in the home feed.");

        schemas["HomePlaylist"] = Obj(new JObject
        {
            ["id"] = SString("Playlist id (dynamic:* or user GUID)."),
            ["name"] = SString("Playlist name."),
            ["icon"] = SString("Font Awesome class, or empty string."),
            ["description"] = SString("Description (dynamic playlists only)."),
            ["songCount"] = SInt("Number of songs (dynamic playlists cap at 100)."),
            ["lastPlayedUtc"] = SDateTime("Last played time (null for dynamic/never-played).", nullable: true),
            ["thumbnail"] = SString("Playlist artwork data URL, or null.", nullable: true),
            ["isDynamic"] = SBool("True for built-in dynamic playlists.")
        }, "Playlist card in the home feed.");

        schemas["HomeFeedResponse"] = Obj(new JObject
        {
            ["playlists"] = SArray(Ref("HomePlaylist"), "Dynamic playlists and recently played/updated user playlists."),
            ["recommended"] = SArray(Ref("HomeRecommendedSong"), "Recommended library songs."),
            ["recommendedEnabled"] = SBool("Whether recommendations are enabled."),
            ["recentlyPlayed"] = SArray(Ref("HomeRecentlyPlayed"), "Recently played songs (one per song)."),
            ["newlyAdded"] = SArray(Ref("HomeNewlyAdded"), "Newest present library songs."),
            ["albums"] = SArray(Ref("HomeAlbum"), "Home albums."),
            ["recommendedAlbums"] = SArray(Ref("HomeAlbum"), "Recommended albums."),
            ["artists"] = SArray(Ref("HomeArtist"), "Home artists."),
            ["recommendedArtists"] = SArray(Ref("HomeArtist"), "Recommended artists."),
            ["stats"] = Obj(new JObject
            {
                ["totalSongs"] = SInt("Total library songs."),
                ["presentSongs"] = SInt("Present library songs."),
                ["totalPlaylists"] = SInt("User playlist count."),
                ["totalAlbums"] = SInt("Album count."),
                ["totalArtists"] = SInt("Artist count."),
                ["totalPlays"] = SInt("Play history entry count.")
            }, "Home feed totals.")
        }, "Home feed payload.", required: new[]
        {
            "playlists", "recommended", "recommendedEnabled", "recentlyPlayed", "newlyAdded",
            "albums", "recommendedAlbums", "artists", "recommendedArtists", "stats"
        });

        schemas["ThumbnailsRequest"] = Obj(new JObject
        {
            ["songIds"] = SArray(SString("Library song id."), "Library song ids to resolve (first 64 are used).", maxItems: 64)
        }, "Thumbnail lookup body.");

        schemas["ThumbnailsResponse"] = Obj(new JObject
        {
            ["thumbs"] = MapOf(SString("Artwork data URL (data:image/...;base64,...)."), "Map of song id to artwork data URL."),
            ["pending"] = SInt("Number of artwork conversions still queued.")
        }, "Resolved artwork data URLs.", required: new[] { "thumbs", "pending" });

        // ── Settings ─────────────────────────────────────────────────
        schemas["Settings"] = Obj(new JObject
        {
            ["address"] = SString("Companion server base URL."),
            ["fetchingTimer"] = SInt("Request poll interval in seconds (minimum 1)."),
            ["threads"] = SInt("Download worker thread count (minimum 1)."),
            ["autoEnqueue"] = SBool("Auto-enqueue approved requests."),
            ["requestUrl"] = SString("Public request page URL."),
            ["presentationFullscreen"] = SBool("Presentation window fullscreen flag."),
            ["normalizeVolume"] = SBool("Enable volume normalization."),
            ["equalizer"] = Ref("EqualizerConfiguration"),
            ["useCaptionLyricsFallback"] = SBool("Use YouTube captions when lyrics lookup fails."),
            ["enableAnnouncements"] = SBool("Enable announcements."),
            ["bearerToken"] = SString("Companion server bearer token."),
            ["defaultSorting"] = SString("Default request sorting."),
            ["defaultSubmitMethod"] = SEnum("Default request submission method.", "search", "url"),
            ["libraryScanFolders"] = SArray(SString("Absolute folder path."), "Library scan folders."),
            ["libraryAllowedExtensions"] = SArray(SString("Extension without dot."), "Allowed library file extensions."),
            ["libraryAutoScanOnStartup"] = SBool("Scan library on startup."),
            ["libraryAutoAddDownloads"] = SBool("Auto-add downloaded songs to the library."),
            ["operatingMode"] = SString("Operating mode (SongRequests or MusicPlayer)."),
            ["presentationZoom"] = SNumber("Presentation zoom (0.5..2.0).", minimum: 0.5, maximum: 2),
            ["libraryRemoveMissingOnScan"] = SBool("Remove missing files during scanning."),
            ["libraryRecommendationsEnabled"] = SBool("Enable library recommendations."),
            ["autoplayEnabled"] = SBool("Enable autoplay recommendations."),
            ["lyricsFontScale"] = SNumber("Lyrics font scale."),
            ["lyricsHidden"] = SBool("Hide lyrics panel."),
            ["audioSampleRate"] = SInt("Playback sample rate (0 = Auto/48 kHz, or 44100/48000/96000)."),
            ["audioOutputDeviceNumber"] = SInt("Audio output device number (-1 = system default)."),
            ["metadataProviderMusicBrainz"] = SBool("Enable MusicBrainz metadata provider."),
            ["metadataProviderITunes"] = SBool("Enable iTunes metadata provider."),
            ["metadataProviderDeezer"] = SBool("Enable Deezer metadata provider."),
            ["metadataProviderCoverArtArchive"] = SBool("Enable Cover Art Archive metadata provider."),
            ["metadataProviderAcoustId"] = SBool("Enable AcoustID metadata provider."),
            ["acoustIdApiKey"] = SString("AcoustID API key."),
            ["metadataProviderDiscogs"] = SBool("Enable Discogs metadata provider."),
            ["discogsToken"] = SString("Discogs token."),
            ["metadataProviderPriority"] = SArray(SString("Provider name."), "Metadata provider priority order."),
            ["logPlayback"] = SBool("Log playback to the companion server."),
            ["useNewUI"] = SBool("Use the new UI."),
            ["autoStart"] = SBool("Start with the OS session."),
            ["startMinimized"] = SBool("Start minimized."),
            ["minimizeToTray"] = SBool("Minimize to tray."),
            ["closeToTray"] = SBool("Close to tray."),
            ["traySupported"] = SBool("Read-only: whether tray is supported on this platform."),
            ["autoStartSupported"] = SBool("Read-only: whether OS autostart is supported."),
            ["isMobile"] = SBool("Read-only: whether running on Android/iOS."),
            ["selfUpdateSupported"] = SBool("Read-only: whether in-app updates are supported."),
            ["globalKeyboardShortcuts"] = SBool("Enable global keyboard shortcuts."),
            ["globalShortcutsSupported"] = SBool("Read-only: whether global shortcuts are supported."),
            ["registeredGlobalShortcuts"] = SInt("Read-only: number of registered global shortcuts."),
            ["toolPromptDismissed"] = SBool("Remember that the tool prompt was declined."),
            ["cookieBrowser"] = SString("Browser used for YouTube cookie import, or empty string."),
            ["autoGrabCookies"] = SBool("Automatically import cookies."),
            ["newLaunchExperience"] = SBool("Use the new launch experience."),
            ["systemMediaIntegration"] = SBool("Enable OS media session integration."),
            ["listenTogetherEnabled"] = SBool("Enable ListenTogether beta."),
            ["listenTogetherQualityKbps"] = SInt("ListenTogether stream quality in kbps (192/256/320/510)."),
            ["autoAnalyzeSongs"] = SBool("Analyze each track when it starts."),
            ["autoAnalyzeLibraryOnAdd"] = SBool("Analyze library songs when added."),
            ["autoAnalyzeLibraryOnAlgorithmUpdate"] = SBool("Re-analyze library after algorithm updates."),
            ["karaokeMode"] = SBool("Enable karaoke mode."),
            ["playKaraokeVersions"] = SBool("Play linked karaoke versions instead of originals."),
            ["enhancedVocalRemoval"] = SBool("Use local AI vocal separation when available."),
            ["aiVocalModelId"] = SString("Selected AI vocal model id."),
            ["aiDisclaimerAccepted"] = SBool("Whether the AI model disclaimer was accepted."),
            ["systemMediaSupported"] = SBool("Read-only: whether system media integration is supported."),
            ["systemMediaBackend"] = SString("Read-only: active system media backend name."),
            ["systemMediaActive"] = SBool("Read-only: whether system media session is active."),
            ["apiEnabled"] = SBool("Enable local HTTP/WebSocket API."),
            ["apiBindAddress"] = SString("API bind address (127.0.0.1 by default)."),
            ["apiPort"] = SInt("API TCP port (8730 by default)."),
            ["apiToken"] = SString("API bearer token; empty disables authentication."),
            ["mcpEnabled"] = SBool("Enable MCP server."),
            ["mcpBindAddress"] = SString("MCP bind address."),
            ["mcpPort"] = SInt("MCP TCP port (8731 by default)."),
            ["mcpToken"] = SString("MCP bearer token; empty disables authentication."),
            ["integrationStatus"] = Ref("IntegrationStatus")
        }, "Full application configuration returned by /api/v1/settings.");

        schemas["SettingsUpdateBody"] = new JObject
        {
            ["description"] = "Either a partial Settings object or { \"settings\": { ... } }.",
            ["anyOf"] = new JArray(
                Ref("Settings"),
                Obj(new JObject
                {
                    ["settings"] = Ref("Settings")
                }, "Settings wrapper.", required: new[] { "settings" }))
        };

        // ── Soundboard / announcement / Music Share ──────────────────
        schemas["SoundboardPage"] = Obj(new JObject
        {
            ["index"] = SInt("Zero-based page index."),
            ["id"] = SString("Page id."),
            ["name"] = SString("Page name."),
            ["columns"] = SInt("Grid columns (1..12)."),
            ["rows"] = SInt("Grid rows (1..12).")
        }, "Soundboard page summary.");

        schemas["SoundboardMidiMapping"] = Obj(new JObject
        {
            ["channel"] = SInt("MIDI channel (1..16)."),
            ["note"] = SInt("MIDI note number (0..127)."),
            ["messageType"] = SString("MIDI message type (for example NoteOn or ControlChange)."),
            ["velocityPressed"] = SInt("Velocity sent when pressed."),
            ["velocityUnpressed"] = SInt("Velocity sent when released.")
        }, "MIDI mapping on a soundboard button.");

        schemas["SoundboardButton"] = Obj(new JObject
        {
            ["index"] = SInt("Linear button index."),
            ["row"] = SInt("Grid row."),
            ["col"] = SInt("Grid column."),
            ["name"] = SString("Button label."),
            ["icon"] = SString("Emoji or icon."),
            ["color"] = SString("Hex colour (for example #2A2A2A)."),
            ["length"] = SNumber("Audio length in seconds."),
            ["volume"] = SNumber("Button volume (0..3)."),
            ["repeatMode"] = SString("Repeat mode: none, loop or repeat-n."),
            ["fadeIn"] = SBool("Fade in on play."),
            ["fadeOut"] = SBool("Fade out on stop."),
            ["soundFile"] = SString("File name inside the soundboard folder, or empty."),
            ["isEmpty"] = SBool("True when no sound file is assigned."),
            ["customOutputDeviceNumber"] = SInt("Per-button output device number, or null for global.", nullable: true),
            ["midi"] = NullableRef("SoundboardMidiMapping", "MIDI mapping, or null."),
            ["shortcut"] = NullableRef("SoundboardShortcut", "Keyboard shortcut, or null.")
        }, "One soundboard button.");

        schemas["SoundboardShortcut"] = Obj(new JObject
        {
            ["enabled"] = SBool("Whether the shortcut is enabled."),
            ["gesture"] = SString("Shortcut gesture.")
        }, "Keyboard shortcut binding.");

        schemas["SoundboardState"] = Obj(new JObject
        {
            ["pages"] = SArray(Ref("SoundboardPage"), "All pages."),
            ["currentPageIndex"] = SInt("Current page index."),
            ["currentPage"] = Obj(new JObject
            {
                ["id"] = SString("Page id."),
                ["name"] = SString("Page name."),
                ["columns"] = SInt("Grid columns."),
                ["rows"] = SInt("Grid rows.")
            }, "Current page summary."),
            ["buttons"] = SArray(Ref("SoundboardButton"), "Buttons on the current page."),
            ["masterVolume"] = SNumber("Master volume (0..3)."),
            ["outputDeviceNumber"] = SInt("Global output device number (-1 = default)."),
            ["audioDevices"] = SArray(Ref("AudioDevice"), "Available output devices."),
            ["midiEnabled"] = SBool("Whether MIDI control is enabled."),
            ["midiInputDevice"] = SInt("Selected MIDI input device number."),
            ["midiOutputDevice"] = SInt("Selected MIDI output device number."),
            ["midiInputs"] = SArray(Ref("AudioDevice"), "Available MIDI input devices."),
            ["midiOutputs"] = SArray(Ref("AudioDevice"), "Available MIDI output devices."),
            ["emptyFeedbackVelocity"] = SInt("MIDI velocity feedback for empty buttons."),
            ["keyboardShortcuts"] = Obj(new JObject
            {
                ["stopAll"] = Ref("SoundboardShortcut"),
                ["volumeUp"] = Ref("SoundboardShortcut"),
                ["volumeDown"] = Ref("SoundboardShortcut"),
                ["nextPage"] = Ref("SoundboardShortcut"),
                ["previousPage"] = Ref("SoundboardShortcut")
            }, "Global soundboard shortcuts."),
            ["supportedFormats"] = SArray(SString("File extension."), "Supported audio formats."),
            ["isAssignMode"] = SBool("Whether MIDI learn mode is active.")
        }, "Soundboard state.", required: new[]
        {
            "pages", "currentPageIndex", "currentPage", "buttons", "masterVolume",
            "outputDeviceNumber", "audioDevices", "midiEnabled", "midiInputDevice",
            "midiOutputDevice", "midiInputs", "midiOutputs", "emptyFeedbackVelocity",
            "keyboardShortcuts", "supportedFormats", "isAssignMode"
        });

        schemas["SoundboardActionRequest"] = Obj(new JObject
        {
            ["row"] = SInt("Button row (play, browse-file, update-button, delete-button, clear-midi)."),
            ["col"] = SInt("Button column."),
            ["value"] = SNumber("Master volume (set-master-volume; 0..3)."),
            ["deviceNumber"] = SInt("Output device number (set-output-device)."),
            ["index"] = SInt("Page index or delta (set-page, delete-page, rename-page, move-page)."),
            ["delta"] = SInt("Page step delta (step-page, move-page)."),
            ["name"] = SString("Page or button name."),
            ["icon"] = SString("Button icon/emoji."),
            ["color"] = SString("Button hex colour."),
            ["soundFile"] = SString("Button sound file name."),
            ["repeatMode"] = SString("Button repeat mode."),
            ["fadeIn"] = SBool("Button fade-in flag."),
            ["fadeOut"] = SBool("Button fade-out flag."),
            ["customOutputDeviceNumber"] = SInt("Button output device number, or null.", nullable: true),
            ["shortcutEnabled"] = SBool("Button shortcut enabled flag."),
            ["shortcutGesture"] = SString("Button shortcut gesture."),
            ["columns"] = SInt("Grid columns (1..12)."),
            ["rows"] = SInt("Grid rows (1..12)."),
            ["enabled"] = SBool("MIDI/assign-mode toggle."),
            ["inputDevice"] = SInt("MIDI input device number."),
            ["outputDevice"] = SInt("MIDI output device number."),
            ["mapping"] = Obj(new JObject
            {
                ["channel"] = SInt("MIDI channel."),
                ["note"] = SInt("MIDI note."),
                ["messageType"] = SString("MIDI message type."),
                ["velocityPressed"] = SInt("Pressed velocity."),
                ["velocityUnpressed"] = SInt("Released velocity.")
            }, "MIDI mapping body; null clears the mapping.", nullable: true),
            ["velocity"] = SInt("Empty-button feedback velocity (0..127)."),
            ["shortcuts"] = FreeObject("Keyboard shortcut map keyed by action (stopAll, volumeUp, volumeDown, nextPage, previousPage)."),
            ["url"] = SString("YouTube URL for import-youtube.")
        }, "Soundboard action body. Fields depend on the action; see the action list.");

        schemas["SoundboardActionResult"] = Obj(new JObject
        {
            ["success"] = SBool("True on success."),
            ["masterVolume"] = SNumber("Updated master volume (set-master-volume)."),
            ["currentPageIndex"] = SInt("Current page index (step-page/move-page)."),
            ["isAssignMode"] = SBool("Assign-mode flag (set-assign-mode/start-midi-assign)."),
            ["fileName"] = SString("Imported/copied file name (browse-file/import-youtube)."),
            ["duration"] = SNumber("Audio duration in seconds (browse-file/import-youtube)."),
            ["name"] = SString("Suggested button name (browse-file/import-youtube)."),
            ["cancelled"] = SBool("True when the file picker was cancelled (browse-file).")
        }, "Soundboard action result.");
        schemas["SoundboardActionResult"]!["anyOf"] = new JArray(
            new JObject { ["required"] = new JArray("success") },
            new JObject { ["required"] = new JArray("cancelled") });

        schemas["AnnouncementState"] = Obj(new JObject
        {
            ["isActive"] = SBool("Whether the announcement is live."),
            ["state"] = SEnum("Announcement state.", "idle", "preparing", "live"),
            ["text"] = SString("Status text."),
            ["dimDb"] = SNumber("Music ducking depth in dB (0..50)."),
            ["playSound"] = SBool("Whether the pre-announcement chime plays."),
            ["pushToTalk"] = SBool("Whether push-to-talk mode is enabled.")
        }, "Announcement state.", required: new[] { "isActive", "state", "text", "dimDb", "playSound", "pushToTalk" });

        schemas["AnnouncementActionRequest"] = Obj(new JObject
        {
            ["value"] = SNumber("Ducking depth in dB for set-dim-db (0..50, default 20).", minimum: 0, maximum: 50),
            ["enabled"] = SBool("Toggle value for set-play-sound / set-push-to-talk.")
        }, "Announcement action body.");

        schemas["MusicShareStatus"] = Obj(new JObject
        {
            ["sharing"] = SBool("Whether this instance is hosting."),
            ["receiving"] = SBool("Whether this instance is receiving."),
            ["metadataOnly"] = SBool("Whether the session shares metadata only."),
            ["sessionId"] = SString("Active 6-digit session id, or null.", nullable: true),
            ["status"] = SEnum("Service status.", "idle", "connecting", "connected", "streaming", "buffering", "error", "disconnected"),
            ["elapsed"] = SNumber("Seconds since hosting started."),
            ["bytesSent"] = SInt("Bytes of audio sent.", format: "int64"),
            ["receiveVolume"] = SNumber("Receive volume (0..1).", minimum: 0, maximum: 1)
        }, "Music Share status.", required: new[]
        {
            "sharing", "receiving", "metadataOnly", "sessionId", "status", "elapsed",
            "bytesSent", "receiveVolume"
        });

        schemas["MusicShareActionRequest"] = Obj(new JObject
        {
            ["metadataOnly"] = SBool("For start: share metadata only (default true).", @default: true),
            ["sessionId"] = SString("For connect: 6-digit session code.", pattern: "^[0-9]{6}$", minLength: 6, maxLength: 6),
            ["receiveAudio"] = SBool("For connect: also receive audio (default true).", @default: true),
            ["value"] = SNumber("For set-volume: receive volume (0..1, default 1).", minimum: 0, maximum: 1)
        }, "Music Share action body.");

        schemas["MusicShareActionResult"] = Obj(new JObject
        {
            ["success"] = SBool("True on success."),
            ["sessionId"] = SString("Session id returned by start/connect."),
            ["metadataOnly"] = SBool("Whether metadata-only mode is active (start)."),
            ["volume"] = SNumber("Applied receive volume (set-volume).", minimum: 0, maximum: 1)
        }, "Music Share action result.", required: new[] { "success" });

        // ── Search / lyrics ──────────────────────────────────────────
        schemas["YoutubeSearchResult"] = Obj(new JObject
        {
            ["videoId"] = SString("YouTube video id."),
            ["title"] = SString("Video title."),
            ["author"] = SString("Channel name."),
            ["duration"] = SString("Duration as a formatted string (for example 00:03:33), or empty when unknown.")
        }, "One YouTube search result.", required: new[] { "videoId", "title", "author", "duration" });

        schemas["YoutubeSearchResponse"] = Obj(new JObject
        {
            ["results"] = SArray(Ref("YoutubeSearchResult"), "Top search results.")
        }, "YouTube search results.", required: new[] { "results" });

        schemas["LyricsResponse"] = Obj(new JObject
        {
            ["lyrics"] = SString("Lyrics text (may be empty)."),
            ["title"] = SString("Video title when known."),
            ["artist"] = SString("Channel/artist when known."),
            ["cached"] = SBool("True when the response came from the local video-data cache."),
            ["source"] = SEnum("Lyrics source when a description/subtitle fallback was used.", "subtitles")
        }, "Lyrics lookup response.", required: new[] { "lyrics" });

        // ── Requests / bodies shared across routes ───────────────────
        schemas["SeekRequest"] = Obj(new JObject
        {
            ["position"] = SNumber("Normalized seek position (0..1).", minimum: 0, maximum: 1)
        }, "Seek body.");

        schemas["VolumeRequest"] = Obj(new JObject
        {
            ["value"] = SNumber("Volume (0..1).", minimum: 0, maximum: 1)
        }, "Volume body.");

        schemas["CrossfadeRequest"] = Obj(new JObject
        {
            ["value"] = SNumber("Crossfade duration in seconds (0 or positive).", minimum: 0)
        }, "Crossfade body.");

        schemas["QueueRequest"] = Obj(new JObject
        {
            ["ytid"] = SString("YouTube video id to queue immediately."),
            ["songId"] = SString("Library song id to queue."),
            ["videoUrl"] = SString("YouTube URL to download, import into the library, then play/queue.", format: "uri"),
            ["videoId"] = SString("YouTube video id accepted by downloadAndPlayYouTube directly."),
            ["action"] = SEnum("For videoUrl: play, playNext or queue (default play).", "play", "playNext", "queue"),
            ["title"] = SString("Optional title metadata for videoUrl download."),
            ["author"] = SString("Optional artist metadata for videoUrl download.")
        }, "Queue body. Provide ytid, songId or videoUrl.");
        schemas["QueueRequest"]!["anyOf"] = new JArray(
            new JObject { ["required"] = new JArray("ytid") },
            new JObject { ["required"] = new JArray("songId") },
            new JObject { ["required"] = new JArray("videoUrl") },
            new JObject { ["required"] = new JArray("videoId") });

        schemas["QueueAddResponse"] = Obj(new JObject
        {
            ["success"] = SBool("True on success."),
            ["songId"] = SString("Imported library song id (videoUrl/videoId path)."),
            ["action"] = SEnum("Action performed by download path.", "play", "playNext", "queue")
        }, "Queue mutation result.", required: new[] { "success" });

        return schemas;
    }

    private static JObject BuildWebSocketExtension() => new()
    {
        ["path"] = "/api/v1/ws",
        ["protocol"] = "JSON text frames (UTF-8)",
        ["authentication"] = "Optional token via '?token=<token>' (or '?access_token=<token>') or Authorization/X-Api-Token header.",
        ["events"] = new JArray(AppIntegrationServer.KnownEvents),
        ["clientRequest"] = new JObject
        {
            ["type"] = "request",
            ["id"] = "1",
            ["method"] = "getLibrarySongs",
            ["params"] = new JObject { ["page"] = 1, ["pageSize"] = 25 }
        },
        ["clientMessageTypes"] = new JArray(
            new JObject { ["type"] = "request", ["description"] = "Run a command: { id, method, params? }." },
            new JObject { ["type"] = "command", ["description"] = "Alias of request." },
            new JObject { ["type"] = "subscribe", ["description"] = "Subscribe to event names: { events: [string] }; ['*'] restores all events." },
            new JObject { ["type"] = "unsubscribe", ["description"] = "Unsubscribe from event names: { events: [string] }." },
            new JObject { ["type"] = "status", ["description"] = "Request a full status snapshot response." },
            new JObject { ["type"] = "ping", ["description"] = "Liveness ping; server replies with pong." }),
        ["serverMessageTypes"] = new JArray(
            new JObject { ["type"] = "hello", ["fields"] = new JArray("version", "protocol", "status", "sentUtc") },
            new JObject { ["type"] = "response", ["fields"] = new JArray("id", "result") },
            new JObject { ["type"] = "event", ["fields"] = new JArray("event", "eventName", "data", "sentUtc") },
            new JObject { ["type"] = "pong", ["fields"] = new JArray("utcNow") },
            new JObject { ["type"] = "error", ["fields"] = new JArray("id", "error") })
    };

    private static JObject BuildPaths()
    {
        var paths = new JObject();

        paths["/"] = new JObject { ["get"] = Op("Short API index", "Status", responseSchema: Ref("ApiIndexResponse")) };
        paths["/api"] = new JObject { ["get"] = Op("Short API index (alias)", "Status", responseSchema: Ref("ApiIndexResponse")) };
        paths["/api/v1"] = new JObject { ["get"] = Op("Short API index (alias)", "Status", responseSchema: Ref("ApiIndexResponse")) };
        paths["/health"] = new JObject
        {
            ["get"] = Op("Liveness probe (no authentication)", "Status",
                responseSchema: Ref("HealthResponse"), auth: false, badRequest: false)
        };
        paths["/openapi.json"] = new JObject
        {
            ["get"] = Op("This OpenAPI 3.0 document", "Integration", responseSchema: FreeObject("OpenAPI 3.0.3 document."))
        };
        paths["/api/v1/openapi.json"] = new JObject
        {
            ["get"] = Op("This OpenAPI 3.0 document (alias)", "Integration", responseSchema: FreeObject("OpenAPI 3.0.3 document."))
        };
        paths["/api/v1/capabilities"] = new JObject
        {
            ["get"] = Op("Every command, parameter and event", "Integration", responseSchema: Ref("CapabilitiesResponse"))
        };
        paths["/api/v1/version"] = new JObject
        {
            ["get"] = Op("Application version", "Status", responseSchema: Ref("VersionResponse"))
        };
        paths["/api/v1/status"] = new JObject
        {
            ["get"] = Op("Full application and server status", "Status", responseSchema: Ref("StatusResponse"))
        };

        // ── Songs ────────────────────────────────────────────────────
        var songQueryParams = Params(
            QueryParam("q", SString(), "Free-text search over title, artist, album, genre, submit message and id."),
            QueryParam("query", SString(), "Alias for q."),
            QueryParam("source", SEnum(null, "all", "sendinlist", "library"), "Source filter (default all).", @default: "all"),
            QueryParam("from", SEnum(null, "all", "sendinlist", "library"), "Alias for source."),
            QueryParam("limit", SInt(minimum: 1, maximum: 1000), "Maximum results (1..1000, default 100).", @default: 100),
            QueryParam("offset", SInt(minimum: 0), "Result offset (default 0).", @default: 0),
            QueryParam("refresh", SBool(), "Bypass the 5-second send-in cache."),
            QueryParam("artwork", SBool(), "Include library artwork as data URLs."));

        paths["/api/v1/songs"] = new JObject
        {
            ["get"] = Op("Search send-in-list and/or library songs", "Songs", songQueryParams,
                responseSchema: Ref("SongSearchResponse"))
        };
        paths["/api/v1/search"] = new JObject
        {
            ["get"] = Op("Search both song sources (alias of /songs?source=all)", "Songs", Params(
                QueryParam("q", SString(), "Free-text search over title, artist, album, genre, submit message and id."),
                QueryParam("query", SString(), "Alias for q."),
                QueryParam("limit", SInt(minimum: 1, maximum: 1000), "Maximum results (1..1000, default 100).", @default: 100),
                QueryParam("offset", SInt(minimum: 0), "Result offset (default 0).", @default: 0),
                QueryParam("refresh", SBool(), "Bypass the 5-second send-in cache."),
                QueryParam("artwork", SBool(), "Include library artwork as data URLs.")),
                responseSchema: Ref("SongSearchResponse"))
        };
        paths["/api/v1/songs/{source}/{id}"] = new JObject
        {
            ["get"] = Op("Read one song by source and id", "Songs", Params(
                PathParam("source", SEnum(null, "all", "sendinlist", "library"), "Source (sendinlist or library; aliases sendin/requests/request and local; other values act as all)."),
                PathParam("id", SString(), "YouTube video id (sendinlist) or library song id (library)."),
                QueryParam("artwork", SBool(), "Include library artwork as a data URL."),
                QueryParam("refresh", SBool(), "Bypass the send-in cache when source is sendinlist.")),
                responseSchema: OneOf("SendinSong or LibrarySong.", Ref("SendinSong"), Ref("LibrarySong")),
                notFound: true)
        };

        paths["/api/v1/requests"] = new JObject
        {
            ["get"] = Op("Send-in list with metadata and approval state", "Requests", Params(
                QueryParam("q", SString(), "Filter over title, artist, message and id."),
                QueryParam("query", SString(), "Alias for q."),
                QueryParam("limit", SInt(minimum: 1, maximum: 1000), "Maximum results (default 100).", @default: 100),
                QueryParam("offset", SInt(minimum: 0), "Result offset (default 0).", @default: 0),
                QueryParam("refresh", SBool(), "Bypass the send-in cache."),
                QueryParam("artwork", SBool(), "Accepted for parity; send-in entries have no artwork data URL.")),
                responseSchema: Ref("RequestsResponse"))
        };
        paths["/api/v1/blacklist"] = new JObject
        {
            ["get"] = Op("Server blacklist with cached metadata", "Requests", Params(
                QueryParam("refresh", SBool(), "Accepted for compatibility; the blacklist is fetched from the companion server on every call.")),
                responseSchema: Ref("BlacklistResponse"))
        };
        paths["/api/v1/bad-words"] = new JObject
        {
            ["get"] = Op("List blocked words", "Requests", responseSchema: Ref("BadWordsResponse")),
            ["post"] = Op("Add a blocked word", "Requests", requestBody: Body(Ref("WordRequest")),
                responseSchema: Ref("CommandExternalResult")),
            ["delete"] = Op("Remove a blocked word", "Requests", requestBody: Body(Ref("WordRequest")),
                responseSchema: Ref("CommandExternalResult"))
        };
        paths["/api/v1/sendin"] = new JObject
        {
            ["get"] = Op("Read the server send-in permission", "Requests", responseSchema: Ref("SendinStatusResponse")),
            ["post"] = Op("Toggle the server send-in permission", "Requests",
                responseSchema: Ref("CommandExternalResult"))
        };

        // ── Playback ─────────────────────────────────────────────────
        paths["/api/v1/player"] = new JObject
        {
            ["get"] = Op("Current track, transport state, quality and lyrics status", "Playback",
                responseSchema: Ref("PlayerState"))
        };
        paths["/api/v1/player/play-pause"] = PostAction("Toggle playback", "Playback", responseSchema: Ref("ActionResult"));
        paths["/api/v1/player/next"] = PostAction("Skip to the next queue item", "Playback", responseSchema: Ref("ActionResult"));
        paths["/api/v1/player/previous"] = PostAction("Go to the previous queue item", "Playback", responseSchema: Ref("ActionResult"));
        paths["/api/v1/player/stop"] = PostAction("Stop playback", "Playback", responseSchema: Ref("ActionResult"));
        paths["/api/v1/player/repeat"] = PostAction("Toggle repeat", "Playback", responseSchema: Ref("ActionResult"));
        paths["/api/v1/player/seek"] = PostAction("Seek in the current track", "Playback",
            bodySchema: Ref("SeekRequest"), responseSchema: Ref("ActionResult"));
        paths["/api/v1/player/volume"] = PostAction("Set volume (0..1)", "Playback",
            bodySchema: Ref("VolumeRequest"), responseSchema: Ref("ActionResult"));
        paths["/api/v1/player/crossfade"] = PostAction("Set crossfade seconds", "Playback",
            bodySchema: Ref("CrossfadeRequest"), responseSchema: Ref("ActionResult"));

        paths["/api/v1/queue"] = new JObject
        {
            ["get"] = Op("Read play and playlist queues", "Queue", responseSchema: Ref("QueueState")),
            ["post"] = Op("Queue a song by ytid, songId or videoUrl", "Queue",
                requestBody: Body(Ref("QueueRequest")), responseSchema: Ref("QueueAddResponse")),
            ["delete"] = Op("Clear the upcoming play queue (keeps the current song)", "Queue",
                responseSchema: Ref("ActionResult"))
        };
        paths["/api/v1/queue/{index}"] = new JObject
        {
            ["delete"] = Op("Remove one play-queue item by index", "Queue", Params(
                PathParam("index", SInt(minimum: 0), "Zero-based play-queue index.")),
                responseSchema: Ref("ActionResult"))
        };
        paths["/api/v1/queue/shuffle"] = PostAction("Shuffle the play queue", "Queue", responseSchema: Ref("ActionResult"));

        paths["/api/v1/devices/audio"] = new JObject
        {
            ["get"] = Op("List audio output devices", "Playback", responseSchema: Ref("AudioDevicesResponse")),
            ["post"] = Op("Select an audio output device", "Playback",
                requestBody: Body(Ref("AudioDeviceRequest")), responseSchema: Ref("AudioDeviceSelectResponse"))
        };

        // ── Advanced audio ───────────────────────────────────────────
        var equalizerOps = new JObject
        {
            ["get"] = Op("Read the 10-band equalizer, presets and current curve", "Advanced Audio",
                responseSchema: Ref("EqualizerState")),
            ["put"] = Op("Apply equalizer enabled/preamp/preset/gains", "Advanced Audio",
                requestBody: Body(Ref("EqualizerUpdateRequest")), responseSchema: Ref("EqualizerState")),
            ["post"] = Op("Apply equalizer enabled/preamp/preset/gains (alias of PUT)", "Advanced Audio",
                requestBody: Body(Ref("EqualizerUpdateRequest")), responseSchema: Ref("EqualizerState")),
            ["patch"] = Op("Apply equalizer enabled/preamp/preset/gains (alias of PUT)", "Advanced Audio",
                requestBody: Body(Ref("EqualizerUpdateRequest")), responseSchema: Ref("EqualizerState"))
        };
        paths["/api/v1/equalizer"] = equalizerOps;
        paths["/api/v1/equalizer/presets"] = new JObject
        {
            ["get"] = Op("List factory and user equalizer presets (same payload as getEqualizer)", "Advanced Audio",
                responseSchema: Ref("EqualizerState")),
            ["post"] = Op("Save the current curve as a named preset", "Advanced Audio",
                requestBody: Body(Ref("PresetNameRequest")), responseSchema: Ref("EqualizerState"))
        };
        paths["/api/v1/equalizer/presets/{name}"] = new JObject
        {
            ["delete"] = Op("Delete a user preset by name", "Advanced Audio", Params(
                PathParam("name", SString(), "URL-encoded preset name.")),
                responseSchema: Ref("EqualizerState"))
        };
        paths["/api/v1/equalizer/reset"] = PostAction("Reset and disable the equalizer", "Advanced Audio",
            responseSchema: Ref("EqualizerState"));

        paths["/api/v1/sleep-timer"] = new JObject
        {
            ["get"] = Op("Read sleep-timer state and remaining seconds", "Advanced Audio",
                responseSchema: Ref("SleepTimerState")),
            ["post"] = Op("Start the sleep timer", "Advanced Audio",
                requestBody: Body(Ref("StartSleepTimerRequest"), required: false), responseSchema: Ref("SleepTimerState")),
            ["delete"] = Op("Cancel the sleep timer and restore volume", "Advanced Audio",
                responseSchema: Ref("SleepTimerState"))
        };
        paths["/api/v1/sleep-timer/extend"] = PostAction("Extend the running sleep timer", "Advanced Audio",
            bodySchema: Ref("ExtendSleepTimerRequest"), responseSchema: Ref("SleepTimerState"));
        paths["/api/v1/sleep-timer/options"] = new JObject
        {
            ["post"] = Op("Change fade length or play-last-song-to-end", "Advanced Audio",
                requestBody: Body(Ref("SleepTimerOptionsRequest")), responseSchema: Ref("SleepTimerState")),
            ["put"] = Op("Change fade length or play-last-song-to-end (alias)", "Advanced Audio",
                requestBody: Body(Ref("SleepTimerOptionsRequest")), responseSchema: Ref("SleepTimerState"))
        };

        paths["/api/v1/analysis"] = new JObject
        {
            ["get"] = Op("Read a cached BPM/loudness/drop analysis", "Advanced Audio", AnalysisTargetParams(),
                responseSchema: NullableRef("SongAnalysisResult")),
            ["post"] = Op("Analyse a song (BPM, loudness, quality, drops, timeline)", "Advanced Audio",
                requestBody: Body(Ref("SongAnalysisRequest")), responseSchema: Ref("SongAnalysisResult"))
        };
        paths["/api/v1/analysis/cache"] = new JObject
        {
            ["get"] = Op("List every cached song analysis for the current algorithm version", "Advanced Audio",
                responseSchema: Ref("SongAnalysisCacheResponse")),
            ["delete"] = Op("Delete every cached song analysis", "Advanced Audio",
                responseSchema: Ref("AnalysisCacheClearResponse"))
        };
        paths["/api/v1/analysis/{key}"] = new JObject
        {
            ["get"] = Op("Read one cached analysis by key", "Advanced Audio", Params(
                PathParam("key", SString(), "Analysis key returned by POST /api/v1/analysis or /analysis/{key}.")),
                responseSchema: NullableRef("SongAnalysisResult"))
        };

        paths["/api/v1/library/analysis"] = new JObject
        {
            ["get"] = Op("Read background library analysis progress", "Advanced Audio",
                responseSchema: Ref("LibraryAnalysisStatus")),
            ["post"] = Op("Start background library analysis", "Advanced Audio",
                requestBody: Body(Ref("StartLibraryAnalysisRequest"), required: false),
                responseSchema: Ref("LibraryAnalysisStatus")),
            ["delete"] = Op("Stop background library analysis", "Advanced Audio",
                responseSchema: Ref("LibraryAnalysisStatus"))
        };

        paths["/api/v1/karaoke/generate"] = new JObject
        {
            ["post"] = Op("Generate a versioned instrumental/karaoke file (long-running)", "Karaoke",
                requestBody: Body(Ref("KaraokeGenerateRequest")), responseSchema: Ref("KaraokeGenerationResponse"))
        };
        paths["/api/v1/karaoke"] = new JObject
        {
            ["get"] = Op("Read the linked karaoke version for a song", "Karaoke", KaraokeParams(),
                responseSchema: NullableRef("KaraokeVersion")),
            ["delete"] = Op("Delete a linked karaoke file", "Karaoke", KaraokeParams(),
                responseSchema: Ref("DeleteKaraokeResponse"))
        };
        paths["/api/v1/karaoke/versions"] = new JObject
        {
            ["get"] = Op("List every linked karaoke version", "Karaoke", responseSchema: Ref("KaraokeVersionsResponse"))
        };

        // ── Library ──────────────────────────────────────────────────
        paths["/api/v1/library/songs"] = new JObject
        {
            ["get"] = Op("Page through library songs", "Library", Params(
                QueryParam("page", SInt(minimum: 1), "1-based page number (default 1).", @default: 1),
                QueryParam("pageSize", SInt(minimum: 1), "Page size (default 50).", @default: 50),
                QueryParam("sortBy", SEnum(null, "dateAdded", "title", "artist", "album", "duration", "playCount", "fileSize"), "Sort field (case-insensitive, default dateAdded).", @default: "dateAdded"),
                QueryParam("descending", SBool(), "Descending order (default true).", @default: true),
                QueryParam("filterMissing", SBool(), "Exclude songs whose files are missing."),
                QueryParam("filterDuplicates", SEnum(null, "all", "hash", "metadata", "none"), "Duplicate filter (default all).", @default: "all")),
                responseSchema: Ref("LibrarySongsResponse"))
        };
        paths["/api/v1/library/stats"] = new JObject
        {
            ["get"] = Op("Library totals, missing files and duplicates", "Library", responseSchema: Ref("LibraryStatsResponse"))
        };
        paths["/api/v1/library/status"] = new JObject
        {
            ["get"] = Op("Library scan status, folders and extensions", "Library", responseSchema: Ref("LibraryStatusResponse"))
        };
        paths["/api/v1/library/scan"] = new JObject
        {
            ["post"] = Op("Start a library scan (long-running)", "Library", responseSchema: Ref("LibraryScanResponse")),
            ["delete"] = Op("Cancel a running library scan", "Library", responseSchema: Ref("ActionResult"))
        };
        paths["/api/v1/library/home"] = new JObject
        {
            ["get"] = Op("Home feed: playlists, recommendations, history, albums and artists", "Library", Params(
                QueryParam("count", SInt(minimum: 1, maximum: 100), "Items per row (default 20, max 100).", @default: 20)),
                responseSchema: Ref("HomeFeedResponse"))
        };
        paths["/api/v1/library/thumbnails"] = new JObject
        {
            ["post"] = Op("Resolve artwork data URLs for library songs", "Library",
                requestBody: Body(Ref("ThumbnailsRequest")), responseSchema: Ref("ThumbnailsResponse"))
        };

        // ── Playlists ────────────────────────────────────────────────
        paths["/api/v1/playlists"] = new JObject
        {
            ["get"] = Op("List manual and dynamic playlists", "Playlists", responseSchema: Ref("PlaylistsResponse")),
            ["post"] = Op("Create a playlist (icon is a Font Awesome class such as fa-list)", "Playlists",
                requestBody: Body(Ref("CreatePlaylistRequest"), required: false),
                responseSchema: Ref("CreatePlaylistResponse"))
        };
        paths["/api/v1/playlists/{playlistId}"] = new JObject
        {
            ["get"] = Op("Read one playlist (includes icon and songs)", "Playlists", Params(PlaylistIdParam()),
                responseSchema: Ref("PlaylistDetail")),
            ["patch"] = Op("Rename a playlist or change its icon", "Playlists", Params(PlaylistIdParam()),
                requestBody: Body(Ref("UpdatePlaylistRequest"), required: false), responseSchema: Ref("ActionResult")),
            ["put"] = Op("Rename a playlist or change its icon (alias of PATCH)", "Playlists", Params(PlaylistIdParam()),
                requestBody: Body(Ref("UpdatePlaylistRequest"), required: false), responseSchema: Ref("ActionResult")),
            ["post"] = Op("Rename a playlist or change its icon (alias of PATCH)", "Playlists", Params(PlaylistIdParam()),
                requestBody: Body(Ref("UpdatePlaylistRequest"), required: false), responseSchema: Ref("ActionResult")),
            ["delete"] = Op("Delete a playlist", "Playlists", Params(PlaylistIdParam()),
                responseSchema: Ref("ActionResult"))
        };
        paths["/api/v1/playlists/{playlistId}/songs"] = new JObject
        {
            ["post"] = Op("Add a library song to a playlist", "Playlists", Params(PlaylistIdParam()),
                requestBody: Body(Ref("AddPlaylistSongRequest")), responseSchema: Ref("AddPlaylistSongResponse"))
        };
        paths["/api/v1/playlists/{playlistId}/entries/{entryId}"] = new JObject
        {
            ["delete"] = Op("Remove an entry from a playlist", "Playlists", Params(
                PlaylistIdParam(),
                PathParam("entryId", SString(), "Playlist entry id.")),
                responseSchema: Ref("ActionResult"))
        };
        paths["/api/v1/playlists/{playlistId}/play"] = new JObject
        {
            ["post"] = Op("Play a playlist now", "Playlists", Params(PlaylistIdParam()),
                responseSchema: Ref("PlaylistActionResult"))
        };
        paths["/api/v1/playlists/{playlistId}/queue"] = new JObject
        {
            ["post"] = Op("Append a playlist to the play queue", "Playlists", Params(PlaylistIdParam()),
                responseSchema: Ref("PlaylistActionResult"))
        };

        // ── History ──────────────────────────────────────────────────
        paths["/api/v1/history"] = new JObject
        {
            ["get"] = Op("Local play history", "History", Params(
                QueryParam("count", SInt(minimum: 1), "Maximum entries (default 50).", @default: 50)),
                responseSchema: Ref("HistoryResponse"))
        };
        paths["/api/v1/history/{entryId}"] = new JObject
        {
            ["delete"] = Op("Remove one local history entry", "History", Params(
                PathParam("entryId", SString(), "History entry id.")),
                responseSchema: Ref("ActionResult"))
        };
        paths["/api/v1/played-songs"] = new JObject
        {
            ["get"] = Op("Server played-songs history", "History", responseSchema: Ref("PlayedSongsResponse")),
            ["delete"] = Op("Clear the server played-songs history", "History",
                responseSchema: Ref("ClearPlayedSongsResponse"))
        };

        // ── Search / lyrics ──────────────────────────────────────────
        paths["/api/v1/youtube/search"] = new JObject
        {
            ["get"] = Op("Search YouTube", "Songs", Params(
                QueryParam("q", SString(), "Search query (alias: query). Required for a successful search."),
                QueryParam("query", SString(), "Alias for q.")),
                responseSchema: Ref("YoutubeSearchResponse"))
        };
        paths["/api/v1/lyrics"] = new JObject
        {
            ["get"] = Op("Lyrics for a video", "Songs", Params(
                QueryParam("videoId", SString(), "YouTube video id (required for a successful lookup)."),
                QueryParam("videoUrl", SString(), "Optional YouTube URL.")),
                responseSchema: Ref("LyricsResponse"))
        };

        // ── Settings ─────────────────────────────────────────────────
        paths["/api/v1/settings"] = new JObject
        {
            ["get"] = Op("Read the full configuration", "Settings", responseSchema: Ref("Settings")),
            ["put"] = Op("Update configuration values", "Settings",
                requestBody: Body(Ref("SettingsUpdateBody")), responseSchema: Ref("ActionResult")),
            ["patch"] = Op("Update configuration values", "Settings",
                requestBody: Body(Ref("SettingsUpdateBody")), responseSchema: Ref("ActionResult")),
            ["post"] = Op("Update configuration values (alias of PUT/PATCH)", "Settings",
                requestBody: Body(Ref("SettingsUpdateBody")), responseSchema: Ref("ActionResult"))
        };

        // ── Soundboard / announcement / Music Share ──────────────────
        paths["/api/v1/soundboard"] = new JObject
        {
            ["get"] = Op("Soundboard state (pages, buttons, volumes, MIDI)", "Soundboard",
                responseSchema: Ref("SoundboardState"))
        };
        paths["/api/v1/soundboard/{action}"] = new JObject
        {
            ["post"] = Op("Soundboard action (play, stop-all, set-page, set-master-volume, add-page, ...)", "Soundboard",
                Params(PathParam("action", SString(), "Action name: command name without the 'soundboard' prefix, in kebab-case (for example play, stop-all, set-page, set-master-volume, add-page, update-button, set-button-midi, import-youtube). Including get-state returns the full state.")),
                requestBody: Body(Ref("SoundboardActionRequest"), required: false),
                responseSchema: OneOf("SoundboardState for get-state, otherwise SoundboardActionResult.",
                    Ref("SoundboardState"), Ref("SoundboardActionResult")))
        };

        paths["/api/v1/announcement"] = new JObject
        {
            ["get"] = Op("Announcement state", "Announcement", responseSchema: Ref("AnnouncementState"))
        };
        paths["/api/v1/announcement/{action}"] = new JObject
        {
            ["post"] = Op("Announcement action (start, stop, press, release, set-dim-db, set-play-sound, set-push-to-talk, open, close, get-state)", "Announcement",
                Params(PathParam("action", SString(), "Action name: command name without the 'announcement' prefix, in kebab-case (start, stop, press, release, set-dim-db, set-play-sound, set-push-to-talk, open, close, get-state).")),
                requestBody: Body(Ref("AnnouncementActionRequest"), required: false),
                responseSchema: OneOf("AnnouncementState for open, otherwise ActionResult.",
                    Ref("AnnouncementState"), Ref("ActionResult")))
        };

        paths["/api/v1/musicshare"] = new JObject
        {
            ["get"] = Op("Music Share status", "Music Share", responseSchema: Ref("MusicShareStatus"))
        };
        paths["/api/v1/musicshare/{action}"] = new JObject
        {
            ["post"] = Op("Music Share action (start, stop, connect, disconnect, set-volume, get-status)", "Music Share",
                Params(PathParam("action", SString(), "Action name: command name without the 'musicShare' prefix, in kebab-case.")),
                requestBody: Body(Ref("MusicShareActionRequest"), required: false),
                responseSchema: OneOf("MusicShareStatus for get-status, otherwise MusicShareActionResult.",
                    Ref("MusicShareStatus"), Ref("MusicShareActionResult")))
        };

        // ── Generic commands ─────────────────────────────────────────
        paths["/api/v1/commands"] = new JObject
        {
            ["get"] = Op("Command catalogue", "Integration", responseSchema: Ref("CapabilitiesResponse")),
            ["post"] = Op("Execute a command from the catalogue", "Integration",
                requestBody: Body(Ref("CommandRequest")), responseSchema: FreeObject("Command result (shape depends on the command)."))
        };
        paths["/api/v1/commands/{command}"] = new JObject
        {
            ["post"] = Op("Execute any command by name", "Integration", Params(
                PathParam("command", SString(), "Command name from /api/v1/capabilities.")),
                requestBody: Body(FreeObject("Command arguments; { arguments: {...} }, { params: {...} } and a direct object are all accepted."), required: false),
                responseSchema: FreeObject("Command result (shape depends on the command)."))
        };

        return paths;
    }

    // ── Helpers ──────────────────────────────────────────────────────

    private static JObject PostAction(string summary, string tag, JToken? bodySchema = null, JToken? responseSchema = null)
        => new()
        {
            ["post"] = Op(summary, tag,
                requestBody: bodySchema == null ? null : Body(bodySchema),
                responseSchema: responseSchema ?? Ref("ActionResult"))
        };

    private static JObject Op(
        string summary,
        string tag,
        JArray? parameters = null,
        JObject? requestBody = null,
        JToken? responseSchema = null,
        bool auth = true,
        bool notFound = false,
        bool badRequest = true)
    {
        var operation = new JObject
        {
            ["summary"] = summary,
            ["tags"] = new JArray(tag),
            ["responses"] = new JObject()
        };
        var responses = (JObject)operation["responses"]!;
        responses["200"] = JsonResponse(responseSchema ?? FreeObject("Command result."));
        if (notFound) responses["404"] = ErrorResponse("Not found");
        if (badRequest) responses["400"] = ErrorResponse("Bad request (invalid JSON, missing parameter, or command error)");
        if (auth) responses["401"] = ErrorResponse("Unauthorized: missing or invalid API token");
        responses["500"] = ErrorResponse("Internal server error");
        responses["504"] = ErrorResponse("Request cancelled or timed out");
        if (!auth) operation["security"] = new JArray(new JObject());

        if (parameters != null) operation["parameters"] = parameters;
        if (requestBody != null) operation["requestBody"] = requestBody;
        return operation;
    }

    private static JObject Body(JToken schema, bool required = true, string? description = null)
    {
        var body = new JObject
        {
            ["required"] = required,
            ["content"] = new JObject
            {
                ["application/json"] = new JObject { ["schema"] = schema }
            }
        };
        if (description != null) body["description"] = description;
        return body;
    }

    private static JObject JsonResponse(JToken schema, string description = "Success")
        => new()
        {
            ["description"] = description,
            ["content"] = new JObject
            {
                ["application/json"] = new JObject { ["schema"] = schema }
            }
        };

    private static JObject ErrorResponse(string description) => JsonResponse(Ref("Error"), description);

    private static JArray Params(params JObject[] parameters)
    {
        var array = new JArray();
        foreach (var p in parameters) array.Add(p);
        return array;
    }

    private static JObject QueryParam(string name, JObject schema, string description, object? @default = null, bool required = false, bool deprecated = false)
    {
        if (@default != null) schema["default"] = JToken.FromObject(@default);
        var param = new JObject
        {
            ["name"] = name,
            ["in"] = "query",
            ["required"] = required,
            ["description"] = description,
            ["schema"] = schema
        };
        if (deprecated) param["deprecated"] = true;
        return param;
    }

    private static JObject PathParam(string name, JObject schema, string description) => new()
    {
        ["name"] = name,
        ["in"] = "path",
        ["required"] = true,
        ["description"] = description,
        ["schema"] = schema
    };

    private static JObject PlaylistIdParam()
        => PathParam("playlistId", SString(), "Playlist id (user GUID or dynamic:* id).");

    private static JArray AnalysisTargetParams() => Params(
        QueryParam("songId", SString(), "Library song id (alias: id)."),
        QueryParam("songPath", SString(), "Audio file path (aliases: path, filePath)."),
        QueryParam("analysisKey", SString(), "Analysis cache key."),
        QueryParam("title", SString(), "Optional title override."),
        QueryParam("artist", SString(), "Optional artist override."));

    private static JArray KaraokeParams() => Params(
        QueryParam("songId", SString(), "Library song id (alias: id)."),
        QueryParam("songPath", SString(), "Audio file path (aliases: path, filePath)."),
        QueryParam("title", SString(), "Optional title override."),
        QueryParam("artist", SString(), "Optional artist override."));

    // ── Schema builders ──────────────────────────────────────────────

    private static JObject SString(string? description = null, string? format = null, bool nullable = false, string? pattern = null, int? minLength = null, int? maxLength = null)
    {
        var s = new JObject { ["type"] = "string" };
        if (description != null) s["description"] = description;
        if (format != null) s["format"] = format;
        if (nullable) s["nullable"] = true;
        if (pattern != null) s["pattern"] = pattern;
        if (minLength.HasValue) s["minLength"] = minLength.Value;
        if (maxLength.HasValue) s["maxLength"] = maxLength.Value;
        return s;
    }

    private static JObject SEnum(string? description, params string[] values)
    {
        var s = SString(description);
        s["enum"] = new JArray(values);
        return s;
    }

    private static JObject SInt(string? description = null, bool nullable = false, int? minimum = null, int? maximum = null, int? @default = null, string? format = null)
    {
        var s = new JObject { ["type"] = "integer" };
        if (description != null) s["description"] = description;
        if (format != null) s["format"] = format;
        if (nullable) s["nullable"] = true;
        if (minimum.HasValue) s["minimum"] = minimum.Value;
        if (maximum.HasValue) s["maximum"] = maximum.Value;
        if (@default.HasValue) s["default"] = @default.Value;
        return s;
    }

    private static JObject SNumber(string? description = null, bool nullable = false, double? minimum = null, double? maximum = null, double? @default = null)
    {
        var s = new JObject { ["type"] = "number" };
        if (description != null) s["description"] = description;
        if (nullable) s["nullable"] = true;
        if (minimum.HasValue) s["minimum"] = minimum.Value;
        if (maximum.HasValue) s["maximum"] = maximum.Value;
        if (@default.HasValue) s["default"] = @default.Value;
        return s;
    }

    private static JObject SBool(string? description = null, bool nullable = false, bool? @default = null)
    {
        var s = new JObject { ["type"] = "boolean" };
        if (description != null) s["description"] = description;
        if (nullable) s["nullable"] = true;
        if (@default.HasValue) s["default"] = @default.Value;
        return s;
    }

    private static JObject SDateTime(string? description = null, bool nullable = false)
        => SString(description, "date-time", nullable);

    private static JObject SArray(JToken items, string? description = null, bool nullable = false, int? minItems = null, int? maxItems = null)
    {
        var s = new JObject
        {
            ["type"] = "array",
            ["items"] = items
        };
        if (description != null) s["description"] = description;
        if (nullable) s["nullable"] = true;
        if (minItems.HasValue) s["minItems"] = minItems.Value;
        if (maxItems.HasValue) s["maxItems"] = maxItems.Value;
        return s;
    }

    private static JObject Obj(JObject properties, string? description = null, string[]? required = null, bool nullable = false, bool allowAdditional = false)
    {
        var o = new JObject
        {
            ["type"] = "object",
            ["properties"] = properties
        };
        if (description != null) o["description"] = description;
        if (required is { Length: > 0 }) o["required"] = new JArray(required);
        if (nullable) o["nullable"] = true;
        if (allowAdditional) o["additionalProperties"] = true;
        return o;
    }

    private static JObject FreeObject(string? description = null)
    {
        var o = new JObject { ["type"] = "object", ["additionalProperties"] = true };
        if (description != null) o["description"] = description;
        return o;
    }

    private static JObject AnySchema(string description)
        => new() { ["description"] = description };

    private static JObject MapOf(JToken values, string? description = null)
    {
        var o = new JObject
        {
            ["type"] = "object",
            ["additionalProperties"] = values
        };
        if (description != null) o["description"] = description;
        return o;
    }

    private static JObject Ref(string schema) => new() { ["$ref"] = "#/components/schemas/" + schema };

    private static JObject NullableRef(string schema, string? description = null)
    {
        var o = new JObject
        {
            ["nullable"] = true,
            ["allOf"] = new JArray(Ref(schema))
        };
        if (description != null) o["description"] = description;
        return o;
    }

    private static JObject OneOf(string description, params JToken[] schemas)
        => new()
        {
            ["description"] = description,
            ["oneOf"] = new JArray(schemas)
        };

    private static JObject OneOf(params JToken[] schemas) => new() { ["oneOf"] = new JArray(schemas) };

    private static JObject Tag(string name, string description) => new()
    {
        ["name"] = name,
        ["description"] = description
    };
}
