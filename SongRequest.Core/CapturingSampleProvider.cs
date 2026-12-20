using System;
using NAudio.Wave;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Sample provider that captures audio samples while passing them through.
///
/// The copy only happens while something is actually listening
/// (<see cref="SamplesCaptured"/> has subscribers). Before, an always-attached
/// forwarding handler kept the event non-null and made the audio thread allocate
/// and copy a float array for every buffer even when visualization, Music Share
/// and ListenTogether were all idle.
/// </summary>
public class CapturingSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly object _subscriberSync = new();
    private volatile EventHandler<float[]>? _samplesCaptured;
    private bool _hasLoggedFormat;

    public event EventHandler<float[]>? SamplesCaptured
    {
        add
        {
            lock (_subscriberSync) _samplesCaptured += value;
        }
        remove
        {
            lock (_subscriberSync) _samplesCaptured -= value;
        }
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public CapturingSampleProvider(ISampleProvider source)
    {
        _source = source;
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int samplesRead = _source.Read(buffer, offset, count);

        if (!_hasLoggedFormat && samplesRead > 0)
        {
            System.Diagnostics.Debug.WriteLine($"🎙️ CapturingSampleProvider format: {WaveFormat}");
            System.Diagnostics.Debug.WriteLine($"   Encoding: {WaveFormat.Encoding}, {WaveFormat.BitsPerSample}bit, {WaveFormat.SampleRate}Hz, {WaveFormat.Channels}ch");
            _hasLoggedFormat = true;
        }

        var handler = _samplesCaptured;
        if (samplesRead > 0 && handler != null)
        {
            // Make a defensive copy before the consumer can hold onto it.
            var samples = new float[samplesRead];
            Buffer.BlockCopy(buffer, offset * sizeof(float), samples, 0, samplesRead * sizeof(float));

            try { handler.Invoke(this, samples); } catch { }
        }

        return samplesRead;
    }
}
