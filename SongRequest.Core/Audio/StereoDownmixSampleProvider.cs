using System;
using NAudio.Wave;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Downmixes channel layouts the mixer cannot accept (5.1 FLAC/AC3, quad, …)
/// to stereo. NAudio's <c>MixingSampleProvider</c> rejects any input whose
/// channel count differs from the mixer format, which used to make multichannel
/// files fail playback (and leak decoders during crossfade retries).
/// </summary>
internal sealed class StereoDownmixSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _source;
    private readonly int _channels;
    private float[] _input = Array.Empty<float>();

    public StereoDownmixSampleProvider(ISampleProvider source)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _channels = source.WaveFormat.Channels;
        if (_channels < 2)
            throw new ArgumentException("The source must have at least two channels.", nameof(source));

        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 2);
    }

    public WaveFormat WaveFormat { get; }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        // The caller asks for output samples (stereo), so request whole input
        // frames. Reading directly into the caller's buffer would return fewer
        // samples than one multichannel frame and drop them.
        int framesWanted = buffer.Length / 2;
        if (framesWanted <= 0) return 0;

        int needed = framesWanted * _channels;
        if (_input.Length < needed) _input = new float[needed];

        int read = _source.Read(_input.AsSpan(0, needed));
        if (read <= 0) return 0;

        int frames = read / _channels;
        if (frames <= 0) return 0;

        // L/R plus centre and surrounds; LFE is folded in at low level so it is
        // not lost entirely. The scale keeps a correlated full-scale signal from
        // clipping after the sum.
        bool hasCenter = _channels >= 3;
        bool hasSurround = _channels >= 5;
        bool hasLfe = _channels >= 4;
        double scale = 1.0 / (1.0 + (hasCenter ? 0.707 : 0) + (hasSurround ? 0.707 : 0) + (hasLfe ? 0.25 : 0));

        int write = 0;
        for (int frame = 0; frame < frames; frame++)
        {
            int i = frame * _channels;
            double left = _input[i];
            double right = _input[i + 1];

            if (hasCenter)
            {
                double center = _input[i + 2];
                left += center * 0.707;
                right += center * 0.707;
            }
            if (hasLfe)
            {
                double lfe = _input[i + 3];
                left += lfe * 0.25;
                right += lfe * 0.25;
            }
            if (hasSurround)
            {
                double surroundLeft = _input[i + 4];
                double surroundRight = _channels >= 6 ? _input[i + 5] : _input[i + 4];
                left += surroundLeft * 0.707;
                right += surroundRight * 0.707;
            }

            left *= scale;
            right *= scale;
            if (left > 1) left = 1; else if (left < -1) left = -1;
            if (right > 1) right = 1; else if (right < -1) right = -1;

            buffer[write++] = (float)left;
            buffer[write++] = (float)right;
        }

        return write;
    }
}
