using System;
using NAudio.Wave;
using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

public class StereoDownmixTests
{
    private sealed class FixedSource : ISampleProvider
    {
        private readonly float[] _samples;
        private int _position;

        public FixedSource(int sampleRate, int channels, float[] samples)
        {
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
            _samples = samples;
        }

        public WaveFormat WaveFormat { get; }

        public int Read(Span<float> buffer)
        {
            var temp = new float[buffer.Length];
            int read = Read(temp, 0, temp.Length);
            temp.AsSpan(0, read).CopyTo(buffer);
            return read;
        }
        public int Read(float[] buffer, int offset, int count)
        {
            int n = Math.Min(count, _samples.Length - _position);
            if (n <= 0) return 0;
            Array.Copy(_samples, _position, buffer, offset, n);
            _position += n;
            return n;
        }
    }

    [Fact]
    public void FiveOne_IsDownmixedToStereoWithoutClip()
    {
        // One frame: L=0.8, R=0.6, C=0.5, LFE=0.3, Ls=0.4, Rs=0.2
        var source = new FixedSource(48000, 6, new[] { 0.8f, 0.6f, 0.5f, 0.3f, 0.4f, 0.2f });
        var downmix = new StereoDownmixSampleProvider(source);
        var output = new float[2];

        int read = downmix.Read(output, 0, output.Length);

        Assert.Equal(2, read);
        Assert.Equal(2, downmix.WaveFormat.Channels);
        Assert.InRange(output[0], -1f, 1f);
        Assert.InRange(output[1], -1f, 1f);
        Assert.True(output[0] > output[1], "the louder left channel should stay louder");
    }

    [Fact]
    public void Quad_KeepsTheFrontPairAndFoldsTheSurrounds()
    {
        var source = new FixedSource(44100, 4, new[] { 0.5f, 0.5f, 0.25f, 0.25f });
        var downmix = new StereoDownmixSampleProvider(source);
        var output = new float[2];

        int read = downmix.Read(output, 0, output.Length);

        Assert.Equal(2, read);
        Assert.True(output[0] > 0.25f);
        Assert.Equal(output[0], output[1], 3);
    }
}
