using System;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Creates <see cref="IAudioSource"/> instances.
///
/// The default backend is the cross-platform FFmpeg decoder (a bundled
/// <c>tools</c> folder, next to the app, or on the PATH), which handles every
/// container/codec — including the Opus-in-WebM files YouTube downloads that are
/// saved with a <c>.mp3</c> extension. Mobile hosts register their own backend
/// (platform decoders) through <see cref="Provider"/>.
/// </summary>
public static class AudioSourceFactory
{
    /// <summary>Opens a decoded audio source. Registered by the host (optional).</summary>
    public static Func<string, IAudioSource>? Provider { get; set; }

    /// <summary>
    /// Opens a playback source that converts directly to the mixer format.
    /// Hosts with a native decoder may register this overload so rate/channel
    /// conversion happens on their decoder thread instead of the audio render
    /// thread; falls back to <see cref="Provider"/> when unset.
    /// </summary>
    public static Func<string, int, int, IAudioSource>? PlaybackProvider { get; set; }

    public static IAudioSource Open(string path)
        => Provider?.Invoke(path) ?? OpenWithFFmpeg(path);

    /// <summary>
    /// Opens a source for the playback graph and lets FFmpeg convert directly to
    /// the mixer format. That removes the extra WDL resampler stage (and its
    /// double-resample with the output device) for 48/96 kHz and multichannel
    /// files. Hosts with a native decoder (Android) keep their own source and the
    /// engine resamples only when necessary.
    /// </summary>
    public static IAudioSource OpenForPlayback(string path, int sampleRate, int channels)
        => PlaybackProvider?.Invoke(path, sampleRate, channels)
           ?? Provider?.Invoke(path)
           ?? OpenWithFFmpeg(path, sampleRate, channels);

    /// <summary>Opens a live HTTP stream without probing (duration/seek are unknown).</summary>
    public static IAudioSource OpenStream(string url, int sampleRate = 48000, int channels = 2)
    {
        var ffmpeg = FFmpegLocator.FindFfmpeg()
            ?? throw new System.IO.FileNotFoundException(
                "FFmpeg is required for audio playback but was not found.");
        return new FFmpegAudioSource(url, ffmpeg, null, sampleRate, channels,
            probe: false, maxQueuedChunks: 8);
    }

    public static bool IsStreamPath(string path)
        => Uri.TryCreate(path, UriKind.Absolute, out var uri) &&
           (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);

    private static IAudioSource OpenWithFFmpeg(string path, int sampleRate = 0, int channels = 0)
    {
        var ffmpeg = FFmpegLocator.FindFfmpeg()
            ?? throw new System.IO.FileNotFoundException(
                "FFmpeg is required for audio playback but was not found. " +
                "Place it in the 'tools' folder next to the app or install it on the PATH.");

        return new FFmpegAudioSource(
            path,
            ffmpeg,
            FFmpegLocator.FindFfprobe(),
            sampleRate,
            channels);
    }
}
