using System;
using NAudio.Wave;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Plays the host's live Ogg/Opus relay stream on a desktop guest. The guest's
/// own MusicEngine stays untouched, so local playback settings never fight the
/// shared stream.
/// </summary>
public sealed class ListenTogetherListenerAudioPlayer : IDisposable
{
    private readonly object _sync = new();
    private IAudioSource? _source;
    private IAudioOutput? _output;
    private float _volume = 1f;

    public Func<IAudioOutput> OutputFactory { get; set; } = AudioOutputFactory.Create;
    public bool IsPlaying { get; private set; }

    public double BufferedSeconds => _source is FFmpegAudioSource stream
        ? stream.BufferedDuration.TotalSeconds
        : 0;
    public string? LastError { get; private set; }
    public event Action? StatusChanged;

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            lock (_sync)
            {
                if (_output != null)
                {
                    try { _output.Volume = _volume; } catch { }
                }
            }
        }
    }

    public bool Start(string streamUrl)
    {
        Stop();
        lock (_sync)
        {
            try
            {
                _source = AudioSourceFactory.OpenStream(streamUrl, 48000, 2);
                _output = OutputFactory();
                _output.Init(_source.ToSampleProvider());
                _output.Volume = _volume;
                _output.PlaybackStopped += (_, _) =>
                {
                    IsPlaying = false;
                    StatusChanged?.Invoke();
                };
                IsPlaying = _output.Play();
                LastError = IsPlaying ? null : "The audio output did not start.";
                ListenTogetherDiagnostics.Record(IsPlaying
                    ? "listener: playing" : "listener: output did not start");
                StatusChanged?.Invoke();
                return IsPlaying;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                ListenTogetherDiagnostics.Record("listener: " + ex.Message);
                Stop();
                StatusChanged?.Invoke();
                return false;
            }
        }
    }

    public void Stop()
    {
        lock (_sync)
        {
            try { _output?.Stop(); } catch { }
            try { _output?.Dispose(); } catch { }
            try { _source?.Dispose(); } catch { }
            _output = null;
            _source = null;
            IsPlaying = false;
        }
    }

    public void Dispose() => Stop();
}
