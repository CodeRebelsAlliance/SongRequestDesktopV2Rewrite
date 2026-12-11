using System;
using System.Collections.Generic;
using System.Linq;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Applies the shared queue to the host's authoritative <see cref="MusicEngine"/>.
/// Only the host runs this; other members keep their own local player untouched.
/// Existing non-ListenTogether queue rows are preserved.
/// </summary>
public sealed class ListenTogetherHostCoordinator
{
    private readonly MusicEngine _music;
    private readonly ListenTogetherLibraryService _library;
    private readonly Func<string?> _selfMachineId;

    public ListenTogetherHostCoordinator(MusicEngine music,
        ListenTogetherLibraryService library, Func<string?> selfMachineId)
    {
        _music = music;
        _library = library;
        _selfMachineId = selfMachineId;
    }

    public void Apply(ListenTogetherLobby? lobby)
    {
        if (lobby == null)
        {
            _music.PrefetchAhead = 1;
            return;
        }
        if (lobby.IsClosed) return;
        if (!string.Equals(lobby.HostMachineId, _selfMachineId(),
                StringComparison.Ordinal)) return;
        _music.PrefetchAhead = Math.Max(2, _music.PrefetchAhead);

        var desired = lobby.Queue.OrderBy(item => item.Position).ToList();
        var desiredIds = desired.Select(item => item.Id)
            .ToHashSet(StringComparer.Ordinal);
        var desiredById = desired.ToDictionary(item => item.Id,
            StringComparer.Ordinal);

        // Drop rows that left the shared queue, or remote rows whose source went
        // away. Never remove index 0: that is the track currently loaded.
        int firstRemovable = _music.IsPlaybackActive ? 1 : 0;
        for (int index = _music.Queue.Count - 1; index >= firstRemovable; index--)
        {
            var song = _music.Queue[index];
            if (song.ListenTogetherItemId == null) continue;
            bool keep = desiredIds.Contains(song.ListenTogetherItemId);
            if (keep && desiredById.TryGetValue(song.ListenTogetherItemId, out var item) &&
                !string.Equals(item.SourceMachineId, _selfMachineId(),
                    StringComparison.Ordinal) &&
                string.IsNullOrWhiteSpace(item.AudioUrl))
                keep = false;
            if (!keep) _music.RemoveQueueItem(index);
        }

        foreach (var item in desired)
        {
            var song = _music.Queue.FirstOrDefault(row =>
                string.Equals(row.ListenTogetherItemId, item.Id, StringComparison.Ordinal));
            if (song == null)
            {
                if (string.Equals(item.SourceMachineId, _selfMachineId(),
                        StringComparison.Ordinal))
                {
                    song = _library.ResolveLocalSong(item.SongId);
                    if (song == null) continue;
                }
                else
                {
                    // The source member uploads encoded audio ahead of time; the
                    // host streams it directly through FFmpeg.
                    string? audioUrl = _library.ResolveStreamUrl(item.AudioUrl);
                    if (string.IsNullOrWhiteSpace(audioUrl)) continue;
                    song = new Song(item.Title, item.Artist, null,
                        TimeSpan.FromMilliseconds(Math.Max(0, item.DurationMs)),
                        audioUrl);
                }
                ApplyMetadata(song, item);
                _music.AddSong(song);
            }
            else
            {
                ApplyMetadata(song, item);
            }
        }

        ReorderSharedTail(desired);
    }

    private void ReorderSharedTail(IReadOnlyList<ListenTogetherQueueItem> desired)
    {
        var shared = _music.Queue
            .Where(song => song.ListenTogetherItemId != null)
            .ToList();
        if (shared.Count < 2) return;
        int start = _music.Queue.IndexOf(shared[0]);
        if (start <= 0) return; // never disturb the now-playing slot

        var byId = shared.ToDictionary(song => song.ListenTogetherItemId!,
            StringComparer.Ordinal);
        int offset = 0;
        foreach (var item in desired)
        {
            if (!byId.TryGetValue(item.Id, out var song)) continue;
            int current = _music.Queue.IndexOf(song);
            int target = start + offset;
            if (current != target && target > 0)
                _music.MoveQueueItem(current, target);
            offset++;
        }
    }

    private void ApplyMetadata(Song song, ListenTogetherQueueItem item)
    {
        song.ListenTogetherItemId = item.Id;
        song.ListenTogetherSourceMachineId = item.SourceMachineId;
        song.ListenTogetherSourceMachineName = item.SourceMachineName;
        song.ListenTogetherAddedByName = item.AddedByName;
        song.ListenTogetherSongId = item.SongId;
        song.ListenTogetherAddedByMachineId = item.AddedByMachineId;
        song.ListenTogetherFileKey = item.FileKey;
        song.ListenTogetherArtworkUrl = item.ArtworkUrl;
        string? audioUrl = _library.ResolveStreamUrl(item.AudioUrl);
        if (!string.IsNullOrWhiteSpace(audioUrl) &&
            !string.Equals(song.songPath, audioUrl, StringComparison.Ordinal) &&
            !_music.IsPlaying)
            song.songPath = audioUrl;
        if (!string.IsNullOrWhiteSpace(item.Title)) song.Title = item.Title;
        if (!string.IsNullOrWhiteSpace(item.Artist)) song.Artist = item.Artist;
        if (item.DurationMs > 0)
        {
            song.Duration = TimeSpan.FromMilliseconds(item.DurationMs);
            song.length = TimeDisplay.Clock(song.Duration);
        }
    }
}
