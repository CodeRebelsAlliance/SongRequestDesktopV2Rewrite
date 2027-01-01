using System.Collections.Concurrent;
using System.IO;
using System.Net;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

/// <summary>
/// Drives the interop request/response bus directly (no Photino) and checks the
/// JSON contract of each command.
/// </summary>
public class InteropDispatchTests
{
    private static (HeadlessHost Host, YoutubeFormInterop Interop, ConcurrentQueue<string> Responses) Create()
    {
        var host = new HeadlessHost(new List<Cookie>());
        var interop = new YoutubeFormInterop(host, host.YoutubeService);
        var responses = new ConcurrentQueue<string>();
        interop.SendMessage = responses.Enqueue;
        return (host, interop, responses);
    }

    private static async Task<JObject> Request(YoutubeFormInterop interop, ConcurrentQueue<string> responses, string method, string id = "t1", Action<JObject>? customize = null)
    {
        var msg = new JObject { ["type"] = "request", ["id"] = id, ["method"] = method };
        customize?.Invoke(msg);
        interop.HandleMessage(msg.ToString(Formatting.None));

        for (int i = 0; i < 200; i++)
        {
            while (responses.TryDequeue(out var json))
            {
                var obj = JObject.Parse(json);
                if (obj["type"]?.ToString() == "response" && obj["id"]?.ToString() == id)
                    return obj;
            }
            await Task.Delay(10);
        }

        throw new TimeoutException($"No response for '{method}'");
    }

    [Fact]
    public async Task GetAuthBrowsers_ReturnsSupportedBrowsers()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getAuthBrowsers");

        var browsers = response["result"]?["browsers"] as JArray;
        Assert.NotNull(browsers);
        Assert.Contains("chrome", browsers!.Select(b => b.ToString()));
    }

    [Fact]
    public async Task GetHomeFeed_ReturnsTheFourHomeRows()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getHomeFeed");
        var result = response["result"];

        Assert.NotNull(result);
        Assert.NotNull(result!["playlists"]);
        Assert.NotNull(result["recommended"]);
        Assert.NotNull(result["recentlyPlayed"]);
        Assert.NotNull(result["newlyAdded"]);
        Assert.NotNull(result["stats"]);
    }

    private static void SeedLibrary(YoutubeFormInterop interop, params LibrarySong[] songs)
    {
        lock (interop.LibraryService.Data)
        {
            interop.LibraryService.Data.Songs.Clear();
            interop.LibraryService.Data.Playlists.Clear();
            interop.LibraryService.Data.PlayHistory.Clear();
            foreach (var song in songs) interop.LibraryService.Data.Songs.Add(song);
            interop.LibraryService.Data.RebuildIndex();
        }
    }

    private static LibrarySong LibrarySong(string id, string title, string album, string artist, uint track)
        => new()
        {
            Id = id,
            Title = title,
            Album = album,
            AlbumArtist = artist,
            Artist = artist,
            Track = track,
            Duration = TimeSpan.FromMinutes(3),
            FilePath = "/music/" + id + ".mp3",
            FileStatus = FileStatus.Present,
        };

    [Fact]
    public async Task SearchLibrary_ReturnsSongsAlbumsAndPlaylists()
    {
        var (_, interop, responses) = Create();
        SeedLibrary(interop,
            LibrarySong("a1", "Breathe", "The Dark Side of the Moon", "Pink Floyd", 1),
            LibrarySong("a2", "Time", "The Dark Side of the Moon", "Pink Floyd", 3));
        var playlist = interop.LibraryService.CreatePlaylist("Road Trip");
        interop.LibraryService.AddSongToPlaylist(playlist.Id, "a1");

        var albumResponse = await Request(interop, responses, "searchLibrary", "album-search", msg =>
            msg["query"] = "dark side");
        var albumResult = albumResponse["result"]!;
        Assert.Equal(2, albumResult["results"]!.Children().Count());
        var albums = albumResult["albums"] as JArray;
        Assert.NotNull(albums);
        var album = Assert.Single(albums!);
        Assert.Equal("The Dark Side of the Moon", album["title"]?.ToString());
        Assert.Equal("Pink Floyd", album["albumArtist"]?.ToString());
        Assert.Equal(2, album["localTrackCount"]?.ToObject<int>());

        var playlistResponse = await Request(interop, responses, "searchLibrary", "playlist-search", msg =>
            msg["query"] = "road trip");
        var playlists = playlistResponse["result"]!["playlists"] as JArray;
        Assert.NotNull(playlists);
        Assert.Contains(playlists!, p => p["name"]?.ToString() == "Road Trip" && p["isDynamic"]?.ToObject<bool>() == false);
    }

    [Fact]
    public async Task SearchLibrary_ReturnsArtists()
    {
        var (_, interop, responses) = Create();
        SeedLibrary(interop,
            LibrarySong("a1", "Breathe", "The Dark Side of the Moon", "Pink Floyd", 1),
            LibrarySong("b1", "Around the World", "Homework", "Daft Punk", 1));

        var response = await Request(interop, responses, "searchLibrary", "artist-search", msg =>
            msg["query"] = "pink");
        var artists = response["result"]!["artists"] as JArray;

        Assert.NotNull(artists);
        var artist = Assert.Single(artists!);
        Assert.Equal("Pink Floyd", artist["name"]?.ToString());
        Assert.Equal(1, artist["localTrackCount"]?.ToObject<int>());
        Assert.Equal(1, artist["albumCount"]?.ToObject<int>());
    }

    [Fact]
    public async Task GetHomeFeed_IncludesAlbumsArtistsAndRecommendations()
    {
        var (_, interop, responses) = Create();
        SeedLibrary(interop,
            LibrarySong("a1", "Breathe", "The Dark Side of the Moon", "Pink Floyd", 1),
            LibrarySong("b1", "Around the World", "Homework", "Daft Punk", 1));

        var response = await Request(interop, responses, "getHomeFeed");
        var result = response["result"]!;

        var albums = result["albums"] as JArray;
        var recommended = result["recommendedAlbums"] as JArray;
        var artists = result["artists"] as JArray;
        var recommendedArtists = result["recommendedArtists"] as JArray;
        Assert.NotNull(albums);
        Assert.NotNull(recommended);
        Assert.NotNull(artists);
        Assert.NotNull(recommendedArtists);
        Assert.Equal(2, albums!.Count);
        Assert.Equal(2, recommended!.Count);
        Assert.Equal(2, artists!.Count);
        Assert.Equal(2, recommendedArtists!.Count);
        Assert.Contains(albums, a => a["title"]?.ToString() == "Homework");
        Assert.Contains(artists, a => a["name"]?.ToString() == "Pink Floyd");
        Assert.Equal(2, result["stats"]!["totalAlbums"]?.ToObject<int>());
        Assert.Equal(2, result["stats"]!["totalArtists"]?.ToObject<int>());

        SeedLibrary(interop);
    }

    [Fact]
    public async Task GetPlaylists_IncludesTheDynamicMixes()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getPlaylists");
        var playlists = response["result"]?["playlists"] as JArray;

        Assert.NotNull(playlists);
        var ids = playlists!.Select(p => p["id"]?.ToString()).ToList();
        Assert.Contains("dynamic:random-mix", ids);
        Assert.Contains("dynamic:most-played", ids);
        Assert.Contains("dynamic:recently-added", ids);
        Assert.All(playlists.Where(p => p["id"]?.ToString()?.StartsWith("dynamic:") == true),
            p => Assert.True(p["isDynamic"]?.ToObject<bool>()));
    }

    [Fact]
    public async Task PlaylistSummaries_IncludeArtworkTilesForTheMobileMosaic()
    {
        var temp = Path.Combine(Path.GetTempPath(), "sr-playlist-thumbs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var store = new ThumbnailStore
        {
            CacheDirectory = Path.Combine(temp, "cache"),
            BackgroundWorkersEnabled = false,
            ConverterAvailable = () => true,
            Downscale = (_, target) =>
            {
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                File.WriteAllBytes(target, new byte[512]);
                return true;
            },
        };

        try
        {
            var (_, interop, responses) = Create();
            interop.Thumbnails = store;

            var songs = new List<LibrarySong>();
            for (int i = 1; i <= 5; i++)
            {
                var thumb = Path.Combine(temp, "cover" + i + ".jpg");
                File.WriteAllBytes(thumb, new byte[200]);
                Assert.NotNull(store.GetDataUrlImmediate(thumb));
                var song = LibrarySong("p" + i, "Track " + i, "Album", "Artist", (uint)i);
                song.ThumbnailPath = thumb;
                songs.Add(song);
            }
            SeedLibrary(interop, songs.ToArray());
            var playlist = interop.LibraryService.CreatePlaylist("Road Trip", icon: "fa-road");
            foreach (var song in songs)
                interop.LibraryService.AddSongToPlaylist(playlist.Id, song.Id);

            // Home feed: first four tiles in playlist order (the card renders three + "+2").
            var home = await Request(interop, responses, "getHomeFeed");
            var homePlaylist = home["result"]!["playlists"]!.Children()
                .First(p => p["id"]?.ToString() == playlist.Id);
            var homeTiles = homePlaylist["thumbnails"] as JArray;
            Assert.NotNull(homeTiles);
            Assert.Equal(4, homeTiles!.Count);
            Assert.Equal(new[] { "p1", "p2", "p3", "p4" },
                homeTiles.Select(t => t["songId"]?.ToString()).ToArray());
            Assert.All(homeTiles, t => Assert.StartsWith("data:image/", t["thumbnail"]?.ToString()));
            Assert.Equal(5, homePlaylist["songCount"]?.ToObject<int>());

            // Library overview asks for mosaic data + just the first cards.
            var lists = await Request(interop, responses, "getPlaylists", "plist", msg =>
            {
                msg["includeThumbnails"] = true;
                msg["limit"] = 4;
            });
            var returned = lists["result"]!["playlists"] as JArray;
            Assert.NotNull(returned);
            Assert.Equal(4, returned!.Count);   // three dynamic mixes + first manual playlist
            var manual = returned.Last();
            Assert.Equal(playlist.Id, manual["id"]?.ToString());
            Assert.Equal(4, (manual["thumbnails"] as JArray)!.Count);
            Assert.Equal(playlist.Id, manual["id"]?.ToString());

            // A default getPlaylists response stays lightweight (small rows only need the icon).
            var plain = await Request(interop, responses, "getPlaylists", "plist-plain");
            var plainManual = plain["result"]!["playlists"]!.Children()
                .First(p => p["id"]?.ToString() == playlist.Id);
            Assert.Null(plainManual["thumbnails"]);
        }
        finally
        {
            try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task GetPlaylists_OverviewCanPutUserPlaylistsFirstNewestFirst()
    {
        var (_, interop, responses) = Create();
        SeedLibrary(interop);
        var older = interop.LibraryService.CreatePlaylist("Older");
        var newer = interop.LibraryService.CreatePlaylist("Newer");
        older.CreatedUtc = new DateTime(2026, 1, 1, 8, 0, 0, DateTimeKind.Utc);
        newer.CreatedUtc = new DateTime(2026, 3, 1, 8, 0, 0, DateTimeKind.Utc);

        var response = await Request(interop, responses, "getPlaylists", "overview", msg =>
        {
            msg["manualFirst"] = true;
            msg["sort"] = "newest";
            msg["limit"] = 5;
        });
        var playlists = response["result"]!["playlists"] as JArray;
        Assert.NotNull(playlists);
        Assert.Equal(5, playlists!.Count);
        Assert.Equal("Newer", playlists[0]["name"]?.ToString());
        Assert.Equal("Older", playlists[1]["name"]?.ToString());
        Assert.False(playlists[0]["isDynamic"]!.ToObject<bool>());
        Assert.False(playlists[1]["isDynamic"]!.ToObject<bool>());
        Assert.True(playlists[2]["isDynamic"]!.ToObject<bool>());

        // Default order remains the lightweight dynamic-first summary for other callers.
        var defaults = await Request(interop, responses, "getPlaylists", "default-order");
        var defaultList = defaults["result"]!["playlists"] as JArray;
        Assert.NotNull(defaultList);
        Assert.True(defaultList![0]["isDynamic"]!.ToObject<bool>());
    }

    [Fact]
    public async Task GetPlaylist_DynamicMix_IsReadOnly()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getPlaylist", customize: msg =>
            msg["playlistId"] = "dynamic:random-mix");

        var result = response["result"];
        Assert.NotNull(result);
        Assert.True(result!["isDynamic"]?.ToObject<bool>());
        Assert.False(result["canModify"]?.ToObject<bool>());
        Assert.Equal("Random Mix", result["name"]?.ToString());
    }

    [Fact]
    public async Task GetMusicAudioDevices_AlwaysListsTheSystemDefault()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getMusicAudioDevices");
        var devices = response["result"]?["devices"] as JArray;

        Assert.NotNull(devices);
        Assert.Contains(devices!, d => d["number"]?.ToObject<int>() == -1);
    }

    [Fact]
    public async Task SoundboardBrowseFile_ResponseGoesToTheRequestingWindow_AfterAwait()
    {
        var (_, interop, defaultResponses) = Create();
        var targeted = new ConcurrentQueue<string>();

        var temp = Path.Combine(Path.GetTempPath(), "sr-sound-" + Guid.NewGuid().ToString("N") + ".wav");
        try
        {
            File.WriteAllBytes(temp, new byte[] { 0x52, 0x49, 0x46, 0x46, 0, 0, 0, 0, 0x57, 0x41, 0x56, 0x45 });
            interop.PickSoundFile = async _ =>
            {
                await Task.Delay(50);       // forces the async continuation onto another thread
                return temp;
            };

            var msg = new JObject
            {
                ["type"] = "request",
                ["id"] = "browse-1",
                ["method"] = "soundboardBrowseFile",
                ["row"] = 0,
                ["col"] = 0
            };

            interop.HandleMessage(msg.ToString(Formatting.None), targeted.Enqueue);

            for (int i = 0; i < 300 && targeted.IsEmpty; i++) await Task.Delay(10);
            Assert.True(targeted.TryDequeue(out var json), "no response reached the requesting page");

            var response = JObject.Parse(json!);
            Assert.Equal("browse-1", response["id"]?.ToString());
            Assert.True(response["result"]?["success"]?.ToObject<bool>() == true);
            Assert.Empty(defaultResponses);

            var fileName = response["result"]?["fileName"]?.ToString();
            if (!string.IsNullOrEmpty(fileName))
            {
                try { File.Delete(Path.Combine(SoundboardConfiguration.GetSoundboardFolder(), fileName)); } catch { }
            }
        }
        finally
        {
            try { File.Delete(temp); } catch { }
        }
    }

    [Fact]
    public async Task SetMusicOutputDevice_AppliesTheChoiceToTheEngine()
    {
        var (host, interop, responses) = Create();

        var response = await Request(interop, responses, "setMusicOutputDevice",
            customize: m => m["deviceNumber"] = 7);

        Assert.True(response["result"]?["success"]?.ToObject<bool>());
        Assert.Equal(7, host.Music.OutputDeviceNumber);
    }

    [Fact]
    public async Task MusicShareConnect_InvalidCode_ReportsFailureSoThePanelCanRetry()
    {
        var (_, interop, responses) = Create();
        var events = new ConcurrentQueue<(string Name, JObject? Data)>();
        interop.EventRaised += (name, data) =>
            events.Enqueue((name, data == null ? null : JObject.FromObject(data)));

        var response = await Request(interop, responses, "musicShareConnect", customize: msg =>
            msg["sessionId"] = "12");

        Assert.Equal("Session ID must be 6 digits", response["result"]?["error"]?.ToString());

        // The desktop panel responds to events, not to this response.
        Assert.Contains(events, e => e.Name == "musicShareError");
        var status = events.Where(e => e.Name == "musicShareStatus")
            .Select(e => e.Data)
            .LastOrDefault(d => d?["status"]?.ToString() == "error");
        Assert.NotNull(status);
        Assert.False(status!["receiving"]?.ToObject<bool>());
    }

    [Fact]
    public async Task UnknownMethod_ReturnsError()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "thisMethodDoesNotExist");

        Assert.Contains("Unknown method", response["result"]?["error"]?.ToString());
    }

    [Fact]
    public async Task GetStartupData_ReturnsAResponse()    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getStartupData");

        Assert.NotNull(response["result"]);
    }

    [Fact]
    public async Task GetRemoteConfig_ReturnsAResponse()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getRemoteConfig");

        Assert.NotNull(response["result"]);
        Assert.Equal("t1", response["id"]?.ToString());
    }

    [Theory]
    [InlineData("getVersion")]
    [InlineData("getSettings")]
    [InlineData("getStartupData")]
    [InlineData("getAuthBrowsers")]
    [InlineData("getVolumeCrossfade")]
    [InlineData("getPlayHistory")]
    [InlineData("getPlaylists")]
    [InlineData("getLibraryStats")]
    [InlineData("getLibraryStatus")]
    [InlineData("soundboardGetState")]
    [InlineData("announcementGetState")]
    [InlineData("musicShareGetStatus")]
    public async Task ReadOnlyCommands_ReturnAResponse(string method)
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, method);

        Assert.Equal("t1", response["id"]?.ToString());
        Assert.True(response.ContainsKey("result"), $"no result for {method}");
    }

    [Theory]
    [InlineData("showMusicPlayer")]
    [InlineData("toggleRepeat")]
    [InlineData("shuffleQueue")]
    [InlineData("clearQueue")]
    [InlineData("stop")]
    [InlineData("playPause")]
    [InlineData("soundboardStopAll")]
    [InlineData("clearAuthCookies")]
    [InlineData("closePresentation")]
    [InlineData("closeVisualization")]
    [InlineData("soundboardClose")]
    [InlineData("announcementClose")]
    [InlineData("cancelLibraryScan")]
    public async Task SafeStatefulCommands_ReturnAResponse(string method)
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, method);

        Assert.Equal("t1", response["id"]?.ToString());
        Assert.True(response.ContainsKey("result"), $"no result for {method}");
    }

    [Fact]
    public void SendEvent_EmitsEventEnvelope()
    {
        var (_, interop, responses) = Create();

        interop.SendEvent("unitTestEvent", new { value = 42 });

        Assert.True(responses.TryDequeue(out var json));
        var obj = JObject.Parse(json!);
        Assert.Equal("event", obj["type"]?.ToString());
        Assert.Equal("unitTestEvent", obj["eventName"]?.ToString());
        Assert.Equal(42, obj["data"]?["value"]?.ToObject<int>());
    }

    [Fact]
    public void SendEvent_WithNullData_IsAllowed()
    {
        var (_, interop, responses) = Create();

        interop.SendEvent("noData", null);

        Assert.True(responses.TryDequeue(out var json));
        var obj = JObject.Parse(json!);
        Assert.Equal("event", obj["type"]?.ToString());
        Assert.Equal("noData", obj["eventName"]?.ToString());
    }

    [Fact]
    public async Task GetSettings_IncludesStartupAndWindowOptions()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getSettings");
        var result = response["result"];

        Assert.NotNull(result);
        Assert.NotNull(result!["autoStart"]);
        Assert.NotNull(result["startMinimized"]);
        Assert.NotNull(result["minimizeToTray"]);
        Assert.NotNull(result["closeToTray"]);
        Assert.NotNull(result["traySupported"]);
        Assert.NotNull(result["autoStartSupported"]);
        Assert.NotNull(result["globalKeyboardShortcuts"]);
        Assert.NotNull(result["globalShortcutsSupported"]);
    }

    [Fact]
    public async Task GetToolStatus_ReportsEachToolAndFlags()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "getToolStatus");
        var result = response["result"];

        Assert.NotNull(result);
        Assert.NotNull(result!["ffmpeg"]);
        Assert.NotNull(result["ffprobe"]);
        Assert.NotNull(result["ytDlp"]);
        Assert.NotNull(result["audioReady"]);
        Assert.NotNull(result["allPresent"]);
        Assert.NotNull(result["toolsDirectory"]);
    }

    [Fact]
    public async Task DownloadTools_WithNothingSelected_ReturnsError()
    {
        var (_, interop, responses) = Create();

        var response = await Request(interop, responses, "downloadTools");

        Assert.Contains("Nothing", response["result"]?["error"]?.ToString());
    }

    [Fact]
    public async Task Quit_Command_InvokesTheHostQuitHandler()
    {
        var (_, interop, responses) = Create();
        var quitCalls = 0;
        interop.QuitRequested = () => quitCalls++;

        try
        {
            var response = await Request(interop, responses, "quit", "q1");

            Assert.True(response["result"]?["success"]?.ToObject<bool>() == true);
            Assert.Equal(1, quitCalls);
        }
        finally
        {
            interop.QuitRequested = null;
            while (responses.TryDequeue(out _)) { }
        }
    }

    [Fact]
    public async Task SaveSettings_ClearingTheCrashGuardLetsTheTrayBeRetried()
    {
        var (_, interop, responses) = Create();
        StartupGuard.DisableTray();
        try
        {
            Assert.True(StartupGuard.TrayDisabled);

            var response = await Request(interop, responses, "saveSettings", "tray1", msg =>
            {
                msg["settings"] = new JObject { ["minimizeToTray"] = false, ["closeToTray"] = false };
            });

            Assert.True(response["result"]?["success"]?.ToObject<bool>() == true, response["result"]?.ToString());
            Assert.False(StartupGuard.TrayDisabled);
        }
        finally
        {
            StartupGuard.ClearTrayDisabled();
            while (responses.TryDequeue(out _)) { }
        }
    }

    [Fact]
    public async Task SaveRemoteConfig_ToleratesNullValuesFromTheWebUi()
    {
        var (_, interop, responses) = Create();
        var previous = ConfigService.Instance.Current.RemoteControl.MidiInputDevice;
        try
        {
            // The web UI cannot express "no value" for a number: parseInt('') is NaN and
            // JSON.stringify(NaN) is null. This used to fail the whole save with
            // "Can not convert Null to Int32." when no MIDI device was selected.
            var response = await Request(interop, responses, "saveRemoteConfig", "null1", msg =>
            {
                msg["midiEnabled"] = false;
                msg["midiInputDevice"] = JValue.CreateNull();
                msg["midiOutputDevice"] = JValue.CreateNull();
            });

            Assert.True(response["result"]?["success"]?.ToObject<bool>() == true, response["result"]?.ToString());
            Assert.Equal(previous, ConfigService.Instance.Current.RemoteControl.MidiInputDevice);
        }
        finally
        {
            while (responses.TryDequeue(out _)) { }
        }
    }

    [Fact]
    public async Task SaveSettings_ToleratesNullValuesFromTheWebUi()
    {
        var (_, interop, responses) = Create();
        var previous = ConfigService.Instance.Current.Threads;
        try
        {
            var response = await Request(interop, responses, "saveSettings", "null2", msg =>
            {
                msg["settings"] = new JObject
                {
                    ["fetchingTimer"] = JValue.CreateNull(),
                    ["threads"] = JValue.CreateNull(),
                    ["normalizeVolume"] = JValue.CreateNull(),
                    ["libraryScanFolders"] = JValue.CreateNull(),
                };
            });

            Assert.True(response["result"]?["success"]?.ToObject<bool>() == true, response["result"]?.ToString());
            Assert.Equal(previous, ConfigService.Instance.Current.Threads);
        }
        finally
        {
            while (responses.TryDequeue(out _)) { }
        }
    }

    [Fact]
    public async Task CompleteSetup_MarksTheHostReadyForDownloads()
    {
        var (host, interop, responses) = Create();
        try
        {
            Assert.False(host.SetupComplete);

            var response = await Request(interop, responses, "completeSetup", "cs1",
                msg => msg["startupMode"] = "SongRequests");

            Assert.True(response["result"]?["success"]?.ToObject<bool>() == true);
            Assert.True(host.SetupComplete);
        }
        finally
        {
            host.SetupComplete = false;
            while (responses.TryDequeue(out _)) { }
        }
    }

    [Fact]
    public async Task CookieBrowser_IsRememberedAndReportedToTheUI()
    {
        var (_, interop, responses) = Create();
        var previous = ConfigService.Instance.Current.CookieBrowser;
        try
        {
            // The startup prompt's choice is persisted...
            var save = new JObject { ["type"] = "request", ["id"] = "cb1", ["method"] = "saveCookieBrowser", ["browser"] = "firefox" };
            interop.HandleMessage(save.ToString(Formatting.None));
            Assert.Equal("firefox", ConfigService.Instance.Current.CookieBrowser);

            // ...and comes back to both the startup prompt and the settings UI, so the
            // picker defaults to it instead of the first browser in the list.
            var startup = await Request(interop, responses, "getStartupData", "cb2");
            Assert.Equal("firefox", startup["result"]?["cookieBrowser"]?.ToString());

            var settings = await Request(interop, responses, "getSettings", "cb3");
            Assert.Equal("firefox", settings["result"]?["cookieBrowser"]?.ToString());
        }
        finally
        {
            ConfigService.Instance.Update(cfg => cfg.CookieBrowser = previous);

            while (responses.TryDequeue(out _)) { }
        }
    }

    [Fact]
    public async Task ListenTogether_StateToggleAndQualityAreExposed()
    {
        var (_, interop, responses) = Create();
        var previousEnabled = ConfigService.Instance.Current.ListenTogetherEnabled;
        var previousQuality = ConfigService.Instance.Current.ListenTogetherQualityKbps;
        try
        {
            ConfigService.Instance.Update(cfg =>
            {
                cfg.ListenTogetherEnabled = false;
                cfg.ListenTogetherQualityKbps = 320;
            });

            var initial = await Request(interop, responses, "listenTogetherGetState", "lt1");
            Assert.False(initial["result"]?["enabled"]?.ToObject<bool>() ?? true);
            Assert.Equal(320, initial["result"]?["qualityKbps"]?.ToObject<int>());

            var enable = await Request(interop, responses, "listenTogetherSetEnabled", "lt2",
                msg => msg["enabled"] = true);
            Assert.True(enable["result"]?["success"]?.ToObject<bool>() ?? false);
            Assert.True(ConfigService.Instance.Current.ListenTogetherEnabled);

            var quality = await Request(interop, responses, "listenTogetherSetQuality", "lt3",
                msg => msg["kbps"] = 510);
            Assert.Equal(510, ConfigService.Instance.Current.ListenTogetherQualityKbps);
            Assert.Equal(510, quality["result"]?["state"]?["qualityKbps"]?.ToObject<int>());
        }
        finally
        {
            ConfigService.Instance.Update(cfg =>
            {
                cfg.ListenTogetherEnabled = previousEnabled;
                cfg.ListenTogetherQualityKbps = previousQuality;
            });
            while (responses.TryDequeue(out _)) { }
        }
    }
}
