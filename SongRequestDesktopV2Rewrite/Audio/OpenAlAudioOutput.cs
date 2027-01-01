using System;
using System.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Silk.NET.OpenAL;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Cross-platform <see cref="IAudioOutput"/> backed by OpenAL Soft (via
/// Silk.NET). Samples are pulled from the supplied <see cref="ISampleProvider"/>,
/// converted to float/16-bit PCM and streamed through a small ring of OpenAL
/// buffers.
///
/// Mirrors the semantics of the NAudio <c>WaveOutEvent</c> implementation:
/// a starved/ended source raises <see cref="PlaybackStopped"/>, and
/// <see cref="Play"/> resumes/re-primes the buffer ring.
/// </summary>
internal sealed unsafe class OpenAlAudioOutput : IAudioOutput
{
    private const int BufferCount = 4;
    private const int FramesPerBuffer = 4096;

    /// <summary>
    /// Serializes ALL OpenAL calls of every output in the process.
    ///
    /// <c>alcMakeContextCurrent</c> is <b>process-wide</b> with the OpenAL build we
    /// ship, not per-thread: while the announcement chime played, its context was
    /// current and the music's feed thread issued its own calls (with source/buffer
    /// ids from the music context) against the chime's context — every one of them
    /// failed with <c>AL_INVALID_NAME</c>, the music's buffers stopped being queued and
    /// the track "hung"/looped while the chime stayed broken. Each output therefore
    /// selects its context <i>inside</i> this gate, immediately before its calls.
    ///
    /// The gate is deliberately held only around OpenAL calls: sample decoding
    /// runs outside it so one stalled decoder cannot block other outputs or UI
    /// state/volume calls.
    /// </summary>
    internal static readonly object AlGate = new();

    private readonly object _sync = new();
    private readonly AL _al;
    private readonly ALContext _alc;

    private Device* _device;
    private Context* _context;
    private int _currentDeviceNumber = -1;
    private uint _source;
    private readonly uint[] _bufferIds = new uint[BufferCount];
    private readonly uint[] _unqueueScratch = new uint[BufferCount];

    private ISampleProvider? _provider;
    private float[] _floatScratch = Array.Empty<float>();
    private short[] _shortScratch = Array.Empty<short>();
    private int _channels = 2;
    private int _sampleRate = 44100;
    private bool _useFloat;
    private uint _ditherState = 0x9E3779B9u;

    private Thread? _thread;
    private AutoResetEvent? _wake;
    private volatile bool _running;
    private bool _started;
    private bool _stoppedRaised;
    private bool _disposed;
    private volatile bool _sourceExhausted;
    private int _deviceNumber = -1;
    private float _volume = 1f;
    private PlaybackState _state = PlaybackState.Stopped;

    public event EventHandler? PlaybackStopped;

    public OpenAlAudioOutput()
    {
        _alc = ALContext.GetApi();
        _al = AL.GetApi();

        OpenDevice(-1); // default device — validates OpenAL availability early
    }

    /// <summary>Closes any open device and opens the one for <paramref name="number"/> (-1 = default).</summary>
    private void OpenDevice(int number)
    {
        lock (AlGate)
        {
            if (_context != null)
            {
                try { EnsureCurrent(); } catch { }
                try { _alc.MakeContextCurrent(null); } catch { }
                try { _alc.DestroyContext(_context); } catch { }
                _context = null;
            }
            if (_device != null)
            {
                try { _alc.CloseDevice(_device); } catch { }
                _device = null;
            }

            var name = number >= 0 ? OpenAlDevices.NameAt(number) : null;

            _device = name != null ? _alc.OpenDevice(name) : _alc.OpenDevice(null);
            if (_device == null && name != null) _device = _alc.OpenDevice(null); // fall back to default
            if (_device == null) throw new InvalidOperationException("Unable to open an OpenAL device.");

            _context = _alc.CreateContext(_device, null);
            if (_context == null) throw new InvalidOperationException("Unable to create an OpenAL context.");

            _alc.MakeContextCurrent(_context);
            _currentDeviceNumber = name != null ? number : -1;
        }
    }

    public PlaybackState PlaybackState
    {
        get { lock (_sync) return _state; }
    }

    public float Volume
    {
        get => _volume;
        set
        {
            _volume = Math.Clamp(value, 0f, 1f);
            lock (AlGate)
            lock (_sync)
            {
                if (!_started || _disposed) return;
                EnsureCurrent();
                _al.SetSourceProperty(_source, SourceFloat.Gain, _volume);
            }
        }
    }

    public int DeviceNumber
    {
        get => _deviceNumber;
        // Applied when Init runs (the device is opened/reopened there).
        set => _deviceNumber = value;
    }

    public void Init(ISampleProvider source) => InitCore(source);

    public void Init(IWaveProvider source) => InitCore(source.ToSampleProvider());

    private void InitCore(ISampleProvider provider)
    {
        // Resolve the device list before taking AlGate: OpenAlDevices.Names()
        // locks Sync and then AlGate, while this path holds AlGate. Doing the
        // probe outside the gate avoids a lock-order deadlock with the UI's
        // device menu.
        if (_deviceNumber >= 0) OpenAlDevices.Names();

        lock (AlGate)
        lock (_sync)
        {
            if (_started || _disposed) return;

            _provider = provider;
            _channels = provider.WaveFormat.Channels == 1 ? 1 : 2;
            _sampleRate = provider.WaveFormat.SampleRate;
            if (_sampleRate <= 0) _sampleRate = 44100;

            _floatScratch = new float[FramesPerBuffer * _channels];
            _shortScratch = new short[FramesPerBuffer * _channels];

            if (_currentDeviceNumber != _deviceNumber) OpenDevice(_deviceNumber);

            EnsureCurrent();
            // OpenAL Soft exposes AL_EXT_float32: uploading the engine's float
            // samples directly avoids a 16-bit quantization step in the mixer.
            try { _useFloat = _al.IsExtensionPresent("AL_EXT_float32"); } catch { _useFloat = false; }
            fixed (uint* p = _bufferIds) _al.GenBuffers(BufferCount, p);
            fixed (uint* p = &_source) _al.GenSources(1, p);
            _al.SetSourceProperty(_source, SourceFloat.Gain, _volume);

            _started = true;
            _state = PlaybackState.Stopped;

            _wake = new AutoResetEvent(false);
            _running = true;
            _thread = new Thread(FeedLoop) { IsBackground = true, Name = "openal-feed" };
            _thread.Start();
        }
    }

    public bool Play()
    {
        lock (AlGate)
        lock (_sync)
        {
            if (!_started || _disposed) return false;
            _stoppedRaised = false;
            _sourceExhausted = false;
            _state = PlaybackState.Playing;
            EnsureCurrent();

            _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
            if (queued > 0)
                EnsureSourcePlaying();

            // The feed thread fills the buffer ring when it sees an empty queue;
            // priming is asynchronous so starting playback never decodes on the
            // caller's thread.
            try { _wake?.Set(); } catch { }
            return _state == PlaybackState.Playing;
        }
    }

    public void Pause()
    {
        lock (AlGate)
        lock (_sync)
        {
            if (!_started || _disposed) return;
            EnsureCurrent();
            _al.SourcePause(_source);
            if (_state == PlaybackState.Playing) _state = PlaybackState.Paused;
            try { _wake?.Set(); } catch { }
        }
    }

    public void Stop()
    {
        lock (AlGate)
        lock (_sync)
        {
            if (!_started || _disposed) return;
            EnsureCurrent();
            _al.SourceStop(_source);
            _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int queued);
            if (queued > 0)
            {
                int n = Math.Min(queued, BufferCount);
                fixed (uint* p = _unqueueScratch) _al.SourceUnqueueBuffers(_source, n, p);
            }
            _state = PlaybackState.Stopped;
            try { _wake?.Set(); } catch { }
        }
        RaiseStopped();
    }

    private void FeedLoop()
    {
        lock (AlGate) { try { _alc.MakeContextCurrent(_context); } catch { } }

        while (_running)
        {
            bool playing = false;
            bool finished = false;
            try { finished = RefillOnce(out playing); }
            catch { finished = true; }

            if (finished)
            {
                bool raise = false;
                lock (_sync)
                {
                    if (_state == PlaybackState.Playing)
                    {
                        _state = PlaybackState.Stopped;
                        raise = !_stoppedRaised;
                        _stoppedRaised = true;
                    }
                }
                if (raise) RaiseStopped();
            }

            try
            {
                // Active playback keeps a short poll for refill; paused/stopped
                // streams sleep until Play/Pause/Stop wakes them.
                var wait = finished ? 50 : playing ? 10 : 100;
                _wake?.WaitOne(wait);
            }
            catch
            {
                if (!_running) break;
            }
        }
    }

    /// <summary>
    /// Unqueues processed buffers, refills them from the provider outside the
    /// OpenAL gate and uploads them. Returns true when the stream ended and the
    /// output should report <see cref="PlaybackStopped"/>.
    /// </summary>
    private bool RefillOnce(out bool playing)
    {
        playing = false;
        int processed = 0;
        int queued = 0;

        lock (AlGate)
        lock (_sync)
        {
            if (!_started || _disposed) return false;
            playing = _state == PlaybackState.Playing;
            if (!playing) return false;

            EnsureCurrent();
            _al.GetSourceProperty(_source, GetSourceInteger.BuffersProcessed, out processed);
            _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out queued);

            if (processed > 0)
            {
                processed = Math.Min(processed, BufferCount);
                for (int i = 0; i < processed; i++)
                {
                    uint id;
                    _al.SourceUnqueueBuffers(_source, 1, &id);
                    _unqueueScratch[i] = id;
                }
                queued -= processed;
            }
            else
            {
                _al.GetSourceProperty(_source, GetSourceInteger.SourceState, out int state);
                if ((SourceState)state == SourceState.Playing)
                    return false;

                if (_sourceExhausted && queued == 0)
                    return true;

                if (queued > 0)
                {
                    EnsureSourcePlaying();
                    return false;
                }
                // queued == 0 with a live provider: fall through and fill all
                // buffers (first Play or a restart after a starved source).
            }
        }

        bool failed = false;
        int filled = 0;

        if (processed > 0)
        {
            for (int i = 0; i < processed; i++)
            {
                uint id = _unqueueScratch[i];
                if (FillBuffer(id)) { QueueBuffer(id); filled++; }
                else failed = true;
            }
        }
        else if (queued == 0)
        {
            for (int i = 0; i < BufferCount; i++)
            {
                uint id = _bufferIds[i];
                if (FillBuffer(id)) { QueueBuffer(id); filled++; }
                else { failed = true; break; }
            }
        }

        if (filled == 0 && failed)
        {
            lock (AlGate)
            lock (_sync)
            {
                if (!_started || _disposed) return false;
                EnsureCurrent();
                _al.GetSourceProperty(_source, GetSourceInteger.BuffersQueued, out int remaining);
                if (remaining == 0) return true;
                EnsureSourcePlaying();
            }
            return false;
        }

        lock (AlGate)
        lock (_sync)
        {
            if (!_started || _disposed) return false;
            if (_state == PlaybackState.Playing)
            {
                EnsureCurrent();
                EnsureSourcePlaying();
            }
        }
        return false;
    }

    private void QueueBuffer(uint bufferId)
    {
        lock (AlGate)
        lock (_sync)
        {
            if (!_started || _disposed || _state == PlaybackState.Stopped) return;
            EnsureCurrent();
            _al.SourceQueueBuffers(_source, 1, &bufferId);
        }
    }

    private void EnsureSourcePlaying()
    {
        EnsureCurrent();
        _al.GetSourceProperty(_source, GetSourceInteger.SourceState, out int st);
        if ((SourceState)st != SourceState.Playing) _al.SourcePlay(_source);
    }

    /// <summary>
    /// Reads up to one buffer of samples and uploads them to OpenAL. Returns true
    /// when frames were queued. The provider read happens without holding the
    /// OpenAL gates so a slow decoder cannot block other outputs or UI calls.
    /// </summary>
    private bool FillBuffer(uint bufferId)
    {
        var provider = _provider;
        if (provider == null) return false;

        int sampleCount = FramesPerBuffer * _channels;
        int read = 0;
        while (read < sampleCount)
        {
            int r = provider.Read(_floatScratch.AsSpan(read, sampleCount - read));
            if (r <= 0) break;
            read += r;
        }
        if (read <= 0)
        {
            _sourceExhausted = true;
            return false;
        }

        for (int i = 0; i < read; i++)
        {
            float v = _floatScratch[i];
            if (v > 1f) v = 1f;
            else if (v < -1f) v = -1f;
            _floatScratch[i] = v;

            if (!_useFloat)
            {
                // TPDF dither keeps 24-bit sources from developing quantization
                // distortion when the device only accepts 16-bit PCM.
                double dither = NextDither() - NextDither();
                int sample = (int)Math.Round(v * 32767.0 + dither);
                if (sample > 32767) sample = 32767;
                else if (sample < -32768) sample = -32768;
                _shortScratch[i] = (short)sample;
            }
        }

        int frames = read / _channels;
        if (frames <= 0) return false;

        _sourceExhausted = false;

        lock (AlGate)
        lock (_sync)
        {
            if (!_started || _disposed || _state == PlaybackState.Stopped) return false;
            // The provider read above runs arbitrary code (decoding), which can take
            // long enough for another output's thread to make its context current.
            // Never assume the context is still ours: re-select right before the call.
            EnsureCurrent();

            if (_useFloat)
            {
                // AL_FORMAT_MONO_FLOAT32 = 0x10010, STEREO_FLOAT32 = 0x10011.
                var format = (BufferFormat)(_channels == 1 ? 0x10010 : 0x10011);
                fixed (float* p = _floatScratch)
                {
                    _al.BufferData(bufferId, format, p, read * sizeof(float), _sampleRate);
                }
            }
            else
            {
                fixed (short* p = _shortScratch)
                {
                    _al.BufferData(bufferId,
                        _channels == 1 ? BufferFormat.Mono16 : BufferFormat.Stereo16,
                        p, frames * _channels * 2, _sampleRate);
                }
            }
        }

        return true;
    }

    private void EnsureCurrent()
    {
        if (_alc.GetCurrentContext() != _context)
            _alc.MakeContextCurrent(_context);
    }

    /// <summary>Uniform [0,1) sample for TPDF dither (xorshift, no shared Random).</summary>
    private double NextDither()
    {
        uint x = _ditherState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        _ditherState = x;
        return (x & 0xFFFFFF) / 16777216.0;
    }

    private void RaiseStopped()
    {
        var handler = PlaybackStopped;
        if (handler != null) ThreadPool.QueueUserWorkItem(_ => handler(this, EventArgs.Empty));
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
        }

        _running = false;
        try { _wake?.Set(); } catch { }
        try { _thread?.Join(750); } catch { }   // must be outside the gate: the feed thread needs it

        lock (AlGate)
        lock (_sync)
        {
            try
            {
                if (_started)
                {
                    EnsureCurrent();
                    fixed (uint* p = &_source) _al.DeleteSources(1, p);
                    fixed (uint* p = _bufferIds) _al.DeleteBuffers(BufferCount, p);
                    _started = false;
                }
            }
            catch { }

            // Never leave a destroyed context as the process-wide current one.
            try { if (_context != null && _alc.GetCurrentContext() == _context) _alc.MakeContextCurrent(null); } catch { }
            try { if (_context != null) _alc.DestroyContext(_context); } catch { }
            try { if (_device != null) _alc.CloseDevice(_device); } catch { }
            _context = null;
            _device = null;
        }

        try { _wake?.Dispose(); } catch { }
        _wake = null;
    }
}
