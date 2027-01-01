using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using Android.Media;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using SongRequestDesktopV2Rewrite;

namespace SongRequest.Mobile;

/// <summary>
/// Android <see cref="IAudioSource"/>: the platform's own demuxer + decoder
/// (<c>MediaExtractor</c> + <c>MediaCodec</c>) turned into a float32 sample
/// provider, which is what the engine's mixer, crossfade, loudness scan and
/// visualisation tap consume.
///
/// Decoding, channel conversion and resampling all run on a dedicated decoder
/// thread with a bounded output queue, so the AudioTrack render thread only
/// copies ready PCM (and never blocks on MediaCodec). The exposed
/// <see cref="WaveFormat"/> is the requested playback format when the engine
/// supplies one, otherwise the track's native format, so library scans stay
/// cheap.
/// </summary>
internal sealed class AndroidAudioSource : IAudioSource, ISampleProvider, IPreloadableAudioSource
{
    /// <summary>Decoder dequeue timeout while waiting for codec output (µs).</summary>
    private const long DrainTimeoutUs = 5_000;

    /// <summary>Output frames per queued chunk (~43 ms at 48 kHz).</summary>
    private const int ChunkFrames = 2048;

    /// <summary>Bounded queue so a fast decoder cannot grow memory without limit.</summary>
    private const int MaxQueuedChunks = 8;

    private readonly object _queueLock = new();
    private readonly object _stateLock = new();
    private readonly Queue<(float[] Data, int Count)> _queue = new();

    private readonly string _path;
    private readonly int _exposedRate;
    private readonly int _exposedChannels;
    private readonly TimeSpan _duration;

    private float[]? _current;
    private int _currentOffset;
    private int _currentCount;
    private int _queuedChunks;

    private Thread? _decoderThread;
    private bool _started;
    private volatile bool _producerDone;
    private volatile bool _disposed;

    private long _seekBaseFrames;
    private long _framesConsumed;
    private int _decodeGeneration;
    private float _volume = 1f;

    public AndroidAudioSource(string path, int targetSampleRate = 0, int targetChannels = 0)
    {
        _path = path;

        int trackRate = 44100;
        int trackChannels = 2;
        var duration = TimeSpan.Zero;

        var extractor = new MediaExtractor();
        try
        {
            extractor.SetDataSource(path);

            MediaFormat? trackFormat = null;
            int trackIndex = -1;
            for (int i = 0; i < extractor.TrackCount; i++)
            {
                var format = extractor.GetTrackFormat(i);
                var mime = format?.GetString(MediaFormat.KeyMime);
                if (mime != null && mime.StartsWith("audio/", StringComparison.Ordinal))
                {
                    trackFormat = format;
                    trackIndex = i;
                    break;
                }
            }

            if (trackFormat == null)
                throw new InvalidOperationException($"No audio track in '{path}'.");

            trackRate = GetInt(trackFormat, MediaFormat.KeySampleRate, 44100);
            trackChannels = GetInt(trackFormat, MediaFormat.KeyChannelCount, 2);

            var durationUs = GetLong(trackFormat, MediaFormat.KeyDuration, 0);
            duration = durationUs > 0 ? TimeSpan.FromMilliseconds(durationUs / 1000.0) : TimeSpan.Zero;
            Android.Util.Log.Debug("SongRequest",
                $"source: {System.IO.Path.GetFileName(path)} {trackRate}Hz {trackChannels}ch {duration.TotalSeconds:F2}s mime={trackFormat.GetString(MediaFormat.KeyMime)} track={trackIndex}");
        }
        finally
        {
            try { extractor.Release(); } catch { }
        }

        if (duration <= TimeSpan.Zero)
        {
            // Some containers omit KEY_DURATION; the tags usually know, and the
            // engine's end-of-track tick needs a real length.
            duration = FFmpegProbe.TryDurationFromTagLib(path);
            Android.Util.Log.Debug("SongRequest",
                $"duration from tags: {duration.TotalSeconds:F2}s for {System.IO.Path.GetFileName(path)}");
        }

        _duration = duration;
        _exposedRate = targetSampleRate > 0 ? Math.Clamp(targetSampleRate, 8000, 192000) : trackRate;
        _exposedChannels = targetChannels > 0 ? Math.Clamp(targetChannels, 1, 2) : trackChannels;

        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(_exposedRate, _exposedChannels);
    }

    public WaveFormat WaveFormat { get; }

    public TimeSpan TotalTime => _duration;

    public long Length => _duration > TimeSpan.Zero
        ? (long)(_duration.TotalSeconds * _exposedRate * _exposedChannels * 4)
        : 0;

    public bool IsEndOfStream
    {
        get
        {
            lock (_queueLock)
            {
                if (_disposed) return true;
                return _producerDone && _queue.Count == 0 &&
                       (_current == null || _currentOffset >= _currentCount);
            }
        }
    }

    public TimeSpan CurrentTime
    {
        get => FramesToTime(Interlocked.Read(ref _seekBaseFrames) + Interlocked.Read(ref _framesConsumed));
        set => SeekToBytes(TimeToBytes(value));
    }

    /// <summary>Position in exposed-format bytes (looping and the loudness scan use it).</summary>
    public long Position
    {
        get => (long)(CurrentTime.TotalSeconds * _exposedRate * _exposedChannels * 4);
        set => SeekToBytes(value);
    }

    public float Volume
    {
        get => _volume;
        set => _volume = Math.Max(0f, value);
    }

    public ISampleProvider ToSampleProvider() => this;

    /// <summary>Starts the background decoder thread so prefetched tracks are ready.</summary>
    public void Prime()
    {
        if (_disposed) return;
        EnsureStarted();
    }

    public int Read(float[] buffer, int offset, int count)
        => Read(buffer.AsSpan(offset, count));

    public int Read(Span<float> buffer)
    {
        int count = buffer.Length;
        if (_disposed || count <= 0) return 0;
        int usable = count - (count % _exposedChannels);
        if (usable <= 0) return 0;

        EnsureStarted();

        int written = 0;
        while (written < usable)
        {
            lock (_queueLock)
            {
                if (_disposed) break;

                if (_current == null || _currentOffset >= _currentCount)
                {
                    ReturnCurrentLocked();

                    while (_queue.Count == 0)
                    {
                        if (_disposed || _producerDone) break;
                        Monitor.Wait(_queueLock, 100);
                    }

                    if (_disposed || _queue.Count == 0) break;

                    var next = _queue.Dequeue();
                    _queuedChunks--;
                    _current = next.Data;
                    _currentCount = next.Count;
                    _currentOffset = 0;
                    Monitor.PulseAll(_queueLock); // wake a producer waiting for space
                }

                int take = Math.Min(usable - written, _currentCount - _currentOffset);
                if (take <= 0) break;
                _current.AsSpan(_currentOffset, take).CopyTo(buffer.Slice(written, take));
                _currentOffset += take;
                written += take;

                if (_currentOffset >= _currentCount)
                    ReturnCurrentLocked();
            }
        }

        if (written > 0)
        {
            Interlocked.Add(ref _framesConsumed, written / _exposedChannels);

            if (_volume != 1f)
            {
                for (int i = 0; i < written; i++) buffer[i] *= _volume;
            }
        }

        return written;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        lock (_queueLock)
        {
            ClearQueueLocked();
            ReturnCurrentLocked();
            _currentCount = 0;
            _currentOffset = 0;
            Monitor.PulseAll(_queueLock);
        }

        Thread? thread;
        lock (_stateLock)
        {
            thread = _decoderThread;
            _decoderThread = null;
        }
        try { thread?.Join(150); } catch { }

        Android.Util.Log.Debug("SongRequest",
            $"source dispose: {System.IO.Path.GetFileName(_path)} pos={CurrentTime.TotalSeconds:F1}s");
    }

    private void EnsureStarted()
    {
        if (_started || _disposed) return;
        lock (_stateLock)
        {
            if (_started || _disposed) return;
            _started = true;
            var thread = new Thread(DecoderLoop)
            {
                IsBackground = true,
                Name = "AndroidAudioDecoder",
            };
            _decoderThread = thread;
            thread.Start();
        }
    }

    // ── Decoder thread ──────────────────────────────────────────────────────

    private void DecoderLoop()
    {
        while (!_disposed)
        {
            int generation = Volatile.Read(ref _decodeGeneration);
            double startSeconds = Interlocked.Read(ref _seekBaseFrames) / (double)_exposedRate;

            bool naturalEnd;
            try
            {
                naturalEnd = RunSession(generation, startSeconds);
            }
            catch (Exception ex)
            {
                Android.Util.Log.Debug("SongRequest", $"decoder session failed: {ex.Message}");
                naturalEnd = true;
            }

            if (_disposed) break;
            if (generation != Volatile.Read(ref _decodeGeneration)) continue;

            // Natural end (or an unrecoverable stream): wake the consumer and
            // park this thread until a seek asks for another session.
            if (!naturalEnd)
                continue;

            lock (_queueLock)
            {
                if (_disposed) break;
                if (generation != Volatile.Read(ref _decodeGeneration)) continue;
                _producerDone = true;
                Monitor.PulseAll(_queueLock);
                while (!_disposed && generation == Volatile.Read(ref _decodeGeneration))
                    Monitor.Wait(_queueLock, 250);
            }
        }
    }

    private bool RunSession(int generation, double startSeconds)
    {
        RawDecoder? raw = null;
        try
        {
            raw = new RawDecoder(
                _path,
                startSeconds,
                () => _disposed || generation != Volatile.Read(ref _decodeGeneration));

            if (!raw.Prepare()) return true;
            raw.ConsumeFormatChanged();

            ISampleProvider chain = BuildChain(raw);
            int chunkSamples = ChunkFrames * _exposedChannels;

            while (!_disposed && generation == Volatile.Read(ref _decodeGeneration))
            {
                float[] chunk = ArrayPool<float>.Shared.Rent(chunkSamples);
                int filled = 0;
                bool discard = false;

                try
                {
                    while (filled < chunkSamples)
                    {
                        if (_disposed || generation != Volatile.Read(ref _decodeGeneration))
                        {
                            ArrayPool<float>.Shared.Return(chunk);
                            return false;
                        }

                        int read = chain.Read(chunk.AsSpan(filled, chunkSamples - filled));
                        if (read <= 0) break;
                        filled += read;

                        if (raw.ConsumeFormatChanged())
                        {
                            // Adaptive stream changed its output format: rebuild
                            // the conversion chain and discard the partial chunk.
                            chain = BuildChain(raw);
                            discard = true;
                            break;
                        }
                    }
                }
                catch (Exception ex)
                {
                    Android.Util.Log.Debug("SongRequest", $"decode failed: {ex.Message}");
                    ArrayPool<float>.Shared.Return(chunk);
                    return true;
                }

                if (discard)
                {
                    ArrayPool<float>.Shared.Return(chunk);
                    continue;
                }

                if (filled <= 0)
                {
                    ArrayPool<float>.Shared.Return(chunk);
                    return true;
                }

                lock (_queueLock)
                {
                    while (_queuedChunks >= MaxQueuedChunks &&
                           !_disposed &&
                           generation == Volatile.Read(ref _decodeGeneration))
                    {
                        Monitor.Wait(_queueLock, 60);
                    }

                    if (_disposed || generation != Volatile.Read(ref _decodeGeneration))
                    {
                        ArrayPool<float>.Shared.Return(chunk);
                        return false;
                    }

                    _queue.Enqueue((chunk, filled));
                    _queuedChunks++;
                    Monitor.PulseAll(_queueLock);
                }
            }

            return false;
        }
        finally
        {
            raw?.Dispose();
        }
    }

    private ISampleProvider BuildChain(RawDecoder raw)
    {
        ISampleProvider sp = raw;
        var format = raw.WaveFormat;

        if (format.Channels == 1 && _exposedChannels == 2)
        {
            sp = new MonoToStereoSampleProvider(sp);
        }
        else if (format.Channels > 2 && _exposedChannels == 2)
        {
            sp = new StereoDownmixSampleProvider(sp);
        }
        else if (_exposedChannels == 1 && format.Channels >= 2)
        {
            if (format.Channels > 2)
                sp = new StereoDownmixSampleProvider(sp);
            sp = new StereoToMonoSampleProvider(sp);
        }

        if (format.SampleRate != _exposedRate)
            sp = new WdlResamplingSampleProvider(sp, _exposedRate);

        return sp;
    }

    private void ClearQueueLocked()
    {
        while (_queue.Count > 0)
        {
            var item = _queue.Dequeue();
            ArrayPool<float>.Shared.Return(item.Data);
        }
        _queuedChunks = 0;
    }

    private void ReturnCurrentLocked()
    {
        if (_current != null)
        {
            ArrayPool<float>.Shared.Return(_current);
            _current = null;
        }
        _currentCount = 0;
        _currentOffset = 0;
    }

    private void SeekToBytes(long bytes)
    {
        if (bytes < 0) bytes = 0;

        lock (_queueLock)
        {
            if (_disposed) return;

            var target = TimeSpan.FromSeconds(bytes / (double)(_exposedRate * _exposedChannels * 4));
            ClearQueueLocked();
            ReturnCurrentLocked();

            Interlocked.Exchange(ref _seekBaseFrames, (long)(target.TotalSeconds * _exposedRate));
            Interlocked.Exchange(ref _framesConsumed, 0);
            _producerDone = false;
            Interlocked.Increment(ref _decodeGeneration);
            Monitor.PulseAll(_queueLock);
        }
    }

    private long TimeToBytes(TimeSpan time)
        => (long)(Math.Max(0, time.TotalSeconds) * _exposedRate * _exposedChannels * 4);

    private TimeSpan FramesToTime(long frames)
        => _exposedRate <= 0 ? TimeSpan.Zero : TimeSpan.FromSeconds(frames / (double)_exposedRate);

    private static int GetInt(MediaFormat format, string key, int fallback)
    {
        try { return format.ContainsKey(key) ? format.GetInteger(key) : fallback; }
        catch { return fallback; }
    }

    private static long GetLong(MediaFormat format, string key, long fallback)
    {
        try { return format.ContainsKey(key) ? format.GetLong(key) : fallback; }
        catch { return fallback; }
    }

    /// <summary>
    /// Pull-based reader over one MediaExtractor/MediaCodec session. Only ever
    /// used from the decoder thread; reuses its BufferInfo and conversion arrays.
    /// </summary>
    private sealed class RawDecoder : ISampleProvider, IDisposable
    {
        private readonly Func<bool> _cancelled;
        private readonly MediaCodec.BufferInfo _info = new();
        private MediaExtractor? _extractor;
        private MediaCodec? _codec;
        private int _rate;
        private int _channels;
        private bool _decoderFloat;
        private bool _inputDone;
        private bool _outputDone;
        private bool _disposed;
        private int _decodeFailures;
        private bool _formatChanged;

        private float[] _current = Array.Empty<float>();
        private int _currentCount;
        private int _currentOffset;
        private short[] _shortScratch = Array.Empty<short>();

        public RawDecoder(string path, double startSeconds, Func<bool> cancelled)
        {
            _cancelled = cancelled;

            var extractor = new MediaExtractor();
            try
            {
                extractor.SetDataSource(path);

                MediaFormat? trackFormat = null;
                int trackIndex = -1;
                for (int i = 0; i < extractor.TrackCount; i++)
                {
                    var format = extractor.GetTrackFormat(i);
                    var mime = format?.GetString(MediaFormat.KeyMime);
                    if (mime != null && mime.StartsWith("audio/", StringComparison.Ordinal))
                    {
                        trackFormat = format;
                        trackIndex = i;
                        break;
                    }
                }

                if (trackFormat == null)
                    throw new InvalidOperationException($"No audio track in '{path}'.");

                extractor.SelectTrack(trackIndex);
                var mimeType = trackFormat.GetString(MediaFormat.KeyMime)
                    ?? throw new InvalidOperationException("The audio track has no MIME type.");

                _rate = GetInt(trackFormat, MediaFormat.KeySampleRate, 44100);
                _channels = GetInt(trackFormat, MediaFormat.KeyChannelCount, 2);

                var codec = MediaCodec.CreateDecoderByType(mimeType);
                codec.Configure(trackFormat, null, null, MediaCodecConfigFlags.None);
                codec.Start();

                if (startSeconds > 0)
                {
                    try
                    {
                        extractor.SeekTo((long)(startSeconds * 1_000_000), MediaExtractorSeekTo.ClosestSync);
                    }
                    catch { }
                }

                _extractor = extractor;
                _codec = codec;
                extractor = null!;
                codec = null!;
            }
            finally
            {
                try { extractor?.Release(); } catch { }
            }
        }

        public WaveFormat WaveFormat => NAudio.Wave.WaveFormat.CreateIeeeFloatWaveFormat(_rate, _channels);

        /// <summary>Pumps until the first decoded buffer is available or the stream ends.</summary>
        public bool Prepare()
        {
            while (true)
            {
                if (_cancelled()) return false;
                if (_currentOffset < _currentCount) return true;
                if (DecodeNextOutput()) return true;
                if (_outputDone && _currentCount == 0) return false;
                if (_cancelled()) return false;
            }
        }

        public bool ConsumeFormatChanged()
        {
            bool changed = _formatChanged;
            _formatChanged = false;
            return changed;
        }

        public int Read(float[] buffer, int offset, int count)
            => Read(buffer.AsSpan(offset, count));

        public int Read(Span<float> buffer)
        {
            int count = buffer.Length;
            if (count <= 0) return 0;
            int channels = Math.Max(1, _channels);
            int usable = count - (count % channels);
            if (usable <= 0) return 0;

            int written = 0;
            while (written < usable)
            {
                if (_currentOffset >= _currentCount)
                {
                    if (!DecodeNextOutput()) break;
                }

                int take = Math.Min(usable - written, _currentCount - _currentOffset);
                if (take <= 0) break;
                _current.AsSpan(_currentOffset, take).CopyTo(buffer.Slice(written, take));
                _currentOffset += take;
                written += take;
            }

            return written;
        }

        private bool DecodeNextOutput()
        {
            var codec = _codec;
            var extractor = _extractor;
            if (codec == null || extractor == null) return false;

            // Called only after the previous decoded buffer was fully consumed.
            _currentCount = 0;
            _currentOffset = 0;

            while (!_disposed && !_cancelled())
            {
                int outIndex = codec.DequeueOutputBuffer(_info, DrainTimeoutUs);

                if (outIndex >= 0)
                {
                    try
                    {
                        if (_info.Size > 0)
                        {
                            var buffer = codec.GetOutputBuffer(outIndex);
                            if (buffer != null)
                            {
                                buffer.Position(_info.Offset);
                                DecodeOutputBuffer(buffer, _info.Size);
                            }
                        }

                        _decodeFailures = 0;

                        if ((_info.Flags & MediaCodecBufferFlags.EndOfStream) != 0)
                            _outputDone = true;
                    }
                    catch (Exception ex)
                    {
                        _decodeFailures++;
                        Android.Util.Log.Debug("SongRequest",
                            $"Decode failure #{_decodeFailures}: {ex.Message}");
                        if (_decodeFailures > 20) _outputDone = true;
                    }
                    finally
                    {
                        try { codec.ReleaseOutputBuffer(outIndex, false); } catch { }
                    }

                    if (_currentCount > 0) return true;
                    if (_outputDone) return false;
                    continue;
                }

                if (outIndex == (int)MediaCodecInfoState.OutputFormatChanged)
                {
                    ApplyFormat(codec.OutputFormat);
                    continue;
                }

                if (outIndex == (int)MediaCodecInfoState.OutputBuffersChanged)
                    continue;

                // Nothing to drain: feed the decoder.
                if (!_inputDone)
                {
                    int inIndex = codec.DequeueInputBuffer(DrainTimeoutUs);
                    if (inIndex >= 0)
                    {
                        var input = codec.GetInputBuffer(inIndex);
                        if (input != null)
                        {
                            input.Clear();
                            int size = extractor.ReadSampleData(input, 0);
                            if (size < 0)
                            {
                                codec.QueueInputBuffer(inIndex, 0, 0, 0, MediaCodecBufferFlags.EndOfStream);
                                _inputDone = true;
                            }
                            else
                            {
                                codec.QueueInputBuffer(inIndex, 0, size, extractor.SampleTime, MediaCodecBufferFlags.None);
                                extractor.Advance();
                            }
                        }
                    }
                }

                if (_inputDone && _outputDone && _currentCount == 0)
                    return false;
            }

            return false;
        }

        private void DecodeOutputBuffer(Java.Nio.ByteBuffer buffer, int size)
        {
            if (_decoderFloat)
            {
                int count = size / 4;
                if (count <= 0) return;

                if (_current.Length < count) _current = new float[count];
                buffer.AsFloatBuffer().Get(_current, 0, count);
                _currentCount = count;
            }
            else
            {
                int shorts = size / 2;
                if (shorts <= 0) return;

                if (_shortScratch.Length < shorts) _shortScratch = new short[shorts];
                buffer.AsShortBuffer().Get(_shortScratch, 0, shorts);

                if (_current.Length < shorts) _current = new float[shorts];
                for (int i = 0; i < shorts; i++)
                    _current[i] = _shortScratch[i] / 32768f;
                _currentCount = shorts;
            }

            _currentOffset = 0;
        }

        private void ApplyFormat(MediaFormat? format)
        {
            if (format == null) return;

            var rate = GetInt(format, MediaFormat.KeySampleRate, _rate);
            var channels = GetInt(format, MediaFormat.KeyChannelCount, _channels);
            if (rate <= 0) rate = _rate;
            if (channels <= 0) channels = _channels;

            var encoding = GetInt(format, MediaFormat.KeyPcmEncoding, (int)Encoding.Pcm16bit);
            bool isFloat = encoding == (int)Encoding.PcmFloat;

            if (rate == _rate && channels == _channels && isFloat == _decoderFloat)
                return;

            _rate = rate;
            _channels = channels;
            _decoderFloat = isFloat;
            _formatChanged = true;

            Android.Util.Log.Debug("SongRequest",
                $"decoder output format: {_rate}Hz {_channels}ch float={_decoderFloat}");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            try { _codec?.Stop(); } catch { }
            try { _codec?.Release(); } catch { }
            try { _extractor?.Release(); } catch { }
            _codec = null;
            _extractor = null;
        }
    }
}
