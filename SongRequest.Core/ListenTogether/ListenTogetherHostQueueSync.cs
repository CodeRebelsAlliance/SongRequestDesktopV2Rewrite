using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Publishes the host's authoritative MusicEngine queue to the room. Guests see
/// and mutate this same queue; there is no second ListenTogether queue.
/// </summary>
public sealed class ListenTogetherHostQueueSync : IDisposable
{
    private readonly MusicEngine _music;
    private readonly ListenTogetherClient _client;
    private readonly ListenTogetherLibraryService _library;
    private readonly Func<string?> _selfMachineId;
    private readonly Func<string?> _selfMachineName;
    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private string? _lobbyId;
    private int _pending;
    private int _disposed;

    public ListenTogetherHostQueueSync(MusicEngine music, ListenTogetherClient client,
        ListenTogetherLibraryService library, Func<string?> selfMachineId,
        Func<string?> selfMachineName)
    {
        _music = music;
        _client = client;
        _library = library;
        _selfMachineId = selfMachineId;
        _selfMachineName = selfMachineName;
        _music.QueueChanged += OnQueueChanged;
        _music.QueuesChanged += OnQueueChanged;
    }

    public void Start(string lobbyId)
    {
        lock (_sync)
        {
            _lobbyId = lobbyId;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
        }
        Schedule();
    }

    public void Stop()
    {
        lock (_sync)
        {
            _lobbyId = null;
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        }
    }

    private void OnQueueChanged(object? sender, EventArgs args) => Schedule();

    private void Schedule()
    {
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        CancellationToken token;
        string? lobby;
        lock (_sync)
        {
            token = _cts?.Token ?? CancellationToken.None;
            lobby = _lobbyId;
        }
        if (string.IsNullOrWhiteSpace(lobby) || token.IsCancellationRequested)
        {
            Interlocked.Exchange(ref _pending, 0);
            return;
        }
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, token).ConfigureAwait(false);
                await PublishAsync(lobby, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                ListenTogetherDiagnostics.Record("host queue sync: " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref _pending, 0);
            }
        }, token);
    }

    private async Task PublishAsync(string lobbyId, CancellationToken token)
    {
        string self = _selfMachineId() ?? string.Empty;
        string selfName = _selfMachineName() ?? "Host";
        var items = new List<ListenTogetherQueueItem>();
        lock (_music.Queue)
        {
            int index = 0;
            foreach (var song in _music.Queue)
            {
                string id = song.ListenTogetherItemId ?? StableId(song.songPath, index);
                song.ListenTogetherItemId = id;
                string? librarySongId = song.ListenTogetherSongId;
                if (string.IsNullOrWhiteSpace(librarySongId))
                {
                    var librarySong = _library.FindByPath(song.songPath);
                    librarySongId = librarySong?.Id;
                }
                items.Add(new ListenTogetherQueueItem
                {
                    Id = id,
                    Position = index + 1,
                    SourceMachineId = song.ListenTogetherSourceMachineId ?? self,
                    SourceMachineName = song.ListenTogetherSourceMachineName ?? selfName,
                    SongId = librarySongId ?? "host:" + id,
                    Title = song.Title ?? string.Empty,
                    Artist = song.Artist ?? string.Empty,
                    Album = string.Empty,
                    DurationMs = (long)Math.Max(0, song.Duration.TotalMilliseconds),
                    ArtworkUrl = song.ListenTogetherArtworkUrl,
                    FileKey = song.ListenTogetherFileKey ?? string.Empty,
                    AddedByMachineId = song.ListenTogetherAddedByMachineId ?? self,
                    AddedByName = song.ListenTogetherAddedByName ?? selfName,
                    Availability = "ready",
                });
                index++;
            }
        }
        await _client.SyncHostQueueAsync(lobbyId, items, null, token)
            .ConfigureAwait(false);
    }

    private static string StableId(string? path, int index)
    {
        string key = (path ?? string.Empty) + "|" + index;
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(key));
        return "host-" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _music.QueueChanged -= OnQueueChanged;
        _music.QueuesChanged -= OnQueueChanged;
        Stop();
    }
}
