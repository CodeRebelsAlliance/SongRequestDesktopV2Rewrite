using System;
using System.Collections.Generic;
using System.Linq;

namespace SongRequestDesktopV2Rewrite
{
    /// <summary>
    /// Karaoke syllable timing shared through Music Share. Mirrors the payload
    /// consumed by the presentation's karaoke.js renderer.
    /// </summary>
    public sealed class MusicShareKaraoke
    {
        public List<MusicShareKaraokeLine> Lines { get; set; } = new();
        public List<MusicShareKaraokePause> Pauses { get; set; } = new();

        public static MusicShareKaraoke From(KaraokeLyricsData data) => new()
        {
            Lines = data.Lines.Select(line => new MusicShareKaraokeLine
            {
                Time = line.Time,
                End = line.End,
                Text = line.Text,
                Words = line.Words.Select(word => new MusicShareKaraokeWord
                {
                    Start = word.Start,
                    End = word.End,
                    Text = word.Text
                }).ToList(),
                Syllables = line.Syllables.Select(syllable => new MusicShareKaraokeSyllable
                {
                    Start = syllable.Start,
                    End = syllable.End,
                    Text = syllable.Text,
                    WordIndex = syllable.WordIndex
                }).ToList()
            }).ToList(),
            Pauses = data.Pauses.Select(pause => new MusicShareKaraokePause
            {
                Start = pause.Start,
                End = pause.End,
                Duration = pause.Duration
            }).ToList()
        };
    }

    public sealed class MusicShareKaraokeLine
    {
        public double Time { get; set; }
        public double End { get; set; }
        public string Text { get; set; } = "";
        public List<MusicShareKaraokeWord> Words { get; set; } = new();
        public List<MusicShareKaraokeSyllable> Syllables { get; set; } = new();
    }

    public sealed class MusicShareKaraokeWord
    {
        public double Start { get; set; }
        public double End { get; set; }
        public string Text { get; set; } = "";
    }

    public sealed class MusicShareKaraokeSyllable
    {
        public double Start { get; set; }
        public double End { get; set; }
        public string Text { get; set; } = "";
        public int WordIndex { get; set; }
    }

    public sealed class MusicShareKaraokePause
    {
        public double Start { get; set; }
        public double End { get; set; }
        public double Duration { get; set; }
    }

    /// <summary>
    /// Metadata packet sent from sharer to server and from server to receiver
    /// </summary>
    public class MusicShareMetadata
    {
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Lyrics { get; set; } = string.Empty;
        public bool HasSyncedLyrics { get; set; }
        public double ElapsedSeconds { get; set; }
        public double TotalSeconds { get; set; }
        public string? ThumbnailData { get; set; }  // Base64-encoded JPEG
        public long Timestamp { get; set; } // Unix timestamp for synchronization

        /// <summary>Syllable/pause timings for the online and desktop presentation.</summary>
        public MusicShareKaraoke? Karaoke { get; set; }

        /// <summary>Detected song sections (intro/verse/chorus/...), when analysis exists.</summary>
        public List<SongPart>? Chapters { get; set; }
    }

    /// <summary>
    /// Audio chunk packet
    /// </summary>
    public class AudioChunk
    {
        [System.Text.Json.Serialization.JsonPropertyName("data")]
        public string Data { get; set; } = string.Empty; // Base64-encoded audio data

        [System.Text.Json.Serialization.JsonPropertyName("sampleRate")]
        public int SampleRate { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("channels")]
        public int Channels { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("timestamp")]
        public long Timestamp { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("sequenceNumber")]
        public int SequenceNumber { get; set; }
    }

    /// <summary>
    /// Session info
    /// </summary>
    public class ShareSession
    {
        public string SessionId { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public DateTime StartTime { get; set; }
        public int ListenerCount { get; set; }
    }

    /// <summary>
    /// Connection status
    /// </summary>
    public enum ShareStatus
    {
        Idle,
        Connecting,
        Connected,
        Streaming,
        Buffering,
        Error,
        Disconnected
    }
}
