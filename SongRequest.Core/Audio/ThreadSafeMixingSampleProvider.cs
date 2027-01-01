using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// A copy-on-write replacement for NAudio's <c>MixingSampleProvider</c>.
///
/// The stock mixer holds a lock around its input list for the entire duration of
/// <see cref="Read"/>, including every input's blocking decoder read. The audio
/// feed thread can therefore sit in a blocking <c>Read</c> while holding that
/// lock, and a track transition (adding/removing a mixer input from another
/// thread) then blocks forever. That froze playback exactly at song boundaries
/// when a decoder stalled or took a moment to produce its first buffer.
///
/// Here <see cref="Read"/> works from an immutable snapshot and never takes the
/// mutation lock. Adding or removing inputs is O(inputs) and never waits for the
/// audio thread, so track hand-offs cannot deadlock on the mixer.
/// </summary>
public sealed class ThreadSafeMixingSampleProvider : ISampleProvider
{
    private readonly object _sync = new();
    private ISampleProvider[] _inputs = Array.Empty<ISampleProvider>();

    public ThreadSafeMixingSampleProvider(WaveFormat waveFormat)
    {
        if (waveFormat.Encoding != WaveFormatEncoding.IeeeFloat)
            throw new ArgumentException("Mixer wave format must be IEEE float", nameof(waveFormat));
        WaveFormat = waveFormat;
    }

    public WaveFormat WaveFormat { get; }

    /// <summary>
    /// When true, <see cref="Read"/> pads with silence and always returns the
    /// requested sample count. Keeps the output alive while the queue advances.
    /// </summary>
    public bool ReadFully { get; set; }

    /// <summary>Snapshot of the active inputs (safe to enumerate).</summary>
    public IEnumerable<ISampleProvider> MixerInputs
    {
        get { lock (_sync) return (ISampleProvider[])_inputs.Clone(); }
    }

    /// <summary>Raised when an input returned fewer samples than requested and was removed.</summary>
    public event EventHandler<SampleProviderEventArgs>? MixerInputEnded;

    public void AddMixerInput(ISampleProvider mixerInput)
    {
        if (mixerInput == null) throw new ArgumentNullException(nameof(mixerInput));
        if (mixerInput.WaveFormat.SampleRate != WaveFormat.SampleRate ||
            mixerInput.WaveFormat.Channels != WaveFormat.Channels)
        {
            throw new ArgumentException("All mixer inputs must have the same WaveFormat");
        }

        lock (_sync)
        {
            if (_inputs.Length >= 1024)
                throw new InvalidOperationException("Too many mixer inputs");
            var next = new ISampleProvider[_inputs.Length + 1];
            Array.Copy(_inputs, next, _inputs.Length);
            next[_inputs.Length] = mixerInput;
            Volatile.Write(ref _inputs, next);
        }
    }

    public void RemoveMixerInput(ISampleProvider mixerInput)
    {
        if (mixerInput == null) return;
        lock (_sync)
        {
            int index = Array.IndexOf(_inputs, mixerInput);
            if (index < 0) return;
            var next = new ISampleProvider[_inputs.Length - 1];
            Array.Copy(_inputs, 0, next, 0, index);
            Array.Copy(_inputs, index + 1, next, index, _inputs.Length - index - 1);
            Volatile.Write(ref _inputs, next);
        }
    }

    public void RemoveAllMixerInputs()
    {
        lock (_sync) Volatile.Write(ref _inputs, Array.Empty<ISampleProvider>());
    }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        int count = buffer.Length;
        var inputs = Volatile.Read(ref _inputs);
        int produced = 0;
        List<ISampleProvider>? ended = null;
        var scratch = ArrayPool<float>.Shared.Rent(count);
        try
        {
            // Match NAudio's mixing order (last added input first) so the
            // crossfading track is always mixed.
            for (int index = inputs.Length - 1; index >= 0; index--)
            {
                var input = inputs[index];
                int read = input.Read(scratch.AsSpan(0, count));
                for (int i = 0; i < read; i++)
                {
                    if (i >= produced) buffer[i] = scratch[i];
                    else buffer[i] += scratch[i];
                }
                if (read > produced) produced = read;
                if (read < count)
                {
                    ended ??= new List<ISampleProvider>();
                    ended.Add(input);
                }
            }
        }
        finally
        {
            ArrayPool<float>.Shared.Return(scratch, clearArray: false);
        }

        if (ended != null)
        {
            foreach (var input in ended)
            {
                bool removed;
                lock (_sync)
                {
                    int index = Array.IndexOf(_inputs, input);
                    if (index < 0)
                    {
                        removed = false;
                    }
                    else
                    {
                        var next = new ISampleProvider[_inputs.Length - 1];
                        Array.Copy(_inputs, 0, next, 0, index);
                        Array.Copy(_inputs, index + 1, next, index, _inputs.Length - index - 1);
                        Volatile.Write(ref _inputs, next);
                        removed = true;
                    }
                }

                if (removed)
                {
                    try { MixerInputEnded?.Invoke(this, new SampleProviderEventArgs(input)); } catch { }
                }
            }
        }

        if (ReadFully && produced < count)
        {
            buffer.Slice(produced, count - produced).Clear();
            produced = count;
        }

        return produced;
    }
}
