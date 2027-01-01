using NAudio.Wave;
using SongRequestDesktopV2Rewrite;
using Xunit;

namespace SongRequestDesktopV2Rewrite.UnitTests;

public class SongAnalysisTests
{
    [Fact]
    public void Analyzer_DetectsBpmLoudnessDropsAndQuality()
    {
        // 120 BPM click track with a quiet intro, then a loud drop at 5 s.
        var samples = BuildClickTrack(seconds: 10, bpm: 120, dropAt: 5);
        var source = new BufferSource(samples, 44100, 1);
        var analyzer = new SongAnalyzer(_ => source);
        var path = Path.Combine(TestSupport.NewTempDir("analysis-click"), "click.wav");
        File.WriteAllBytes(path, new byte[128]);

        var analysis = analyzer.Analyze(path, "Test", "Artist");

        Assert.InRange(analysis.Bpm, 112, 128);
        Assert.True(analysis.BpmConfidence > 0.1, $"confidence {analysis.BpmConfidence}");
        Assert.True(analysis.IntegratedLoudnessLufs < 0);
        Assert.True(analysis.PeakDb <= 0);
        Assert.True(analysis.DynamicRangeDb > 1);
        Assert.Equal(44100, analysis.Quality.SampleRate);
        Assert.Equal(1, analysis.Quality.Channels);
        Assert.False(string.IsNullOrWhiteSpace(analysis.Quality.Summary));
        Assert.True(analysis.Quality.Score > 0);
        Assert.InRange(analysis.Timeline.Count, 10, 2000);
        Assert.Contains(analysis.Drops, d => Math.Abs(d.Time - 5) < 2.5);
        Assert.Contains("FFT", analysis.AnalysisPath);
        Assert.Contains("segmented tempo", analysis.AnalysisPath);
        Assert.NotEmpty(analysis.BpmSegments);
        Assert.All(analysis.BpmSegments, seg =>
        {
            Assert.True(seg.EndSeconds > seg.StartSeconds);
            Assert.InRange(seg.Bpm, 55, 205);
            Assert.InRange(seg.Confidence, 0, 1);
        });
        Assert.Equal(0, analysis.BpmSegments[0].StartSeconds);
        Assert.Equal(analysis.DurationSeconds, analysis.BpmSegments[^1].EndSeconds, 1);
    }

    [Fact]
    public void Analyzer_DoesNotInventDropsInConstantAudio()
    {
        var samples = new float[44100 * 6];
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (float)(Math.Sin(2 * Math.PI * 440 * i / 44100.0) * 0.2);

        var path = Path.Combine(TestSupport.NewTempDir("analysis-constant"), "constant.wav");
        File.WriteAllBytes(path, new byte[128]);
        var analysis = new SongAnalyzer(_ => new BufferSource(samples, 44100, 1))
            .Analyze(path);

        Assert.True(analysis.Drops.Count <= 1,
            "constant audio should not produce a list of drops");
    }

    [Fact]
    public async Task Service_CachesFreshAnalysisAndPersistsIt()
    {
        var directory = TestSupport.NewTempDir("analysis");
        var cachePath = Path.Combine(directory, "cache.json");
        var samples = BuildClickTrack(seconds: 4, bpm: 100, dropAt: 2);
        int opens = 0;

        var service = new SongAnalysisService(_ =>
        {
            opens++;
            return new BufferSource(samples, 44100, 1);
        }, cachePath);

        var path = Path.Combine(directory, "song.wav");
        File.WriteAllBytes(path, new byte[1024]);

        var first = await service.AnalyzeAsync(path, "Song", "Artist");
        var second = await service.AnalyzeAsync(path, "Song", "Artist");

        Assert.Same(first, second);
        Assert.Equal(1, opens);
        Assert.True(File.Exists(cachePath));

        var reloaded = new SongAnalysisService(_ => throw new InvalidOperationException("must use cache"), cachePath);
        var cached = reloaded.GetFresh(path);
        Assert.NotNull(cached);
        Assert.Equal(first.Bpm, cached!.Bpm);
        Assert.Equal(first.SongPath, cached.SongPath);
    }

    [Fact]
    public async Task Service_ForceReanalyses()
    {
        var directory = TestSupport.NewTempDir("analysis-force");
        var cachePath = Path.Combine(directory, "cache.json");
        var samples = BuildClickTrack(seconds: 3, bpm: 120, dropAt: 1.5);
        int opens = 0;
        var service = new SongAnalysisService(_ =>
        {
            opens++;
            return new BufferSource(samples, 44100, 1);
        }, cachePath);

        var path = Path.Combine(directory, "song.wav");
        File.WriteAllBytes(path, new byte[64]);

        await service.AnalyzeAsync(path);
        await service.AnalyzeAsync(path, force: true);

        Assert.Equal(2, opens);
    }

    [Fact]
    public void Analyzer_DetectsVersesChorusBridgeAndOutro()
    {
        var samples = BuildStructuredSong();
        var path = Path.Combine(TestSupport.NewTempDir("analysis-parts"), "parts.wav");
        File.WriteAllBytes(path, new byte[128]);

        var analysis = new SongAnalyzer(_ => new BufferSource(samples, 44100, 1))
            .Analyze(path, "Parts", "Artist");

        Assert.NotEmpty(analysis.Parts);
        var types = analysis.Parts.Select(p => p.Type).ToList();
        string dump = string.Join(" | ", analysis.Parts.Select(p => p.Type + ":" + p.Label + "@" + p.StartSeconds + "-" + p.EndSeconds));
        Assert.True(types.Contains("verse"), dump);
        Assert.True(types.Contains("chorus"), dump);
        Assert.True(types.Contains("bridge"), dump);
        Assert.True(types.Contains("intro"), dump);
        Assert.True(types.Contains("outro"), dump);

        Assert.Equal(0, analysis.Parts[0].StartSeconds, 1);
        Assert.True(analysis.Parts[^1].EndSeconds >= analysis.DurationSeconds - 1);
        for (int i = 0; i < analysis.Parts.Count; i++)
        {
            Assert.True(analysis.Parts[i].EndSeconds > analysis.Parts[i].StartSeconds);
            Assert.Contains(analysis.Parts[i].Type, new[] { "intro", "verse", "pre-chorus", "chorus", "bridge", "outro", "full" });
            if (i > 0)
                Assert.True(analysis.Parts[i].StartSeconds >= analysis.Parts[i - 1].EndSeconds - 0.2,
                    "song parts must not overlap");
        }
        Assert.Contains(analysis.Parts, p => p.Label.StartsWith("Chorus", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(88)]
    [InlineData(128)]
    [InlineData(174)]
    public void Analyzer_DetectsTempoAcrossTheCommonRange(int expectedBpm)
    {
        var samples = BuildClickTrack(seconds: 20, bpm: expectedBpm, dropAt: 999);
        var path = Path.Combine(TestSupport.NewTempDir("analysis-tempo"), "tempo.wav");
        File.WriteAllBytes(path, new byte[128]);

        var analysis = new SongAnalyzer(_ => new BufferSource(samples, 44100, 1))
            .Analyze(path, "Tempo", "Artist");

        Assert.InRange(analysis.Bpm, expectedBpm * 0.97, expectedBpm * 1.03);
        Assert.True(analysis.BpmConfidence > 0.1, $"confidence {analysis.BpmConfidence}");
    }

    [Fact]
    public void Lyrics_RefineASingleLargeChorusIntoSections()
    {
        var analysis = new SongAnalysis
        {
            SongPath = "/music/lyrics.mp3",
            DurationSeconds = 56,
            Parts = new List<SongPart>
            {
                new() { StartSeconds = 0, EndSeconds = 4, DurationSeconds = 4, Type = "intro", Label = "Intro", EnergyDb = -28 },
                new() { StartSeconds = 4, EndSeconds = 52, DurationSeconds = 48, Type = "chorus", Label = "Chorus 1", EnergyDb = -14 },
                new() { StartSeconds = 52, EndSeconds = 56, DurationSeconds = 4, Type = "outro", Label = "Outro", EnergyDb = -28 }
            }
        };

        var lyrics = new List<TimedLyricLine>
        {
            new(5, "walking down the road"),
            new(7, "city lights are calling me"),
            new(9, "every step is getting colder"),
            new(13, "we are rising up"),
            new(15, "hold on to the night"),
            new(17, "we are rising up again"),
            new(21, "another door is open"),
            new(23, "letters on the table"),
            new(25, "nothing here is broken"),
            new(29, "we are rising up"),
            new(31, "hold on to the night"),
            new(33, "we are rising up again"),
            new(37, "underneath the water"),
            new(39, "silent as a stone"),
            new(41, "waiting for the morning"),
            new(45, "we are rising up"),
            new(47, "hold on to the night"),
            new(49, "we are rising up again")
        };

        SongAnalyzer.RefinePartsWithLyrics(analysis, lyrics);

        Assert.True(analysis.LyricsUsedForParts);
        var types = analysis.Parts.Select(p => p.Type).ToList();
        Assert.Contains("chorus", types);
        Assert.Contains("verse", types);
        Assert.True(analysis.Parts.Max(p => p.DurationSeconds) < 46,
            string.Join(" | ", analysis.Parts.Select(p => $"{p.Type}@{p.StartSeconds}-{p.EndSeconds}")));
        Assert.Contains(analysis.Parts, p => p.Type == "chorus" && p.StartSeconds >= 12 && p.StartSeconds <= 14);
    }

    [Fact]
    public void Analyzer_ReportsPerPartRhythmEnergyAndSpeedVariation()
    {
        int sampleRate = 44100;
        int seconds = 24;
        var samples = new float[sampleRate * seconds];
        double beat = 0.5; // 120 BPM
        int clickLength = (int)(sampleRate * 0.045);
        for (int i = 0; i < samples.Length; i++)
        {
            double time = i / (double)sampleRate;
            samples[i] = time < 12.0
                ? (float)(Math.Sin(2 * Math.PI * 220 * i / sampleRate) * 0.08)
                : (float)(Math.Sin(2 * Math.PI * 440 * i / sampleRate) * 0.24);
        }

        void AddTone(double time, double freq, double amp, double decay = 0.012)
        {
            int start = (int)Math.Round(time * sampleRate);
            int length = (int)(sampleRate * 0.08);
            for (int i = 0; i < length && start + i < samples.Length; i++)
            {
                double env = Math.Exp(-i / (sampleRate * decay));
                samples[start + i] += (float)(Math.Sin(2 * Math.PI * freq * i / sampleRate) * env * amp);
            }
        }

        for (double t = 0; t < seconds; t += beat)
            AddTone(t, 180, 0.30); // steady pulse in both sections
        // Second half adds fast high-pitched notes without changing BPM.
        for (double t = 12.0; t < seconds; t += 0.125)
            AddTone(t, 5200, 0.22, 0.006);

        var path = Path.Combine(TestSupport.NewTempDir("analysis-rhythm-parts"), "rhythm-parts.wav");
        File.WriteAllBytes(path, new byte[128]);
        var analysis = new SongAnalyzer(_ => new BufferSource(samples, sampleRate, 1))
            .Analyze(path, "Rhythm Parts", "Test");

        Assert.True(analysis.HasBeatAnalysis);
        Assert.True(analysis.Beats.Count > 10, $"beats {analysis.Beats.Count}");
        Assert.True(analysis.NoteRate > 0.5, $"note rate {analysis.NoteRate}");
        Assert.True(analysis.HasConstantBeat, $"regularity {analysis.BeatRegularity} strength {analysis.BeatStrength}");

        var slowPart = analysis.Parts.FirstOrDefault(p => p.StartSeconds <= 6 && p.EndSeconds >= 6);
        var fastPart = analysis.Parts.FirstOrDefault(p => p.StartSeconds <= 18 && p.EndSeconds >= 18);
        Assert.NotNull(slowPart);
        Assert.NotNull(fastPart);
        Assert.True(fastPart!.NoteRate > slowPart!.NoteRate,
            $"fast {fastPart.NoteRate} slow {slowPart.NoteRate}");
        Assert.True(fastPart.FastNoteRate > slowPart.FastNoteRate,
            $"fast fast-rate {fastPart.FastNoteRate} slow {slowPart.FastNoteRate}");
        Assert.True(fastPart.Speed > slowPart.Speed,
            $"fast speed {fastPart.Speed} slow {slowPart.Speed}");
        Assert.All(analysis.Parts, p =>
        {
            Assert.InRange(p.Energy, 0, 1);
            Assert.InRange(p.Speed, 0, 1);
            Assert.InRange(p.BeatRegularity, 0, 1);
            Assert.InRange(p.BeatStrength, 0, 1);
            Assert.True(p.NoteRate >= 0);
        });
        Assert.All(analysis.Timeline, frame =>
        {
            Assert.InRange(frame.BeatStrength, 0, 1);
            Assert.True(frame.NoteRate >= 0);
            Assert.True(frame.FastNoteRate >= 0);
        });
    }

    [Fact]
    public void Analyzer_KeepsIsolatedSingleBeatsInBeatlessPassage()
    {
        int sampleRate = 44100;
        int seconds = 24;
        var samples = new float[sampleRate * seconds];
        for (int i = 0; i < samples.Length; i++)
        {
            double env = Math.Min(1.0, Math.Min(i, samples.Length - i) / (sampleRate * 0.5));
            samples[i] = (float)(Math.Sin(2 * Math.PI * 440 * i / sampleRate) * 0.035 * env);
        }

        int clickLength = (int)(sampleRate * 0.06);
        foreach (double time in new[] { 3.0, 11.0, 19.0 })
        {
            int start = (int)Math.Round(time * sampleRate);
            for (int i = 0; i < clickLength && start + i < samples.Length; i++)
            {
                double env = Math.Exp(-i / (sampleRate * 0.012));
                samples[start + i] += (float)(Math.Sin(2 * Math.PI * 180 * i / sampleRate) * env * 0.55);
            }
        }

        var path = Path.Combine(TestSupport.NewTempDir("analysis-isolated"), "isolated.wav");
        File.WriteAllBytes(path, new byte[128]);
        var analysis = new SongAnalyzer(_ => new BufferSource(samples, sampleRate, 1))
            .Analyze(path, "Isolated Hits", "Test");

        Assert.True(analysis.HasBeatAnalysis);
        Assert.False(analysis.HasConstantBeat,
            $"regularity {analysis.BeatRegularity} beats {analysis.Beats.Count}");
        Assert.Contains(analysis.Beats, b => Math.Abs(b.Time - 3.0) < 0.35);
        Assert.Contains(analysis.Beats, b => Math.Abs(b.Time - 11.0) < 0.35);
        Assert.Contains(analysis.Beats, b => Math.Abs(b.Time - 19.0) < 0.35);
        Assert.True(analysis.Beats.Count(b => b.Isolated) >= 3,
            string.Join(", ", analysis.Beats.Select(b => $"{b.Time}:{b.Isolated}")));
        Assert.True(analysis.BeatRegularity < 0.35,
            $"regularity {analysis.BeatRegularity}");
        Assert.True(analysis.NoteRate < 3.0, $"note rate {analysis.NoteRate}");
        Assert.Contains(analysis.Parts, p => p.IsolatedBeats >= 1);
        Assert.True(analysis.Parts.Sum(p => p.IsolatedBeats) >= 3);
    }

    private static float[] BuildStructuredSong()
    {
        int sampleRate = 44100;
        var sections = new (double Seconds, double Amplitude, double Frequency)[]
        {
            (6, 0.05, 180),   // intro
            (14, 0.22, 220),  // verse
            (14, 0.62, 440),  // chorus
            (14, 0.22, 220),  // verse
            (14, 0.62, 440),  // chorus
            (12, 0.34, 6000), // bridge (different spectral balance)
            (14, 0.62, 440),  // chorus
            (8, 0.05, 180)    // outro
        };

        int total = (int)(sections.Sum(s => s.Seconds) * sampleRate);
        var samples = new float[total];
        int offset = 0;
        foreach (var section in sections)
        {
            int count = (int)(section.Seconds * sampleRate);
            for (int i = 0; i < count && offset + i < samples.Length; i++)
            {
                double fade = Math.Min(1, Math.Min(i, count - i) / (sampleRate * 0.03));
                samples[offset + i] = (float)(Math.Sin(2 * Math.PI * section.Frequency * i / sampleRate) *
                    section.Amplitude * fade);
            }
            offset += count;
        }
        return samples;
    }

    [Fact]
    public void Analyzer_LocksTempoWithOffbeatSubdivisions()
    {
        // Kick on every beat at 125 BPM plus softer eighth-note offbeats.
        // Integer-frame autocorrelation used to drift and report 83.4/62 BPM.
        int sampleRate = 44100;
        int seconds = 24;
        var samples = new float[sampleRate * seconds];
        double beat = 60.0 / 125.0;
        int clickLength = (int)(sampleRate * 0.045);
        for (int b = 0; b * beat < seconds; b++)
        {
            foreach (double offset in new[] { 0.0, beat * 0.5 })
            {
                double time = b * beat + offset;
                int start = (int)(time * sampleRate);
                double amplitude = offset == 0 ? 0.65 : 0.20;
                for (int i = 0; i < clickLength && start + i < samples.Length; i++)
                {
                    double env = Math.Exp(-i / (sampleRate * 0.010));
                    samples[start + i] += (float)(Math.Sin(2 * Math.PI * 180 * i / sampleRate) * env * amplitude);
                }
            }
        }
        var path = Path.Combine(TestSupport.NewTempDir("analysis-125"), "offbeat.wav");
        File.WriteAllBytes(path, new byte[64]);
        var analysis = new SongAnalyzer(_ => new BufferSource(samples, sampleRate, 1))
            .Analyze(path, "Offbeat", "Test");
        Assert.InRange(analysis.Bpm, 123.5, 126.5);
        Assert.True(analysis.BpmConfidence > 0.3, $"confidence {analysis.BpmConfidence}");
        Assert.All(analysis.BpmSegments, seg => Assert.InRange(seg.Bpm, 121.0, 129.0));
    }

    [Fact]
    public void Analyzer_DetectsTempoChangeSegments()
    {
        int sampleRate = 44100;
        int total = sampleRate * 24;
        var samples = new float[total];
        int clickLength = (int)(sampleRate * 0.04);
        void AddClick(int start, double amp)
        {
            for (int i = 0; i < clickLength && start + i < samples.Length; i++)
            {
                double env = Math.Exp(-i / (sampleRate * 0.009));
                samples[start + i] += (float)(Math.Sin(2 * Math.PI * 190 * i / sampleRate) * env * amp);
            }
        }
        for (double t = 0; t < 12.0; t += 60.0 / 100.0)
            AddClick((int)(t * sampleRate), 0.55);
        for (double t = 12.0; t < 24.0; t += 60.0 / 140.0)
            AddClick((int)(t * sampleRate), 0.55);

        var path = Path.Combine(TestSupport.NewTempDir("analysis-segments"), "change.wav");
        File.WriteAllBytes(path, new byte[64]);
        var analysis = new SongAnalyzer(_ => new BufferSource(samples, sampleRate, 1))
            .Analyze(path, "Change", "Test");
        Assert.True(analysis.BpmSegments.Count >= 3);
        Assert.Contains(analysis.BpmSegments, s => Math.Abs(s.Bpm - 100) < 4 && s.Confidence >= 0.2);
        Assert.Contains(analysis.BpmSegments, s => Math.Abs(s.Bpm - 140) < 5 && s.Confidence >= 0.2);
    }

    [Fact]
    public void Analyzer_DetectsRiserThatReturnsToNormalTempo()
    {
        int sampleRate = 44100;
        int seconds = 20;
        var samples = new float[sampleRate * seconds];
        int clickLength = (int)(sampleRate * 0.035);
        void AddClick(double time, double amp)
        {
            int start = (int)Math.Round(time * sampleRate);
            for (int i = 0; i < clickLength && start + i < samples.Length; i++)
            {
                double env = Math.Exp(-i / (sampleRate * 0.008));
                samples[start + i] += (float)(Math.Sin(2 * Math.PI * 200 * i / sampleRate) * env * amp);
            }
        }
        // Normal 120 BPM pulse before the riser.
        for (double t = 0; t < 9.0; t += 0.5) AddClick(t, 0.45);
        // Accelerating roll from 120 BPM toward 480 BPM over 3 seconds.
        double cursor = 9.0;
        while (cursor < 12.0)
        {
            AddClick(cursor, 0.55);
            double progress = Math.Clamp((cursor - 9.0) / 3.0, 0, 1);
            double interval = 0.5 + (0.125 - 0.5) * progress;
            cursor += interval;
        }
        // Return to the normal 120 BPM pulse after the riser.
        for (double t = 12.3; t < seconds; t += 0.5) AddClick(t, 0.45);

        var path = Path.Combine(TestSupport.NewTempDir("analysis-riser"), "riser.wav");
        File.WriteAllBytes(path, new byte[64]);
        var analysis = new SongAnalyzer(_ => new BufferSource(samples, sampleRate, 1))
            .Analyze(path, "Riser", "Test");

        Assert.NotEmpty(analysis.Risers);
        var riser = analysis.Risers[0];
        Assert.InRange(riser.StartSeconds, 8.3, 10.5);
        Assert.InRange(riser.PeakSeconds, 9.5, 12.2);
        Assert.InRange(riser.EndSeconds, 10.0, 13.2);
        Assert.True(riser.PeakSeconds >= riser.StartSeconds);
        Assert.True(riser.EndSeconds >= riser.PeakSeconds);
        Assert.True(riser.PeakBpm > riser.StartBpm * 1.5,
            $"peak {riser.PeakBpm} start {riser.StartBpm}");
        Assert.InRange(riser.EndBpm, 100, 140);
        Assert.True(riser.Confidence > 0.25);
    }

    [Fact]
    public void DropDetector_AccountsForTempoConfidenceAndSnapsToBeat()
    {
        const double hop = 0.02;
        const int frameCount = 800; // 16 s
        const int transition = 258; // 5.16 s, near but not on the 120 BPM grid
        var frames = BuildStepFrames(frameCount, transition,
            quietDb: -32, loudDb: -10);

        var highTempo = SongAnalyzer.DetectDrops(frames, hop, frameCount * hop,
            bpm: 120.0, beatOffset: 0.0, bpmConfidence: 0.85);
        Assert.NotEmpty(highTempo);
        var high = highTempo[0];
        Assert.Equal("drop", high.Type);
        Assert.InRange(high.Time, 4.95, 5.05); // snapped to the 5.0 s beat
        Assert.True(high.Confidence > 0.55, $"high confidence {high.Confidence}");

        var lowTempo = SongAnalyzer.DetectDrops(frames, hop, frameCount * hop,
            bpm: 120.0, beatOffset: 0.0, bpmConfidence: 0.15);
        Assert.NotEmpty(lowTempo);
        var low = lowTempo[0];
        Assert.True(low.Confidence < high.Confidence * 0.80,
            $"low {low.Confidence} should be clearly below high {high.Confidence}");
        // With unreliable tempo only a close beat snap is allowed.
        Assert.True(Math.Abs(low.Time - 5.0) > Math.Abs(high.Time - 5.0) - 0.01);

        // Extremely low confidence still allows an unmistakable drop, but
        // discounts it and suppresses weak/moderate candidates.
        var veryLow = SongAnalyzer.DetectDrops(frames, hop, frameCount * hop,
            bpm: 120.0, beatOffset: 0.0, bpmConfidence: 0.04);
        Assert.All(veryLow, d => Assert.True(d.Confidence < high.Confidence * 0.75));
    }

    [Fact]
    public void DropDetector_RejectsTransientsAndDownwardTransitions()
    {
        const double hop = 0.02;
        const int frameCount = 800;

        // A single short crash must not become a drop because it cannot keep
        // the post-window energy elevated.
        var transient = BuildFlatFrames(frameCount, rmsDb: -32);
        for (int i = 190; i < 195; i++)
        {
            transient[i].RmsDb = -4;
            transient[i].Low = 0.7;
            transient[i].Sub = 0.5;
            transient[i].Presence = 0.35;
            transient[i].High = 0.15;
        }
        var transientDrops = SongAnalyzer.DetectDrops(transient, hop,
            frameCount * hop, 120.0, 0.0, 0.85);
        Assert.DoesNotContain(transientDrops, d => d.Type == "drop");

        // Loud to quieter/brighter (e.g. chorus into verse) is not a drop.
        var downward = BuildFlatFrames(frameCount, rmsDb: -10);
        for (int i = 250; i < frameCount; i++)
        {
            downward[i].RmsDb = -24;
            downward[i].Low = 0.15;
            downward[i].Sub = 0.1;
            downward[i].Presence = 0.45;
            downward[i].High = 0.25;
        }
        var downwardDrops = SongAnalyzer.DetectDrops(downward, hop,
            frameCount * hop, 120.0, 0.0, 0.85);
        Assert.DoesNotContain(downwardDrops, d => d.Type == "drop");
    }

    [Fact]
    public void RiserDetector_AccountsForTempoConfidence()
    {
        const double hop = 0.01;
        const int frameCount = 2000; // 20 s
        var frames = BuildFlatFrames(frameCount, rmsDb: -20);
        foreach (var frame in frames) frame.Flux = 0;

        void AddPulse(double time, double strength = 12.0)
        {
            int index = (int)Math.Round(time / hop);
            if (index >= 0 && index < frames.Count)
                frames[index].Flux = strength;
        }

        for (double t = 0.0; t < 8.0; t += 0.5)
            AddPulse(t);
        double cursor = 8.0;
        while (cursor < 11.0)
        {
            AddPulse(cursor);
            double progress = Math.Min(Math.Max((cursor - 8.0) / 3.0, 0), 1);
            cursor += 0.5 + (0.11 - 0.5) * progress;
        }
        for (double t = 11.5; t < 19.5; t += 0.5)
            AddPulse(t);

        var highTempo = SongAnalyzer.DetectRisers(frames, hop, 20.0,
            baseBpm: 120.0, baseConfidence: 0.85);
        Assert.NotEmpty(highTempo);
        var riser = highTempo[0];
        Assert.InRange(riser.StartSeconds, 7.0, 9.5);
        Assert.InRange(riser.PeakSeconds, 10.0, 11.8);
        Assert.InRange(riser.EndSeconds, 10.7, 13.5);
        Assert.True(riser.Confidence > 0.30, $"confidence {riser.Confidence}");

        var lowTempo = SongAnalyzer.DetectRisers(frames, hop, 20.0,
            baseBpm: 120.0, baseConfidence: 0.10);
        if (lowTempo.Count > 0)
        {
            Assert.All(lowTempo, r =>
                Assert.True(r.Confidence < riser.Confidence * 0.80,
                    $"low {r.Confidence} vs high {riser.Confidence}"));
        }
    }

    private static List<SongAnalyzer.RawFrame> BuildFlatFrames(int count, double rmsDb)
    {
        var frames = new List<SongAnalyzer.RawFrame>(count);
        for (int i = 0; i < count; i++)
        {
            frames.Add(new SongAnalyzer.RawFrame
            {
                Index = i,
                RmsDb = rmsDb,
                Low = 0.5,
                Sub = 0.3,
                High = 0.05,
                Presence = 0.15,
                Flux = 0.2
            });
        }
        return frames;
    }

    private static List<SongAnalyzer.RawFrame> BuildStepFrames(
        int count, int transition, double quietDb, double loudDb)
    {
        var frames = new List<SongAnalyzer.RawFrame>(count);
        for (int i = 0; i < count; i++)
        {
            bool loud = i >= transition;
            frames.Add(new SongAnalyzer.RawFrame
            {
                Index = i,
                RmsDb = loud ? loudDb : quietDb,
                Low = loud ? 0.72 : 0.50,
                Sub = loud ? 0.46 : 0.30,
                High = loud ? 0.15 : 0.04,
                Presence = loud ? 0.35 : 0.10,
                Flux = loud ? 0.45 : 0.2
            });
        }
        return frames;
    }

    private static float[] BuildClickTrack(int seconds, double bpm, double dropAt)
    {
        int sampleRate = 44100;
        var samples = new float[sampleRate * seconds];
        int clickLength = (int)(sampleRate * 0.05);
        double interval = 60.0 / bpm;
        int clicks = (int)(seconds / interval);

        for (int click = 0; click < clicks; click++)
        {
            double time = click * interval;
            int start = (int)(time * sampleRate);
            double amplitude = time >= dropAt ? 0.75 : 0.08;
            for (int i = 0; i < clickLength && start + i < samples.Length; i++)
            {
                double envelope = Math.Exp(-i / (sampleRate * 0.012));
                samples[start + i] += (float)(Math.Sin(2 * Math.PI * 180 * i / sampleRate) * envelope * amplitude);
            }
        }

        return samples;
    }

    /// <summary>Finite decoded source used by the analyzer tests.</summary>
    private sealed class BufferSource : IAudioSource, ISampleProvider
    {
        private readonly float[] _samples;
        private int _position;

        public BufferSource(float[] samples, int sampleRate, int channels)
        {
            _samples = samples;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(sampleRate, channels);
        }

        public WaveFormat WaveFormat { get; }
        public TimeSpan TotalTime => TimeSpan.FromSeconds((double)_samples.Length / (WaveFormat.SampleRate * WaveFormat.Channels));
        public TimeSpan CurrentTime
        {
            get => TimeSpan.FromSeconds((double)_position / (WaveFormat.SampleRate * WaveFormat.Channels));
            set => _position = Math.Clamp((int)(value.TotalSeconds * WaveFormat.SampleRate * WaveFormat.Channels), 0, _samples.Length);
        }
        public long Length => _samples.Length * 4L;
        public long Position { get => _position * 4L; set => _position = (int)Math.Clamp(value / 4L, 0, _samples.Length); }
        public float Volume { get; set; } = 1f;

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

        public ISampleProvider ToSampleProvider() => this;
        public void Dispose() { }
    }
}
