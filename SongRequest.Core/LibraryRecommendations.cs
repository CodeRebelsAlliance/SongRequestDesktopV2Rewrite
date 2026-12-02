using System;
using System.Collections.Generic;
using System.Linq;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Library recommendation engine described in <c>docs/library-data-models.md</c>.
///
/// Candidates are scored from several signals that share the documented weights:
/// artist/album affinity, genre affinity, fresh discovery, similarity to the recent
/// listening (including tempo/energy) and collaborative data when a server provides
/// it. Explicit feedback (completed plays, skips) and the engine's own past
/// suggestions modulate the score so it does not keep pushing the same tracks.
///
/// Selection is diversified: a batch is not filled with one artist. The caller can
/// exclude the current queue/playlist, which is what autoplay uses.
/// </summary>
public static class RecommendationEngine
{
    // Signal weights — keep in sync with docs/library-data-models.md.
    public const double ArtistAffinityWeight = 0.30;
    public const double GenreAffinityWeight = 0.20;
    public const double FreshDiscoveryWeight = 0.25;
    public const double RecentlyEnjoyedWeight = 0.15;
    public const double CollaborativeWeight = 0.10;

    /// <summary>Half-life (days) of a play's influence on affinity.</summary>
    private const double AffinityHalfLifeDays = 14.0;

    /// <summary>How many recent plays feed the "recently enjoyed" similarity.</summary>
    private const int RecentSeedCount = 20;

    /// <summary>How many of the most recently played songs are kept out of the suggestions.</summary>
    private const int ExcludeRecentlyPlayedCount = 3;

    /// <summary>Discount applied to songs the engine suggested and the listener skipped.</summary>
    private const double EchoChamberDiscount = 0.5;

    /// <summary>Default diversity cap: how many tracks from one artist in a batch.</summary>
    public const int DefaultMaxPerArtist = 2;

    /// <summary>Days after which a well-liked, unplayed-recently track is a rediscovery.</summary>
    private const double RediscoveryDays = 45;

    public sealed record ScoredSong(LibrarySong Song, double Score, string Reason, string Signal);

    /// <summary>
    /// Scores the library and returns the best <paramref name="count"/> suggestions,
    /// highest score first.
    /// </summary>
    /// <param name="data">The library (songs + play history).</param>
    /// <param name="count">Maximum number of suggestions.</param>
    /// <param name="nowUtc">"Now" — injectable so the affinity decay is testable.</param>
    /// <param name="excludeIds">Song IDs or file paths that must not be suggested (queue).</param>
    /// <param name="seedSongPath">The track that is playing; its tempo is used as a continuity hint.</param>
    /// <param name="maxPerArtist">Diversity cap per artist in one batch (0 disables it).</param>
    public static List<ScoredSong> Recommend(
        LibraryData data,
        int count = 20,
        DateTime? nowUtc = null,
        IReadOnlyCollection<string>? excludeIds = null,
        string? seedSongPath = null,
        int maxPerArtist = DefaultMaxPerArtist)
    {
        var result = new List<ScoredSong>();
        if (data == null || count <= 0) return result;

        var now = nowUtc ?? DateTime.UtcNow;
        var excluded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (excludeIds != null)
        {
            foreach (var value in excludeIds)
            {
                if (!string.IsNullOrWhiteSpace(value)) excluded.Add(value);
            }
        }

        // Only library-indexed, playable songs can be suggested.
        var candidates = data.Songs
            .Where(s => s != null &&
                        s.FileStatus == FileStatus.Present &&
                        !string.IsNullOrEmpty(s.FilePath) &&
                        !excluded.Contains(s.Id) &&
                        !excluded.Contains(s.FilePath))
            .ToList();
        if (candidates.Count == 0) return result;

        var byId = candidates.ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);
        var history = data.PlayHistory ?? new List<PlayHistoryEntry>();

        var artistAffinity = BuildAffinity(history, byId, now, s => Normalize(s.Artist));
        var genreAffinity = BuildAffinity(history, byId, now, s => Normalize(s.Genre));
        var albumAffinity = BuildAffinity(history, byId, now, s => Normalize(s.Album));

        // Seed songs for the similarity signal: what was played recently, newest first.
        var recentSeeds = history
            .OrderByDescending(e => e.PlayedUtc)
            .Select(e => byId.TryGetValue(e.SongId, out var s) ? s : null)
            .Where(s => s != null)
            .Take(RecentSeedCount)
            .Select(s => s!)
            .ToList();
        var seedVectors = recentSeeds.Select(s => (Song: s, Vector: Features(s))).ToList();

        var seedSong = FindByPath(candidates, seedSongPath) ?? recentSeeds.FirstOrDefault();
        var seedBpm = seedSong?.Bpm ?? 0;

        var recentlyPlayedIds = new HashSet<string>(
            candidates
                .Where(s => s.LastPlayedUtc.HasValue)
                .OrderByDescending(s => s.LastPlayedUtc!.Value)
                .Take(ExcludeRecentlyPlayedCount)
                .Select(s => s.Id),
            StringComparer.OrdinalIgnoreCase);

        // Per-song reaction to the engine's own past suggestions.
        var suggestedIds = new HashSet<string>(
            history.Where(e => IsRecommendationTrigger(e.Trigger)).Select(e => e.SongId),
            StringComparer.OrdinalIgnoreCase);
        var skippedSuggestedIds = new HashSet<string>(
            history.Where(e => IsRecommendationTrigger(e.Trigger) && !e.Completed)
                    .GroupBy(e => e.SongId, StringComparer.OrdinalIgnoreCase)
                    .Where(g => g.All(e => !e.Completed))
                    .Select(g => g.Key),
            StringComparer.OrdinalIgnoreCase);

        // Explicit feedback per song: a listener who repeatedly skipped a track is
        // telling the engine more than a raw play count does.
        var feedback = BuildFeedback(history, byId);

        foreach (var song in candidates)
        {
            if (recentlyPlayedIds.Contains(song.Id)) continue;

            double artist = Math.Max(
                Lookup(artistAffinity, Normalize(song.Artist)),
                Lookup(albumAffinity, Normalize(song.Album)) * 0.92);
            double genre = Lookup(genreAffinity, Normalize(song.Genre));
            double fresh = Freshness(song);
            var songVector = Features(song);
            var (recent, seed, rediscovery) = RecentlyEnjoyed(song, songVector, seedVectors, seedBpm, now);
            const double collaborative = 0.0;   // reserved for server-side data

            double score =
                ArtistAffinityWeight * artist +
                GenreAffinityWeight * genre +
                FreshDiscoveryWeight * fresh +
                RecentlyEnjoyedWeight * recent +
                CollaborativeWeight * collaborative;

            if (feedback.TryGetValue(song.Id, out var reaction))
            {
                // Completed plays validate the track; skipped ones pull it down.
                score *= reaction.Weight;
            }

            if (skippedSuggestedIds.Contains(song.Id)) score *= EchoChamberDiscount;
            else if (suggestedIds.Contains(song.Id)) score *= (EchoChamberDiscount + 1) / 2;

            if (score <= 0) continue;

            var (signal, reason) = rediscovery
                ? ("recently_enjoyed", "A favourite you haven't heard in a while")
                : Explain(song, artist, genre, fresh, recent, seed);
            result.Add(new ScoredSong(song, Clamp01(score), reason, signal));
        }

        var ordered = result
            .OrderByDescending(r => r.Score)
            .ThenByDescending(r => r.Song.DateAddedUtc)
            .ThenBy(r => r.Song.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return Diversify(ordered, count, Math.Max(0, maxPerArtist));
    }

    /// <summary>
    /// Greedy diversity pass: prefer a varied batch, then fill any remaining slots
    /// (so a large library still returns the requested count).
    /// </summary>
    private static List<ScoredSong> Diversify(List<ScoredSong> ordered, int count, int maxPerArtist)
    {
        if (maxPerArtist <= 0 || ordered.Count <= count) return ordered.Take(count).ToList();

        var picked = new List<ScoredSong>(count);
        var perArtist = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var deferred = new List<ScoredSong>();

        foreach (var item in ordered)
        {
            if (picked.Count >= count) break;
            var artist = Normalize(item.Song.Artist);
            if (string.IsNullOrEmpty(artist)) artist = "?";

            perArtist.TryGetValue(artist, out int used);
            if (used >= maxPerArtist)
            {
                deferred.Add(item);
                continue;
            }

            perArtist[artist] = used + 1;
            picked.Add(item);
        }

        for (int i = 0; i < deferred.Count && picked.Count < count; i++)
            picked.Add(deferred[i]);

        return picked;
    }

    // ──────────────────────────────────────────────────────────────
    //  Signals
    // ──────────────────────────────────────────────────────────────

    /// <summary>
    /// Recency-weighted share of plays per key (artist or genre), normalised so the
    /// listener's current favourite is 1.0. Completions count for more than skips, and
    /// the engine's own suggestions count for less (no echo chamber).
    /// </summary>
    private static Dictionary<string, double> BuildAffinity(
        List<PlayHistoryEntry> history,
        Dictionary<string, LibrarySong> byId,
        DateTime now,
        Func<LibrarySong, string> keySelector)
    {
        var sums = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in history)
        {
            if (entry == null) continue;
            if (!byId.TryGetValue(entry.SongId, out var song)) continue;

            var key = keySelector(song);
            if (string.IsNullOrEmpty(key)) continue;

            double decay = Math.Pow(0.5, Math.Max(0, (now - entry.PlayedUtc).TotalDays) / AffinityHalfLifeDays);
            double weight = entry.Completed ? 1.0 : 0.6;
            if (IsRecommendationTrigger(entry.Trigger)) weight *= 0.7;

            sums.TryGetValue(key, out double current);
            sums[key] = current + decay * weight;
        }

        if (sums.Count == 0) return sums;

        double max = sums.Values.Max();
        if (max <= 0) return sums;

        foreach (var key in sums.Keys.ToList()) sums[key] /= max;
        return sums;
    }

    /// <summary>
    /// Explicit reaction to a track. Repeated skips cost more than a single one;
    /// completed listens give a small, bounded boost.
    /// </summary>
    private static Dictionary<string, (double Weight, bool Completed)> BuildFeedback(
        List<PlayHistoryEntry> history,
        Dictionary<string, LibrarySong> byId)
    {
        var feedback = new Dictionary<string, (int Played, int Completed, int Skipped)>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in history)
        {
            if (entry == null || !byId.ContainsKey(entry.SongId)) continue;

            feedback.TryGetValue(entry.SongId, out var counts);
            if (entry.Completed)
            {
                counts.Played++;
                counts.Completed++;
            }
            else
            {
                counts.Played++;
                counts.Skipped++;
            }
            feedback[entry.SongId] = counts;
        }

        var result = new Dictionary<string, (double Weight, bool Completed)>(StringComparer.OrdinalIgnoreCase);
        foreach (var (songId, counts) in feedback)
        {
            if (counts.Played == 0) continue;
            double completionRate = counts.Completed / (double)counts.Played;

            // One early skip while browsing is normal; two or more are a pattern.
            double weight = counts.Skipped >= 2
                ? 0.55 + completionRate * 0.30
                : 0.80 + completionRate * 0.20;
            weight = Math.Clamp(weight, 0.45, 1.08);
            result[songId] = (weight, completionRate >= 0.5);
        }
        return result;
    }

    /// <summary>
    /// "Fresh discovery": never played, with complete metadata. A song with a title,
    /// artist, album, genre and duration is worth the full 25%.
    /// </summary>
    private static double Freshness(LibrarySong song)
    {
        if (song.PlayCount > 0) return 0.0;

        int filled = 0;
        if (!string.IsNullOrWhiteSpace(song.Title)) filled++;
        if (!string.IsNullOrWhiteSpace(song.Artist) && !string.Equals(song.Artist, "Unknown", StringComparison.OrdinalIgnoreCase)) filled++;
        if (!string.IsNullOrWhiteSpace(song.Album)) filled++;
        if (!string.IsNullOrWhiteSpace(song.Genre)) filled++;
        if (song.Duration > TimeSpan.Zero) filled++;
        if (!string.IsNullOrWhiteSpace(song.ThumbnailPath)) filled++;

        // 1 of 6 fields is enough to be suggestable, all 6 gives the full weight.
        const int expectedFields = 5;   // thumbnail is a bonus, not a requirement
        return Math.Clamp(filled / (double)expectedFields, 0.2, 1.0);
    }

    /// <summary>
    /// Cosine similarity between the song and the recently played tracks, over the
    /// artist/genre/album/tag feature space, plus tempo continuity for the track
    /// currently playing. Returns the best match, its seed and whether the song is
    /// a rediscovery (well liked but not heard in a while).
    /// </summary>
    private static (double Score, LibrarySong? Seed, bool Rediscovery) RecentlyEnjoyed(
        LibrarySong song,
        Dictionary<string, double> songVector,
        List<(LibrarySong Song, Dictionary<string, double> Vector)> seeds,
        uint seedBpm,
        DateTime now)
    {
        double best = 0;
        LibrarySong? bestSeed = null;

        if (seeds.Count > 0)
        {
            double a = 0;
            foreach (var value in songVector.Values) a += value * value;
            double songNorm = Math.Sqrt(a);

            if (songNorm > 0)
            {
                foreach (var (seed, seedVector) in seeds)
                {
                    if (string.Equals(seed.Id, song.Id, StringComparison.OrdinalIgnoreCase)) continue;

                    double dot = 0, b = 0;
                    foreach (var kv in songVector)
                    {
                        if (seedVector.TryGetValue(kv.Key, out double other)) dot += kv.Value * other;
                    }
                    foreach (var value in seedVector.Values) b += value * value;

                    double denom = songNorm * Math.Sqrt(b);
                    if (denom <= 0) continue;

                    double similarity = dot / denom;
                    if (similarity > best)
                    {
                        best = similarity;
                        bestSeed = seed;
                    }
                }
            }
        }

        // Tempo continuity: mixing into a similar BPM keeps a set flowing.
        if (seedBpm > 0 && song.Bpm > 0)
        {
            double diff = Math.Abs((double)song.Bpm - seedBpm);
            double tempo = Math.Exp(-(diff * diff) / (2 * 18.0 * 18.0));
            best = best * 0.82 + tempo * 0.18;
        }

        bool rediscovery = false;
        if (song.PlayCount >= 3 && song.LastPlayedUtc.HasValue)
        {
            double days = Math.Max(0, (now - song.LastPlayedUtc.Value).TotalDays);
            if (days >= RediscoveryDays && best < 0.55)
            {
                double forgotten = Math.Clamp((days - RediscoveryDays) / 120.0, 0, 1) * 0.55 + 0.35;
                best = Math.Max(best, forgotten);
                rediscovery = true;
            }
        }

        return (Clamp01(best), bestSeed, rediscovery);
    }

    /// <summary>Sparse feature vector: artist, genre, album and tags.</summary>
    private static Dictionary<string, double> Features(LibrarySong song)
    {
        var features = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        void Add(string prefix, string? value, double weight)
        {
            var v = Normalize(value);
            if (string.IsNullOrEmpty(v)) return;
            features[prefix + ":" + v] = weight;
        }

        Add("artist", song.Artist, 1.0);
        Add("genre", song.Genre, 0.8);
        Add("album", song.Album, 0.6);
        if (song.Tags != null)
            foreach (var tag in song.Tags) Add("tag", tag, 0.9);

        return features;
    }

    /// <summary>Dominant signal + a reason the UI can show.</summary>
    private static (string Signal, string Reason) Explain(
        LibrarySong song, double artist, double genre, double fresh, double recent, LibrarySong? seed)
    {
        var contributions = new (string Signal, double Value, string Reason)[]
        {
            ("artist_affinity", ArtistAffinityWeight * artist,
                string.IsNullOrWhiteSpace(song.Artist) || string.Equals(song.Artist, "Unknown", StringComparison.OrdinalIgnoreCase)
                    ? "An artist you listen to"
                    : $"More from {song.Artist}"),
            ("genre_affinity", GenreAffinityWeight * genre,
                string.IsNullOrWhiteSpace(song.Genre) ? "A genre you listen to" : $"More {song.Genre}"),
            ("fresh_discovery", FreshDiscoveryWeight * fresh, "New in your library"),
            ("recently_enjoyed", RecentlyEnjoyedWeight * recent,
                seed != null ? $"Because you played {seed.Title}" : "Similar to your recent listening"),
            ("collaborative", 0, "Popular with listeners like you"),
        };

        var best = contributions.OrderByDescending(c => c.Value).First();
        return (best.Signal, best.Reason);
    }

    // ──────────────────────────────────────────────────────────────
    //  Helpers
    // ──────────────────────────────────────────────────────────────

    private static LibrarySong? FindByPath(IEnumerable<LibrarySong> songs, string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        return songs.FirstOrDefault(s => string.Equals(s.FilePath, path, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsRecommendationTrigger(string? trigger)
        => string.Equals(trigger, "recommendation", StringComparison.OrdinalIgnoreCase);

    private static double Lookup(Dictionary<string, double> table, string key)
        => !string.IsNullOrEmpty(key) && table.TryGetValue(key, out double value) ? value : 0.0;

    private static string Normalize(string? value) => (value ?? string.Empty).Trim().ToLowerInvariant();

    private static double Clamp01(double value) => double.IsNaN(value) ? 0 : Math.Clamp(value, 0.0, 1.0);
}
