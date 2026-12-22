using System;
using System.Collections.Generic;
using System.Linq;

namespace SongRequestDesktopV2Rewrite.Integration;

/// <summary>
/// One command exposed by the web-UI bridge and therefore by the local API and
/// MCP server. <see cref="Parameters"/> is documentation for the JSON properties
/// the command understands; it is not a validation schema.
/// </summary>
public sealed record CommandInfo(
    string Name,
    string Category,
    string Description,
    string[] Parameters,
    bool Dangerous = false);

/// <summary>
/// Machine-readable catalogue of every command the application accepts. The API
/// publishes it at <c>/api/v1/capabilities</c>, the MCP server exposes it through
/// the <c>get_capabilities</c> tool and <c>songrequest://capabilities</c>
/// resource, and <c>run_songrequest_command</c> accepts any name from it.
/// </summary>
public static class CommandCatalog
{
    private static readonly List<CommandInfo> Commands = Build();

    public static IReadOnlyList<CommandInfo> All => Commands;

    public static CommandInfo? Find(string? name) =>
        name == null
            ? null
            : Commands.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.Ordinal));

    public static IReadOnlyList<string> Names => Commands.Select(c => c.Name).ToArray();

    private static List<CommandInfo> Build()
    {
        var list = new List<CommandInfo>();

        void Add(string name, string category, string description, string[]? parameters = null, bool dangerous = false)
            => list.Add(new CommandInfo(name, category, description, parameters ?? Array.Empty<string>(), dangerous));

        // ── Windows and UI ────────────────────────────────────────────────
        Add("showMusicPlayer", "Windows", "Open the music player window or tab.", null);
        Add("closeMusicPlayer", "Windows", "Close the music player window or tab.", null);
        Add("showPlayerSettings", "Windows", "Open the music player's player settings tab.", null);
        Add("showPresentation", "Windows", "Open the presentation window.", null);
        Add("closePresentation", "Windows", "Close the presentation window.", null);
        Add("presentationReady", "Windows", "Tell the app the presentation page finished loading and push its current state.", null);
        Add("showVisualization", "Windows", "Open the audio visualization window.", null);
        Add("visualizationReady", "Windows", "Start/refresh the audio visualization stream after the page is ready.", null);
        Add("closeVisualization", "Windows", "Close the visualization window.", null);
        Add("showSoundboard", "Windows", "Open the soundboard window or tab.", null);
        Add("soundboardClose", "Windows", "Close the soundboard window or tab.", null);
        Add("setFullscreen", "Windows", "Enter or leave fullscreen for a named sub-window.", new[] { "window", "enabled" });
        Add("setOperatingMode", "Windows", "Switch the app's operating mode live.", new[] { "mode" }, true);
        Add("stageStatus", "Stage", "Read the mobile stage (LAN presentation + HDMI mirror) status.", null);
        Add("stageStart", "Stage", "Start the mobile stage presentation server and HDMI mirror.", null);
        Add("stageStop", "Stage", "Stop the mobile stage presentation server.", null);

        // ── Playback ──────────────────────────────────────────────────────
        Add("playPause", "Playback", "Toggle playback.", null);
        Add("skipNext", "Playback", "Play the next queue item.", null);
        Add("skipPrevious", "Playback", "Go back to the previous queue item.", null);
        Add("stop", "Playback", "Stop playback.", null);
        Add("seek", "Playback", "Seek within the current track (normalized 0..1).", new[] { "position" });
        Add("toggleRepeat", "Playback", "Toggle repeat mode.", null);
        Add("setVolume", "Playback", "Set the player volume (0..1).", new[] { "value" });
        Add("setCrossfade", "Playback", "Set the crossfade duration in seconds.", new[] { "value" });
        Add("getVolumeCrossfade", "Playback", "Read volume, crossfade and whether volume is controllable.", null);
        Add("getMusicAudioDevices", "Playback", "List audio output devices.", null);
        Add("setMusicOutputDevice", "Playback", "Select the music player's audio output device (-1 = system default).", new[] { "deviceNumber" });
        Add("saveLyricsSettings", "Playback", "Persist lyrics font scale and visibility.", new[] { "fontScale", "hidden" });
        Add("requestLyrics", "Playback", "Fetch and send lyrics for the current song.", null);
        Add("musicPlayerReady", "Playback", "Signal that the music player page is ready.", null);

        // ── Queue ─────────────────────────────────────────────────────────
        Add("shuffleQueue", "Queue", "Shuffle the play queue.", null);
        Add("clearQueue", "Queue", "Clear the upcoming play queue (keeps the currently playing song).", null);
        Add("removeQueueItem", "Queue", "Remove one play-queue item by index.", new[] { "index" });
        Add("moveQueueItem", "Queue", "Move a play-queue item.", new[] { "fromIndex", "toIndex" });
        Add("removePlaylistQueueItem", "Queue", "Remove one playlist-queue item by index.", new[] { "index" });
        Add("movePlaylistQueueItem", "Queue", "Move a playlist-queue item.", new[] { "fromIndex", "toIndex" });
        Add("removeAutoplayItem", "Queue", "Remove one autoplay recommendation by index.", new[] { "index" });
        Add("moveAutoplayItem", "Queue", "Move an autoplay recommendation.", new[] { "fromIndex", "toIndex" });
        Add("queueAutoplayItem", "Queue", "Add an autoplay recommendation to the play queue.", new[] { "index" });
        Add("playAutoplayItem", "Queue", "Play an autoplay recommendation now.", new[] { "index" });
        Add("setAutoplayEnabled", "Queue", "Enable or disable autoplay recommendations.", new[] { "enabled" });
        Add("clearPlaylistQueue", "Playlist", "Clear the playlist queue.", null);
        Add("queueSong", "Queue", "Queue a downloaded song by YouTube id.", new[] { "ytid" });
        Add("playNext", "Queue", "Insert a downloaded song after the current one.", new[] { "ytid" });
        Add("playLibrarySong", "Queue", "Play a library song now.", new[] { "songId" });
        Add("queueLibrarySong", "Queue", "Append a library song to the queue.", new[] { "songId" });
        Add("queueLibrarySongs", "Queue", "Append several library songs to the queue.", new[] { "songIds" });
        Add("playLibrarySongNext", "Queue", "Insert a library song after the current one.", new[] { "songId" });
        Add("downloadAndPlayYouTube", "Queue", "Download a YouTube video and play or queue it.", new[] { "videoId", "videoUrl", "action", "title", "author" });
        Add("downloadVideo", "Queue", "Download a YouTube video without queueing it.", new[] { "videoUrl" });
        Add("downloadAndProcess", "Queue", "Download a request and run a queue action on it.", new[] { "ytid", "action" });
        Add("isFileDownloaded", "Queue", "Check whether a YouTube video is already downloaded.", new[] { "ytid" });
        Add("addLocalFiles", "Queue", "Open the local-file picker and add the chosen files to the queue.", new[] { "mode" }, true);
        Add("importLibrary", "Library", "Open the platform picker and import music into the library.", new[] { "mode" }, true);

        // ── Requests and moderation ───────────────────────────────────────
        Add("fetchData", "Requests", "Refresh the request/send-in list and blacklist from the companion server.", null);
        Add("approve", "Requests", "Approve a request.", new[] { "ytid" });
        Add("unapprove", "Requests", "Withdraw approval from a request.", new[] { "ytid" });
        Add("delete", "Requests", "Delete a request.", new[] { "ytid" }, true);
        Add("blacklist", "Requests", "Add a video to the server blacklist.", new[] { "ytid" }, true);
        Add("unblacklist", "Requests", "Remove a video from the server blacklist.", new[] { "ytid" });
        Add("getBadWords", "Requests", "List the server's blocked words.", null);
        Add("addBadWord", "Requests", "Add a blocked word.", new[] { "word" });
        Add("deleteBadWord", "Requests", "Remove a blocked word.", new[] { "word" });
        Add("submitSong", "Requests", "Submit a song request to the companion server.", new[] { "videoId", "message" });
        Add("toggleSendin", "Requests", "Toggle whether the server accepts new song requests.", null);
        Add("getSendinStatus", "Requests", "Read the server's send-in permission.", null);
        Add("getLyrics", "YouTube", "Get lyrics for a video.", new[] { "videoId", "videoUrl" });
        Add("searchLyrics", "YouTube", "Search the lyrics provider.", new[] { "query" });
        Add("getThumbnail", "YouTube", "Get a video thumbnail as a data URL.", new[] { "videoId" });
        Add("searchYoutube", "YouTube", "Search YouTube.", new[] { "query" });

        // ── Library ───────────────────────────────────────────────────────
        Add("scanLibrary", "Library", "Scan all configured library folders.", null);
        Add("cancelLibraryScan", "Library", "Cancel a running library scan.", null);
        Add("getLibraryStatus", "Library", "Read library status and scan configuration.", null);
        Add("getLibrarySongs", "Library", "Page through library songs.", new[] { "page", "pageSize", "sortBy", "descending", "filterMissing", "filterDuplicates" });
        Add("searchLibrary", "Library", "Search library songs, artists, albums and playlists.", new[] { "query", "maxResults" });
        Add("getArtist", "Library", "Read an artist with local tracks, albums and cached provider metadata. Pass artistId, or songId to open the artist of a song.", new[] { "artistId", "songId", "refresh" });
        Add("playArtist", "Library", "Play an artist's local tracks in album/track order.", new[] { "artistId" });
        Add("shuffleArtist", "Library", "Shuffle an artist's local tracks into the queue and start playing.", new[] { "artistId" });
        Add("queueArtist", "Library", "Append an artist's local tracks to the queue.", new[] { "artistId" });
        Add("getAlbum", "Library", "Read an album with its tracks, provider metadata and missing-track markers. Pass albumId, or songId to open the album that contains a song.", new[] { "albumId", "songId", "refresh" });
        Add("playAlbum", "Library", "Play an album's local tracks in track order.", new[] { "albumId" });
        Add("shuffleAlbum", "Library", "Shuffle an album's local tracks into the queue and start playing.", new[] { "albumId" });
        Add("queueAlbum", "Library", "Append an album's local tracks to the queue.", new[] { "albumId" });
        Add("deleteLibrarySong", "Library", "Delete a library song.", new[] { "songId", "deleteFile" }, true);
        Add("updateLibrarySongMetadata", "Library", "Edit a library song's basic metadata.", new[] { "songId", "title", "artist", "album", "genre", "tags" });
        Add("openMetadataEditor", "Library", "Open the metadata editor for a library song.", new[] { "songId" });
        Add("closeMetadataEditor", "Library", "Close the metadata editor.", null);
        Add("getSongMetadata", "Library", "Read every editable field, lyrics and artwork for a library song.", new[] { "songId" });
        Add("saveSongMetadata", "Library", "Write metadata, lyrics and artwork to the file (or the library when the file cannot be written).", new[] { "songId", "title", "artist", "albumArtist", "album", "genre", "year", "track", "disc", "bpm", "comment", "composer", "lyricist", "conductor", "publisher", "copyright", "isrc", "grouping", "lyrics", "artworkDataUrl", "removeArtwork" }, true);
        Add("identifySongMetadata", "Library", "Identify a library song against the enabled online catalogues.", new[] { "songId" });
        Add("searchSongMetadata", "Library", "Search online catalogues by title/artist.", new[] { "songId", "query" });
        Add("fetchSongArtwork", "Library", "Download artwork from a provider URL.", new[] { "url" });
        Add("pickSongArtwork", "Library", "Pick an image file for the metadata editor.", null, true);
        Add("fetchSongLyrics", "Library", "Fetch lyrics for a library song from LRCLIB.", new[] { "songId" });
        Add("getMetadataProviderStatus", "Library", "Read live rate-limit, cooldown and availability status for online metadata providers.", null);
        Add("addLibraryScanFolder", "Library", "Add a folder to the library scan list.", new[] { "folder" });
        Add("removeLibraryScanFolder", "Library", "Remove a folder from the library scan list.", new[] { "folder" });
        Add("importToLibrary", "Library", "Register an existing file or downloaded video in the library.", new[] { "filePath", "youTubeId", "videoUrl", "title", "artist" });
        Add("getLibraryStats", "Library", "Library totals, duplicates and sources.", null);
        Add("flagLibrarySongMissing", "Library", "Mark a library song's file as missing.", new[] { "songId" });
        Add("getHomeFeed", "Library", "Home feed: playlists, artist/album/song recommendations, recent, new and collection rows.", new[] { "count" });
        Add("getThumbnails", "Library", "Resolve artwork data URLs for library songs.", new[] { "songIds" });

        // ── Playlists ─────────────────────────────────────────────────────
        Add("getPlaylists", "Playlists", "List manual and dynamic playlists.", null);
        Add("getPlaylist", "Playlists", "Read one playlist with its songs.", new[] { "playlistId" });
        Add("createPlaylist", "Playlists", "Create a playlist. The icon is a Font Awesome class such as fa-list or fa-fire.", new[] { "name", "icon", "emoji" });
        Add("addSongToPlaylist", "Playlists", "Add a library song to a playlist.", new[] { "playlistId", "songId" });
        Add("removePlaylistEntry", "Playlists", "Remove an entry from a playlist.", new[] { "playlistId", "entryId" });
        Add("reorderPlaylistEntry", "Playlists", "Move a playlist entry.", new[] { "playlistId", "entryId", "newSortOrder" });
        Add("deletePlaylist", "Playlists", "Delete a playlist.", new[] { "playlistId" }, true);
        Add("updatePlaylist", "Playlists", "Rename a playlist or change its icon (Font Awesome class, e.g. fa-list).", new[] { "playlistId", "name", "icon", "emoji" });
        Add("playPlaylist", "Playlists", "Play a playlist now.", new[] { "playlistId", "shuffle" });
        Add("queuePlaylist", "Playlists", "Append a playlist to the play queue.", new[] { "playlistId" });
        Add("shufflePlaylist", "Playlists", "Shuffle a playlist's resolved songs into the queue.", new[] { "playlistId" });

        // ── History ───────────────────────────────────────────────────────
        Add("getPlayHistory", "History", "Read local play history.", new[] { "count" });
        Add("removePlayHistoryEntry", "History", "Remove one local play-history entry.", new[] { "entryId" });
        Add("getPlayedSongs", "History", "Read the server's played-songs list.", null);
        Add("clearPlayedSongs", "History", "Clear the server's played-songs list.", null, true);

        // ── Settings, auth and tools ──────────────────────────────────────
        Add("getSettings", "Settings", "Read the full application configuration.", null);
        Add("saveSettings", "Settings", "Update configuration values.", new[] { "settings" });
        Add("reloadConfig", "Settings", "Reload config.json from disk and apply it.", null);
        Add("config", "Settings", "Read the small fetch configuration used by the main page.", null);
        Add("getRemoteConfig", "MIDI", "Read keybind and MIDI mappings plus device lists.", null);
        Add("saveRemoteConfig", "MIDI", "Save keybinds and MIDI mappings.", new[] { "midiEnabled", "midiInputDevice", "midiOutputDevice", "keybinds", "midis" });
        Add("applyMidiDevices", "MIDI", "Apply MIDI input/output devices live.", new[] { "midiEnabled", "midiInputDevice", "midiOutputDevice" });
        Add("testMidiFeedback", "MIDI", "Send a feedback test to the configured MIDI output.", null);
        Add("startMidiCapture", "MIDI", "Start capturing the next MIDI message for mapping.", null);
        Add("stopMidiCapture", "MIDI", "Stop the MIDI capture.", null);
        Add("getStartupData", "Settings", "Read startup-flow state and available choices.", null);
        Add("saveLaunchOptions", "Settings", "Persist launch/startup choices.", new[] { "remember", "mode", "openSoundboard", "openVisualization" });
        Add("getAuthBrowsers", "Authentication", "List browsers available for YouTube cookie import.", null);
        Add("openAuthUrl", "Authentication", "Open the SchülerApp authentication URL in the system browser.", null, true);
        Add("triggerAuth", "Authentication", "Run the authentication trigger flow.", null, true);
        Add("signIn", "Authentication", "Start the platform's in-app YouTube sign-in.", null, true);
        Add("grabCookies", "Authentication", "Import YouTube cookies from a browser with yt-dlp.", new[] { "browser" }, true);
        Add("saveCookieBrowser", "Authentication", "Remember the browser used for cookie import.", new[] { "browser" });
        Add("submitCookies", "Authentication", "Save pasted YouTube cookies.", new[] { "cookies" }, true);
        Add("clearAuthCookies", "Authentication", "Delete saved YouTube cookies.", null, true);
        Add("completeSetup", "Settings", "Mark the startup/setup flow as finished.", new[] { "mode", "remember" });
        Add("getToolStatus", "Tools", "Read FFmpeg/FFprobe/yt-dlp availability.", null);
        Add("downloadTools", "Tools", "Download FFmpeg and/or yt-dlp into the app's tools folder.", new[] { "ffmpeg", "ytdlp" }, true);
        Add("dismissToolPrompt", "Tools", "Remember that the tool download prompt was declined.", null);
        Add("getVersion", "Settings", "Read the application version.", null);
        Add("checkForUpdates", "Tools", "Check GitHub for a newer release.", null);
        Add("installUpdate", "Tools", "Download and install an available update.", null, true);
        Add("getIntegrationStatus", "Settings", "Read the API and MCP server status.", null);
        Add("quit", "Settings", "Quit SongRequest.", null, true);

        // ── Soundboard ────────────────────────────────────────────────────
        Add("soundboardGetState", "Soundboard", "Read the soundboard pages, buttons, volumes and MIDI state.", null);
        Add("soundboardPlay", "Soundboard", "Play one soundboard button.", new[] { "row", "col" });
        Add("soundboardStopAll", "Soundboard", "Stop every playing soundboard clip.", null);
        Add("soundboardSetMasterVolume", "Soundboard", "Set soundboard master volume (0..1).", new[] { "value" });
        Add("soundboardSetOutputDevice", "Soundboard", "Select the soundboard audio output device.", new[] { "deviceNumber" });
        Add("soundboardSetPage", "Soundboard", "Select a soundboard page.", new[] { "index" });
        Add("soundboardStepPage", "Soundboard", "Step the soundboard page forward or back.", new[] { "delta" });
        Add("soundboardAddPage", "Soundboard", "Add a soundboard page.", new[] { "name", "columns", "rows" });
        Add("soundboardDeletePage", "Soundboard", "Delete a soundboard page.", new[] { "index" }, true);
        Add("soundboardRenamePage", "Soundboard", "Rename a soundboard page.", new[] { "index", "name" });
        Add("soundboardMovePage", "Soundboard", "Move a soundboard page.", new[] { "index", "delta" });
        Add("soundboardSetGridSize", "Soundboard", "Change the current page's grid size.", new[] { "columns", "rows" });
        Add("soundboardBrowseFile", "Soundboard", "Pick a sound file for a button.", new[] { "row", "col" }, true);
        Add("soundboardUpdateButton", "Soundboard", "Edit a button's label, icon, colour, file, volume, repeat/fade options, output device or shortcut.", new[] { "row", "col", "name", "icon", "color", "soundFile", "fadeIn", "fadeOut", "repeatMode", "volume", "customOutputDeviceNumber", "shortcutEnabled", "shortcutGesture" });
        Add("soundboardDeleteButton", "Soundboard", "Clear a soundboard button.", new[] { "row", "col" }, true);
        Add("soundboardClearMidi", "Soundboard", "Clear a button's MIDI mapping.", new[] { "row", "col" });
        Add("soundboardSetMidiEnabled", "Soundboard", "Enable or disable soundboard MIDI control.", new[] { "enabled" });
        Add("soundboardSetMidiDevices", "Soundboard", "Choose soundboard MIDI devices.", new[] { "inputDevice", "outputDevice" });
        Add("soundboardSetAssignMode", "Soundboard", "Enable or disable MIDI learn mode.", new[] { "enabled" });
        Add("soundboardStartMidiAssign", "Soundboard", "Start MIDI learn for the selected button.", null);
        Add("soundboardSetButtonMidi", "Soundboard", "Assign (or clear) a MIDI mapping on a button.", new[] { "row", "col", "mapping" });
        Add("soundboardSetEmptyFeedback", "Soundboard", "Set the feedback velocity used for empty buttons.", new[] { "velocity" });
        Add("soundboardTestMidiFeedback", "Soundboard", "Test soundboard MIDI feedback LEDs.", null);
        Add("soundboardSaveKeyboardShortcuts", "Soundboard", "Save soundboard keyboard shortcuts.", new[] { "shortcuts" });
        Add("soundboardImportYoutube", "Soundboard", "Download a YouTube video into a soundboard button.", new[] { "url", "row", "col" }, true);

        // ── Announcement ──────────────────────────────────────────────────
        Add("announcementOpen", "Announcement", "Open the announcement window.", null);
        Add("announcementClose", "Announcement", "Close the announcement window.", null);
        Add("announcementGetState", "Announcement", "Read announcement state and settings.", null);
        Add("announcementStart", "Announcement", "Start the microphone announcement.", null);
        Add("announcementStop", "Announcement", "Stop the microphone announcement.", null);
        Add("announcementPress", "Announcement", "Push-to-talk press.", null);
        Add("announcementRelease", "Announcement", "Push-to-talk release.", null);
        Add("announcementSetDimDb", "Announcement", "Set music ducking depth in dB.", new[] { "value" });
        Add("announcementSetPlaySound", "Announcement", "Enable or disable the announcement chime.", new[] { "enabled" });
        Add("announcementSetPushToTalk", "Announcement", "Enable or disable push-to-talk.", new[] { "enabled" });

        // ── Music Share ───────────────────────────────────────────────────
        Add("musicShareStart", "Music Share", "Start hosting a Music Share session.", new[] { "metadataOnly" });
        Add("musicShareStop", "Music Share", "Stop the Music Share session.", null);
        Add("musicShareConnect", "Music Share", "Connect to a Music Share session by 6-digit session id.", new[] { "sessionId", "receiveAudio" });
        Add("musicShareDisconnect", "Music Share", "Disconnect from a Music Share session.", null);
        Add("musicShareGetStatus", "Music Share", "Read Music Share state, peers and transfer counters.", null);
        Add("musicShareSetVolume", "Music Share", "Set the received Music Share volume (0..1).", new[] { "value" });

        // ── Presentation ──────────────────────────────────────────────────
        Add("setPresentationZoom", "Windows", "Set the presentation zoom (0.5..2.0).", new[] { "zoom" });
        Add("setPresentationSource", "Windows", "Choose what the presentation shows (player or music share).", new[] { "source" });

        // ── Advanced audio ────────────────────────────────────────────────
        Add("getEqualizer", "Advanced Audio", "Read the 10-band equalizer state, bands and presets.", null);
        Add("setEqualizer", "Advanced Audio", "Apply equalizer enabled/preamp/preset/gains in one call.", new[] { "enabled", "preampDb", "preset", "gains" });
        Add("setEqualizerEnabled", "Advanced Audio", "Enable or bypass the equalizer.", new[] { "enabled" });
        Add("setEqualizerBand", "Advanced Audio", "Set one equalizer band gain in dB (-12..12).", new[] { "index", "gainDb" });
        Add("setEqualizerPreset", "Advanced Audio", "Apply a factory or user equalizer preset.", new[] { "preset" });
        Add("saveEqualizerPreset", "Advanced Audio", "Save the current curve as a named user preset.", new[] { "name" });
        Add("deleteEqualizerPreset", "Advanced Audio", "Delete a user equalizer preset.", new[] { "name" });
        Add("resetEqualizer", "Advanced Audio", "Reset and disable the equalizer.", null);
        Add("getSleepTimer", "Advanced Audio", "Read sleep-timer state and remaining seconds.", null);
        Add("startSleepTimer", "Advanced Audio", "Start the sleep timer.", new[] { "minutes", "fadeOutSeconds", "playLastSongToEnd" });
        Add("cancelSleepTimer", "Advanced Audio", "Cancel the sleep timer and restore volume.", null);
        Add("extendSleepTimer", "Advanced Audio", "Add minutes to the running sleep timer.", new[] { "minutes" });
        Add("setSleepTimerOptions", "Advanced Audio", "Change fade length or play-last-song-to-end.", new[] { "fadeOutSeconds", "playLastSongToEnd" });
        Add("getSongAnalysis", "Advanced Audio", "Read a cached BPM/loudness/drop analysis for a song.", new[] { "songId", "songPath", "title", "artist" });
        Add("analyzeSong", "Advanced Audio", "Analyse a song's BPM, loudness, quality and drops (may take a few seconds).", new[] { "songId", "songPath", "force", "title", "artist" });
        Add("getSongAnalysisCache", "Advanced Audio", "List every cached song analysis.", null);
        Add("getLibraryAnalysisStatus", "Advanced Audio", "Read library pre-analysis progress/state.", null);
        Add("startLibraryAnalysis", "Advanced Audio", "Start background analysis of the whole library.", new[] { "force" });
        Add("stopLibraryAnalysis", "Advanced Audio", "Stop background library analysis.", null);
        Add("clearSongAnalysisCache", "Advanced Audio", "Delete every cached song analysis.", null, true);
        Add("generateKaraokeVersion", "Karaoke", "Generate an on-device instrumental/karaoke version (may take a while).", new[] { "songId", "songPath", "force" });
        Add("getKaraokeVersion", "Karaoke", "Read the linked karaoke version for a song.", new[] { "songId", "songPath" });
        Add("getKaraokeVersions", "Karaoke", "List every linked karaoke version.", null);
        Add("deleteKaraokeVersion", "Karaoke", "Delete a linked karaoke version.", new[] { "songId", "songPath" }, true);
        Add("getAiVocalModels", "Karaoke", "List local AI vocal-separation models and their install status, size, quality and speed ratings.", null);
        Add("downloadAiVocalModel", "Karaoke", "Download a local AI vocal-separation model.", new[] { "modelId" });
        Add("deleteAiVocalModel", "Karaoke", "Delete a downloaded local AI vocal-separation model.", new[] { "modelId" }, true);
        Add("selectAiVocalModel", "Karaoke", "Select the local AI vocal-separation model used for karaoke generation.", new[] { "modelId" });

        // ── ListenTogether (beta) ─────────────────────────────────────────
        Add("listenTogetherGetState", "ListenTogether", "Read the beta flag, listener quality and lobby state.", null);
        Add("listenTogetherSetEnabled", "ListenTogether", "Enable or disable the ListenTogether beta feature.", new[] { "enabled" });
        Add("listenTogetherSetQuality", "ListenTogether", "Set the listener stream quality in kbps (192/256/320/510; default 320).", new[] { "kbps" });
        Add("listenTogetherEnsureRegistered", "ListenTogether", "Register this machine or refresh its ListenTogether profile.", new[] { "machineName", "avatar" });
        Add("listenTogetherUpdateProfile", "ListenTogether", "Update the machine display name/avatar.", new[] { "machineName", "avatar" });
        Add("listenTogetherGetFriends", "ListenTogether", "List friends, pending requests and blocked machines.", null);
        Add("listenTogetherAddFriend", "ListenTogether", "Send a friend request by friend code.", new[] { "friendCode", "message" });
        Add("listenTogetherAcceptFriend", "ListenTogether", "Accept a pending friend request.", new[] { "requestId" });
        Add("listenTogetherRemoveFriend", "ListenTogether", "Remove a friend.", new[] { "friendId" });
        Add("listenTogetherBlockFriend", "ListenTogether", "Block a machine.", new[] { "machineId", "reason" });
        Add("listenTogetherUnblockFriend", "ListenTogether", "Unblock a machine.", new[] { "machineId" });
        Add("listenTogetherPreviewLobby", "ListenTogether", "Preview a lobby by its join code.", new[] { "code" });
        Add("listenTogetherCreateLobby", "ListenTogether", "Create a ListenTogether lobby.", new[] { "name", "qualityKbps", "maxMembers", "visibility" });
        Add("listenTogetherJoinLobby", "ListenTogether", "Join a lobby by code.", new[] { "code", "role" });
        Add("listenTogetherGetLobby", "ListenTogether", "Refresh the current lobby snapshot.", new[] { "lobbyId" });
        Add("listenTogetherLeaveLobby", "ListenTogether", "Leave the lobby; the host leaving closes it.", new[] { "lobbyId" });
        Add("listenTogetherEndLobby", "ListenTogether", "End a lobby (owner only).", new[] { "lobbyId" });
        Add("listenTogetherUpdateLobby", "ListenTogether", "Update lobby name, quality or member limit.", new[] { "lobbyId", "name", "qualityKbps", "maxMembers", "visibility" });
        Add("listenTogetherSetMemberRole", "ListenTogether", "Change a member role.", new[] { "lobbyId", "machineId", "role" });
        Add("listenTogetherSetMemberPermission", "ListenTogether", "Override one member capability.", new[] { "lobbyId", "machineId", "capability", "allowed" });
        Add("listenTogetherKickMember", "ListenTogether", "Remove a member from the lobby.", new[] { "lobbyId", "machineId" });
        Add("listenTogetherInviteFriend", "ListenTogether", "Invite a friend to the lobby.", new[] { "lobbyId", "machineId" });
        Add("listenTogetherGetInvites", "ListenTogether", "List pending lobby invitations.", null);
        Add("listenTogetherDismissInvite", "ListenTogether", "Dismiss a lobby invitation.", new[] { "inviteId" });
        Add("listenTogetherPublishLibrary", "ListenTogether", "Publish this machine's sanitized library to the lobby.", new[] { "lobbyId" });
        Add("listenTogetherSearchLibrary", "ListenTogether", "Search all member libraries in the lobby.", new[] { "lobbyId", "query", "limit" });
        Add("listenTogetherAddToQueue", "ListenTogether", "Add a member's song to the shared queue.", new[] { "lobbyId", "sourceMachineId", "songId", "expectedVersion" });
        Add("listenTogetherRemoveFromQueue", "ListenTogether", "Remove an item from the shared queue.", new[] { "lobbyId", "itemId", "expectedVersion" });
        Add("listenTogetherMoveQueueItem", "ListenTogether", "Move a shared queue item to a position.", new[] { "lobbyId", "itemId", "position", "expectedVersion" });
        Add("listenTogetherClearQueue", "ListenTogether", "Clear the shared queue.", new[] { "lobbyId", "expectedVersion" });
        Add("listenTogetherGetQueue", "ListenTogether", "Refresh the shared queue snapshot.", new[] { "lobbyId" });
        Add("listenTogetherStartRelay", "ListenTogether", "Start publishing the host-mixed audio stream.", new[] { "lobbyId" });
        Add("listenTogetherStopRelay", "ListenTogether", "Stop publishing the host stream.", null);
        Add("listenTogetherStartListening", "ListenTogether", "Play the host's relay stream.", new[] { "lobbyId" });
        Add("listenTogetherStopListening", "ListenTogether", "Stop playing the relay stream.", null);
        Add("listenTogetherSetListenerVolume", "ListenTogether", "Set relay playback volume (0..1).", new[] { "volume" });
        Add("listenTogetherGetDiagnostics", "ListenTogether", "Read the telemetry-free ListenTogether diagnostics ring.", null);

        return list
            .GroupBy(c => c.Name, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(c => c.Category, StringComparer.Ordinal)
            .ThenBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
    }
}
