using System;
using System.IO;
using System.Linq;
using SongRequestDesktopV2Rewrite.Integration;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

/// <summary>
/// Deletion guard, not a behaviour test: every command/control listed here is a
/// shipped feature. If a refactor removes one, this fails before users notice.
/// </summary>
public class FeatureInventoryTests
{
    private static readonly string[] CriticalCommands =
    {
        // playback + queue
        "playPause", "skipNext", "skipPrevious", "stop", "seek", "setVolume", "setCrossfade",
        "shuffleQueue", "clearQueue", "removeQueueItem", "moveQueueItem",
        "removePlaylistQueueItem", "movePlaylistQueueItem", "clearPlaylistQueue",
        "playLibrarySong", "queueLibrarySong", "queueLibrarySongs", "playLibrarySongNext",
        "setAutoplayEnabled", "playAutoplayItem",
        // artists/albums/library
        "getArtist", "playArtist", "shuffleArtist", "queueArtist",
        "getAlbum", "playAlbum", "shuffleAlbum", "queueAlbum",
        "searchLibrary", "getHomeFeed", "getPlaylists", "playPlaylist", "queuePlaylist",
        // player features
        "getEqualizer", "setEqualizer", "setEqualizerEnabled", "setEqualizerPreset",
        "getSleepTimer", "startSleepTimer", "cancelSleepTimer",
        "getSongAnalysis", "analyzeSong", "generateKaraokeVersion",
        "showMusicPlayer", "showPresentation", "showSoundboard", "showVisualization",
        "musicPlayerReady", "getVolumeCrossfade", "getMusicAudioDevices", "setMusicOutputDevice",
        // settings/media
        "saveSettings", "getSettings"
    };

    private static readonly string[] DesktopUiIds =
    {
        "btn-prev", "btn-play", "btn-next", "btn-shuffle", "btn-repeat",
        "volume-slider", "crossfade-slider", "btn-device", "btn-expand",
        "queue-list", "btn-clear-queue", "btn-add-files", "btn-add-next",
        "view-artist-detail", "artist-detail-play", "artist-detail-shuffle",
        "artist-detail-queue", "artist-detail-refresh", "artist-detail-albums", "artist-detail-tracks",
        "view-album-detail", "album-detail-play", "album-detail-queue",
        "btn-equalizer", "btn-sleep-timer", "btn-analysis", "btn-settings", "btn-share",
        "context-menu", "btn-presentation", "btn-visualization"
    };

    private static readonly string[] MobileUiIds =
    {
        "mm-artist", "mm-view-artist", "mm-artist-play", "mm-artist-shuffle",
        "mm-artist-queue", "mm-artist-refresh", "mm-artist-albums", "mm-artist-tracks",
        "mm-view-album", "mm-album-play", "mm-album-queue",
        "mm-queue", "mm-play", "mm-next", "mm-prev"
    };

    [Fact]
    public void CriticalCommandsAreStillDiscoverable()
    {
        var names = CommandCatalog.Names;
        var missing = CriticalCommands.Where(name => !names.Contains(name, StringComparer.Ordinal)).ToArray();
        Assert.True(missing.Length == 0, "missing commands: " + string.Join(", ", missing));
    }

    [Fact]
    public void CriticalDesktopAndMobileControlsStillExist()
    {
        var root = FindRepoRoot();
        var desktop = File.ReadAllText(Path.Combine(root, "SongRequestDesktopV2Rewrite", "newui", "musicplayer.html"));
        var mobile = File.ReadAllText(Path.Combine(root, "SongRequestDesktopV2Rewrite", "newui", "mobilemusic.html"));

        var missingDesktop = DesktopUiIds.Where(id => !desktop.Contains("id=\"" + id + "\"", StringComparison.Ordinal)).ToArray();
        var missingMobile = MobileUiIds.Where(id => !mobile.Contains("id=\"" + id + "\"", StringComparison.Ordinal)).ToArray();

        Assert.True(missingDesktop.Length == 0, "missing desktop controls: " + string.Join(", ", missingDesktop));
        Assert.True(missingMobile.Length == 0, "missing mobile controls: " + string.Join(", ", missingMobile));
    }

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SongRequestDesktopV2Rewrite.slnx")))
                return dir.FullName;
            dir = dir.Parent;
        }

        throw new InvalidOperationException("Could not locate the repository root from " + AppContext.BaseDirectory);
    }
}
