using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SongRequestDesktopV2Rewrite;
using SongRequestDesktopV2Rewrite.ListenTogether;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

public class ListenTogetherLibraryTests
{
    [Fact]
    public async Task PublishLibrary_MapsSanitizedPagesWithoutPaths()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        AddSong(library, "song-1", "First", "Artist", 120);
        AddSong(library, "song-2", "Second", "Artist", 180);
        var backend = new LibraryBackend();
        using var client = NewClient(backend);
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");

        int count = await service.PublishLibraryAsync("lobby-1");

        Assert.Equal(2, count);
        Assert.Single(backend.Bodies);
        Assert.Contains("\"reset\":true", backend.Bodies[0]);
        Assert.Contains("\"songId\":\"song-1\"", backend.Bodies[0]);
        Assert.DoesNotContain("filePath", backend.Bodies[0]);
        Assert.DoesNotContain(library.Data.Songs[0].FilePath, backend.Bodies[0]);
    }

    [Fact]
    public async Task PublishLibrary_SplitsLargeLibrariesIntoBoundedPages()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        for (int index = 0; index < 250; index++)
            AddSong(library, "bulk-" + index, "Song " + index, "Artist", 60);
        var backend = new LibraryBackend();
        using var client = NewClient(backend);
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");

        int count = await service.PublishLibraryAsync("lobby-1");

        Assert.Equal(250, count);
        Assert.Equal(2, backend.Bodies.Count);
        Assert.Contains("\"reset\":true", backend.Bodies[0]);
        Assert.Contains("\"reset\":false", backend.Bodies[1]);
        Assert.Equal(200, CountSongs(backend.Bodies[0]));
        Assert.Equal(50, CountSongs(backend.Bodies[1]));
    }

    private static int CountSongs(string body)
        => JObject.Parse(body)["songs"]?.Count() ?? 0;

    [Fact]
    public async Task Search_MergesLocalAndRemoteHitsAndDedupes()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        AddSong(library, "local-1", "Shared Song", "Artist", 200);
        var backend = new LibraryBackend
        {
            SearchJson = """
                {"success":true,"songs":[
                  {"songId":"remote-1","sourceMachineId":"machine-2","sourceMachineName":"Friend-PC",
                   "title":"Shared Song","artist":"Artist","album":"","durationMs":200000,
                   "fileKey":"remote-1","availability":"ready"},
                  {"songId":"remote-2","sourceMachineId":"machine-2","sourceMachineName":"Friend-PC",
                   "title":"Only Remote","artist":"Other","album":"","durationMs":90000,
                   "fileKey":"remote-2","availability":"ready"}
                ]}
                """,
        };
        using var client = NewClient(backend);
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");

        var results = await service.SearchAsync("lobby-1", "song");

        Assert.Equal(2, results.Count);
        var shared = Assert.Single(results, result => result.Song.Title == "Shared Song");
        Assert.True(shared.IsLocal);
        Assert.Contains("Studio-PC", shared.Sources);
        Assert.Contains("Friend-PC", shared.Sources);
    }

    [Fact]
    public async Task Browse_ReturnsEveryRemoteCatalogRowWithoutAQuery()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        var backend = new LibraryBackend
        {
            SearchJson = """
                {"success":true,"songs":[
                  {"songId":"remote-1","sourceMachineId":"machine-2","sourceMachineName":"Friend-PC",
                   "title":"Remote One","artist":"Artist","album":"","durationMs":100000,
                   "fileKey":"remote-1","availability":"ready"},
                  {"songId":"remote-2","sourceMachineId":"machine-3","sourceMachineName":"Other-PC",
                   "title":"Remote Two","artist":"Artist","album":"","durationMs":120000,
                   "fileKey":"remote-2","availability":"ready"}
                ]}
                """,
        };
        using var client = NewClient(backend);
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");

        var results = await service.BrowseAsync("lobby-1", 100);

        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.False(result.IsLocal));
        Assert.Contains(results, result => result.Song.Title == "Remote One" &&
            result.Sources.Contains("Friend-PC"));
        Assert.Contains(results, result => result.Song.Title == "Remote Two" &&
            result.Sources.Contains("Other-PC"));
        Assert.Contains(backend.Requests, uri => uri.Query.Contains("query=&", StringComparison.Ordinal));
    }

    [Fact]
    public async Task UploadLibraryArtwork_UploadsCachedThumbnailsForCatalogSongs()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        AddSong(library, "song-1", "First", "Artist", 120);
        AddSong(library, "song-2", "Second", "Artist", 180);
        string thumbnail = Path.Combine(Path.GetTempPath(),
            "lt-artwork-" + Guid.NewGuid().ToString("N") + ".png");
        File.WriteAllBytes(thumbnail, new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3 });
        library.Data.Songs.Single(song => song.Id == "song-1").ThumbnailPath = thumbnail;
        var backend = new LibraryBackend();
        using var client = NewClient(backend);
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");

        await service.PublishLibraryAsync("lobby-1");
        backend.Requests.Clear();
        await service.UploadLibraryArtworkAsync("lobby-1");

        Assert.Contains(backend.Requests, uri =>
            uri.AbsolutePath.EndsWith("/library/song-1/artwork", StringComparison.Ordinal));
        Assert.DoesNotContain(backend.Requests, uri =>
            uri.AbsolutePath.EndsWith("/library/song-2/artwork", StringComparison.Ordinal));
    }

    [Fact]
    public void Coordinator_AppliesLocalQueueAndPreservesUnrelatedRows()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        string path = AddSong(library, "song-1", "First", "Artist", 120);
        var music = new MusicEngine { ConfigAccessor = () => NoNormalization() };
        var other = new Song("Other", "Artist", null, TimeSpan.FromSeconds(10), path);
        music.AddSong(other);
        var backend = new LibraryBackend();
        using var client = NewClient(backend);
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");
        var coordinator = new ListenTogetherHostCoordinator(music, service, () => "machine-1");

        var lobby = new ListenTogetherLobby
        {
            Id = "lobby-1",
            HostMachineId = "machine-1",
            Queue =
            {
                new ListenTogetherQueueItem
                {
                    Id = "q1",
                    Position = 1,
                    SourceMachineId = "machine-1",
                    SourceMachineName = "Studio-PC",
                    SongId = "song-1",
                    Title = "First",
                    Artist = "Artist",
                    AddedByName = "Friend-PC",
                    DurationMs = 120000,
                },
            },
        };

        coordinator.Apply(lobby);

        Assert.Equal(2, music.Queue.Count);
        Assert.Same(other, music.Queue[0]);
        Assert.Equal("q1", music.Queue[1].ListenTogetherItemId);
        Assert.Equal("Friend-PC", music.Queue[1].ListenTogetherAddedByName);

        lobby.Queue.Clear();
        coordinator.Apply(lobby);
        Assert.Single(music.Queue);
        Assert.Same(other, music.Queue[0]);
    }

    [Fact]
    public void Coordinator_SkipsRemoteSourcesUntilTheRelayExists()
    {
        TestSupport.ResetLibrary();
        using var library = new LibraryService();
        var music = new MusicEngine { ConfigAccessor = () => NoNormalization() };
        using var client = NewClient(new LibraryBackend());
        var service = new ListenTogetherLibraryService(library, client,
            () => "machine-1", () => "Studio-PC");
        var coordinator = new ListenTogetherHostCoordinator(music, service, () => "machine-1");

        coordinator.Apply(new ListenTogetherLobby
        {
            Id = "lobby-1",
            HostMachineId = "machine-1",
            Queue =
            {
                new ListenTogetherQueueItem
                {
                    Id = "remote-q",
                    Position = 1,
                    SourceMachineId = "machine-2",
                    SongId = "remote-song",
                },
            },
        });

        Assert.Empty(music.Queue);
    }

    private static string AddSong(LibraryService library, string id, string title,
        string artist, int seconds)
    {
        string path = Path.Combine(Path.GetTempPath(), id + ".mp3");
        File.WriteAllBytes(path, new byte[] { 0 });
        var song = new LibrarySong
        {
            Id = id,
            Title = title,
            Artist = artist,
            Album = "Album",
            Duration = TimeSpan.FromSeconds(seconds),
            FilePath = path,
            FileStatus = FileStatus.Present,
        };
        library.Data.Songs.Add(song);
        library.Data.RebuildIndex();
        return path;
    }

    private static ListenTogetherClient NewClient(HttpMessageHandler handler) => new()
    {
        AutoPolling = false,
        ConfigAccessor = () => new Config
        {
            ListenTogetherEnabled = true,
            Address = "http://backend.test",
            ListenTogetherMachineId = "machine-1",
            ListenTogetherMachineToken = "token-123",
            ListenTogetherDisplayName = "Studio-PC",
        },
        ConfigUpdater = _ => { },
        HttpClientOverride = new HttpClient(handler),
    };

    private static Config NoNormalization() => new()
    {
        NormalizeVolume = false,
        NormalizationActive = false,
    };

    private sealed class LibraryBackend : HttpMessageHandler
    {
        public List<string> Bodies { get; } = new();
        public List<Uri> Requests { get; } = new();
        public string SearchJson { get; set; } = "{\"success\":true,\"songs\":[]}";

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            if (request.Content != null)
                Bodies.Add(await request.Content.ReadAsStringAsync(cancellationToken));
            string json = request.RequestUri!.AbsolutePath.EndsWith("/library",
                StringComparison.Ordinal)
                ? SearchJson
                : "{\"success\":true}";
            await Task.Yield();
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }
}
