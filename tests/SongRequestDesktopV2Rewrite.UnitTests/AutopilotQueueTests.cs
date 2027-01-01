using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Threading.Tasks;
using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

/// <summary>
/// Autopilot must add a sent-in request to the queue once. Before this fix the
/// fetched-id set was only kept in memory, so every app restart treated the whole
/// send-in list as new and appended it to the restored queue again.
/// </summary>
public class AutopilotQueueTests
{
    private sealed class Sandbox : IDisposable
    {
        private readonly string _root = Path.Combine(TestSupport.NewTempDir(), "autopilot");
        private readonly string _download = AppPaths.DownloadPath;
        private readonly string _dataRoot = AppPaths.DataRoot;
        private readonly string _appData = AppPaths.AppDataDir;
        private readonly string? _container = DownloadedAudio.PreferredContainer;

        public string Downloads { get; }

        public Sandbox()
        {
            Downloads = Path.Combine(_root, "downloadedvideos");
            Directory.CreateDirectory(Downloads);
            AppPaths.DataRoot = _root;
            AppPaths.AppDataDir = Path.Combine(_root, "appdata");
            AppPaths.DownloadPath = Downloads;
            DownloadedAudio.PreferredContainer = null;
        }

        public void SeedDownloadedVideo(HeadlessHost host, string videoId)
        {
            var path = Path.Combine(Downloads, videoId + ".mp3");
            File.WriteAllBytes(path, new byte[32 * 1024]);

            var data = host.Engine.Cache.GetOrCreate(videoId);
            data.Title = "Song " + videoId;
            data.Creator = "Artist";
            data.DurationTicks = TimeSpan.FromSeconds(30).Ticks;
            data.SubtitlesFetched = true; // keep AddVideoPanel offline in tests
            host.SaveVideoDataCache();
        }

        public void Dispose()
        {
            DownloadedAudio.PreferredContainer = _container;
            AppPaths.DownloadPath = _download;
            AppPaths.DataRoot = _dataRoot;
            AppPaths.AppDataDir = _appData;
        }
    }

    private static async Task WithAutoEnqueueAsync(Func<Task> test)
    {
        var cfg = ConfigService.Instance.Current!;
        var previous = cfg.AutoEnqueue;
        cfg.AutoEnqueue = true;
        try { await test(); }
        finally { cfg.AutoEnqueue = previous; }
    }

    [Fact]
    public async Task Autopilot_QueuesANewRequestOnlyOnce_AcrossHostRestarts()
    {
        using var sandbox = new Sandbox();
        await WithAutoEnqueueAsync(async () =>
        {
            var videoId = "autoq" + Guid.NewGuid().ToString("N")[..6];
            var url = $"https://www.youtube.com/watch?v={videoId}";

            var first = new HeadlessHost(new List<Cookie>());
            first.SetupComplete = true;
            first.InitialLoadComplete = true;
            sandbox.SeedDownloadedVideo(first, videoId);

            await first.AddVideoPanelAsync(url);

            Assert.Single(first.Music.Queue);
            Assert.Equal(videoId, Path.GetFileNameWithoutExtension(first.Music.Queue[0].songPath));
            Assert.True(first.Engine.Cache.TryGet(videoId, out var firstData));
            Assert.True(firstData!.RequestQueued);
            Assert.Contains(videoId, first.fetchedYtids);
            Assert.True(File.Exists(Path.Combine(AppPaths.AppDataDir, "fetched-ytids.json")));

            // A restart reloads both the fetched set and the persistent queued marker.
            var restored = new HeadlessHost(new List<Cookie>());
            restored.SetupComplete = true;
            restored.InitialLoadComplete = true;
            Assert.Contains(videoId, restored.fetchedYtids);
            Assert.False(restored.Music.Queue.Count > 0);

            await restored.AddVideoPanelAsync(url);

            Assert.Empty(restored.Music.Queue);

            // A genuinely new request still queues exactly once on the restarted host.
            var nextId = "autoq" + Guid.NewGuid().ToString("N")[..6];
            sandbox.SeedDownloadedVideo(restored, nextId);
            await restored.AddVideoPanelAsync($"https://www.youtube.com/watch?v={nextId}");
            await restored.AddVideoPanelAsync($"https://www.youtube.com/watch?v={nextId}");

            Assert.Single(restored.Music.Queue);
            Assert.Equal(nextId, Path.GetFileNameWithoutExtension(restored.Music.Queue[0].songPath));

            // Explicit user queueing is still allowed even after the request was handled.
            await restored.QueueSongById(videoId);
            Assert.Equal(2, restored.Music.Queue.Count);
        });
    }

    [Fact]
    public async Task Autopilot_SkipsARequestAlreadyRestoredInTheQueue()
    {
        using var sandbox = new Sandbox();
        await WithAutoEnqueueAsync(async () =>
        {
            var videoId = "autoq" + Guid.NewGuid().ToString("N")[..6];
            var host = new HeadlessHost(new List<Cookie>());
            host.SetupComplete = true;
            host.InitialLoadComplete = true;
            sandbox.SeedDownloadedVideo(host, videoId);

            // Simulates the first run after updating from an older version: the
            // old session already has the song, but no RequestQueued marker exists.
            var path = Path.Combine(sandbox.Downloads, videoId + ".mp3");
            host.Music.Queue.Add(new Song("Existing", "Artist", null, TimeSpan.FromSeconds(30), path));

            await host.AddVideoPanelAsync($"https://www.youtube.com/watch?v={videoId}");

            Assert.Single(host.Music.Queue);
            Assert.True(host.Engine.Cache.TryGet(videoId, out var data));
            Assert.True(data!.RequestQueued);
        });
    }

    [Fact]
    public void RequestQueuedMarker_PersistsAndResetsWhenRequestLeavesTheList()
    {
        using var sandbox = new Sandbox();
        _ = sandbox;

        var cache = new VideoCache();
        var firstId = "mark" + Guid.NewGuid().ToString("N")[..6];
        var secondId = "mark" + Guid.NewGuid().ToString("N")[..6];

        Assert.True(cache.TryMarkRequestQueued(firstId));
        Assert.False(cache.TryMarkRequestQueued(firstId));
        Assert.True(cache.TryMarkRequestQueued(secondId));
        cache.Save();

        var reloaded = new VideoCache();
        Assert.False(reloaded.TryMarkRequestQueued(firstId));

        // firstId stays active, secondId is no longer in the send-in list.
        Assert.True(reloaded.ResetRequestQueuedExcept(new HashSet<string> { firstId }));
        Assert.False(reloaded.TryMarkRequestQueued(firstId));
        Assert.True(reloaded.TryMarkRequestQueued(secondId));
    }
}
