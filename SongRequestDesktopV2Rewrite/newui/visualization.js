(function () {
  'use strict';

  // ── IPC ────────────────────────────────────────────────────────
  var requestId = 0;
  function postToHost(method, params) {
    var msg = JSON.stringify(Object.assign({ type: 'request', id: ++requestId, method: method }, params || {}));
    if (!SongRequestHost.sendToHost(msg)) console.error('Failed to send message: no host channel');
  }

  function handleIncoming(json) {
    try {
      const msg = JSON.parse(json);
      if (msg.type === 'event' && msg.eventName === 'audioSamples') {
        decodeFrame(msg.data);
      } else if (msg.type === 'event' && msg.eventName === 'equalizerUpdate') {
        setEqualizer(msg.data || {});
      } else if (msg.type === 'event' && msg.eventName === 'mobileThemeColors') {
        if (window.SongRequestTheme) window.SongRequestTheme.apply(msg.data || {}, 'vz', '#1d1b20', '#26232c');
        resize();
      } else if (msg.type === 'event' && msg.eventName === 'refresh') {
        // Android pauses JavaScript in a hidden web view. When this page becomes
        // visible again the canvas may still have the 1×1 size measured while it
        // was hidden, so re-measure and re-request the audio tap.
        resize();
        requestAnimationFrame(resize);
      }
    } catch (e) { console.error('Parse error:', e); }
  }
  // Register the host -> page handler. Photino exposes
  // window.external.receiveMessage(callback); it must be *called* (assigning to
  // it replaces Photino's shim, after which no host message is ever delivered).
  SongRequestHost.registerHostMessageHandler(handleIncoming);

  // ── State ──────────────────────────────────────────────────────
  let mode = 'RTA';
  let _samples = new Float32Array(0);   // interleaved, -1..1
  let _mono = new Float32Array(0);
  let _channels = 2;
  let _sampleRate = 44100;
  let _lastFrameTime = 0;
  let _analysisDirty = false;
  let _rafId = 0;
  let _eq = { enabled: false, preampDb: 0, preset: 'Flat', gains: [0,0,0,0,0,0,0,0,0,0] };

  function decodeFrame(evt) {
    if (!evt || !evt.data) return;
    try {
      const raw = atob(evt.data);
      const n = raw.length;
      const s = new Float32Array(n);
      for (let i = 0; i < n; i++) {
        let v = raw.charCodeAt(i);
        if (v > 127) v -= 256;
        s[i] = v / 127;
      }
      _samples = s;
      _channels = evt.channels > 0 ? evt.channels : 1;
      _sampleRate = evt.sampleRate || 44100;
      buildMono();
      _lastFrameTime = performance.now();
      _analysisDirty = true;
      scheduleRender();
    } catch (e) { /* ignore malformed frame */ }
  }

  function buildMono() {
    const ch = _channels;
    if (ch <= 1) { _mono = _samples; return; }
    const frames = Math.floor(_samples.length / ch);
    const m = new Float32Array(frames);
    for (let i = 0; i < frames; i++) {
      let sum = 0;
      for (let c = 0; c < ch; c++) sum += _samples[i * ch + c];
      m[i] = sum / ch;
    }
    _mono = m;
  }

  // ── Canvas ─────────────────────────────────────────────────────
  const canvas = document.getElementById('viz-canvas');
  const ctx = canvas.getContext('2d');
  const idleEl = document.getElementById('viz-idle');

  function resize() {
    const dpr = window.devicePixelRatio || 1;
    const rect = canvas.parentElement.getBoundingClientRect();
    const width = Math.max(1, Math.round(rect.width * dpr));
    const height = Math.max(1, Math.round(rect.height * dpr));
    if (canvas.width !== width || canvas.height !== height) {
      canvas.width = width;
      canvas.height = height;
    }
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  }
  window.addEventListener('resize', resize);
  window.addEventListener('orientationchange', () => setTimeout(resize, 80));
  if (window.visualViewport) window.visualViewport.addEventListener('resize', resize);
  // The stage page can be created while its tab is still hidden (notably in the
  // Android WebView). Without observing the element itself the canvas kept the
  // 1×1 size measured at load and stayed black; a window resize never fired.
  if (window.ResizeObserver) {
    try { new ResizeObserver(resize).observe(canvas.parentElement); } catch (e) { }
  }
  resize();

  // ── FFT / band helpers (pure, unit-tested in tests/js/vizmath.test.js) ──
  const viz = window.SongRequestViz;
  const fft = viz.fft;

  const BAR_COUNT = 64;
  const FFT_SIZE = 2048;
  // Reused FFT work buffers; allocating two 2048-float arrays per audio frame
  // produced megabytes of garbage per second while the window was open.
  const fftRe = new Float32Array(FFT_SIZE);
  const fftIm = new Float32Array(FFT_SIZE);
  // 1..(binCount-1) of a 2048-point FFT, log-spaced for the circular view.
  const bandEdges = viz.spectrumEdges(BAR_COUNT, FFT_SIZE / 2, 1, FFT_SIZE / 2 - 1);
  const smoothed = new Float32Array(BAR_COUNT);
  let autoGain = 1.0;

  function fillFft(samples) {
    const N = FFT_SIZE;
    const mono = samples;
    const start = Math.max(0, mono.length - N);
    for (let i = 0; i < N; i++) {
      const s = (start + i < mono.length) ? mono[start + i] : 0;
      const w = 0.5 - 0.5 * Math.cos(2 * Math.PI * i / (N - 1)); // Hann
      fftRe[i] = s * w;
      fftIm[i] = 0;
    }
    fft(fftRe, fftIm);
  }

  // ── RTA ────────────────────────────────────────────────────────
  // Third-octave analyser with a calibrated dBFS scale, peak hold and the live
  // equalizer curve overlaid, so the display shows what the EQ is doing.
  const RTA_BANDS = 30;
  const rtaTargets = new Float32Array(RTA_BANDS);
  const rtaLevels = new Float32Array(RTA_BANDS);
  const rtaPeaks = new Float32Array(RTA_BANDS);
  let _rtaEdges = null;
  let _rtaEdgeRate = 0;
  const EQ_FREQS = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000];

  function setEqualizer(data) {
    const bands = (data && data.bands) || [];
    _eq = {
      enabled: !!(data && data.enabled),
      preampDb: Number(data && data.preampDb) || 0,
      preset: (data && data.preset) || 'Flat',
      gains: EQ_FREQS.map(function (_, i) {
        const band = bands[i];
        return Number(band && band.gainDb) || 0;
      })
    };
    if (mode === 'RTA') _analysisDirty = true;
  }

  function computeSpectrum() {
    const N = FFT_SIZE;
    fillFft(_mono);

    const mag = viz.magnitudes(fftRe, fftIm, N / 2);
    // Log bands with fractional edges (no two bars share a bin) + a frequency tilt,
    // so the bass is not pinned at full scale while everything else sits near zero.
    const bands = viz.applyTilt(
      viz.bandsFromMagnitudes(mag, bandEdges), bandEdges, _sampleRate, N);

    let maxVal = 0.0001;
    for (let b = 0; b < BAR_COUNT; b++) if (bands[b] > maxVal) maxVal = bands[b];

    // Auto gain (decay towards 1)
    const targetGain = 0.6 / maxVal;
    autoGain = autoGain * 0.95 + targetGain * 0.05;
    if (autoGain > 40) autoGain = 40;
    if (autoGain < 1) autoGain = 1;

    for (let b = 0; b < BAR_COUNT; b++) {
      let v = bands[b] * autoGain;
      if (v > 1) v = 1;
      smoothed[b] = smoothed[b] * 0.7 + v * 0.3;
    }
    return mag;
  }

  function computeRta() {
    if (!_analysisDirty && _mono.length > 0) return;
    _analysisDirty = false;

    const N = FFT_SIZE;
    fillFft(_mono);
    const mag = viz.magnitudes(fftRe, fftIm, N / 2);
    if (!_rtaEdges || _rtaEdgeRate !== _sampleRate) {
      _rtaEdges = viz.octaveEdges(_sampleRate, N, 20, 20000, 3);
      _rtaEdgeRate = _sampleRate;
    }
    const levels = viz.bandLevels(mag, _rtaEdges);
    for (let b = 0; b < RTA_BANDS; b++) {
      const db = viz.dbFromLevel(b > 0 && b < levels.length ? levels[b] : 0);
      rtaTargets[b] = viz.dbToNormalized(db, -72, 0);
    }
  }

  function spectrumColor(mag) {
    // blue -> cyan -> magenta -> red
    const m = Math.max(0, Math.min(1, mag));
    let r, g, b;
    if (m < 0.5) { const t = m / 0.5; r = 91 + (79 - 91) * t; g = 141 + (240 - 141) * t; b = 239 + (255 - 239) * t; }
    else { const t = (m - 0.5) / 0.5; r = 79 + (255 - 79) * t; g = 240 + (70 - 240) * t; b = 255 + (130 - 255) * t; }
    return `rgb(${r|0},${g|0},${b|0})`;
  }

  // ── Renderers ──────────────────────────────────────────────────
  function rms(samples, offset, step) {
    let sum = 0, count = 0;
    for (let i = offset; i < samples.length; i += step) { sum += samples[i] * samples[i]; count++; }
    return count > 0 ? Math.sqrt(sum / count) : 0;
  }

  function rtaColor(band, level) {
    const t = RTA_BANDS > 1 ? band / (RTA_BANDS - 1) : 0;
    const hue = 196 + 148 * t;           // blue -> violet -> pink
    const light = 42 + level * 30;
    return 'hsl(' + hue.toFixed(1) + ', 88%, ' + light.toFixed(1) + '%)';
  }

  function eqResponseAt(hz) {
    if (!_eq.enabled) return 0;
    let sum = _eq.preampDb;
    for (let b = 0; b < EQ_FREQS.length; b++) {
      const octaves = Math.log(Math.max(hz, 10) / EQ_FREQS[b]) / Math.LN2;
      sum += _eq.gains[b] * Math.exp(-(octaves * octaves) / (2 * 0.8 * 0.8));
    }
    return sum;
  }

  function renderRta(w, h) {
    computeRta();

    const left = w >= 520 ? 46 : 8;
    const right = 10;
    const top = 18;
    const bottom = 22;
    const plotW = Math.max(10, w - left - right);
    const plotH = Math.max(10, h - top - bottom);

    // dB grid
    ctx.font = '10px system-ui, sans-serif';
    ctx.textAlign = 'right';
    ctx.textBaseline = 'middle';
    ctx.lineWidth = 1;
    for (let db = 0; db >= -66; db -= 12) {
      const y = top + (1 - viz.dbToNormalized(db, -72, 0)) * plotH;
      ctx.strokeStyle = db === 0 ? 'rgba(255,255,255,0.16)' : 'rgba(255,255,255,0.07)';
      ctx.beginPath(); ctx.moveTo(left, y); ctx.lineTo(left + plotW, y); ctx.stroke();
      if (w >= 520) {
        ctx.fillStyle = 'rgba(255,255,255,0.45)';
        ctx.fillText(db + ' dB', left - 6, y);
      }
    }

    const gap = Math.max(1, plotW / RTA_BANDS * 0.22);
    const barW = Math.max(2, plotW / RTA_BANDS - gap);

    for (let b = 0; b < RTA_BANDS; b++) {
      const target = rtaTargets[b];
      rtaLevels[b] = viz.smoothLevel(rtaLevels[b], target, 0.62, 0.16);
      let peak = rtaPeaks[b];
      if (rtaLevels[b] >= peak) peak = rtaLevels[b];
      else peak = Math.max(rtaLevels[b], peak - 0.0045);
      rtaPeaks[b] = peak;

      const x = left + b * (plotW / RTA_BANDS) + gap / 2;
      const barH = Math.max(1, rtaLevels[b] * plotH);
      const y = top + plotH - barH;

      // Solid per-band colour (a gradient per bar per frame was costly on phone
      // GPUs); the hue walks the spectrum so the meter stays colourful.
      ctx.fillStyle = rtaColor(b, 0.45 + rtaLevels[b] * 0.55);
      ctx.fillRect(x, y, barW, barH);

      // peak cap
      const peakY = top + plotH - Math.max(1, peak * plotH);
      ctx.fillStyle = 'rgba(255,255,255,0.72)';
      ctx.fillRect(x, peakY, barW, Math.max(1, h * 0.003));
    }

    // Equalizer curve (log-frequency, ±18 dB display range around the current preamp)
    const steps = Math.max(60, Math.round(plotW / 4));
    ctx.beginPath();
    for (let s = 0; s <= steps; s++) {
      const x = left + plotW * (s / steps);
      const hz = 20 * Math.pow(1000, s / steps); // 20 Hz .. 20 kHz
      const gain = eqResponseAt(hz);
      const y = Math.max(top + 4, Math.min(top + plotH - 4,
        top + plotH * 0.5 - (gain / 18) * (plotH * 0.42)));
      if (s === 0) ctx.moveTo(x, y);
      else ctx.lineTo(x, y);
    }
    ctx.strokeStyle = _eq.enabled ? 'rgba(255, 214, 120, 0.92)' : 'rgba(255,255,255,0.18)';
    ctx.lineWidth = 2;
    ctx.stroke();

    if (_eq.enabled) {
      ctx.fillStyle = 'rgba(255,255,255,0.85)';
      ctx.font = 'bold 11px system-ui, sans-serif';
      ctx.textAlign = 'left';
      ctx.textBaseline = 'top';
      ctx.fillText('EQ · ' + _eq.preset + (Math.abs(_eq.preampDb) > 0.05
        ? ' · pre ' + (_eq.preampDb > 0 ? '+' : '') + _eq.preampDb.toFixed(1) + ' dB' : ''),
        left + 8, top + 4);
    } else {
      ctx.fillStyle = 'rgba(255,255,255,0.35)';
      ctx.font = '11px system-ui, sans-serif';
      ctx.textAlign = 'left';
      ctx.textBaseline = 'top';
      ctx.fillText('EQ off', left + 8, top + 4);
    }

    // frequency labels
    ctx.fillStyle = 'rgba(255,255,255,0.35)';
    ctx.font = '9px system-ui, sans-serif';
    ctx.textAlign = 'center';
    ctx.textBaseline = 'top';
    const labels = [31, 125, 500, 2000, 8000, 16000];
    for (let i = 0; i < labels.length; i++) {
      const norm = Math.log(labels[i] / 20) / Math.log(1000);
      const x = left + plotW * norm;
      if (x > left + 8 && x < left + plotW - 8) {
        ctx.fillText(labels[i] >= 1000 ? (labels[i] / 1000) + 'k' : String(labels[i]), x, top + plotH + 4);
      }
    }
  }

  function renderWaveform(w, h) {
    const mono = _mono;
    // Leave a small inset so the 2 px stroke is never clipped by narrow phone
    // screens, and keep headroom above/below the waveform.
    const padX = Math.max(8, Math.min(18, w * 0.05));
    const plotW = Math.max(1, w - padX * 2);
    const centerY = h / 2;
    const amp = Math.max(1, Math.min(h * 0.42, h / 2 - 12));
    const clamp = (v) => Math.max(-1, Math.min(1, v));

    ctx.strokeStyle = 'rgba(120,120,120,0.3)';
    ctx.lineWidth = 1;
    ctx.beginPath(); ctx.moveTo(padX, centerY); ctx.lineTo(w - padX, centerY); ctx.stroke();

    if (mono.length === 0) return;

    ctx.strokeStyle = '#5b8def';
    ctx.lineWidth = 2;
    ctx.lineJoin = 'round';
    ctx.lineCap = 'round';
    ctx.beginPath();

    if (mono.length >= plotW) {
      // More samples than columns: draw the min/max envelope of each column so the
      // shape stays readable instead of aliasing into noise.
      const columns = Math.max(1, Math.round(plotW));
      const per = mono.length / columns;
      for (let col = 0; col < columns; col++) {
        const x = padX + (columns <= 1 ? 0 : (col / (columns - 1)) * plotW);
        const from = Math.floor(col * per);
        const to = Math.min(mono.length, Math.max(from + 1, Math.floor((col + 1) * per)));
        let lo = 1, hi = -1;
        for (let i = from; i < to; i++) {
          const v = clamp(mono[i]);
          if (v < lo) lo = v;
          if (v > hi) hi = v;
        }
        if (lo > hi) { lo = 0; hi = 0; }
        ctx.moveTo(x, centerY - hi * amp);
        ctx.lineTo(x, centerY - lo * amp);
      }
    } else {
      // Fewer samples than columns: stretch the buffer across the whole width
      // (the old code stopped at the buffer length and drew only half of it).
      const columns = Math.max(2, Math.round(plotW));
      for (let col = 0; col < columns; col++) {
        const x = padX + (col / (columns - 1)) * plotW;
        const v = clamp(viz.sampleAt(mono, viz.sampleIndexForColumn(col, columns, mono.length)));
        const y = centerY - v * amp;
        if (col === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
      }
    }

    ctx.stroke();
    ctx.lineCap = 'butt';
  }

  function renderCircular(w, h) {
    computeSpectrum();
    const cx = w / 2, cy = h / 2;
    const radius = Math.min(w, h) * 0.3;
    ctx.fillStyle = '#5b8def';
    ctx.beginPath();
    ctx.arc(cx, cy, radius * 0.3, 0, Math.PI * 2);
    ctx.fill();

    const angleStep = (Math.PI * 2) / BAR_COUNT;
    ctx.lineWidth = 3;
    ctx.lineCap = 'round';
    for (let i = 0; i < BAR_COUNT; i++) {
      const mag = smoothed[i];
      const angle = i * angleStep;
      const x1 = cx + Math.cos(angle) * radius;
      const y1 = cy + Math.sin(angle) * radius;
      const x2 = cx + Math.cos(angle) * (radius + mag * radius * 2);
      const y2 = cy + Math.sin(angle) * (radius + mag * radius * 2);
      ctx.strokeStyle = spectrumColor(mag);
      ctx.beginPath(); ctx.moveTo(x1, y1); ctx.lineTo(x2, y2); ctx.stroke();
    }
  }

  function renderVU(w, h) {
    const ch = _channels;
    const left = rms(_samples, 0, ch >= 2 ? 2 : 1);
    const right = ch >= 2 ? rms(_samples, 1, 2) : left;
    const ldb = 20 * Math.log10(Math.max(left, 0.00001));
    const rdb = 20 * Math.log10(Math.max(right, 0.00001));
    const lLevel = Math.max(0, (ldb + 60) / 60);
    const rLevel = Math.max(0, (rdb + 60) / 60);

    const sidePad = Math.max(10, Math.min(24, w * 0.04));
    const labelW = 24;
    const meterH = Math.max(32, Math.min(62, h * 0.14));
    const spacing = Math.max(18, Math.round(meterH * 0.55));
    const blockH = meterH * 2 + spacing;
    const top = Math.max(sidePad, (h - blockH) / 2);
    const dotR = Math.max(7, Math.min(12, meterH * 0.2));
    const dotGap = 14;
    const meterX = sidePad + labelW;
    const rightReserve = dotR * 2 + dotGap + sidePad;
    const meterW = Math.max(24, Math.min(w - meterX - rightReserve, 480));
    const meterY1 = top;
    const meterY2 = top + meterH + spacing;

    drawMeter(meterX, meterY1, meterW, meterH, lLevel, 'L');
    drawMeter(meterX, meterY2, meterW, meterH, rLevel, 'R');
    drawPeak(meterX + meterW + dotGap + dotR, meterY1 + meterH / 2, left, dotR);
    drawPeak(meterX + meterW + dotGap + dotR, meterY2 + meterH / 2, right, dotR);
  }

  function drawMeter(x, y, w, h, level, label) {
    ctx.fillStyle = '#1e1e1e';
    roundRect(x, y, w, h, 8); ctx.fill();
    const bw = w * level;
    if (bw > 0) {
      const grad = ctx.createLinearGradient(x, 0, x + w, 0);
      grad.addColorStop(0, '#4caf50');
      grad.addColorStop(0.7, '#ffc107');
      grad.addColorStop(1, '#e74c3c');
      ctx.fillStyle = grad;
      roundRect(x, y, bw, h, 8); ctx.fill();
    }
    ctx.fillStyle = '#fff';
    ctx.textBaseline = 'middle';
    ctx.font = 'bold ' + Math.max(12, Math.min(18, Math.round(h * 0.36))) + 'px Segoe UI, sans-serif';
    ctx.textAlign = 'right';
    ctx.fillText(label, x - 9, y + h / 2);
    ctx.textAlign = 'center';
    ctx.font = 'bold ' + Math.max(11, Math.min(14, Math.round(h * 0.28))) + 'px Segoe UI, sans-serif';
    ctx.fillText(Math.round(level * 100) + '%', x + w / 2, y + h / 2);
    ctx.textAlign = 'left';
    ctx.textBaseline = 'alphabetic';
  }

  function drawPeak(x, y, level, radius) {
    const r = radius || 12;
    ctx.fillStyle = level > 0.9 ? '#e74c3c' : level > 0.7 ? '#ffc107' : '#4caf50';
    ctx.globalAlpha = Math.min(1, level * 2);
    ctx.beginPath(); ctx.arc(x, y, r, 0, Math.PI * 2); ctx.fill();
    ctx.globalAlpha = 1;
  }

  const particles = [];
  function renderParticles(w, h) {
    const energy = rms(_mono, 0, 1);
    if (energy > 0.1 && particles.length < 200) {
      const spawn = Math.min(12, Math.floor(energy * 10) + 1);
      for (let i = 0; i < spawn; i++) {
        particles.push({
          x: w / 2 + (Math.random() - 0.5) * 100,
          y: h / 2 + (Math.random() - 0.5) * 100,
          vx: (Math.random() - 0.5) * energy * 50,
          vy: (Math.random() - 0.5) * energy * 50,
          size: Math.random() * 8 + 2,
          life: 1.0,
          hue: Math.random() * 360
        });
      }
    }
    for (let i = particles.length - 1; i >= 0; i--) {
      const p = particles[i];
      p.x += p.vx; p.y += p.vy;
      p.vx *= 0.98; p.vy *= 0.98;
      p.life -= 0.012;
      if (p.life <= 0 || p.x < -20 || p.x > w + 20 || p.y < -20 || p.y > h + 20) { particles.splice(i, 1); continue; }
      ctx.globalAlpha = Math.max(0, p.life);
      ctx.fillStyle = `hsl(${p.hue}, 80%, 60%)`;
      ctx.beginPath(); ctx.arc(p.x, p.y, p.size, 0, Math.PI * 2); ctx.fill();
    }
    ctx.globalAlpha = 1;
  }

  function roundRect(x, y, w, h, r) {
    r = Math.min(r, w / 2, h / 2);
    ctx.beginPath();
    ctx.moveTo(x + r, y);
    ctx.arcTo(x + w, y, x + w, y + h, r);
    ctx.arcTo(x + w, y + h, x, y + h, r);
    ctx.arcTo(x, y + h, x, y, r);
    ctx.arcTo(x, y, x + w, y, r);
    ctx.closePath();
  }

  // ── Main loop ──────────────────────────────────────────────────
  // The loop only runs while audio frames are arriving and the page is visible;
  // it stops after 400 ms without audio and restarts from decodeFrame() or a
  // visibility change instead of waking up forever at 60 fps.
  function scheduleRender() {
    if (_rafId || document.hidden) return;
    _rafId = requestAnimationFrame(render);
  }

  function render() {
    _rafId = 0;
    if (document.hidden) return;
    const w = canvas.clientWidth, h = canvas.clientHeight;
    const dpr = window.devicePixelRatio || 1;
    if (w > 0 && h > 0 &&
        (canvas.width !== Math.round(w * dpr) || canvas.height !== Math.round(h * dpr))) {
      resize();
    }
    if (w <= 0 || h <= 0) return;

    ctx.clearRect(0, 0, w, h);

    const idle = performance.now() - _lastFrameTime > 400;
    const idleDisplay = idle ? 'flex' : 'none';
    if (idleEl.style.display !== idleDisplay) idleEl.style.display = idleDisplay;
    if (idle) return;

    switch (mode) {
      case 'RTA': renderRta(w, h); break;
      case 'Waveform': renderWaveform(w, h); break;
      case 'Circular': renderCircular(w, h); break;
      case 'VUMeter': renderVU(w, h); break;
      case 'Particles': renderParticles(w, h); break;
    }
    scheduleRender();
  }
  scheduleRender();

  // ── UI ─────────────────────────────────────────────────────────
  document.querySelectorAll('.viz-mode').forEach(btn => {
    btn.addEventListener('click', () => {
      document.querySelectorAll('.viz-mode').forEach(b => {
        b.classList.remove('active');
        b.setAttribute('aria-pressed', 'false');
      });
      btn.classList.add('active');
      btn.setAttribute('aria-pressed', 'true');
      mode = btn.dataset.mode;
      particles.length = 0;
    });
  });
  document.querySelectorAll('.viz-mode').forEach(btn => {
    btn.setAttribute('aria-pressed', btn.classList.contains('active') ? 'true' : 'false');
  });

  // Fullscreen is applied to the *native* window by the host: the DOM Fullscreen API
  // needs the embedder to handle WebKit's enter-fullscreen request, which Photino does
  // not do — so `document.documentElement.requestFullscreen()` silently rejects here.
  let _fullscreen = false;
  const fullscreenBtn = document.getElementById('viz-fullscreen');

  function setFullscreenIcon(on) {
    if (!fullscreenBtn) return;
    fullscreenBtn.innerHTML = on ? '<i class="fas fa-compress"></i>' : '<i class="fas fa-expand"></i>';
    fullscreenBtn.title = on ? 'Exit fullscreen' : 'Fullscreen';
  }

  function applyFullscreen(on) {
    _fullscreen = !!on;
    postToHost('setFullscreen', { window: 'visualization', enabled: _fullscreen });
    setFullscreenIcon(_fullscreen);
  }

  if (fullscreenBtn) {
    fullscreenBtn.addEventListener('click', () => applyFullscreen(!_fullscreen));
  }

  const closeBtn = document.getElementById('viz-close');
  if (closeBtn) {
    closeBtn.addEventListener('click', () => postToHost('closeVisualization', {}));
  }

  // Esc leaves fullscreen (the native window has no title bar to do it for us).
  document.addEventListener('keydown', (e) => {
    if (e.key === 'Escape' && _fullscreen) applyFullscreen(false);
  });

  setFullscreenIcon(false);

  // Handshake: the host starts the audio tap only after the page is really ready.
  // On mobile the page may be constructed while hidden, so the first frame can be
  // missed; announcing again on visibility changes re-arms the stream.
  function announceReady() {
    resize();
    requestAnimationFrame(resize);
    scheduleRender();
    postToHost('visualizationReady', {});
  }
  window.addEventListener('load', announceReady);
  document.addEventListener('visibilitychange', () => {
    if (!document.hidden) announceReady();
  });
  setTimeout(announceReady, 0);
})();
