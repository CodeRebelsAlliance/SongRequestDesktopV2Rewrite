// Pure math for the audio visualization (newui/visualization.js).
//
// Kept dependency-free and DOM-free so `node --test tests/js` can cover it: the three
// bugs that made the bars look wrong were all in here (log bands built from *floored*
// edges, no frequency tilt, and a waveform mapping that stopped halfway across).
(function (global) {
  'use strict';

  // ── FFT (iterative radix-2, in place) ─────────────────────────────────────
  function fft(re, im) {
    const n = re.length;
    for (let i = 1, j = 0; i < n; i++) {
      let bit = n >> 1;
      for (; j & bit; bit >>= 1) j ^= bit;
      j ^= bit;
      if (i < j) {
        let t = re[i]; re[i] = re[j]; re[j] = t;
        t = im[i]; im[i] = im[j]; im[j] = t;
      }
    }
    for (let len = 2; len <= n; len <<= 1) {
      const ang = -2 * Math.PI / len;
      const wr = Math.cos(ang), wi = Math.sin(ang);
      for (let i = 0; i < n; i += len) {
        let cwr = 1, cwi = 0;
        for (let j = 0; j < len / 2; j++) {
          const ur = re[i + j], ui = im[i + j];
          const vr = re[i + j + len / 2] * cwr - im[i + j + len / 2] * cwi;
          const vi = re[i + j + len / 2] * cwi + im[i + j + len / 2] * cwr;
          re[i + j] = ur + vr; im[i + j] = ui + vi;
          re[i + j + len / 2] = ur - vr; im[i + j + len / 2] = ui - vi;
          const nwr = cwr * wr - cwi * wi;
          cwi = cwr * wi + cwi * wr;
          cwr = nwr;
        }
      }
    }
  }

  // Magnitude of the (already transformed) spectrum, normalised by the window size.
  function magnitudes(re, im, binCount) {
    const half = binCount == null ? re.length / 2 : binCount;
    const mag = new Float64Array(half);
    for (let k = 0; k < half; k++) mag[k] = Math.sqrt(re[k] * re[k] + im[k] * im[k]) / re.length;
    return mag;
  }

  /**
   * Log-spaced *fractional* band edges over the usable bins.
   *
   * The edges are deliberately not floored: with integer edges (and 64 bars over 256
   * bins) `floor(binCount^(b/64))` stays at 1 for the first eight bars, so bars 1-8
   * all showed bin 1, the next four showed bin 2, and so on — the bars came out in
   * groups of identical values. Fractional edges give every bar its own slice, with
   * sub-bin bands interpolated.
   */
  function spectrumEdges(barCount, binCount, minBin, maxBin) {
    const lo = Math.max(0.5, minBin == null ? 1 : minBin);
    const hi = Math.max(lo + 1, maxBin == null ? binCount - 1 : maxBin);
    const edges = new Float64Array(barCount + 1);
    for (let b = 0; b <= barCount; b++) {
      edges[b] = lo * Math.pow(hi / lo, b / barCount);
    }
    edges[barCount] = hi + 1;   // the last bar always reaches the top bin
    return edges;
  }

  /** Magnitude at a fractional bin index (linear interpolation between bins). */
  function magnitudeAt(mag, index) {
    if (mag.length === 0) return 0;
    if (index <= 0) return mag[0];
    if (index >= mag.length - 1) return mag[mag.length - 1];
    const i0 = Math.floor(index);
    const f = index - i0;
    return mag[i0] + (mag[i0 + 1] - mag[i0]) * f;
  }

  /**
   * Average magnitude per band, sampled across the (interpolated) spectrum.
   *
   * The lowest log bands are narrower than one FFT bin; averaging the integer bins
   * they overlap would return the *same* bin for several bars in a row (that is the
   * "first 8 bars are identical, then 4, then 3…" bug). Sampling the interpolated
   * spectrum instead gives every bar its own value.
   */
  function bandsFromMagnitudes(mag, edges) {
    const barCount = edges.length - 1;
    const bands = new Float64Array(barCount);
    for (let b = 0; b < barCount; b++) {
      const lo = edges[b], hi = edges[b + 1];
      const span = hi - lo;
      const samples = Math.max(3, Math.min(96, Math.ceil(span * 4)));
      let sum = 0;
      for (let s = 0; s < samples; s++) {
        const t = (s + 0.5) / samples;
        sum += magnitudeAt(mag, lo + span * t);
      }
      bands[b] = sum / samples;
    }
    return bands;
  }

  function bandCenterHz(edges, index, sampleRate, fftSize) {
    const hzPerBin = (sampleRate || 44100) / (fftSize || 512);
    return ((edges[index] + edges[index + 1]) / 2) * hzPerBin;
  }

  /**
   * Frequency tilt.
   *
   * Music carries most of its energy at the bottom (roughly 1/f in amplitude), so raw
   * bands leave the bass bars pinned at full scale while everything else stays near
   * zero — the bass looked "almost always max". Lifting each band by
   * (f / ref)^exponent counters that: 0.75 is a three-quarter slope, which makes a
   * typical music spectrum come out close to flat, so the mids and highs get real
   * range instead of being crushed into the bottom few pixels. The auto-gain then
   * normalises to whatever is loudest.
   */
  function applyTilt(bands, edges, sampleRate, fftSize, exponent, refHz) {
    const exp = exponent == null ? 0.75 : exponent;
    const ref = refHz == null ? 200 : refHz;
    const out = new Float64Array(bands.length);
    for (let b = 0; b < bands.length; b++) {
      const hz = Math.max(bandCenterHz(edges, b, sampleRate, fftSize), 20);
      out[b] = bands[b] * Math.pow(hz / ref, exp);
    }
    return out;
  }

  /**
   * Fractional sample position for a canvas column, spanning the *whole* buffer across
   * the whole width.
   *
   * The old waveform walk used `step = max(1, floor(len / width))` and stopped at the
   * end of the buffer, so with a 512-sample frame on a ~1000px canvas it drew 512px and
   * then broke out of the loop — the trace covered only half the view.
   */
  function sampleIndexForColumn(column, width, sampleCount) {
    if (sampleCount <= 0) return 0;
    if (width <= 1 || sampleCount === 1) return 0;
    const x = Math.min(Math.max(column, 0), width - 1) / (width - 1);
    return x * (sampleCount - 1);
  }

  /** Linear interpolation between samples. */
  function sampleAt(samples, index) {
    if (samples.length === 0) return 0;
    const i0 = Math.max(0, Math.min(samples.length - 1, Math.floor(index)));
    const i1 = Math.min(samples.length - 1, i0 + 1);
    const f = Math.max(0, Math.min(1, index - i0));
    return samples[i0] + (samples[i1] - samples[i0]) * f;
  }

  // ── RTA (third-octave) helpers ────────────────────────────────────────────
  // A real-time analyser shows calibrated levels on a dB axis, not just a
  // normalised bar graph. Edges are fractional FFT bins so low third-octave
  // bands (which are narrower than one bin) still get distinct values.

  /** Third-octave band edges from minHz..maxHz (ISO centres 25 Hz..16 kHz). */
  function octaveEdges(sampleRate, fftSize, minHz, maxHz, bandsPerOctave) {
    const rate = sampleRate > 0 ? sampleRate : 44100;
    const size = fftSize > 0 ? fftSize : 2048;
    const perOctave = bandsPerOctave == null ? 3 : bandsPerOctave;
    const lo = Math.max(10, minHz == null ? 25 : minHz);
    const hi = Math.max(lo * 2, maxHz == null ? 16000 : maxHz);
    const hzPerBin = rate / size;
    const count = Math.max(1, Math.round(Math.log2(hi / lo) * perOctave));
    const edges = new Float64Array(count + 1);
    for (let i = 0; i <= count; i++) {
      const hz = lo * Math.pow(2, i / perOctave);
      edges[i] = hz / hzPerBin;
    }
    return edges;
  }

  /**
   * RMS level per band from FFT magnitudes. The 4× factor corrects the Hann
   * window's coherent gain so a full-scale sine reads near 0 dBFS.
   */
  function bandLevels(mag, edges) {
    const bands = new Float64Array(Math.max(0, edges.length - 1));
    for (let b = 0; b < bands.length; b++) {
      const lo = edges[b], hi = edges[b + 1];
      const span = Math.max(0.5, hi - lo);
      const samples = Math.max(3, Math.min(48, Math.ceil(span * 3)));
      let power = 0;
      for (let s = 0; s < samples; s++) {
        const m = magnitudeAt(mag, lo + span * ((s + 0.5) / samples));
        power += m * m;
      }
      bands[b] = Math.sqrt(power / samples) * 4.0;
    }
    return bands;
  }

  function dbFromLevel(level) {
    return 20 * Math.log10(Math.max(level, 1e-7));
  }

  /** Maps dBFS to 0..1 on a floor..ceil scale (default -72..0 dBFS). */
  function dbToNormalized(db, floorDb, ceilDb) {
    const floor = floorDb == null ? -72 : floorDb;
    const ceil = ceilDb == null ? 0 : ceilDb;
    return Math.max(0, Math.min(1, (db - floor) / (ceil - floor)));
  }

  /** Attack/release smoothing for meters (attack is fast, release slow). */
  function smoothLevel(previous, target, attack, release) {
    const a = attack == null ? 0.55 : attack;
    const r = release == null ? 0.12 : release;
    const k = target > previous ? a : r;
    return previous + (target - previous) * k;
  }

  const api = {
    fft: fft,
    magnitudes: magnitudes,
    spectrumEdges: spectrumEdges,
    bandsFromMagnitudes: bandsFromMagnitudes,
    magnitudeAt: magnitudeAt,
    bandCenterHz: bandCenterHz,
    applyTilt: applyTilt,
    sampleIndexForColumn: sampleIndexForColumn,
    sampleAt: sampleAt,
    octaveEdges: octaveEdges,
    bandLevels: bandLevels,
    dbFromLevel: dbFromLevel,
    dbToNormalized: dbToNormalized,
    smoothLevel: smoothLevel,
  };

  global.SongRequestViz = api;
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
})(typeof window !== 'undefined' ? window : globalThis);
