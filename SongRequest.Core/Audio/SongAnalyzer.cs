using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using NAudio.Wave;

namespace SongRequestDesktopV2Rewrite;

/// <summary>
/// Decodes a track once and derives BPM, loudness, dynamic range, quality
/// metadata and smart drop candidates from the audio itself.
///
/// The analysis deliberately uses the same <see cref="IAudioSource"/> seam as
/// playback, so it works with FFmpeg on desktop and the platform decoders on
/// mobile without a second native dependency.
/// </summary>
public sealed class SongAnalyzer
{
    /// <summary>
    /// Bump whenever analysis/chapter/BPM/drop logic changes. Cached analyses with
    /// an older value are treated as stale and can be re-generated automatically.
    /// </summary>
    public const string CurrentAlgorithmVersion = "4.2";

    private const int FftSize = 1024;
    private const int HopSize = 512;
    private const int MaxTimelinePoints = 900;

    private readonly Func<string, IAudioSource> _open;
    private readonly Action<SongAnalysisProgress>? _progress;

    public SongAnalyzer(Func<string, IAudioSource> open, Action<SongAnalysisProgress>? progress = null)
    {
        _open = open;
        _progress = progress;
    }

    public SongAnalysis Analyze(
        string path,
        string title = "",
        string artist = "",
        IReadOnlyList<TimedLyricLine>? timedLyrics = null)
    {
        if (string.IsNullOrWhiteSpace(path)) throw new ArgumentException("A song path is required.", nameof(path));
        if (!File.Exists(path)) throw new FileNotFoundException("The audio file was not found.", path);

        var info = new FileInfo(path);
        var result = new SongAnalysis
        {
            SongPath = path,
            Title = string.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(path) : title,
            Artist = string.IsNullOrWhiteSpace(artist) ? "Unknown" : artist,
            FileSizeBytes = info.Length,
            FileModifiedUtc = info.LastWriteTimeUtc,
            Fingerprint = $"{info.Length}:{info.LastWriteTimeUtc.Ticks}",
            AlgorithmVersion = CurrentAlgorithmVersion
        };

        Report(path, 0.02, "Opening audio");
        using var source = _open(path);
        var format = source.WaveFormat;
        int channels = Math.Max(1, format.Channels);
        int sampleRate = Math.Max(8000, format.SampleRate);
        double duration = source.TotalTime.TotalSeconds;
        result.DurationSeconds = duration;

        var frames = new List<RawFrame>();
        var window = new float[FftSize];
        int windowFill = 0;
        var block = new float[HopSize * channels];
        var monoBlock = new float[HopSize];

        double sumSquares = 0;
        long totalSamples = 0;
        double peak = 0;
        long clipped = 0;
        int lastProgress = 0;

        var previousMagnitudes = new double[FftSize / 2];
        var re = new double[FftSize];
        var im = new double[FftSize];
        var hann = new double[FftSize];
        for (int i = 0; i < FftSize; i++)
            hann[i] = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (FftSize - 1));

        // Per-bin constants are the same for every frame; recomputing the MIDI
        // pitch class and Hz conversion inside the FFT loop was a large share of
        // the analysis time for long songs.
        int binCount = FftSize / 2;
        var binHz = new double[binCount];
        var binPitchClass = new int[binCount];
        for (int k = 1; k < binCount; k++)
        {
            double hz = k * sampleRate / (double)FftSize;
            binHz[k] = hz;
            if (hz >= 30 && hz <= 8000)
            {
                double midi = 69 + 12 * Math.Log(hz / 440.0, 2);
                binPitchClass[k] = ((int)Math.Round(midi) % 12 + 12) % 12;
            }
            else
            {
                binPitchClass[k] = -1;
            }
        }
        var chroma = new double[12];

        int read;
        long frameIndex = 0;
        while ((read = source.Read(block, 0, block.Length)) > 0)
        {
            int framesRead = read / channels;
            for (int f = 0; f < framesRead; f++)
            {
                double sum = 0;
                for (int c = 0; c < channels; c++)
                {
                    float value = block[f * channels + c];
                    sum += value;
                    double abs = Math.Abs(value);
                    if (abs > peak) peak = abs;
                    if (abs >= 0.999) clipped++;
                    sumSquares += value * value;
                    totalSamples++;
                }

                float mono = (float)(sum / channels);
                monoBlock[f] = mono;

                window[windowFill++] = mono;
                if (windowFill == FftSize)
                {
                    var frame = ComputeFrame(window, hann, re, im, previousMagnitudes, binHz, binPitchClass, chroma, frameIndex);
                    frames.Add(frame);
                    Array.Copy(window, HopSize, window, 0, FftSize - HopSize);
                    windowFill = FftSize - HopSize;
                    frameIndex++;
                }
            }

            if (duration > 0)
            {
                int percent = (int)Math.Clamp(source.CurrentTime.TotalSeconds / duration * 100, 0, 100);
                if (percent >= lastProgress + 5)
                {
                    lastProgress = percent;
                    Report(path, 0.05 + percent / 100.0 * 0.85, "Decoding and measuring");
                }
            }
        }

        if (frames.Count == 0)
            throw new InvalidOperationException("The audio file did not contain enough decodable samples to analyse.");

        double effectiveDuration = duration > 0
            ? duration
            : (double)totalSamples / (sampleRate * channels);

        double rms = totalSamples > 0 ? Math.Sqrt(sumSquares / totalSamples) : 0;
        double peakDb = peak > 0 ? 20 * Math.Log10(peak) : -96;
        double averageRmsDb = rms > 0 ? 20 * Math.Log10(rms) : -96;

        result.DurationSeconds = effectiveDuration;
        result.PeakDb = Round(peakDb, 2);
        result.AverageRmsDb = Round(averageRmsDb, 2);
        result.IntegratedLoudnessLufs = Round(LoudnessFromRms(rms), 2);

        var frameDb = new double[frames.Count];
        for (int i = 0; i < frames.Count; i++) frameDb[i] = frames[i].RmsDb;
        double p95 = Percentile(frameDb, 0.95);
        double p10 = Percentile(frameDb, 0.10);
        result.DynamicRangeDb = Round(p95 - p10, 2);
        result.LoudnessRangeLu = Round(p95 - p10, 2);

        Report(path, 0.93, "Detecting tempo and drops");
        double hopSeconds = HopSize / (double)sampleRate;
        var (bpm, confidence, beatOffset, beats) = DetectTempo(frames, hopSeconds);
        result.Bpm = Round(bpm, 1);
        result.BpmConfidence = Round(confidence, 3);
        result.BeatOffsetSeconds = Round(beatOffset, 3);
        result.BeatsDetected = beats;
        result.IsLowConfidence = bpm <= 0 || confidence < 0.18;
        result.BpmSegments = DetectTempoSegments(frames, hopSeconds,
            effectiveDuration, result.Bpm, result.BpmConfidence);
        result.Risers = DetectRisers(frames, hopSeconds,
            effectiveDuration, result.Bpm, result.BpmConfidence);

        result.Drops = DetectDrops(frames, hopSeconds,
            effectiveDuration, result.Bpm, result.BeatOffsetSeconds, result.BpmConfidence);
        result.Parts = DetectParts(frames, hopSeconds, effectiveDuration,
            result.Bpm, result.BeatOffsetSeconds, result.BpmConfidence);

        var rhythm = DetectRhythmFeatures(frames, hopSeconds, effectiveDuration,
            result.Bpm, result.BeatOffsetSeconds, result.BpmConfidence);
        result.Beats = rhythm.Beats;
        result.Timeline = Downsample(frames, hopSeconds, rhythm);
        if (timedLyrics is { Count: >= 4 })
            RefinePartsWithLyrics(result, timedLyrics);
        EnrichSongAndParts(result, frames, hopSeconds, rhythm, effectiveDuration);
        result.Quality = BuildQuality(path, format, effectiveDuration, info.Length, result, clipped, totalSamples);
        result.AnalysisPath =
            $"{result.Quality.Codec} {sampleRate} Hz/{channels}ch → mono downmix → " +
            $"{FftSize}-point FFT (hop {HopSize}) → RMS/band/onset → tempo comb + beat phase → segmented tempo → note/beat rhythm scan → riser scan → drop novelty scan";
        result.AnalyzedUtc = DateTime.UtcNow;

        Report(path, 1.0, "Done");
        return result;
    }

    private static RawFrame ComputeFrame(
        float[] window,
        double[] hann,
        double[] re,
        double[] im,
        double[] previousMagnitudes,
        double[] binHz,
        int[] binPitchClass,
        double[] chroma,
        long frameIndex)
    {
        double sumSquares = 0;
        double framePeak = 0;
        for (int i = 0; i < window.Length; i++)
        {
            double v = window[i];
            sumSquares += v * v;
            double abs = Math.Abs(v);
            if (abs > framePeak) framePeak = abs;
            re[i] = v * hann[i];
            im[i] = 0;
        }

        AnalysisFft.Forward(re, im);

        int bins = FftSize / 2;
        Array.Clear(chroma, 0, chroma.Length);
        double low = 0, mid = 0, high = 0, flux = 0;
        double lowFlux = 0, highFlux = 0;
        double sub = 0, bass = 0, lowMid = 0, presence = 0, brilliance = 0, air = 0;
        double centroidWeighted = 0, centroidPower = 0;
        for (int k = 1; k < bins; k++)
        {
            double real = re[k];
            double imaginary = im[k];
            double mag = Math.Sqrt(real * real + imaginary * imaginary) / FftSize;
            double logMag = Math.Log(1.0 + mag * 120.0);
            double power = mag * mag;
            double hz = binHz[k];

            if (hz < 250) low += power;
            else if (hz < 4000) mid += power;
            else high += power;

            if (hz < 120) sub += power;
            else if (hz < 250) bass += power;

            if (hz >= 250 && hz < 2000) lowMid += power;
            else if (hz >= 2000 && hz < 5000) presence += power;
            else if (hz >= 5000 && hz < 12000) brilliance += power;
            else if (hz >= 12000) air += power;

            int pitchClass = binPitchClass[k];
            if (pitchClass >= 0) chroma[pitchClass] += power;

            centroidWeighted += hz * power;
            centroidPower += power;

            double diff = logMag - previousMagnitudes[k];
            if (diff > 0)
            {
                flux += diff;
                if (hz < 250) lowFlux += diff;
                if (hz >= 4000) highFlux += diff;
            }
            previousMagnitudes[k] = logMag;
        }

        double totalBand = low + mid + high;
        if (totalBand <= 1e-12) totalBand = 1;
        double totalC = sub + bass + lowMid + presence + brilliance + air;
        if (totalC <= 1e-12) totalC = 1;
        double totalChroma = 0;
        for (int i = 0; i < chroma.Length; i++) totalChroma += chroma[i];
        if (totalChroma > 1e-12)
        {
            for (int i = 0; i < chroma.Length; i++) chroma[i] /= totalChroma;
        }

        double rms = Math.Sqrt(sumSquares / window.Length);
        return new RawFrame
        {
            Index = frameIndex,
            Rms = rms,
            RmsDb = rms > 0 ? 20 * Math.Log10(rms) : -96,
            PeakDb = framePeak > 0 ? 20 * Math.Log10(framePeak) : -96,
            Flux = flux,
            LowFlux = lowFlux,
            HighFlux = highFlux,
            Low = low / totalBand,
            Mid = mid / totalBand,
            High = high / totalBand,
            Sub = sub / totalC,
            Bass = bass / totalC,
            LowMid = lowMid / totalC,
            Presence = presence / totalC,
            Brilliance = brilliance / totalC,
            Air = air / totalC,
            Chroma = (double[])chroma.Clone(),
            Centroid = centroidPower > 0 ? centroidWeighted / centroidPower : 0
        };
    }

    private const int TempoPhaseBins = 48;
    private const int TempoWindowBins = 6;

    /// <summary>
    /// Builds the onset strength envelope used by tempo detection. Low-band
    /// flux (kick/bass) is weighted higher than high-frequency shimmer so the
    /// beat locks onto the actual pulse instead of hi-hat subdivisions.
    /// </summary>
    private static double[] BuildOnsetEnvelope(
        List<RawFrame> frames,
        int from,
        int count,
        double hopSeconds,
        bool snareRoll = false)
    {
        int n = Math.Min(count, frames.Count - from);
        var onset = new double[Math.Max(0, n)];
        for (int i = 0; i < n; i++)
        {
            var frame = frames[from + i];
            double previousDb = i > 0 ? frames[from + i - 1].RmsDb : frame.RmsDb;
            double rise = Math.Max(0, frame.RmsDb - previousDb);
            onset[i] = snareRoll
                ? frame.Flux + frame.LowFlux * 0.25 + frame.HighFlux * 0.55 + rise * 0.08
                : frame.Flux + frame.LowFlux * 0.65 + frame.HighFlux * 0.10 + rise * 0.12;
        }

        if (snareRoll)
            return onset;

        int smoothWindow = Math.Max(8, (int)Math.Round(0.75 / hopSeconds));
        var raw = (double[])onset.Clone();
        double running = 0;
        for (int i = 0; i < n; i++)
        {
            running += raw[i];
            if (i >= smoothWindow) running -= raw[i - smoothWindow];
            double baseline = running / Math.Min(i + 1, smoothWindow);
            onset[i] = Math.Max(0, raw[i] - baseline);
        }
        return onset;
    }

    private static double TempoPrior(double bpm, double center = 120.0, double sigma = 0.55)
    {
        if (bpm <= 0) return 0.5;
        double octaves = Math.Log(bpm / center, 2);
        double prior = Math.Exp(-0.5 * (octaves / sigma) * (octaves / sigma));
        return 0.55 + 0.45 * prior;
    }

    /// <summary>
    /// Comb/phase score for one exact (fractional) beat period. Onsets are
    /// folded into phase bins; the fullest phase window measures how well a
    /// pulse train at this tempo explains them. Using fractional periods
    /// avoids the severe drift of integer-frame autocorrelation at 125-180 BPM.
    /// </summary>
    private static double CombTempoScore(
        double[] onset,
        double hopSeconds,
        double bpm,
        double[] bins,
        out double coverage,
        double priorCenter,
        double priorSigma)
    {
        coverage = 0;
        if (bpm <= 0) return 0;
        double period = 60.0 / bpm / hopSeconds;
        if (period < 2.0) return 0;
        double total = 0;
        for (int i = 0; i < onset.Length; i++) total += onset[i];
        if (total <= 1e-12) return 0;

        Array.Clear(bins, 0, bins.Length);
        double invPeriod = 1.0 / period;
        for (int i = 0; i < onset.Length; i++)
        {
            double weight = onset[i];
            if (weight <= 0) continue;
            double u = (i * invPeriod) % 1.0;
            if (u < 0) u += 1.0;
            double pos = u * TempoPhaseBins;
            int k = (int)pos;
            if (k >= TempoPhaseBins) k = TempoPhaseBins - 1;
            double frac = pos - k;
            bins[k] += weight * (1.0 - frac);
            bins[(k + 1) % TempoPhaseBins] += weight * frac;
        }

        double window = 0;
        for (int j = 0; j < TempoWindowBins; j++) window += bins[j];
        double best = window;
        for (int b = 1; b < TempoPhaseBins; b++)
        {
            window += bins[(b + TempoWindowBins - 1) % TempoPhaseBins] - bins[b - 1];
            if (window > best) best = window;
        }

        coverage = best / total;
        return coverage * coverage * period * TempoPrior(bpm, priorCenter, priorSigma);
    }

    private static double SampleOnset(double[] onset, double position)
    {
        if (position < 0 || position > onset.Length - 1) return 0;
        int i = (int)position;
        double frac = position - i;
        if (i >= onset.Length - 1) return onset[onset.Length - 1];
        return onset[i] * (1.0 - frac) + onset[i + 1] * frac;
    }

    private static double FindBeatPhaseFrames(double[] onset, double hopSeconds, double bpm)
    {
        double period = 60.0 / bpm / hopSeconds;
        if (period <= 1 || onset.Length < 2) return 0;
        double bestPhase = 0;
        double bestScore = -1;

        double ScoreAt(double phase)
        {
            double sum = 0;
            int count = 0;
            for (double pos = phase; pos < onset.Length - 0.001; pos += period)
            {
                sum += SampleOnset(onset, pos);
                count++;
            }
            return count > 0 ? sum / count : 0;
        }

        const int coarseSteps = 80;
        for (int s = 0; s < coarseSteps; s++)
        {
            double phase = period * s / coarseSteps;
            double score = ScoreAt(phase);
            if (score > bestScore) { bestScore = score; bestPhase = phase; }
        }

        double radius = period / coarseSteps;
        double centre = bestPhase;
        for (int s = 0; s <= 24; s++)
        {
            double phase = centre - radius + 2 * radius * s / 24.0;
            while (phase < 0) phase += period;
            while (phase >= period) phase -= period;
            double score = ScoreAt(phase);
            if (score > bestScore) { bestScore = score; bestPhase = phase; }
        }
        return bestPhase;
    }

    private static (double Bpm, double Confidence, double PhaseFrames, double Coverage)
        EstimateTempoComb(
            double[] onset,
            double hopSeconds,
            double minBpm,
            double maxBpm,
            double priorCenter,
            double priorSigma,
            bool findPhase)
    {
        int n = onset.Length;
        if (n < 16 || maxBpm <= minBpm)
            return (0, 0, 0, 0);

        double duration = n * hopSeconds;
        double coarseStep = Math.Clamp(2.8 / Math.Max(1.0, duration), 0.025, 0.50);
        int steps = Math.Max(4, (int)Math.Floor((maxBpm - minBpm) / coarseStep) + 1);
        if (steps < 8) coarseStep = (maxBpm - minBpm) / 8.0;
        steps = Math.Max(4, (int)Math.Floor((maxBpm - minBpm) / coarseStep) + 1);

        var scores = new double[steps];
        var coverages = new double[steps];
        var bins = new double[TempoPhaseBins];
        for (int i = 0; i < steps; i++)
        {
            double bpm = minBpm + i * coarseStep;
            scores[i] = CombTempoScore(onset, hopSeconds, bpm, bins,
                out coverages[i], priorCenter, priorSigma);
        }

        var seeds = new List<double>();
        foreach (int index in Enumerable.Range(0, steps).OrderByDescending(i => scores[i]))
        {
            double bpm = minBpm + index * coarseStep;
            if (seeds.Any(existing => Math.Abs(existing - bpm) < Math.Max(1.5, coarseStep * 3)))
                continue;
            seeds.Add(bpm);
            if (seeds.Count >= 6) break;
        }

        double bestBpm = 0, bestScore = -1, bestCoverage = 0;
        var refined = new List<(double Bpm, double Score, double Coverage)>();
        foreach (double seed in seeds)
        {
            double centre = seed;
            double radius = coarseStep * 0.95 + 0.03;
            double fineStep = Math.Min(0.01, Math.Max(0.002, coarseStep / 12.0));
            double localBestBpm = seed, localBestScore = -1, localBestCov = 0;
            for (double bpm = Math.Max(minBpm, centre - radius);
                 bpm <= Math.Min(maxBpm, centre + radius) + 1e-9;
                 bpm += fineStep)
            {
                double score = CombTempoScore(onset, hopSeconds, bpm, bins,
                    out double cov, priorCenter, priorSigma);
                if (score > localBestScore)
                {
                    localBestScore = score;
                    localBestCov = cov;
                    localBestBpm = bpm;
                }
            }
            // Ultra-fine pass around the refined peak.
            centre = localBestBpm;
            radius = fineStep * 2.5;
            fineStep = 0.002;
            for (double bpm = Math.Max(minBpm, centre - radius);
                 bpm <= Math.Min(maxBpm, centre + radius) + 1e-9;
                 bpm += fineStep)
            {
                double score = CombTempoScore(onset, hopSeconds, bpm, bins,
                    out double cov, priorCenter, priorSigma);
                if (score > localBestScore)
                {
                    localBestScore = score;
                    localBestCov = cov;
                    localBestBpm = bpm;
                }
            }
            refined.Add((localBestBpm, localBestScore, localBestCov));
            if (localBestScore > bestScore)
            {
                bestScore = localBestScore;
                bestBpm = localBestBpm;
                bestCoverage = localBestCov;
            }
        }

        if (bestBpm <= 0 || bestScore <= 0)
            return (0, 0, 0, 0);

        double second = 0;
        foreach (var candidate in refined)
        {
            if (Math.Abs(candidate.Bpm - bestBpm) <= Math.Max(1.0, bestBpm * 0.025))
                continue;
            if (candidate.Score > second) second = candidate.Score;
        }
        double contrast = Math.Clamp((bestScore - second) / bestScore, 0, 1);
        double coverageScore = Math.Clamp((bestCoverage - 0.10) / 0.30, 0, 1);
        double confidence = Math.Clamp(contrast * 0.55 + coverageScore * 0.45, 0, 1);
        double phaseFrames = findPhase ? FindBeatPhaseFrames(onset, hopSeconds, bestBpm) : 0;
        return (bestBpm, confidence, phaseFrames, bestCoverage);
    }

    private static (double Bpm, double Confidence, double BeatOffset, int Beats) DetectTempo(
        List<RawFrame> frames,
        double hopSeconds)
    {
        if (frames.Count < 16) return (0, 0, 0, 0);
        var fullOnset = BuildOnsetEnvelope(frames, 0, frames.Count, hopSeconds);
        int windowFrames = Math.Min(fullOnset.Length, Math.Max(32, (int)Math.Round(60.0 / hopSeconds)));
        int bestStart = 0;
        if (fullOnset.Length > windowFrames)
        {
            // Global tempo should describe the main rhythmic body of the track,
            // not be dragged away by a long beatless intro/outro. Pick the most
            // energetic 60-second window.
            double bestEnergy = -1;
            int step = Math.Max(1, (int)Math.Round(5.0 / hopSeconds));
            for (int start = 0; start + windowFrames <= fullOnset.Length; start += step)
            {
                double energy = 0;
                for (int i = 0; i < windowFrames; i++) energy += fullOnset[start + i];
                if (energy > bestEnergy) { bestEnergy = energy; bestStart = start; }
            }
        }
        var onset = new double[Math.Min(windowFrames, fullOnset.Length - bestStart)];
        Array.Copy(fullOnset, bestStart, onset, 0, onset.Length);

        var estimate = EstimateTempoComb(onset, hopSeconds, 52, 205, 120.0, 0.55, true);
        if (estimate.Bpm <= 20)
            return (0, 0, 0, 0);

        double beatSeconds = 60.0 / estimate.Bpm;
        double periodFrames = beatSeconds / hopSeconds;
        double absolutePhase = (bestStart + estimate.PhaseFrames) % periodFrames;
        double beatOffset = absolutePhase * hopSeconds;
        int beats = (int)Math.Floor(frames.Count * hopSeconds / beatSeconds);
        return (estimate.Bpm, estimate.Confidence, beatOffset, beats);
    }

    /// <summary>
    /// Builds windowed local tempo estimates. The existing global BPM/beat
    /// fields are preserved; clients that understand <c>bpmSegments</c> can
    /// follow tempo drift or half/double-time sections segment by segment.
    /// </summary>
    private static List<SongBpmSegment> DetectTempoSegments(
        List<RawFrame> frames,
        double hopSeconds,
        double duration,
        double globalBpm,
        double globalConfidence)
    {
        var result = new List<SongBpmSegment>();
        if (frames.Count < 24 || duration <= 0)
            return result;

        double safeGlobal = globalBpm > 20 ? globalBpm : 120.0;
        double segmentSeconds = Math.Clamp(4.0 * 4.0 * 60.0 / safeGlobal, 6.0, 12.0);
        if (duration <= segmentSeconds * 1.25)
        {
            result.Add(new SongBpmSegment
            {
                StartSeconds = 0,
                EndSeconds = Math.Round(duration, 2),
                Bpm = Math.Round(globalBpm > 20 ? globalBpm : safeGlobal, 1),
                Confidence = Math.Round(Math.Clamp(globalConfidence, 0, 1), 3)
            });
            return result;
        }

        double start = 0;
        while (start < duration - 0.05)
        {
            double end = Math.Min(duration, start + segmentSeconds);
            if (duration - end < segmentSeconds * 0.35)
                end = duration;

            int from = Math.Max(0, (int)Math.Floor((start - 0.8) / hopSeconds));
            int to = Math.Min(frames.Count, (int)Math.Ceiling((end + 0.8) / hopSeconds));
            var (segBpm, segConf) = EstimateLocalTempo(frames, hopSeconds, from, to,
                safeGlobal, globalConfidence);
            if (segBpm <= 20)
            {
                segBpm = safeGlobal;
                segConf = 0;
            }
            else if (segConf < 0.16)
            {
                segBpm = safeGlobal;
                segConf = Math.Min(segConf, 0.10);
            }

            result.Add(new SongBpmSegment
            {
                StartSeconds = Math.Round(start, 2),
                EndSeconds = Math.Round(end, 2),
                Bpm = Math.Round(segBpm, 1),
                Confidence = Math.Round(Math.Clamp(segConf, 0, 1), 3)
            });

            if (end >= duration - 0.001)
                break;
            start = end;
        }
        return result;
    }

    private sealed class RhythmPeak
    {
        public int Index;
        public double Time;
        public double Value;
        public double Strength;
        public double Contrast;
    }

    private sealed class RhythmFeatures
    {
        public double[] NoteRate = Array.Empty<double>();
        public double[] FastNoteRate = Array.Empty<double>();
        public double[] BeatStrength = Array.Empty<double>();
        public List<double> NoteTimes = new();
        public List<double> FastNoteTimes = new();
        public List<SongBeat> Beats = new();
    }

    private static double[] SubtractBaseline(double[] values, double hopSeconds, double windowSeconds)
    {
        int n = values.Length;
        var result = new double[n];
        if (n == 0) return result;
        int window = Math.Max(4, (int)Math.Round(windowSeconds / Math.Max(0.001, hopSeconds)));
        double running = 0;
        for (int i = 0; i < n; i++)
        {
            running += values[i];
            if (i >= window) running -= values[i - window];
            double baseline = running / Math.Min(i + 1, window);
            result[i] = Math.Max(0, values[i] - baseline);
        }
        return result;
    }

    private static List<RhythmPeak> DetectOnsetPeaks(
        double[] envelope,
        double hopSeconds,
        double localWindowSeconds,
        double minGapSeconds,
        double contrast,
        double floorRatio)
    {
        var peaks = new List<RhythmPeak>();
        int n = envelope.Length;
        if (n < 3) return peaks;
        double maxValue = 0;
        var prefix = new double[n + 1];
        for (int i = 0; i < n; i++)
        {
            double v = Math.Max(0, envelope[i]);
            if (v > maxValue) maxValue = v;
            prefix[i + 1] = prefix[i] + v;
        }
        if (maxValue <= 1e-12) return peaks;

        int radius = Math.Max(2, (int)Math.Round(localWindowSeconds * 0.5 / hopSeconds));
        int minGap = Math.Max(1, (int)Math.Round(minGapSeconds / hopSeconds));
        double globalFloor = maxValue * floorRatio;
        for (int i = 1; i < n - 1; i++)
        {
            double value = envelope[i];
            if (value <= globalFloor) continue;
            if (value < envelope[i - 1] || value <= envelope[i + 1]) continue;

            int lo = Math.Max(0, i - radius);
            int hi = Math.Min(n, i + radius + 1);
            double mean = (prefix[hi] - prefix[lo]) / Math.Max(1, hi - lo);
            if (value < mean * contrast + 1e-12) continue;

            var peak = new RhythmPeak
            {
                Index = i,
                Time = i * hopSeconds,
                Value = value,
                Contrast = value / (mean + 1e-12)
            };
            if (peaks.Count > 0 && i - peaks[^1].Index < minGap)
            {
                if (value > peaks[^1].Value) peaks[^1] = peak;
                continue;
            }
            peaks.Add(peak);
        }
        return peaks;
    }

    private static void NormalizePeakStrengths(List<RhythmPeak> peaks)
    {
        if (peaks.Count == 0) return;
        var values = peaks.Select(p => p.Value).ToList();
        double scale = Percentile(values, 0.90);
        if (scale <= 1e-12) scale = values.Max();
        scale = scale * 1.05 + 1e-12;
        foreach (var peak in peaks)
            peak.Strength = Math.Clamp(peak.Value / scale, 0, 1);
    }

    private static double[] SlidingPeakRate(
        int frameCount,
        List<RhythmPeak> peaks,
        double hopSeconds,
        double windowSeconds)
    {
        var result = new double[frameCount];
        if (frameCount <= 0) return result;
        var prefix = new int[frameCount + 1];
        foreach (var peak in peaks)
        {
            if (peak.Index >= 0 && peak.Index < frameCount)
                prefix[peak.Index + 1]++;
        }
        for (int i = 0; i < frameCount; i++) prefix[i + 1] += prefix[i];
        int half = Math.Max(1, (int)Math.Round(windowSeconds * 0.5 / Math.Max(0.001, hopSeconds)));
        for (int i = 0; i < frameCount; i++)
        {
            int lo = Math.Max(0, i - half);
            int hi = Math.Min(frameCount - 1, i + half);
            int count = prefix[hi + 1] - prefix[lo];
            double seconds = Math.Max(hopSeconds, (hi - lo + 1) * hopSeconds);
            result[i] = Math.Round(count / seconds, 3);
        }
        return result;
    }

    private static bool IsBeatMultiple(double interval, double period)
    {
        if (interval <= 0.02 || period <= 0.02) return false;
        double ratio = interval / period;
        double nearest = Math.Max(0.5, Math.Round(ratio * 2.0) / 2.0);
        return Math.Abs(ratio - nearest) <= Math.Max(0.18, nearest * 0.24);
    }

    /// <summary>
    /// Extracts note/onset density, fast-note activity, per-frame beat strength
    /// and individual beat hits from the decoded frames. This keeps isolated
    /// single beats in free-time sections instead of forcing them onto a rigid
    /// BPM grid.
    /// </summary>
    private static RhythmFeatures DetectRhythmFeatures(
        List<RawFrame> frames,
        double hopSeconds,
        double duration,
        double bpm,
        double beatOffset,
        double bpmConfidence)
    {
        var features = new RhythmFeatures();
        int n = frames.Count;
        if (n == 0) return features;

        var noteEnv = BuildOnsetEnvelope(frames, 0, n, hopSeconds);
        var notePeaks = DetectOnsetPeaks(noteEnv, hopSeconds, 0.60, 0.065, 1.55, 0.020);
        NormalizePeakStrengths(notePeaks);
        foreach (var peak in notePeaks) features.NoteTimes.Add(peak.Time);

        var highRaw = new double[n];
        for (int i = 0; i < n; i++)
        {
            var frame = frames[i];
            highRaw[i] = frame.HighFlux + frame.Flux * Math.Clamp(frame.High, 0, 1) * 0.65;
        }
        var highEnv = SubtractBaseline(highRaw, hopSeconds, 0.50);
        var fastPeaks = DetectOnsetPeaks(highEnv, hopSeconds, 0.50, 0.055, 1.45, 0.025);
        NormalizePeakStrengths(fastPeaks);
        foreach (var peak in fastPeaks) features.FastNoteTimes.Add(peak.Time);

        var beatRaw = new double[n];
        for (int i = 0; i < n; i++)
        {
            var frame = frames[i];
            double previousDb = i > 0 ? frames[i - 1].RmsDb : frame.RmsDb;
            double rise = Math.Max(0, frame.RmsDb - previousDb);
            beatRaw[i] = frame.LowFlux
                + frame.Flux * (0.12 + 0.38 * Math.Clamp(frame.Low, 0, 1))
                + rise * 0.06;
        }
        var beatEnv = SubtractBaseline(beatRaw, hopSeconds, 0.85);
        var beatPeaks = DetectOnsetPeaks(beatEnv, hopSeconds, 0.80, 0.16, 1.55, 0.020);
        NormalizePeakStrengths(beatPeaks);

        double beatPeriod = bpm >= 40 && bpm <= 220 ? 60.0 / bpm : 0.0;
        var beats = new List<SongBeat>(beatPeaks.Count);
        for (int i = 0; i < beatPeaks.Count; i++)
        {
            var peak = beatPeaks[i];
            double time = peak.Time;
            bool onGrid = false;
            if (beatPeriod > 0)
            {
                double beatPosition = (time - beatOffset) / beatPeriod;
                double nearest = Math.Round(beatPosition);
                onGrid = Math.Abs(beatPosition - nearest) <= 0.30;
            }

            double previousGap = i > 0 ? time - beatPeaks[i - 1].Time : double.PositiveInfinity;
            double nextGap = i + 1 < beatPeaks.Count ? beatPeaks[i + 1].Time - time : double.PositiveInfinity;
            double maxRegularGap = beatPeriod > 0 ? beatPeriod * 2.35 : 2.2;
            bool neighborOk = previousGap <= maxRegularGap || nextGap <= maxRegularGap;
            bool spacingRegular = false;
            if (beatPeriod > 0 && neighborOk)
            {
                spacingRegular =
                    (i > 0 && IsBeatMultiple(previousGap, beatPeriod)) ||
                    (i + 1 < beatPeaks.Count && IsBeatMultiple(nextGap, beatPeriod));
            }
            bool isolated = beatPeriod <= 0 || !neighborOk
                || (!onGrid && !spacingRegular);
            double confidence = Math.Clamp(
                0.32
                + 0.38 * Math.Clamp(bpmConfidence, 0, 1)
                + 0.30 * Math.Clamp((peak.Contrast - 1.0) / 2.5, 0, 1),
                0, 1);
            beats.Add(new SongBeat
            {
                Time = Round(time, 2),
                Strength = Round(peak.Strength, 3),
                Confidence = Round(confidence, 3),
                Isolated = isolated
            });
        }
        features.Beats = beats;

        features.NoteRate = SlidingPeakRate(n, notePeaks, hopSeconds, 1.5);
        features.FastNoteRate = SlidingPeakRate(n, fastPeaks, hopSeconds, 1.5);

        var beatStrength = new double[n];
        int decayFrames = Math.Max(1, (int)Math.Round(0.24 / hopSeconds));
        foreach (var peak in beatPeaks)
        {
            int from = Math.Max(0, peak.Index - 2);
            int to = Math.Min(n - 1, peak.Index + decayFrames);
            for (int j = from; j <= to; j++)
            {
                double dt = Math.Max(0, (j - peak.Index) * hopSeconds);
                double value = peak.Strength * Math.Exp(-dt / 0.16);
                if (value > beatStrength[j]) beatStrength[j] = value;
            }
        }
        features.BeatStrength = beatStrength;
        return features;
    }

    private static double LocalBpmForRange(SongAnalysis analysis, double start, double end)
    {
        double fallback = analysis.Bpm > 20 ? analysis.Bpm : 120.0;
        double weighted = 0, total = 0;
        foreach (var segment in analysis.BpmSegments)
        {
            double overlap = Math.Min(end, segment.EndSeconds)
                           - Math.Max(start, segment.StartSeconds);
            if (overlap > 0 && segment.Bpm > 20)
            {
                weighted += overlap * segment.Bpm;
                total += overlap;
            }
        }
        return total > 0 ? weighted / total : fallback;
    }

    private static void EnrichSongAndParts(
        SongAnalysis analysis,
        List<RawFrame> frames,
        double hopSeconds,
        RhythmFeatures rhythm,
        double duration)
    {
        if (analysis == null) return;
        double safeDuration = Math.Max(0.01, duration);
        double totalDuration = 0, weightedEnergy = 0, weightedSpeed = 0;
        double weightedBeatStrength = 0, weightedBeatRegularity = 0;
        double constantBeatDuration = 0;

        foreach (var part in analysis.Parts)
        {
            double start = Math.Clamp(part.StartSeconds, 0, safeDuration);
            double end = Math.Clamp(part.EndSeconds, start, safeDuration);
            double partDuration = end - start;
            if (partDuration <= 0.01) continue;

            int frameFrom = Math.Clamp((int)Math.Floor(start / hopSeconds), 0, Math.Max(0, frames.Count - 1));
            int frameTo = Math.Clamp((int)Math.Ceiling(end / hopSeconds), frameFrom + 1, frames.Count);
            double linearSum = 0, lowSum = 0, highShareSum = 0, centroidSum = 0;
            double beatStrengthSum = 0;
            int beatFrameCount = 0;
            for (int f = frameFrom; f < frameTo; f++)
            {
                var frame = frames[f];
                linearSum += Math.Pow(10, frame.RmsDb / 20.0);
                lowSum += frame.Low;
                highShareSum += frame.High;
                centroidSum += frame.Centroid;
                if (f < rhythm.BeatStrength.Length)
                {
                    beatStrengthSum += rhythm.BeatStrength[f];
                    beatFrameCount++;
                }
            }
            int frameCount = Math.Max(1, frameTo - frameFrom);
            double averageLinear = linearSum / frameCount;
            double energyDb = averageLinear > 0 ? 20 * Math.Log10(averageLinear) : -96;
            double energy = Math.Clamp((energyDb + 45.0) / 40.0, 0, 1);

            int noteCount = 0;
            foreach (double time in rhythm.NoteTimes)
                if (time >= start && time < end) noteCount++;
            int fastCount = 0;
            foreach (double time in rhythm.FastNoteTimes)
                if (time >= start && time < end) fastCount++;
            double noteRate = noteCount / partDuration;
            double fastRate = fastCount / partDuration;

            var partBeats = new List<SongBeat>();
            foreach (var beat in rhythm.Beats)
                if (beat.Time >= start && beat.Time < end) partBeats.Add(beat);
            double eventStrengthAverage = partBeats.Count > 0
                ? partBeats.Average(b => b.Strength) : 0;
            double beatStrength = beatFrameCount > 0
                ? Math.Clamp(beatStrengthSum / beatFrameCount, 0, 1) : 0;

            double localBpm = LocalBpmForRange(analysis, start, end);
            double localPeriod = localBpm >= 40 ? 60.0 / localBpm : 0;
            double expectedBeats = localPeriod > 0
                ? Math.Max(0.25, partDuration / localPeriod)
                : Math.Max(1.0, partBeats.Count);
            double density = Math.Clamp(partBeats.Count / expectedBeats, 0, 1);
            double regularFraction = 0;
            double tempoAgreement = 0;
            if (partBeats.Count >= 3)
            {
                var intervals = new List<double>();
                for (int i = 1; i < partBeats.Count; i++)
                    intervals.Add(partBeats[i].Time - partBeats[i - 1].Time);
                var copy = new List<double>(intervals);
                double median = Median(copy);
                if (median > 0.03)
                {
                    int regular = intervals.Count(v =>
                        Math.Abs(v - median) <= Math.Max(0.05, median * 0.28));
                    regularFraction = regular / (double)intervals.Count;
                    if (localPeriod > 0)
                    {
                        double bestDeviation = double.MaxValue;
                        foreach (double multiple in new[] { 0.5, 1.0, 2.0, 3.0, 4.0 })
                        {
                            double expectedInterval = multiple * localPeriod;
                            double deviation = Math.Abs(median - expectedInterval) / expectedInterval;
                            if (deviation < bestDeviation) bestDeviation = deviation;
                        }
                        tempoAgreement = Math.Clamp(1.0 - bestDeviation / 0.35, 0, 1);
                    }
                }
            }
            double regularity = partBeats.Count >= 2
                ? Math.Clamp(density * (0.25 + 0.55 * regularFraction + 0.20 * tempoAgreement), 0, 1)
                : 0;
            bool hasConstantBeat = partBeats.Count >= 4
                && regularity >= 0.55
                && eventStrengthAverage >= 0.35
                && beatStrength >= 0.08;
            int isolatedBeats = partBeats.Count(b => b.Isolated);

            double tempoScore = Math.Clamp((localBpm - 55.0) / 115.0, 0, 1);
            double noteScore = Math.Clamp(noteRate / 6.0, 0, 1);
            double fastScore = Math.Clamp(fastRate / 4.0, 0, 1);
            double speed = Math.Clamp(0.35 * tempoScore + 0.50 * noteScore + 0.15 * fastScore, 0, 1);

            part.EnergyDb = Round(energyDb, 2);
            part.Energy = Round(energy, 3);
            part.LowEnergy = Round(Math.Clamp(lowSum / frameCount, 0, 1), 3);
            part.Brightness = Round(Math.Clamp((centroidSum / frameCount) / 6000.0, 0, 1), 3);
            part.Bpm = Round(localBpm, 1);
            part.NoteRate = Round(noteRate, 2);
            part.FastNoteRate = Round(fastRate, 2);
            part.Speed = Round(speed, 3);
            part.BeatStrength = Round(beatStrength, 3);
            part.BeatRegularity = Round(regularity, 3);
            part.HasConstantBeat = hasConstantBeat;
            part.IsolatedBeats = isolatedBeats;

            totalDuration += partDuration;
            weightedEnergy += part.Energy * partDuration;
            weightedSpeed += part.Speed * partDuration;
            weightedBeatStrength += part.BeatStrength * partDuration;
            weightedBeatRegularity += part.BeatRegularity * partDuration;
            if (hasConstantBeat) constantBeatDuration += partDuration;
        }

        analysis.NoteRate = Round(rhythm.NoteTimes.Count / safeDuration, 2);
        analysis.FastNoteRate = Round(rhythm.FastNoteTimes.Count / safeDuration, 2);
        if (totalDuration > 0)
        {
            analysis.Energy = Round(weightedEnergy / totalDuration, 3);
            analysis.Speed = Round(weightedSpeed / totalDuration, 3);
            analysis.BeatStrength = Round(weightedBeatStrength / totalDuration, 3);
            analysis.BeatRegularity = Round(weightedBeatRegularity / totalDuration, 3);
            analysis.HasConstantBeat = constantBeatDuration >= totalDuration * 0.35
                && rhythm.Beats.Count >= 4;
        }
        else
        {
            analysis.Energy = Round(Math.Clamp((analysis.IntegratedLoudnessLufs + 45.0) / 40.0, 0, 1), 3);
            analysis.Speed = 0;
            analysis.BeatStrength = 0;
            analysis.BeatRegularity = 0;
            analysis.HasConstantBeat = false;
        }
        analysis.HasBeatAnalysis = true;
    }

    private static (double Bpm, double Confidence) EstimateLocalTempo(
        List<RawFrame> frames,
        double hopSeconds,
        int from,
        int to,
        double globalBpm,
        double globalConfidence)
    {
        int count = to - from;
        if (count < 32)
            return (0, 0);

        var onset = BuildOnsetEnvelope(frames, from, count, hopSeconds);
        bool constrain = globalBpm > 20 && globalConfidence > 0.08;
        double minBpm = constrain ? Math.Max(45, globalBpm * 0.68) : 52;
        double maxBpm = constrain ? Math.Min(210, globalBpm * 1.45) : 205;
        var estimate = EstimateTempoComb(onset, hopSeconds, minBpm, maxBpm,
            constrain ? globalBpm : 120.0, constrain ? 0.35 : 0.55, false);
        return (estimate.Bpm, estimate.Confidence);
    }

    private static double Median(List<double> values)
    {
        if (values.Count == 0) return 0;
        values.Sort();
        return values[values.Count / 2];
    }

    /// <summary>
    /// Detects accelerating build-up/riser passages where the beat/pulse rate
    /// climbs to a much faster peak and then falls back to the normal tempo.
    /// It uses short-time transient density (peaks per second), which catches
    /// snare rolls and accelerated percussion without mistaking normal groove
    /// subdivisions for tempo changes.
    /// </summary>
    internal static List<SongRiser> DetectRisers(
        List<RawFrame> frames,
        double hopSeconds,
        double duration,
        double baseBpm,
        double baseConfidence)
    {
        var result = new List<SongRiser>();
        if (frames.Count < 64 || duration < 2.0 || baseBpm < 40)
            return result;

        int n = frames.Count;
        var onset = BuildOnsetEnvelope(frames, 0, n, hopSeconds, true);
        var prefix = new double[n + 1];
        for (int i = 0; i < n; i++) prefix[i + 1] = prefix[i] + onset[i];

        int localWin = Math.Max(3, (int)Math.Round(0.45 / hopSeconds));
        int minGap = Math.Max(2, (int)Math.Round(0.045 / hopSeconds));
        var peaks = new List<(int Index, double Strength)>();
        for (int i = 2; i < n - 2; i++)
        {
            double value = onset[i];
            if (value <= 1e-9) continue;
            if (value < onset[i - 1] || value < onset[i + 1]
                || value < onset[i - 2] || value < onset[i + 2])
                continue;
            int lo = Math.Max(0, i - localWin);
            int hi = Math.Min(n, i + localWin + 1);
            double mean = (prefix[hi] - prefix[lo]) / Math.Max(1, hi - lo);
            if (value < mean * 1.35 + 1e-9) continue;

            if (peaks.Count > 0 && i - peaks[^1].Index < minGap)
            {
                if (value > peaks[^1].Strength)
                    peaks[^1] = (i, value);
                continue;
            }
            peaks.Add((i, value));
        }
        if (peaks.Count < 12)
            return result;

        double sigmaFrames = Math.Max(2.0, 0.30 / hopSeconds);
        int radius = (int)Math.Ceiling(sigmaFrames * 2.5);
        var kernel = new double[2 * radius + 1];
        for (int d = -radius; d <= radius; d++)
            kernel[d + radius] = Math.Exp(-0.5 * (d / sigmaFrames) * (d / sigmaFrames));
        var density = new double[n];
        foreach (var peak in peaks)
        {
            int from = Math.Max(0, peak.Index - radius);
            int to = Math.Min(n - 1, peak.Index + radius);
            for (int i = from; i <= to; i++)
                density[i] += kernel[i - peak.Index + radius];
        }

        // Collect local density maxima.
        var maxima = new List<(int Index, double Value)>();
        for (int i = 1; i < n - 1; i++)
        {
            if (density[i] > density[i - 1] && density[i] >= density[i + 1])
                maxima.Add((i, density[i]));
        }
        maxima.Sort((a, b) => b.Value.CompareTo(a.Value));

        int rejectSep = Math.Max(3, (int)Math.Round(0.8 / hopSeconds));
        var accepted = new List<(int Index, double Value)>();
        foreach (var candidate in maxima)
        {
            if (accepted.Any(a => Math.Abs(a.Index - candidate.Index) < rejectSep))
                continue;
            accepted.Add(candidate);
        }

        int preSpan = Math.Max(4, (int)Math.Round(6.0 / hopSeconds));
        int preGap = Math.Max(2, (int)Math.Round(0.6 / hopSeconds));
        int maxFall = Math.Max(4, (int)Math.Round(3.0 / hopSeconds));
        int postSpan = Math.Max(4, (int)Math.Round(1.5 / hopSeconds));

        foreach (var peak in accepted)
        {
            int p = peak.Index;
            double peakVal = peak.Value;
            if (peakVal <= 0) continue;

            int preEnd = p - preGap;
            if (preEnd < 2) continue;
            int preStart = Math.Max(0, p - preSpan);
            var preValues = new List<double>();
            for (int i = preStart; i < preEnd; i++) preValues.Add(density[i]);
            double preBaseline = Percentile(preValues, 0.25);
            if (preBaseline <= 0 || peakVal < preBaseline * 1.45)
                continue;

            double riseThreshold = preBaseline + 0.18 * (peakVal - preBaseline);
            int start = p;
            while (start > preStart && density[start] > riseThreshold) start--;
            // Gaussian density smoothing shifts the apparent start slightly
            // later; compensate so the visual riser starts with the audio.
            start = Math.Max(preStart, start - (int)Math.Round(0.35 / hopSeconds));
            double riseSeconds = (p - start) * hopSeconds;
            if (riseSeconds < 1.0 || riseSeconds > 10.0)
                continue;

            double returnThreshold = preBaseline * 1.35;
            int end = p;
            int maxEnd = Math.Min(n - 1, p + maxFall);
            while (end < maxEnd && density[end] > returnThreshold) end++;
            if (density[end] > returnThreshold)
                continue;
            double fallSeconds = (end - p) * hopSeconds;
            if (fallSeconds > 2.2)
                continue;

            int postStart = Math.Min(n - 1, end + Math.Max(1, (int)Math.Round(0.25 / hopSeconds)));
            int postEnd = Math.Min(n, postStart + postSpan);
            if (postEnd <= postStart + 2)
                continue;
            var postValues = new List<double>();
            for (int i = postStart; i < postEnd; i++) postValues.Add(density[i]);
            double postBaseline = Median(postValues);
            if (postBaseline > peakVal * 0.64 || postBaseline > preBaseline * 1.75)
                continue;

            double ratio = peakVal / Math.Max(1e-6, preBaseline);
            double tempoConfidence = Math.Clamp(baseConfidence, 0, 1);
            double minimumRatio = tempoConfidence < 0.22 ? 2.10 : 1.90;
            if (ratio < minimumRatio)
                continue;

            double startSec = start * hopSeconds;
            double peakSec = p * hopSeconds;
            double endSec = end * hopSeconds;
            if (startSec < 0.15 || endSec > duration + 0.5)
            {
                startSec = Math.Max(0, startSec);
                endSec = Math.Min(duration, Math.Max(peakSec + 0.1, endSec));
            }
            if (peakSec <= startSec + 0.15 || endSec <= peakSec + 0.05)
                continue;

            double peakBpm = Math.Clamp(baseBpm * ratio, baseBpm * 1.4,
                                        Math.Min(1000.0, baseBpm * 8.0));
            double ratioScore = Math.Clamp((ratio - 1.45) / 2.5, 0, 1);
            double contrastScore = Math.Clamp((peakVal - preBaseline) / peakVal, 0, 1);
            double returnScore = Math.Clamp(1.0 - Math.Abs(Math.Log(
                Math.Max(1e-6, postBaseline) / Math.Max(1e-6, preBaseline))) / 0.45, 0, 1);
            double confidence = ratioScore * 0.50 + contrastScore * 0.30
                              + returnScore * 0.20;
            double tempoFactor = 0.55 + 0.45 * tempoConfidence;
            if (tempoConfidence < 0.18) tempoFactor *= 0.85;
            confidence = Math.Clamp(confidence * tempoFactor, 0, 1);
            if (confidence < 0.30) continue;

            var riser = new SongRiser
            {
                StartSeconds = Round(startSec, 2),
                PeakSeconds = Round(peakSec, 2),
                EndSeconds = Round(endSec, 2),
                StartBpm = Round(baseBpm, 1),
                PeakBpm = Round(peakBpm, 1),
                EndBpm = Round(baseBpm, 1),
                Confidence = Round(confidence, 3)
            };

            int overlap = result.FindIndex(existing =>
                riser.StartSeconds < existing.EndSeconds + 0.5 &&
                riser.EndSeconds > existing.StartSeconds - 0.5);
            if (overlap >= 0)
            {
                if (riser.Confidence > result[overlap].Confidence)
                    result[overlap] = riser;
            }
            else
            {
                result.Add(riser);
            }
        }

        result.Sort((a, b) => a.StartSeconds.CompareTo(b.StartSeconds));
        return result.Take(8).ToList();
    }

    /// <summary>
    /// Confidence-aware drop/build-up detector. Instead of comparing only the
    /// loudest frames in two short windows (which reacts to crashes, fills and
    /// beat-phase alignment), it measures:
    ///  - sustained energy lift across a 2 s pre-window and a 3 s post-window,
    ///  - persistence in 200 ms blocks and in the last second of the post-window,
    ///  - absolute low/sub and presence/high band gains,
    ///  - novel versus the recent 8 s context and relative to the song's own
    ///    loudness distribution,
    ///  - the tempo-analysis confidence, and
    ///  - the beat grid for timing refinement.
    /// Candidates are merged on a beat-aware minimum separation, their onset
    /// is refined with a local energy contrast peak and snapped to the beat
    /// grid when tempo confidence allows it.
    /// </summary>
    internal static List<SongDrop> DetectDrops(
        List<RawFrame> frames,
        double hopSeconds,
        double duration,
        double bpm,
        double beatOffset,
        double bpmConfidence)
    {
        int n = frames.Count;
        if (n < 8) return new List<SongDrop>();
        if (hopSeconds <= 0) hopSeconds = HopSize / (double)44100.0;

        // Prefix sums of linear power and absolute band power make the many
        // sliding-window comparisons cheap and phase-independent.
        var powerPrefix = new double[n + 1];
        var lowPrefix = new double[n + 1];
        var subPrefix = new double[n + 1];
        var highPrefix = new double[n + 1];
        var presencePrefix = new double[n + 1];
        double fluxMean = 0;
        for (int i = 0; i < n; i++)
        {
            var frame = frames[i];
            double power = Math.Pow(10.0, frame.RmsDb / 10.0);
            if (!double.IsFinite(power) || power < 0) power = 0;
            powerPrefix[i + 1] = powerPrefix[i] + power;
            lowPrefix[i + 1] = lowPrefix[i] + power * Math.Max(0, frame.Low);
            subPrefix[i + 1] = subPrefix[i] + power * Math.Max(0, frame.Sub);
            highPrefix[i + 1] = highPrefix[i] + power * Math.Max(0, frame.High);
            presencePrefix[i + 1] = presencePrefix[i] + power * Math.Max(0, frame.Presence);
            fluxMean += frame.Flux;
        }
        fluxMean /= n;
        double fluxVariance = 0;
        for (int i = 0; i < n; i++)
        {
            double delta = frames[i].Flux - fluxMean;
            fluxVariance += delta * delta;
        }
        double fluxStd = Math.Sqrt(fluxVariance / n);
        if (fluxStd <= 1e-9) fluxStd = 1;

        double WindowDb(double[] prefix, int from, int to)
        {
            from = Math.Max(0, Math.Min(n, from));
            to = Math.Max(from, Math.Min(n, to));
            if (to <= from) return -96.0;
            double average = (prefix[to] - prefix[from]) / (to - from);
            return average > 1e-12 ? 10.0 * Math.Log10(average) : -96.0;
        }

        // Song-relative loudness distribution from 1 s windows.
        int oneSecondFrames = Math.Max(1, (int)Math.Round(1.0 / hopSeconds));
        int distributionStep = Math.Max(1, (int)Math.Round(0.5 / hopSeconds));
        var windowLevels = new List<double>();
        for (int j = 0; j + oneSecondFrames <= n; j += distributionStep)
            windowLevels.Add(WindowDb(powerPrefix, j, j + oneSecondFrames));
        if (windowLevels.Count == 0)
            windowLevels.Add(WindowDb(powerPrefix, 0, n));
        double p75 = Percentile(windowLevels, 0.75);

        int beforeWindow = Math.Max(4, (int)Math.Round(2.0 / hopSeconds));
        int afterWindow = Math.Max(4, (int)Math.Round(3.0 / hopSeconds));
        int contextWindow = Math.Max(1, (int)Math.Round(8.0 / hopSeconds));
        int stride = Math.Max(1, (int)Math.Round(0.05 / hopSeconds));
        int blockFrames = Math.Max(1, (int)Math.Round(0.2 / hopSeconds));
        int fluxRadius = Math.Max(1, (int)Math.Round(0.07 / hopSeconds));

        double tempoConfidence = Math.Clamp(bpmConfidence, 0, 1);
        double tempoFactor = 0.55 + 0.45 * tempoConfidence;
        if (tempoConfidence < 0.18) tempoFactor *= 0.85;
        if (bpm <= 20) tempoFactor *= 0.85;

        var candidates = new List<DropCandidate>();
        const double minimumInitialConfidence = 0.42;

        for (int i = beforeWindow; i + afterWindow <= n; i += stride)
        {
            double preEnergy = WindowDb(powerPrefix, i - beforeWindow, i);
            double postEnergy = WindowDb(powerPrefix, i, i + afterWindow);
            if (postEnergy < -55) continue;

            double increase = postEnergy - preEnergy;
            if (increase < 1.0) continue;
            if (postEnergy < p75 - 2.5) continue;

            double recentEnergy = WindowDb(powerPrefix,
                Math.Max(0, i - beforeWindow - contextWindow), i - beforeWindow);
            double recentGain = postEnergy - recentEnergy;
            if (recentGain < Math.Max(0.8, increase * 0.15)) continue;

            double earlyEnergy = WindowDb(powerPrefix, i, i + oneSecondFrames);
            double lateEnergy = WindowDb(powerPrefix,
                i + afterWindow - oneSecondFrames, i + afterWindow);
            if (lateEnergy - preEnergy < Math.Max(0.5, increase * 0.20)) continue;

            double threshold = preEnergy + Math.Max(0.5, increase * 0.32);
            int blockCount = Math.Max(1, afterWindow / blockFrames);
            int aboveBlocks = 0;
            for (int b = 0; b < blockCount; b++)
            {
                int from = i + b * blockFrames;
                if (from + blockFrames <= i + afterWindow
                        && WindowDb(powerPrefix, from, from + blockFrames) >= threshold)
                    aboveBlocks++;
            }
            double sustain = aboveBlocks / (double)blockCount;
            if (sustain < 0.50) continue;

            // Absolute band gains avoid treating a loud-verse-to-brighter-
            // chorus shift as a drop when the bass actually disappeared.
            double lowGain = WindowDb(lowPrefix, i, i + afterWindow)
                           - WindowDb(lowPrefix, i - beforeWindow, i);
            double subGain = WindowDb(subPrefix, i, i + afterWindow)
                           - WindowDb(subPrefix, i - beforeWindow, i);
            double presenceGain = WindowDb(presencePrefix, i, i + afterWindow)
                                - WindowDb(presencePrefix, i - beforeWindow, i);
            double highGain = WindowDb(highPrefix, i, i + afterWindow)
                            - WindowDb(highPrefix, i - beforeWindow, i);

            double energyScore = Math.Clamp((increase - 0.5) / 7.0, 0, 1);
            double earlyScore = Math.Clamp((earlyEnergy - preEnergy - 0.3) / 5.0, 0, 1);
            double sustainScore = Math.Clamp((sustain - 0.45) / 0.45, 0, 1);
            double lateScore = Math.Clamp((lateEnergy - preEnergy - 0.5) / 4.5, 0, 1);
            double bassScore = Math.Clamp(Math.Max(lowGain, subGain * 0.85) / 5.5, 0, 1);
            double airScore = Math.Clamp(Math.Max(presenceGain, highGain) / 5.5, 0, 1);
            double timbreScore = 0.55 * Math.Max(bassScore, airScore)
                               + 0.45 * (0.5 * (bassScore + airScore));

            double peakFlux = 0;
            int fluxFrom = Math.Max(0, i - fluxRadius);
            int fluxTo = Math.Min(n - 1, i + fluxRadius);
            for (int f = fluxFrom; f <= fluxTo; f++)
                peakFlux = Math.Max(peakFlux, frames[f].Flux);
            double noveltyZ = (peakFlux - fluxMean) / fluxStd;
            double noveltyScore = Math.Clamp((noveltyZ - 0.5) / 3.5, 0, 1);

            double decay = Math.Max(0, earlyEnergy - lateEnergy);
            double decayPenalty = 0.16 * Math.Clamp((decay - 2.0) / 4.0, 0, 1);

            double raw = 0.33 * energyScore + 0.15 * earlyScore
                       + 0.22 * sustainScore + 0.10 * lateScore
                       + 0.14 * timbreScore + 0.06 * noveltyScore - decayPenalty;
            double prominenceScore = Math.Clamp((postEnergy - (p75 - 2.0)) / 6.0, 0, 1);
            raw *= 0.82 + 0.18 * prominenceScore;
            raw = Math.Clamp(raw, 0, 1);

            double confidence = raw * tempoFactor;
            if (confidence < minimumInitialConfidence) continue;

            candidates.Add(new DropCandidate
            {
                Index = i,
                Confidence = confidence,
                EnergyIncrease = increase
            });
        }

        // Non-maximum suppression with a beat-aware minimum event spacing.
        double mergeSeconds = (bpm > 40 && bpm < 260)
            ? Math.Clamp(8.0 * 60.0 / bpm, 5.0, 8.0)
            : 8.0;
        int mergeFrames = Math.Max(1, (int)Math.Round(mergeSeconds / hopSeconds));
        candidates.Sort((a, b) => b.Confidence.CompareTo(a.Confidence));
        var merged = new List<DropCandidate>();
        foreach (var candidate in candidates)
        {
            bool duplicate = false;
            foreach (var existing in merged)
            {
                if (Math.Abs(candidate.Index - existing.Index) < mergeFrames)
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate) merged.Add(candidate);
        }

        // Refine every candidate to the steepest sustained energy change in
        // its neighbourhood, then snap to the beat grid when trustworthy.
        int searchFrames = Math.Max(1, (int)Math.Round(1.3 / hopSeconds));
        int contrastFrames = Math.Max(2, (int)Math.Round(1.25 / hopSeconds));
        double beatSeconds = (bpm >= 50 && bpm <= 210) ? 60.0 / bpm : 0.0;
        double maxTime = duration > 0 ? duration : n * hopSeconds;
        var refined = new List<(double Time, double Confidence, double Increase)>();
        foreach (var candidate in merged)
        {
            int bestIndex = candidate.Index;
            double bestContrast = double.NegativeInfinity;
            int lo = Math.Max(contrastFrames + 1, candidate.Index - searchFrames);
            int hi = Math.Min(n - 1, candidate.Index + searchFrames);
            for (int j = lo; j <= hi; j++)
            {
                double contrast = WindowDb(powerPrefix, j, j + contrastFrames)
                                - WindowDb(powerPrefix, j - contrastFrames, j);
                if (contrast > bestContrast)
                {
                    bestContrast = contrast;
                    bestIndex = j;
                }
            }

            double onset = bestIndex * hopSeconds;
            double confidence = candidate.Confidence;
            if (beatSeconds > 0)
            {
                double target = beatOffset
                    + Math.Round((onset - beatOffset) / beatSeconds) * beatSeconds;
                double distance = Math.Abs(target - onset);
                double tolerance = beatSeconds * (bpmConfidence >= 0.20 ? 0.42 : 0.22);
                if (target >= 0 && distance <= tolerance)
                    onset = target;
                else
                    confidence *= 0.93;
            }
            onset = Math.Clamp(onset, 0, maxTime);
            refined.Add((onset, confidence, candidate.EnergyIncrease));
        }
        refined.Sort((a, b) => a.Time.CompareTo(b.Time));

        // A moderate lift shortly before a clearly stronger drop is a build-up
        // marker, not a full drop. QLC+ can use it to start the build section.
        var result = new List<SongDrop>();
        for (int i = 0; i < refined.Count; i++)
        {
            string type = "drop";
            string label = "Drop";
            for (int j = i + 1; j < refined.Count; j++)
            {
                if (refined[j].Time - refined[i].Time > 10.0) break;
                if (refined[j].Confidence >= refined[i].Confidence + 0.10
                        && refined[j].Increase >= refined[i].Increase + 1.5
                        && refined[j].Increase >= 3.0)
                {
                    type = "build-up";
                    label = "Build-up";
                    break;
                }
            }
            result.Add(new SongDrop
            {
                Time = Round(refined[i].Time, 2),
                Confidence = Round(refined[i].Confidence, 3),
                Type = type,
                Label = label
            });
        }
        return result.Take(12).ToList();
    }

    private sealed class DropCandidate
    {
        public int Index;
        public double Confidence;
        public double EnergyIncrease;
    }

    /// <summary>
    /// Groups the decoded track into structural chapters. Boundaries come from
    /// energy/spectrum novelty, then repeated sections are clustered: the loud
    /// recurring cluster is a chorus, quieter recurring sections are verses, and
    /// a unique contrasting middle section becomes the bridge.
    /// </summary>
    private static List<SongPart> DetectParts(
        List<RawFrame> frames,
        double hopSeconds,
        double duration,
        double bpm,
        double beatOffset,
        double bpmConfidence)
    {
        if (frames.Count < 8 || duration <= 0)
            return new List<SongPart>();

        // Work at a musical block size when the tempo is trustworthy. Two bars
        // gives stable chroma/energy statistics, while a 2 s fallback keeps
        // speech-like or rubato material analysable.
        double barSeconds = bpm >= 55 && bpm <= 210 ? 4.0 * 60.0 / bpm : 0;
        double blockSeconds = barSeconds > 0 && bpmConfidence >= 0.15
            ? Math.Clamp(barSeconds, 1.5, 2.5)
            : 2.0;
        int blockFrames = Math.Max(1, (int)Math.Round(blockSeconds / hopSeconds));
        var blocks = new List<PartBlock>();

        for (int i = 0; i < frames.Count; i += blockFrames)
        {
            var slice = frames.Skip(i).Take(blockFrames).ToList();
            if (slice.Count == 0) continue;

            var chroma = new double[12];
            foreach (var frame in slice)
                for (int pc = 0; pc < 12; pc++) chroma[pc] += frame.Chroma[pc];
            double chromaSum = chroma.Sum();
            if (chromaSum > 1e-9)
                for (int pc = 0; pc < 12; pc++) chroma[pc] /= chromaSum;
            else
                chroma = new double[12];

            var block = new PartBlock
            {
                Start = i * hopSeconds,
                End = Math.Min(duration, (i + slice.Count) * hopSeconds),
                Low = slice.Average(f => f.Low),
                Mid = slice.Average(f => f.Mid),
                High = slice.Average(f => f.High),
                Sub = slice.Average(f => f.Sub),
                Bass = slice.Average(f => f.Bass),
                LowMid = slice.Average(f => f.LowMid),
                Presence = slice.Average(f => f.Presence),
                Brilliance = slice.Average(f => f.Brilliance),
                Air = slice.Average(f => f.Air),
                Centroid = slice.Average(f => f.Centroid),
                Flux = slice.Average(f => f.Flux),
                Chroma = chroma
            };

            double linear = slice.Average(f => Math.Pow(10, f.RmsDb / 20.0));
            block.RmsDb = linear > 0 ? 20 * Math.Log10(linear) : -96;
            blocks.Add(block);
        }

        if (blocks.Count < 3)
            return new List<SongPart> { FullSong(duration, blocks) };

        // Novelty between adjacent blocks: a change of harmony (chroma), timbre
        // (band balance), level or attack density. This is much more selective
        // than energy alone.
        var novelty = new double[blocks.Count];
        for (int i = 1; i < blocks.Count; i++)
        {
            var a = blocks[i - 1];
            var b = blocks[i];
            double chromaDistance = 1.0 - Cosine(a.Chroma, b.Chroma);
            double bandDistance =
                Math.Abs(b.Sub - a.Sub) + Math.Abs(b.Bass - a.Bass) +
                Math.Abs(b.LowMid - a.LowMid) + Math.Abs(b.Presence - a.Presence) +
                Math.Abs(b.Brilliance - a.Brilliance) + Math.Abs(b.Air - a.Air);
            novelty[i] =
                0.56 * chromaDistance +
                0.24 * bandDistance +
                0.13 * Math.Abs(b.RmsDb - a.RmsDb) / 8.0 +
                0.07 * Math.Abs(b.Flux - a.Flux);
        }

        // Change-point pass at two window sizes. This catches a verse→chorus
        // level lift even when the harmony stays the same (very common in pop).
        for (int i = 1; i < blocks.Count - 1; i++)
        {
            foreach (int scale in new[] { 2, 4 })
            {
                if (i - scale < 0 || i + scale > blocks.Count) continue;
                double before = blocks.Skip(i - scale).Take(scale).Average(b => b.RmsDb);
                double after = blocks.Skip(i).Take(scale).Average(b => b.RmsDb);
                double change = Math.Abs(after - before);
                if (change >= 1.5)
                    novelty[i] = Math.Max(novelty[i], Math.Min(0.55, change / 8.0));
            }
        }

        double mean = novelty.Skip(1).DefaultIfEmpty(0).Average();
        double variance = novelty.Skip(1).Select(v => (v - mean) * (v - mean)).DefaultIfEmpty(0).Average();
        double threshold = Math.Max(0.12, mean + Math.Sqrt(variance) * 0.85);
        double minPartSeconds = Math.Max(6.0, duration / 20.0);

        // Pick the strongest boundaries first, keeping every part at least
        // minPartSeconds long and capped so the progress bar stays readable.
        var boundaries = new List<double> { 0, duration };
        var candidates = Enumerable.Range(1, blocks.Count - 1)
            .OrderByDescending(i => novelty[i])
            .ToList();

        // Explicit edge pass: quiet intros/outros are often too gradual for a
        // peak-based novelty threshold, but their first/last active block is a
        // reliable chapter boundary.
        double medianBlockDb = Percentile(blocks.Select(b => b.RmsDb).ToList(), 0.5);
        int firstActive = blocks.FindIndex(b => b.RmsDb >= medianBlockDb - 4.0);
        if (firstActive > 0 && blocks[firstActive].Start < duration * 0.25)
            boundaries.Add(blocks[firstActive].Start);
        int lastActive = blocks.FindLastIndex(b => b.RmsDb >= medianBlockDb - 4.0);
        if (lastActive >= 0 && lastActive < blocks.Count - 1 &&
            blocks[lastActive].End > duration * 0.70)
            boundaries.Add(blocks[lastActive].End);

        // Independent change-point candidates for clear level shifts. Keeping
        // these separate from the novelty threshold prevents a noisy novelty
        // distribution from hiding a strong verse→chorus lift.
        var levelChanges = new List<(double At, double Magnitude)>();
        for (int i = 1; i < blocks.Count - 1; i++)
        {
            foreach (int scale in new[] { 2, 4 })
            {
                if (i - scale < 0 || i + scale > blocks.Count) continue;
                double before = blocks.Skip(i - scale).Take(scale).Average(b => b.RmsDb);
                double after = blocks.Skip(i).Take(scale).Average(b => b.RmsDb);
                double change = Math.Abs(after - before);
                if (change >= 2.5)
                    levelChanges.Add((blocks[i].Start, change));
            }
        }
        foreach (var change in levelChanges.OrderByDescending(c => c.Magnitude))
        {
            if (boundaries.Any(b => Math.Abs(b - change.At) < minPartSeconds)) continue;
            boundaries.Add(change.At);
            if (boundaries.Count >= 20) break;
        }

        foreach (int index in candidates)
        {
            if (novelty[index] < threshold) continue;
            double at = blocks[index].Start;

            // Snap confident boundaries to the nearest bar line so chapters
            // start where a listener hears the new section, not a fraction later.
            if (barSeconds >= 0.8 && bpmConfidence >= 0.2)
            {
                double snapped = beatOffset + Math.Round((at - beatOffset) / barSeconds) * barSeconds;
                if (snapped > 0.5 && snapped < duration - 0.5 &&
                    Math.Abs(snapped - at) <= barSeconds * 0.45)
                    at = snapped;
            }

            if (boundaries.Any(b => Math.Abs(b - at) < minPartSeconds)) continue;
            boundaries.Add(at);
            if (boundaries.Count >= 14) break;
        }

        boundaries.Sort();
        var segments = new List<PartSegment>();
        for (int i = 0; i < boundaries.Count - 1; i++)
        {
            double start = boundaries[i];
            double end = boundaries[i + 1];
            if (end - start < 0.5) continue;

            var inside = blocks.Where(b => b.Start >= start - 0.01 && b.Start < end - 0.01).ToList();
            if (inside.Count == 0) continue;

            var chroma = new double[12];
            foreach (var block in inside)
                for (int pc = 0; pc < 12; pc++) chroma[pc] += block.Chroma[pc];
            double chromaSum = chroma.Sum();
            if (chromaSum > 1e-9)
                for (int pc = 0; pc < 12; pc++) chroma[pc] /= chromaSum;

            var segment = new PartSegment
            {
                Start = start,
                End = end,
                RmsDb = inside.Average(b => b.RmsDb),
                Low = inside.Average(b => b.Low),
                Mid = inside.Average(b => b.Mid),
                High = inside.Average(b => b.High),
                Sub = inside.Average(b => b.Sub),
                Bass = inside.Average(b => b.Bass),
                LowMid = inside.Average(b => b.LowMid),
                Presence = inside.Average(b => b.Presence),
                Brilliance = inside.Average(b => b.Brilliance),
                Air = inside.Average(b => b.Air),
                Centroid = inside.Average(b => b.Centroid),
                Flux = inside.Average(b => b.Flux),
                Chroma = chroma
            };

            // Rising energy in the second half is the classic pre-chorus shape.
            int half = Math.Max(1, inside.Count / 2);
            segment.TrendDb = inside.Skip(half).DefaultIfEmpty(inside[^1]).Average(b => b.RmsDb) -
                              inside.Take(half).DefaultIfEmpty(inside[0]).Average(b => b.RmsDb);
            segments.Add(segment);
        }

        if (segments.Count == 0)
            return new List<SongPart> { FullSong(duration, blocks) };

        if (segments.Count == 1 && duration > 30)
        {
            // No usable boundary was found. Split long, uniform analyses into
            // equal chapters rather than pretending a whole song is one verse.
            var only = segments[0];
            double third = (only.End - only.Start) / 3.0;
            segments = new List<PartSegment>
            {
                Slice(only, only.Start, only.Start + third),
                Slice(only, only.Start + third, only.Start + third * 2),
                Slice(only, only.Start + third * 2, only.End)
            };
        }

        AssignPartTypes(segments);
        MergeAdjacent(segments);
        NumberParts(segments);
        return segments.Select(s => new SongPart
        {
            StartSeconds = Round(s.Start, 2),
            EndSeconds = Round(s.End, 2),
            DurationSeconds = Round(s.End - s.Start, 2),
            Type = s.Type,
            Label = s.Label,
            Confidence = Round(s.Confidence, 3),
            EnergyDb = Round(s.RmsDb, 2),
            Energy = Round(s.Energy, 3),
            LowEnergy = Round(s.LowEnergy, 3),
            Brightness = Round(s.Brightness, 3),
            Bpm = Round(s.Bpm, 1),
            NoteRate = Round(s.NoteRate, 2),
            FastNoteRate = Round(s.FastNoteRate, 2),
            Speed = Round(s.Speed, 3),
            BeatStrength = Round(s.BeatStrength, 3),
            BeatRegularity = Round(s.BeatRegularity, 3),
            HasConstantBeat = s.HasConstantBeat,
            IsolatedBeats = s.IsolatedBeats
        }).ToList();
    }

    private static void AssignPartTypes(List<PartSegment> segments)
    {
        int count = segments.Count;
        var medianDb = Percentile(segments.Select(s => s.RmsDb).ToList(), 0.5);

        // Union repeated segments by feature similarity.
        var parent = Enumerable.Range(0, count).ToArray();
        int Find(int x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
        void Union(int a, int b) { a = Find(a); b = Find(b); if (a != b) parent[b] = a; }

        for (int i = 0; i < count; i++)
        {
            for (int j = i + 1; j < count; j++)
            {
                if (Similarity(segments[i], segments[j]) >= 0.90)
                    Union(i, j);
            }
        }

        var clusters = Enumerable.Range(0, count).GroupBy(Find).Select(g => g.ToList()).ToList();
        var repeated = clusters.Where(c => c.Count >= 2).ToList();

        double EnergyRank(double db)
        {
            int below = segments.Count(s => s.RmsDb <= db);
            return segments.Count > 1 ? (double)below / (segments.Count - 1) : 0.5;
        }
        double BrightnessRank(double value)
        {
            int below = segments.Count(s => s.Presence + s.Brilliance <= value);
            return segments.Count > 1 ? (double)below / (segments.Count - 1) : 0.5;
        }
        double ChorusScore(List<int> cluster) =>
            cluster.Average(i => EnergyRank(segments[i].RmsDb)) * 0.60 +
            cluster.Average(i => BrightnessRank(segments[i].Presence + segments[i].Brilliance)) * 0.20 +
            Math.Min(1.0, cluster.Count / 3.0) * 0.20;

        var chorusCluster = repeated
            .OrderByDescending(ChorusScore)
            .FirstOrDefault();

        // A repeated loud cluster is the chorus. If there is no repeated high
        // energy cluster, the loudest section is still the most chorus-like.
        var chorusIndexes = new HashSet<int>(chorusCluster ?? new List<int>());
        if (chorusIndexes.Count == 0)
        {
            int loudest = Enumerable.Range(0, count)
                .OrderByDescending(i => segments[i].RmsDb)
                .First();
            if (segments[loudest].RmsDb > medianDb + 1.0) chorusIndexes.Add(loudest);
        }

        foreach (var cluster in repeated)
        {
            if (cluster == chorusCluster) continue;
            cluster.ForEach(i => segments[i].Type = "verse");
        }
        foreach (int i in chorusIndexes) segments[i].Type = "chorus";

        // Intro/outro are low-energy edges. Do not overwrite a repeated chorus
        // that happens to start the song.
        if (count > 2 && segments[0].RmsDb < medianDb - 1.0 &&
            segments[0].Start < Math.Min(15, segments[^1].End * 0.2))
            segments[0].Type = "intro";

        if (count > 2 && segments[^1].RmsDb < medianDb - 1.0 &&
            segments[^1].End - segments[^1].Start <= Math.Max(20, segments[^1].End * 0.2))
            segments[^1].Type = "outro";

        // Bridge: the unique middle section that contrasts most strongly with the
        // repeated verse/chorus material (different harmony, arrangement or energy).
        int bridge = -1;
        double bestContrast = 0;
        var repeatedCentres = repeated.SelectMany(c => c).ToList();
        for (int i = 1; i < count - 1; i++)
        {
            if (!string.IsNullOrEmpty(segments[i].Type)) continue;
            if (segments[i].Start < segments[^1].End * 0.28) continue;

            double maxSimilarity = repeatedCentres.Count > 0
                ? repeatedCentres.Max(c => Similarity(segments[i], segments[c]))
                : 0;
            double contrast = 1 - maxSimilarity;
            bool energyContrast = Math.Abs(segments[i].RmsDb - medianDb) >= 1.5;
            if ((contrast > 0.08 || energyContrast) && contrast > bestContrast)
            {
                bestContrast = contrast;
                bridge = i;
            }
        }
        if (bridge >= 0) segments[bridge].Type = "bridge";

        // Pre-chorus: a short rising section immediately before a chorus. A
        // recurring verse stays a verse unless its rise is very pronounced.
        var repeatedIndexes = new HashSet<int>(repeated.SelectMany(c => c));
        for (int i = 1; i < count; i++)
        {
            if (segments[i].Type != "chorus") continue;
            var before = segments[i - 1];
            bool repeatedBefore = repeatedIndexes.Contains(i - 1);
            if ((string.IsNullOrEmpty(before.Type) || before.Type == "verse") &&
                before.TrendDb > (repeatedBefore ? 4.0 : 1.5) &&
                before.End - before.Start <= 16)
            {
                before.Type = "pre-chorus";
                before.Confidence = Math.Max(before.Confidence, 0.6);
            }
        }

        // Anything still unclassified becomes a verse, unless it is as loud as
        // the chorus (then it is another chorus-like section).
        double chorusDb = chorusIndexes.Count > 0
            ? chorusIndexes.Average(i => segments[i].RmsDb)
            : medianDb + 3;
        foreach (var segment in segments)
        {
            if (!string.IsNullOrEmpty(segment.Type)) continue;
            segment.Type = segment.RmsDb >= chorusDb - 1.2 ? "chorus" : "verse";
            segment.Confidence = 0.45;
        }

        foreach (int i in chorusIndexes) segments[i].Confidence = 0.8;
        foreach (var cluster in repeated)
        {
            if (cluster == chorusCluster) continue;
            foreach (int i in cluster) segments[i].Confidence = 0.7;
        }
        for (int i = 0; i < count; i++)
        {
            if (segments[i].Confidence <= 0)
                segments[i].Confidence = segments[i].Type is "intro" or "outro" ? 0.75 : 0.55;
        }
    }

    private static void MergeAdjacent(List<PartSegment> segments)
    {
        for (int i = segments.Count - 1; i > 0; i--)
        {
            if (!string.Equals(segments[i - 1].Type, segments[i].Type, StringComparison.Ordinal))
                continue;
            if (Math.Abs(segments[i - 1].End - segments[i].Start) > 0.5) continue;

            double total = segments[i - 1].End - segments[i - 1].Start + segments[i].End - segments[i].Start;
            if (total <= 0) total = 1;
            var a = segments[i - 1];
            var b = segments[i];
            double w1 = (a.End - a.Start) / total;
            double w2 = (b.End - b.Start) / total;
            a.End = b.End;
            a.RmsDb = a.RmsDb * w1 + b.RmsDb * w2;
            a.Energy = a.Energy * w1 + b.Energy * w2;
            a.LowEnergy = a.LowEnergy * w1 + b.LowEnergy * w2;
            a.Brightness = a.Brightness * w1 + b.Brightness * w2;
            a.Bpm = a.Bpm > 0 && b.Bpm > 0 ? a.Bpm * w1 + b.Bpm * w2 : Math.Max(a.Bpm, b.Bpm);
            a.NoteRate = a.NoteRate * w1 + b.NoteRate * w2;
            a.FastNoteRate = a.FastNoteRate * w1 + b.FastNoteRate * w2;
            a.Speed = a.Speed * w1 + b.Speed * w2;
            a.BeatStrength = a.BeatStrength * w1 + b.BeatStrength * w2;
            a.BeatRegularity = a.BeatRegularity * w1 + b.BeatRegularity * w2;
            a.HasConstantBeat = a.HasConstantBeat && b.HasConstantBeat;
            a.IsolatedBeats = a.IsolatedBeats + b.IsolatedBeats;
            a.Confidence = Math.Max(a.Confidence, b.Confidence);
            segments.RemoveAt(i);
        }
    }

    private static void NumberParts(List<PartSegment> segments)
    {
        var counters = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment.Type)) segment.Type = "verse";
            string name = segment.Type switch
            {
                "pre-chorus" => "Pre-chorus",
                "chorus" => "Chorus",
                "verse" => "Verse",
                "intro" => "Intro",
                "outro" => "Outro",
                "bridge" => "Bridge",
                _ => "Section"
            };

            counters.TryGetValue(segment.Type, out int number);
            counters[segment.Type] = ++number;
            bool numbered = segment.Type is "verse" or "chorus" or "pre-chorus";
            segment.Label = numbered ? $"{name} {number}" : name;
        }
    }

    private static double Similarity(PartSegment a, PartSegment b)
    {
        // Harmony is the strongest structural cue, followed by timbre and level.
        // A repeated chorus keeps its chord progression even when the lyrics
        // change; a bridge normally changes both harmony and arrangement.
        double chroma = Cosine(a.Chroma, b.Chroma);
        var av = new[] { a.Sub, a.Bass, a.LowMid, a.Presence, a.Brilliance, a.Air };
        var bv = new[] { b.Sub, b.Bass, b.LowMid, b.Presence, b.Brilliance, b.Air };
        double bands = Cosine(av, bv);
        double energy = Math.Clamp(1.0 - Math.Abs(a.RmsDb - b.RmsDb) / 18.0, 0, 1);

        double similarity = 0.52 * chroma + 0.28 * bands + 0.20 * energy;
        if (Math.Abs(a.RmsDb - b.RmsDb) > 5.0)
            similarity *= 0.72; // verse vs. a much louder chorus
        return similarity;
    }

    private static double Cosine(double[] a, double[] b)
    {
        if (a == null || b == null || a.Length != b.Length || a.Length == 0) return 0;
        double dot = 0, am = 0, bm = 0;
        for (int i = 0; i < a.Length; i++)
        {
            dot += a[i] * b[i];
            am += a[i] * a[i];
            bm += b[i] * b[i];
        }
        if (am <= 1e-12 || bm <= 1e-12) return 0;
        return dot / (Math.Sqrt(am) * Math.Sqrt(bm));
    }

    private static PartSegment Slice(PartSegment source, double start, double end) => new()
    {
        Start = start,
        End = end,
        RmsDb = source.RmsDb,
        Low = source.Low,
        Mid = source.Mid,
        High = source.High,
        Sub = source.Sub,
        Bass = source.Bass,
        LowMid = source.LowMid,
        Presence = source.Presence,
        Brilliance = source.Brilliance,
        Air = source.Air,
        Centroid = source.Centroid,
        Flux = source.Flux,
        Chroma = source.Chroma.ToArray(),
        TrendDb = source.TrendDb,
        Confidence = 0.4,
        Energy = source.Energy,
        LowEnergy = source.LowEnergy,
        Brightness = source.Brightness,
        Bpm = source.Bpm,
        NoteRate = source.NoteRate,
        FastNoteRate = source.FastNoteRate,
        Speed = source.Speed,
        BeatStrength = source.BeatStrength,
        BeatRegularity = source.BeatRegularity,
        HasConstantBeat = source.HasConstantBeat,
        IsolatedBeats = source.IsolatedBeats
    };

    private static SongPart FullSong(double duration, List<PartBlock> blocks)
    {
        double db = blocks.Count > 0 ? blocks.Average(b => b.RmsDb) : -96;
        return new SongPart
        {
            StartSeconds = 0,
            EndSeconds = Round(duration, 2),
            DurationSeconds = Round(duration, 2),
            Type = "full",
            Label = "Full song",
            Confidence = 0.25,
            EnergyDb = Round(db, 2)
        };
    }

    /// <summary>
    /// Uses timed lyrics (<b>not</b> YouTube captions) to refine/split chapters.
    /// Repeated lyric phrases identify choruses; large gaps and unique phrases
    /// identify verse/bridge boundaries. This fixes the common failure where the
    /// whole middle of a song was merged into one very long "chorus".
    /// </summary>
    public static void RefinePartsWithLyrics(SongAnalysis analysis, IReadOnlyList<TimedLyricLine> lyrics)
    {
        if (analysis == null || analysis.Parts.Count == 0 || lyrics == null) return;

        var lines = lyrics
            .Where(l => !string.IsNullOrWhiteSpace(l.Text) && l.TimeSeconds >= 0 &&
                        l.TimeSeconds < analysis.DurationSeconds + 1)
            .OrderBy(l => l.TimeSeconds)
            .ToList();
        if (lines.Count < 4) return;

        int n = lines.Count;
        var times = lines.Select(l => l.TimeSeconds).ToArray();
        var norm = lines.Select(l => NormalizeLyric(l.Text)).ToArray();
        var endTimes = new double[n];
        for (int i = 0; i < n; i++)
        {
            double next = i + 1 < n ? times[i + 1] : analysis.DurationSeconds;
            endTimes[i] = Math.Min(next, times[i] + 8.0);
            if (endTimes[i] <= times[i]) endTimes[i] = times[i] + 1.0;
        }

        // Mark lines that occur in a repeated sequence of at least two lines.
        var repeated = new bool[n];
        var rawSpans = new List<(double Start, double End)>();
        for (int i = 0; i < n; i++)
        {
            if (norm[i].Length < 2) continue;
            for (int j = i + 1; j < n; j++)
            {
                if (!LyricsSimilar(norm[i], norm[j])) continue;
                int length = 0;
                while (i + length < n && j + length < n &&
                       LyricsSimilar(norm[i + length], norm[j + length]))
                    length++;

                if (length < 2) continue;

                for (int k = 0; k < length; k++)
                {
                    repeated[i + k] = true;
                    repeated[j + k] = true;
                }
                rawSpans.Add((times[i], endTimes[i + length - 1]));
                rawSpans.Add((times[j], endTimes[j + length - 1]));
            }
        }

        var repeatedSpans = MergeIntervals(rawSpans);
        var lyricBoundaries = new SortedSet<double>();

        // Instrumental gaps are reliable section boundaries.
        for (int i = 1; i < n; i++)
        {
            if (times[i] - endTimes[i - 1] > 4.0)
                lyricBoundaries.Add(times[i]);
        }

        // Repeated phrase starts/ends delimit choruses (and repeated verses).
        foreach (var span in repeatedSpans)
        {
            if (span.Start > 1) lyricBoundaries.Add(span.Start);
            if (span.End < analysis.DurationSeconds - 1) lyricBoundaries.Add(span.End);
        }

        var refined = new List<PartSegment>();
        double medianPartEnergy = Percentile(
            analysis.Parts.Select(p => p.EnergyDb).DefaultIfEmpty(-30).ToList(), 0.5);
        foreach (var part in analysis.Parts)
        {
            double partDuration = part.EndSeconds - part.StartSeconds;
            if (partDuration <= 0.1) continue;

            double minEdge = Math.Max(3.0, partDuration * 0.14);
            var inside = lyricBoundaries
                .Where(b => b > part.StartSeconds + minEdge && b < part.EndSeconds - minEdge)
                .ToList();

            var points = new List<double> { part.StartSeconds };
            points.AddRange(inside);
            points.Add(part.EndSeconds);

            if (points.Count == 2)
            {
                var segment = PartToSegment(part);
                double coverage = RepeatedCoverage(part.StartSeconds, part.EndSeconds, repeatedSpans);
                if (IsFlexiblePart(part.Type))
                {
                    if (coverage >= 0.45)
                    {
                        segment.Type = segment.RmsDb >= medianPartEnergy - 0.8 ? "chorus" : "verse";
                        segment.Confidence = Math.Max(segment.Confidence, 0.72);
                    }
                    else if (part.Type == "chorus" && coverage < 0.10 && partDuration > 30)
                    {
                        // A huge audio-only "chorus" with no repeated lyric content
                        // is much more likely the whole verse section.
                        segment.Type = "verse";
                        segment.Confidence = Math.Max(segment.Confidence, 0.55);
                    }
                }
                refined.Add(segment);
                continue;
            }

            for (int i = 0; i < points.Count - 1; i++)
            {
                double start = points[i];
                double end = points[i + 1];
                if (end - start < 1.0) continue;

                var segment = new PartSegment
                {
                    Start = start,
                    End = end,
                    RmsDb = part.EnergyDb,
                    Type = part.Type,
                    Confidence = part.Confidence,
                    Energy = part.Energy,
                    LowEnergy = part.LowEnergy,
                    Brightness = part.Brightness,
                    Bpm = part.Bpm,
                    NoteRate = part.NoteRate,
                    FastNoteRate = part.FastNoteRate,
                    Speed = part.Speed,
                    BeatStrength = part.BeatStrength,
                    BeatRegularity = part.BeatRegularity,
                    HasConstantBeat = part.HasConstantBeat,
                    IsolatedBeats = part.IsolatedBeats
                };

                double coverage = RepeatedCoverage(start, end, repeatedSpans);
                if (IsFlexiblePart(part.Type))
                {
                    bool repeatedLyrics = coverage >= 0.30;
                    segment.Type = repeatedLyrics && segment.RmsDb >= medianPartEnergy - 0.8
                        ? "chorus"
                        : "verse";
                    segment.Confidence = repeatedLyrics ? 0.75 : 0.55;
                }

                refined.Add(segment);
            }
        }

        if (refined.Count == 0) return;

        MergeAdjacent(refined);
        NumberParts(refined);
        analysis.Parts = refined.Select(s => new SongPart
        {
            StartSeconds = Round(s.Start, 2),
            EndSeconds = Round(s.End, 2),
            DurationSeconds = Round(s.End - s.Start, 2),
            Type = s.Type,
            Label = s.Label,
            Confidence = Round(s.Confidence, 3),
            EnergyDb = Round(s.RmsDb, 2),
            Energy = Round(s.Energy, 3),
            LowEnergy = Round(s.LowEnergy, 3),
            Brightness = Round(s.Brightness, 3),
            Bpm = Round(s.Bpm, 1),
            NoteRate = Round(s.NoteRate, 2),
            FastNoteRate = Round(s.FastNoteRate, 2),
            Speed = Round(s.Speed, 3),
            BeatStrength = Round(s.BeatStrength, 3),
            BeatRegularity = Round(s.BeatRegularity, 3),
            HasConstantBeat = s.HasConstantBeat,
            IsolatedBeats = s.IsolatedBeats
        }).ToList();
        analysis.LyricsUsedForParts = true;
    }

    private static bool IsFlexiblePart(string type)
        => type is "verse" or "chorus" or "full" or "pre-chorus";

    private static PartSegment PartToSegment(SongPart part) => new()
    {
        Start = part.StartSeconds,
        End = part.EndSeconds,
        RmsDb = part.EnergyDb,
        Type = part.Type,
        Confidence = part.Confidence,
        Energy = part.Energy,
        LowEnergy = part.LowEnergy,
        Brightness = part.Brightness,
        Bpm = part.Bpm,
        NoteRate = part.NoteRate,
        FastNoteRate = part.FastNoteRate,
        Speed = part.Speed,
        BeatStrength = part.BeatStrength,
        BeatRegularity = part.BeatRegularity,
        HasConstantBeat = part.HasConstantBeat,
        IsolatedBeats = part.IsolatedBeats
    };

    private static string NormalizeLyric(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        var builder = new System.Text.StringBuilder(text.Length);
        bool space = false;
        foreach (char ch in text.ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(ch))
            {
                if (space && builder.Length > 0) builder.Append(' ');
                builder.Append(ch);
                space = false;
            }
            else
            {
                space = true;
            }
        }
        return builder.ToString().Trim();
    }

    private static bool LyricsSimilar(string a, string b)
    {
        if (string.Equals(a, b, StringComparison.Ordinal)) return true;
        if (a.Length < 4 || b.Length < 4) return false;
        if (Math.Abs(a.Length - b.Length) > Math.Max(a.Length, b.Length) * 0.35) return false;

        // Levenshtein ratio: repeated chorus lines often differ in one word
        // ("again", a backing vocal, punctuation), so exact equality is brittle.
        int n = a.Length, m = b.Length;
        if (n == 0 || m == 0) return false;
        if (n * m > 40000) return false;

        var previous = new int[m + 1];
        var current = new int[m + 1];
        for (int j = 0; j <= m; j++) previous[j] = j;

        for (int i = 1; i <= n; i++)
        {
            current[0] = i;
            for (int j = 1; j <= m; j++)
            {
                int cost = a[i - 1] == b[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }

        double similarity = 1.0 - (double)previous[m] / Math.Max(n, m);
        return similarity >= 0.86;
    }

    private static List<(double Start, double End)> MergeIntervals(List<(double Start, double End)> intervals)
    {
        var merged = new List<(double Start, double End)>();
        foreach (var interval in intervals.OrderBy(i => i.Start))
        {
            if (merged.Count > 0 && interval.Start <= merged[^1].End + 0.2)
            {
                var last = merged[^1];
                merged[^1] = (last.Start, Math.Max(last.End, interval.End));
            }
            else
            {
                merged.Add(interval);
            }
        }
        return merged;
    }

    private static double RepeatedCoverage(
        double start, double end, List<(double Start, double End)> repeatedSpans)
    {
        if (end <= start) return 0;
        double covered = 0;
        foreach (var span in repeatedSpans)
        {
            double overlap = Math.Min(end, span.End) - Math.Max(start, span.Start);
            if (overlap > 0) covered += overlap;
        }
        return Math.Clamp(covered / (end - start), 0, 1);
    }

    private sealed class PartBlock
    {
        public double Start;
        public double End;
        public double RmsDb;
        public double Low;
        public double Mid;
        public double High;
        public double Sub;
        public double Bass;
        public double LowMid;
        public double Presence;
        public double Brilliance;
        public double Air;
        public double Centroid;
        public double Flux;
        public double[] Chroma = new double[12];
    }

    private sealed class PartSegment
    {
        public double Start;
        public double End;
        public double RmsDb;
        public double Low;
        public double Mid;
        public double High;
        public double Sub;
        public double Bass;
        public double LowMid;
        public double Presence;
        public double Brilliance;
        public double Air;
        public double Centroid;
        public double Flux;
        public double[] Chroma = new double[12];
        public double TrendDb;
        public string Type = "";
        public string Label = "";
        public double Confidence;
        public double Energy;
        public double LowEnergy;
        public double Brightness;
        public double Bpm;
        public double NoteRate;
        public double FastNoteRate;
        public double Speed;
        public double BeatStrength;
        public double BeatRegularity;
        public bool HasConstantBeat;
        public int IsolatedBeats;
    }

    private static SongQualityReport BuildQuality(        string path,
        WaveFormat format,
        double duration,
        long fileSize,
        SongAnalysis analysis,
        long clippedSamples,
        long totalSamples)
    {
        string extension = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
        bool lossless = extension is "FLAC" or "WAV" or "ALAC" or "AIFF" or "AIFF" or "APE" or "DSF";
        string codec = extension switch
        {
            "M4A" or "MP4" or "AAC" => "AAC",
            "MP3" => "MP3",
            "FLAC" => "FLAC",
            "WAV" => "WAV",
            "OGG" or "OPUS" => "Opus",
            "WMA" => "WMA",
            _ => extension.Length > 0 ? extension : "Audio"
        };

        int estimatedBitrate = 0;
        if (duration > 0)
            estimatedBitrate = (int)Math.Round(fileSize * 8.0 / duration / 1000.0);

        double clippingPercent = totalSamples > 0 ? clippedSamples * 100.0 / totalSamples : 0;
        bool clipping = clippingPercent > 0.02;

        double score = 45;
        if (lossless) score += 25;
        else if (estimatedBitrate >= 256) score += 22;
        else if (estimatedBitrate >= 192) score += 15;
        else if (estimatedBitrate >= 128) score += 8;

        if (format.SampleRate >= 48000) score += 12;
        else if (format.SampleRate >= 44100) score += 9;
        else score += 2;

        if (format.Channels >= 2) score += 8;
        if (analysis.DynamicRangeDb >= 10) score += 8;
        else if (analysis.DynamicRangeDb >= 5) score += 4;
        if (clipping) score -= 18;
        score = Math.Clamp(score, 1, 100);

        string tier = score >= 88 ? "is-lossless"
            : score >= 72 ? "is-high"
            : score >= 55 ? "is-good"
            : "is-low";

        return new SongQualityReport
        {
            SampleRate = format.SampleRate,
            Channels = format.Channels,
            Codec = codec,
            Lossless = lossless,
            BitrateKbps = lossless ? 0 : estimatedBitrate,
            DynamicRangeDb = analysis.DynamicRangeDb,
            TruePeakDb = analysis.PeakDb,
            Clipping = clipping,
            ClippingPercent = Math.Round(clippingPercent, 4),
            Score = Math.Round(score, 1),
            Tier = tier,
            Summary = lossless
                ? $"{codec} · {format.SampleRate / 1000.0:0.#} kHz · lossless"
                : $"{codec} · {estimatedBitrate} kbps · {format.SampleRate / 1000.0:0.#} kHz"
        };
    }

    private static List<SongAnalysisFrame> Downsample(
        List<RawFrame> frames,
        double hopSeconds,
        RhythmFeatures rhythm)
    {
        int stride = Math.Max(1, (int)Math.Ceiling(frames.Count / (double)MaxTimelinePoints));
        var result = new List<SongAnalysisFrame>(Math.Min(frames.Count, MaxTimelinePoints));
        for (int i = 0; i < frames.Count; i += stride)
        {
            int end = Math.Min(frames.Count, i + stride);
            double rmsDb = 0, peakDb = double.MinValue, low = 0, mid = 0, high = 0, novelty = 0;
            double noteRate = 0, fastNoteRate = 0, beatStrength = 0;
            for (int f = i; f < end; f++)
            {
                var frame = frames[f];
                rmsDb += frame.RmsDb;
                if (frame.PeakDb > peakDb) peakDb = frame.PeakDb;
                low += frame.Low;
                mid += frame.Mid;
                high += frame.High;
                novelty += frame.Flux;
                if (f < rhythm.NoteRate.Length) noteRate += rhythm.NoteRate[f];
                if (f < rhythm.FastNoteRate.Length) fastNoteRate += rhythm.FastNoteRate[f];
                if (f < rhythm.BeatStrength.Length)
                    beatStrength = Math.Max(beatStrength, rhythm.BeatStrength[f]);
            }

            int count = Math.Max(1, end - i);
            result.Add(new SongAnalysisFrame
            {
                Time = Math.Round(i * hopSeconds, 2),
                RmsDb = Round(rmsDb / count, 2),
                PeakDb = Round(peakDb == double.MinValue ? -96 : peakDb, 2),
                LowEnergy = Round(low / count, 4),
                MidEnergy = Round(mid / count, 4),
                HighEnergy = Round(high / count, 4),
                Novelty = Round(Math.Clamp(novelty / count / 12.0, 0, 1), 4),
                BeatStrength = Round(beatStrength, 4),
                NoteRate = Round(noteRate / count, 3),
                FastNoteRate = Round(fastNoteRate / count, 3)
            });
        }
        return result;
    }

    private static double LoudnessFromRms(double rms)
    {
        if (rms <= 0) return -96;
        // BS.1770-style offset. The analyzer works on the decoded program signal;
        // this approximates integrated LUFS closely enough for normalisation and
        // the quality graph.
        return 20 * Math.Log10(rms) - 0.691;
    }

    private static double Percentile(List<double> values, double percentile)
    {
        if (values.Count == 0) return 0;
        return Percentile(values.ToArray(), percentile);
    }

    private static double Percentile(double[] values, double percentile)
    {
        if (values.Length == 0) return 0;
        var sorted = (double[])values.Clone();
        Array.Sort(sorted);
        double position = Math.Clamp(percentile, 0, 1) * (sorted.Length - 1);
        int lower = (int)Math.Floor(position);
        int upper = Math.Min(sorted.Length - 1, lower + 1);
        double fraction = position - lower;
        return sorted[lower] + (sorted[upper] - sorted[lower]) * fraction;
    }

    private static double Round(double value, int digits)
        => double.IsFinite(value) ? Math.Round(value, digits) : 0;

    private void Report(string path, double progress, string stage)
    {
        try { _progress?.Invoke(new SongAnalysisProgress(path, Math.Clamp(progress, 0, 1), stage)); } catch { }
    }

    internal sealed class RawFrame
    {
        public long Index;
        public double Rms;
        public double RmsDb;
        public double PeakDb;
        public double Flux;
        public double LowFlux;
        public double HighFlux;
        public double Low;
        public double Mid;
        public double High;
        public double Sub;
        public double Bass;
        public double LowMid;
        public double Presence;
        public double Brilliance;
        public double Air;
        public double Centroid;
        public double[] Chroma = new double[12];
    }
}
