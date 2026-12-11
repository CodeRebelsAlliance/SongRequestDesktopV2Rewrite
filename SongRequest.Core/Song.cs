using System;

namespace SongRequestDesktopV2Rewrite;

    /// <summary>
    /// A queued/playable song. The model is intentionally WPF-free; the
    /// <see cref="thumbnail"/> is treated as an opaque platform object (a WPF
    /// <c>Image</c> while the UI is WPF-hosted) so the model can move to a
    /// cross-platform target unchanged.
    /// </summary>
    public class Song
    {
        public string Title { get; set; }
        public string Artist { get; set; }

        /// <summary>Opaque thumbnail (WPF <c>Image</c> for now; null when unavailable).</summary>
        public object? thumbnail { get; set; }

        public string length { get; set; }
        public TimeSpan Duration { get; set; }
        public string songPath { get; set; }

        // Estimated start time relative to now (for queue display)
        public TimeSpan EstimatedStart { get; set; }
        public string EstimatedStartDisplay { get; set; }

        // Loudness in LUFS for volume normalization (-1 means not calculated)
        public double PerceivedLoudness { get; set; } = -1;

        /// <summary>Why autoplay suggested this track (shown in the queue panel).</summary>
        public string? AutoplayReason { get; set; }

        /// <summary>Shared ListenTogether queue row that produced this item.</summary>
        public string? ListenTogetherItemId { get; set; }

        /// <summary>Machine that owns the source library for this item.</summary>
        public string? ListenTogetherSourceMachineId { get; set; }

        /// <summary>Human-readable source machine for “from X’s library” labels.</summary>
        public string? ListenTogetherSourceMachineName { get; set; }

        /// <summary>Human-readable member that queued this item.</summary>
        public string? ListenTogetherAddedByName { get; set; }

        /// <summary>Stable library song id used by the room queue.</summary>
        public string? ListenTogetherSongId { get; set; }

        /// <summary>Machine id of the member that queued this item.</summary>
        public string? ListenTogetherAddedByMachineId { get; set; }

        /// <summary>Opaque file key from the source library.</summary>
        public string? ListenTogetherFileKey { get; set; }

        /// <summary>Optional source artwork URL.</summary>
        public string? ListenTogetherArtworkUrl { get; set; }

        public Song(string title, string artist, object? thumbnail, string length, string songPath)
        {
            Title = title;
            Artist = artist;
            this.thumbnail = thumbnail;
            this.length = length;
            this.songPath = songPath;
            Duration = TimeSpan.Zero;
            EstimatedStart = TimeSpan.Zero;
            EstimatedStartDisplay = "00:00";
        }

        public Song(string title, string artist, object? thumbnail, TimeSpan duration, string songPath)
        {
            Title = title;
            Artist = artist;
            this.thumbnail = thumbnail;
            Duration = duration;
            this.length = TimeDisplay.Clock(duration);
            this.songPath = songPath;
            EstimatedStart = TimeSpan.Zero;
            EstimatedStartDisplay = "00:00";
        }
    }
