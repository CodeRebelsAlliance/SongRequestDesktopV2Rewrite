using System;

namespace SongRequestDesktopV2Rewrite.ListenTogether;

/// <summary>
/// Tracks the host clock/playback samples and the relay sequence. A single
/// host-mixed stream does not need per-listener seeking, but this gives the
/// client a stable offset, jitter estimate, gap counter and host-position
/// estimate for late joins, diagnostics and reconnect decisions.
/// </summary>
public sealed class ListenTogetherStreamSynchronizer
{
    private readonly object _sync = new();
    private bool _hasOffset;
    private double _offsetMs;
    private double _rawOffsetMs;
    private double _jitterMs;
    private long _lastSequence;
    private int _sequenceGaps;
    private int _samples;

    public long EstimatedOffsetMs
    {
        get { lock (_sync) return (long)Math.Round(_offsetMs); }
    }

    public double JitterMs
    {
        get { lock (_sync) return _jitterMs; }
    }

    public int SequenceGaps
    {
        get { lock (_sync) return _sequenceGaps; }
    }

    public int Samples
    {
        get { lock (_sync) return _samples; }
    }

    public bool IsHealthy
    {
        get
        {
            lock (_sync)
                return _samples == 0 || (_jitterMs < 250 && _sequenceGaps == 0);
        }
    }

    public void Reset()
    {
        lock (_sync)
        {
            _hasOffset = false;
            _offsetMs = 0;
            _rawOffsetMs = 0;
            _jitterMs = 0;
            _lastSequence = 0;
            _sequenceGaps = 0;
            _samples = 0;
        }
    }

    public void Update(ListenTogetherSyncState? sample, long localUtcMs = 0)
    {
        if (sample == null || sample.HostUtcMs <= 0) return;
        long local = localUtcMs > 0 ? localUtcMs
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        lock (_sync)
        {
            double raw = local - sample.HostUtcMs;
            if (!_hasOffset)
            {
                _offsetMs = raw;
                _rawOffsetMs = raw;
                _hasOffset = true;
            }
            else
            {
                _offsetMs = (_offsetMs * 3 + raw) / 4;
                _jitterMs = (_jitterMs * 3 + Math.Abs(raw - _rawOffsetMs)) / 4;
                _rawOffsetMs = raw;
            }

            if (sample.Sequence > 0)
            {
                if (_lastSequence > 0 && sample.Sequence > _lastSequence + 1)
                    _sequenceGaps += (int)Math.Min(int.MaxValue,
                        sample.Sequence - _lastSequence - 1);
                _lastSequence = Math.Max(_lastSequence, sample.Sequence);
            }
            _samples++;
        }
    }

    public double EstimatedHostPositionMs(ListenTogetherSyncState? sample, long localUtcMs = 0)
    {
        if (sample == null) return 0;
        long local = localUtcMs > 0 ? localUtcMs
            : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        double position = sample.PositionMs;
        if (sample.Playing)
            position += Math.Max(0, local - sample.HostUtcMs);
        return Math.Max(0, position);
    }

    public double DriftMs(double observedPositionMs, ListenTogetherSyncState? sample,
        long localUtcMs = 0)
        => observedPositionMs - EstimatedHostPositionMs(sample, localUtcMs);
}
