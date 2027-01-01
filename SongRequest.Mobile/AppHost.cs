using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Microsoft.Maui.ApplicationModel;
using SongRequestDesktopV2Rewrite;
using SongRequestDesktopV2Rewrite.Integration;

namespace SongRequest.Mobile;

/// <summary>
/// Wires the shared core to the mobile shell: creates the host + interop (the
/// same objects the desktop entry point creates), routes page messages and their
/// responses back to the right web view, and marshals engine callbacks onto the
/// UI thread.
/// </summary>
public sealed class AppHost : IDisposable
{
    private readonly MainPage _page;

    /// <summary>The running host (single instance; the stage helpers reach the engine through it).</summary>
    public static AppHost? Current { get; private set; }

    public HeadlessHost Host { get; }
    public YoutubeFormInterop Interop { get; }
    public PlayerSessionService PlayerSession { get; }

    /// <summary>The shell page (used by the activity to react to memory pressure).</summary>
    public MainPage Page => _page;
    public MobileShell Shell { get; }

    public AppHost(MainPage page)
    {
        _page = page;
        Current = this;
        Shell = new MobileShell(page);

        Host = new HeadlessHost { NewUiRef = Shell };
        Host.Music.InvokeOnUi = RunOnUi;
        Host.Music.OutputDeviceNumber = ConfigService.Instance.Current?.AudioOutputDeviceNumber ?? -1;
        Host.Music.NowPlayingChanged += song =>
        {
            _miniCurrentSong = song;
            UpdateNativeMini(song, Host.Music.IsPlayingOrPreparing);
        };
        Host.Music.PlayStateChanged += _ => UpdateNativeMini(_miniCurrentSong ?? Host.Music.CurrentSong, Host.Music.IsPlayingOrPreparing);
        PlayerSession = new PlayerSessionService(Host.Music);

        Interop = new YoutubeFormInterop(Host, Host.YoutubeService)
        {
            // Broadcast events belong to the main window (requests/settings page).
            SendMessage = json =>
            {
                if (!_page.SendTo(MainPage.MobileRequestsFile, json))
                    _page.SendTo("index.html", json);
            },
            // Interop handlers read engine state through RunOnUi and use the
            // result synchronously (e.g. getVolumeCrossfade), so those calls must
            // block until the UI thread ran them now that messages are handled on
            // a worker.
            RunOnUi = RunOnUiBlocking,
            PostToUi = PostToUi,
            QuitRequested = () => Application.Current?.Quit(),
        };

        // Each page gets its own response channel — the desktop does the same with
        // a per-window response target, and the pages rely on it (request ids).
        page.HostMessageReceived += OnHostMessage;

        // Restore after the interop exists: the native mini player receives the
        // restored track immediately, even when it starts paused.
        _ = PlayerSession.RestoreAsync();

#if ANDROID
        // In-app YouTube sign-in: the app hosts the login and harvests its cookies
        // (a phone has no browser profile to import from).
        Interop.SignInAsync = () => AndroidSignInPage.ShowAsync();
        Interop.AuthBrowsersProvider = () => new List<string>();

        // Keep downloads alive in the background, with a progress notification.
        Interop.DownloadActivityChanged = (active, title) =>
        {
            var context = Android.App.Application.Context;
            if (active) DownloadService.OnDownloadStarted(context, title);
            else DownloadService.OnDownloadFinished(context);
        };
        Interop.DownloadProgressChanged = progress => DownloadService.OnDownloadProgress(Android.App.Application.Context, progress);

        // Library import: pick files/folders with the platform pickers and copy
        // them into the app sandbox, which is what the scanner can read.
        Interop.PickFilesAsync = title => AndroidFilePickers.PickFilesAsync(title);
        Interop.PickFolderAsync = title => AndroidFilePickers.PickFolderAsync(title);
        Interop.PickSoundFile = title => AndroidFilePickers.PickSoundFileAsync(title);
        Interop.PrepareImportFiles = files => AndroidFilePickers.PrepareFilesAsync(files);
        Interop.PrepareImportFolder = uri => AndroidFilePickers.PrepareFolderAsync(uri);

        // The soundboard editor picks a single file; it needs a real path too.
        Interop.PrepareSoundFile = picked => AndroidFilePickers.PrepareSoundFileAsync(picked);

        // The legacy synchronous dialog (queueing loose files) can only block off
        // the UI thread; the library import above is the supported path.
        Interop.ShowOpenFileDialog = (title, _, _) =>
            MainThread.IsMainThread
                ? null
                : AndroidFilePickers.PickFilesAsync(title).GetAwaiter().GetResult();
#endif

        // Cross-platform image picker for the metadata editor (Android and iOS).
        Interop.PickArtworkFile = () => MobileImagePicker.PickAsync("Choose cover art");

        RemoteControlService.Instance.RegisterMusicEngine(Host.Music);
        AppBootstrap.Initialize();
        RegisterCarMediaBridge();

        // Native mini player for tabs that do not host the music web page. Track
        // changes/play-state events carry everything it displays; the 10 Hz
        // position tick does not need to wake the MAUI UI thread.
        _page.MiniPlayerTapped += () => _page.Select("player");
        _page.MiniPlayTapped += () => MainThread.BeginInvokeOnMainThread(() => Host.Music.TogglePlayPause());
        _page.MiniNextTapped += () => MainThread.BeginInvokeOnMainThread(() => Host.Music.Next());

        if (CarModeState.IsCarMode) ApplyCarMode();

        // Optional local API + MCP server (off by default, see Settings).
        AppIntegrationServer.Instance.Initialize(Host, Interop);
        AppIntegrationServer.Instance.RegisterPlatformCommandHandler(HandleIntegrationPlatformCommandAsync);

        // OS media controls (lock screen, notification, headset/Bluetooth) —
        // the desktop's window does the same for MPRIS/SMTC.
        try { Interop.StartSystemMediaIntegration(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine($"Media session failed: {ex.Message}"); }
    }

    /// <summary>
    /// Host-specific commands for the local API/MCP servers. The stage server
    /// lives in the mobile host (it is Android-only), so it is exposed here and
    /// falls through to the shared interop for every other command.
    /// </summary>
    private static Task<Newtonsoft.Json.Linq.JToken?> HandleIntegrationPlatformCommandAsync(
        string method,
        Newtonsoft.Json.Linq.JObject? arguments,
        System.Threading.CancellationToken cancellationToken)
    {
#if ANDROID
        switch (method)
        {
            case "stageStatus":
                return MainThread.InvokeOnMainThreadAsync(
                    () => (Newtonsoft.Json.Linq.JToken?)Newtonsoft.Json.Linq.JObject.FromObject(StageMirror.StatusObject()));

            case "stageStart":
                return MainThread.InvokeOnMainThreadAsync(() =>
                {
                    StageMirror.Publish();
                    return (Newtonsoft.Json.Linq.JToken?)Newtonsoft.Json.Linq.JObject.FromObject(StageMirror.StatusObject());
                });

            case "stageStop":
                return MainThread.InvokeOnMainThreadAsync(() =>
                {
                    StageMirror.Stop();
                    return (Newtonsoft.Json.Linq.JToken?)Newtonsoft.Json.Linq.JObject.FromObject(StageMirror.StatusObject());
                });
        }
#endif
        return Task.FromResult<Newtonsoft.Json.Linq.JToken?>(null);
    }

    private string? _modeBeforeCar;

    private string? _miniSongPath;
    private string? _miniThumbnail;
    private string? _miniThumbnailTriedPath;
    private Song? _miniCurrentSong;

    private void UpdateNativeMini(Song? song, bool playing)
    {
        if (song == null)
        {
            _miniCurrentSong = null;
            _miniSongPath = null;
            _miniThumbnail = null;
            _miniThumbnailTriedPath = null;
            _page.UpdateMiniPlayer(null, null, false, null);
            return;
        }

        var pathChanged = !string.Equals(_miniSongPath, song.songPath, StringComparison.OrdinalIgnoreCase);
        if (pathChanged)
        {
            _miniSongPath = song.songPath;
            _miniThumbnail = null;
            _miniThumbnailTriedPath = null;
        }

        var thumbnail = _miniThumbnail;
        _page.UpdateMiniPlayer(song.Title, song.Artist, playing, thumbnail);

        if (!string.Equals(_miniThumbnailTriedPath, song.songPath, StringComparison.OrdinalIgnoreCase))
        {
            _miniThumbnailTriedPath = song.songPath;
            var path = song.songPath;
            _ = Task.Run(() =>
            {
                var url = Interop.GetThumbnailDataUrl(path);
                if (!string.Equals(_miniSongPath, path, StringComparison.OrdinalIgnoreCase)) return;
                _miniThumbnail = url;
                _page.UpdateMiniPlayer(song.Title, song.Artist, Host.Music.IsPlayingOrPreparing, url);
            });
        }
    }

    private volatile IReadOnlyList<CarMediaEntry> _carQueueCache = Array.Empty<CarMediaEntry>();
    private Timer? _carQueueSyncTimer;
    private int _carQueueSyncPending;
    private bool _carModeSubscribed;

    private void RegisterCarMediaBridge()
    {
        CarMediaBridge.Register(
            browsePlaylists: () =>
            {
                try
                {
                    return Interop.GetCarPlaylists()
                        .Select(p => new CarPlaylistEntry(p.Id, p.Name, p.Icon, p.SongCount))
                        .ToList();
                }
                catch { return new List<CarPlaylistEntry>(); }
            },
            browsePlaylistSongs: playlistId =>
            {
                try
                {
                    return Interop.GetCarPlaylistSongs(playlistId)
                        .Select(LibraryEntry)
                        .ToList();
                }
                catch { return new List<CarMediaEntry>(); }
            },
            playPlaylist: (playlistId, songId) =>
                Interop.PlayCarPlaylist(playlistId, songId),
            browseLibrary: () =>
            {
                try
                {
                    return Interop.LibraryService.Data.Songs
                        .Where(s => s.FileStatus == FileStatus.Present)
                        .Select(LibraryEntry)
                        .ToList();
                }
                catch { return new List<CarMediaEntry>(); }
            },
            browseQueue: () => _carQueueCache,
            search: query =>
            {
                try
                {
                    return Interop.LibraryService.Data.Search(query ?? string.Empty, 50)
                        .Select(LibraryEntry)
                        .ToList();
                }
                catch { return new List<CarMediaEntry>(); }
            },
            play: PlayCarMediaId);

        CarMediaBridge.SetReady(Host.SetupComplete);
        _carQueueSyncTimer = new Timer(_ => DispatchCarQueueSync(), null, Timeout.Infinite, Timeout.Infinite);

        // Android Auto's queue view reads the framework media-session queue; keep
        // it in step with the engine without waiting for a browse request.
        Host.Music.QueueChanged += OnCarQueueChanged;
        Host.Music.PlaylistQueueChanged += OnCarQueueChanged;
        Host.Music.QueuesChanged += OnCarQueueChanged;
        Host.Music.AutoplayQueueChanged += OnCarQueueChanged;
        CarModeState.Changed += OnCarModeChanged;
        _carModeSubscribed = true;
#if ANDROID
        // The media session may be created after AppHost (or recreated); publish
        // the current queue as soon as it has a token.
        AndroidSessionHolder.SessionChanged += OnCarQueueChanged;
#endif
        OnCarQueueChanged();
    }

    private void OnCarModeChanged(bool enabled)
    {
        if (enabled) OnCarQueueChanged();
    }

    private void OnCarQueueChanged(object? sender, EventArgs e) => OnCarQueueChanged();

    private void OnCarQueueChanged()
    {
        // Queue events can arrive in bursts (playlist import, auto-advance, bulk
        // removals). Coalesce them and build the snapshot on the UI thread once.
        if (Interlocked.Exchange(ref _carQueueSyncPending, 1) != 0) return;
        try { _carQueueSyncTimer?.Change(150, Timeout.Infinite); }
        catch { Interlocked.Exchange(ref _carQueueSyncPending, 0); }
    }

    private void DispatchCarQueueSync()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(RunCarQueueSync);
            return;
        }
        RunCarQueueSync();
    }

    private void RunCarQueueSync()
    {
        // The engine queues are UI-thread collections; snapshot them there and let
        // the car browse/search threads read the immutable snapshot.
        Interlocked.Exchange(ref _carQueueSyncPending, 0);
        var entries = BuildCarQueueEntries();
        _carQueueCache = entries;
        try { CarMediaBridge.NotifyQueueChanged(); } catch { }

#if ANDROID
        // Android Auto's queue is only relevant while a car client / car UI mode
        // is active. Publishing it on every queue change decoded artwork and
        // crossed the binder on the UI thread even on a phone in normal mode.
        if (CarModeState.IsCarMode)
        {
            try { AndroidSessionHolder.UpdateQueue(entries); } catch { }
        }
#endif
    }

    private List<CarMediaEntry> BuildCarQueueEntries()
    {
        var entries = new List<CarMediaEntry>();
        try
        {
            // Build the path index once per snapshot instead of scanning the whole
            // library for every queued row.
            var libraryByPath = new Dictionary<string, LibrarySong>(StringComparer.OrdinalIgnoreCase);
            lock (Interop.LibraryService.Data)
            {
                foreach (var librarySong in Interop.LibraryService.Data.Songs)
                {
                    if (!string.IsNullOrEmpty(librarySong.FilePath))
                        libraryByPath[librarySong.FilePath] = librarySong;
                }
            }

            entries.AddRange(Host.Music.Queue.Select((song, index) =>
                QueueEntry(song, "queue:" + index, libraryByPath)));
            entries.AddRange(Host.Music.PlaylistQueue.Select((song, index) =>
                QueueEntry(song, "plqueue:" + index, libraryByPath)));
        }
        catch { }
        return entries;
    }

    private static CarMediaEntry QueueEntry(
        Song song, string id, IReadOnlyDictionary<string, LibrarySong> libraryByPath)
    {
        LibrarySong? librarySong = null;
        if (!string.IsNullOrEmpty(song.songPath))
            libraryByPath.TryGetValue(song.songPath, out librarySong);

        return new CarMediaEntry(
            id,
            song.Title,
            song.Artist,
            "",
            librarySong?.ThumbnailPath,
            (long)song.Duration.TotalMilliseconds);
    }

    private static CarMediaEntry LibraryEntry(LibrarySong song) => new(
        "library:" + song.Id,
        song.Title,
        song.Artist,
        song.Album,
        song.ThumbnailPath,
        (long)song.Duration.TotalMilliseconds);

    private bool PlayCarMediaId(string mediaId)
    {
        if (string.IsNullOrWhiteSpace(mediaId)) return false;

        if (mediaId.StartsWith("library:", StringComparison.Ordinal))
        {
            var id = mediaId["library:".Length..];
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    var lib = Interop.LibraryService.Data.FindSong(id);
                    if (lib == null || !File.Exists(lib.FilePath)) return;
                    var song = new Song(lib.Title, lib.Artist, lib.ThumbnailPath, lib.Duration, lib.FilePath);
                    Host.Music.ClearQueue(keepCurrent: false);
                    Host.Music.Queue.Add(song);
                    Host.Music.ComputeQueueTimings();
                    Host.Music.PlaySong(song);
                }
                catch { }
            });
            return true;
        }

        if (mediaId.StartsWith("plsong:", StringComparison.Ordinal))
        {
            // plsong:<playlistId>:<songId>; dynamic playlist ids contain a colon.
            var payload = mediaId["plsong:".Length..];
            var separator = payload.LastIndexOf(':');
            if (separator <= 0) return false;
            return Interop.PlayCarPlaylist(payload[..separator], payload[(separator + 1)..]);
        }

        if (mediaId.StartsWith("plqueue:", StringComparison.Ordinal) &&
            int.TryParse(mediaId["plqueue:".Length..], out int playlistIndex))
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    for (int i = 0; i < playlistIndex && Host.Music.PlaylistQueue.Count > 0; i++)
                        Host.Music.RemovePlaylistQueueItem(0);
                    if (Host.Music.PlaylistQueue.Count > 0)
                        Host.Music.AdvanceFromPlaylistQueue();
                }
                catch { }
            });
            return true;
        }

        if (mediaId.StartsWith("queue:", StringComparison.Ordinal) &&
            int.TryParse(mediaId["queue:".Length..], out int queueIndex))
        {
            MainThread.BeginInvokeOnMainThread(() =>
            {
                try
                {
                    while (queueIndex-- > 0 && Host.Music.Queue.Count > 1)
                        Host.Music.RemoveQueueItem(0);
                    if (Host.Music.Queue.Count > 0) Host.Music.PlaySong(Host.Music.Queue[0]);
                }
                catch { }
            });
            return true;
        }

        return false;
    }

    /// <summary>
    /// Android car mode / Android Auto connection: switch to the music-only
    /// layout and remember the previous mode for when the car disconnects.
    /// </summary>
    public void ApplyCarMode()
    {
        if (!MainThread.IsMainThread)
        {
            MainThread.BeginInvokeOnMainThread(ApplyCarMode);
            return;
        }

        if (CarModeState.IsCarMode)
        {
            _modeBeforeCar ??= ConfigService.Instance.Current?.OperatingMode ?? "SongRequests";
            ConfigService.Instance.Update(c => c.OperatingMode = StartupMode.MusicPlayer.ToString());
            _page.EnableCarMode();
        }
        else if (_modeBeforeCar != null)
        {
            var previous = _modeBeforeCar;
            _modeBeforeCar = null;
            ConfigService.Instance.Update(c => c.OperatingMode = previous);
            _page.DisableCarMode(previous);
        }
    }

    private void OnHostMessage(string file, string message)
    {
        try
        {
            // Shell-level messages of the touch music page (which tab it should
            // show, the queue sidebar, the navigation-bar colours). They belong to
            // the mobile shell, not to the shared interop.
            if (TryHandleShellMessage(file, message)) return;

            // Heavy read-only interop builders (home feed/library/playlist JSON)
            // run off the MAUI UI thread; interop marshals UI work and responses
            // through RunOnUi/PostToUi.
            _ = Task.Run(() =>
            {
                try
                {
                    Interop.HandleMessage(message, json => RunOnUi(() => _page.SendTo(file, json)));
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Interop failed for {file}: {ex}");
                }
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Interop failed for {file}: {ex}");
        }
    }

    private bool TryHandleShellMessage(string file, string message)
    {
        Newtonsoft.Json.Linq.JObject request;
        try { request = Newtonsoft.Json.Linq.JObject.Parse(message); }
        catch { return false; }

        if (request["type"]?.ToString() != "request") return false;

        var method = request["method"]?.ToString();
        object? result;

        switch (method)
        {
            case "mobileReady":
                result = new { tab = _page.CurrentTabKey, mode = _page.Mode, car = _page.IsCarMode };
                break;

            case "mobileOpenPlayer":
                _page.Select("player");
                result = new { success = true };
                break;

            case "mobileClosePlayer":
                _page.ClosePlayer();
                result = new { success = true };
                break;

            case "mobileQueueClosed":
                _page.RestoreBaseTab();
                result = new { success = true };
                break;

            case "setLyricsScreenAwake":
                ScreenAwake.SetLyrics(request["enabled"]?.ToObject<bool>() == true);
                result = new { success = true };
                break;

            case "setNavColors":
                _page.SetNavColors(
                    request["primary"]?.ToString(),
                    request["secondary"]?.ToString());
                result = new { success = true };
                break;

            case "mobileMiniVisible":
                _page.SetWebMiniVisible(request["visible"]?.ToObject<bool>() == true);
                result = new { success = true };
                break;

            case "mobilePlayerExpanded":
                _page.SetWebPlayerExpanded(request["expanded"]?.ToObject<bool>() == true);
                result = new { success = true };
                break;

            case "mobileBottomBarVisible":
                _page.SetWebBottomBarVisible(request["visible"]?.ToObject<bool>() == true);
                result = new { success = true };
                break;

            case "stageStatus":
            {
#if ANDROID
                result = StageMirror.StatusObject();
#else
                result = new { running = false };
#endif
                break;
            }

            case "stageStart":
            {
#if ANDROID
                StageMirror.Publish();
                result = StageMirror.StatusObject();
#else
                result = new { running = false, error = "The stage is Android-only." };
#endif
                break;
            }

            case "stageStop":
            {
#if ANDROID
                StageMirror.Stop();
                result = StageMirror.StatusObject();
#else
                result = new { running = false };
#endif
                break;
            }

            default:
                return false;
        }

        var id = request["id"];
        if (id != null)
        {
            var response = Newtonsoft.Json.JsonConvert.SerializeObject(new { type = "response", id, result });
            RunOnUi(() => _page.SendTo(file, response));
        }

        return true;
    }

    private static void RunOnUi(Action action)
    {
        if (MainThread.IsMainThread) action();
        else MainThread.BeginInvokeOnMainThread(action);
    }

    private static void RunOnUiBlocking(Action action)
    {
        if (MainThread.IsMainThread) action();
        else MainThread.InvokeOnMainThreadAsync(action).GetAwaiter().GetResult();
    }

    private static void PostToUi(Action action) => MainThread.BeginInvokeOnMainThread(action);

    public void Dispose()
    {
        Host.Music.QueueChanged -= OnCarQueueChanged;
        Host.Music.PlaylistQueueChanged -= OnCarQueueChanged;
        Host.Music.QueuesChanged -= OnCarQueueChanged;
        Host.Music.AutoplayQueueChanged -= OnCarQueueChanged;
        if (_carModeSubscribed)
        {
            try { CarModeState.Changed -= OnCarModeChanged; } catch { }
            _carModeSubscribed = false;
        }
#if ANDROID
        try { AndroidSessionHolder.SessionChanged -= OnCarQueueChanged; } catch { }
#endif
        var timer = Interlocked.Exchange(ref _carQueueSyncTimer, null);
        try { timer?.Dispose(); } catch { }
        try { PlayerSession.Dispose(); } catch { }
        try { Interop.QuitRequested = null; } catch { }
        try { AppBootstrap.Shutdown(); } catch { }
    }
}
