// Advanced audio UI: equalizer, sleep timer and song analysis.
//
// Shared by the desktop player (musicplayer.html) and the touch player
// (mobilemusic.html). It talks to the host through the same JSON bridge as the
// rest of the UI, so desktop (Photino) and mobile (HybridWebView) run exactly the
// same features. The panel is a centered modal on desktop and a Material bottom
// sheet when the document is marked data-shell="mobile".
(function (global) {
  'use strict';

  var requestId = 0;
  var pending = {};
  var state = {
    equalizer: null,
    sleep: null,
    analysis: null,
    analysisTarget: null,
    analysisProgress: null,
    analysisLoading: false,
    analysisTab: 'overview',
    analysisBeatFilter: 'all',
    view: null,
    sleepTimerHandle: null,
    currentSongPath: '',
    progressAnalysis: null,
    analyses: {},
    autoAnalyzeSongs: true,
    karaokeMode: false,
    analysisPending: false,
    analysisPendingProgress: 0,
    analysisPendingSince: 0,
    karaokeGenerating: false,
    karaokeProgress: 0,
    karaokeStage: '',
    karaokeError: '',
    karaokeTitle: '',
    karaokeClearTimer: null
  };
  var dom = null;

  function isMobile() {
    try {
      return global.document && global.document.documentElement &&
        global.document.documentElement.getAttribute('data-shell') === 'mobile';
    } catch (e) { return false; }
  }

  function host() {
    return global.SongRequestHost;
  }

  function send(message) {
    var bridge = host();
    if (!bridge) return false;
    return bridge.sendToHost(JSON.stringify(message));
  }

  function request(method, params, timeoutMs) {
    return new Promise(function (resolve, reject) {
      var id = 'ad-' + (++requestId);
      var timeout = timeoutMs || 20000;
      var timer = setTimeout(function () {
        delete pending[id];
        reject(new Error('Timed out: ' + method));
      }, timeout);

      pending[id] = {
        resolve: function (value) { clearTimeout(timer); resolve(value); },
        reject: function (error) { clearTimeout(timer); reject(error); }
      };

      var message = { type: 'request', id: id, method: method };
      if (params) for (var key in params) message[key] = params[key];
      if (!send(message)) {
        clearTimeout(timer);
        delete pending[id];
        reject(new Error('No host bridge'));
      }
    });
  }

  function registerHandler() {
    var bridge = host();
    if (!bridge) return;
    bridge.registerHostMessageHandler(function (raw) {
      var message;
      try { message = JSON.parse(raw); } catch (e) { return; }

      if (message.type === 'response') {
        var entry = pending[message.id];
        if (!entry) return;
        delete pending[message.id];
        if (message.result && message.result.error && message.result.success === false) {
          entry.reject(new Error(message.result.error));
        } else {
          entry.resolve(message.result);
        }
        return;
      }

      if (message.type !== 'event') return;
      var data = message.data || {};
      switch (message.eventName) {
        case 'equalizerUpdate':
          state.equalizer = data;
          if (state.view === 'equalizer') render();
          break;
        case 'sleepTimerUpdate':
          state.sleep = data;
          updateSleepPill();
          if (state.view === 'sleep') render();
          break;
        case 'songAnalysisProgress':
          state.analysisProgress = data;
          if (samePath(data.songPath, state.currentSongPath)) {
            state.analysisPending = true;
            state.analysisPendingProgress = Number(data.progress) || 0;
            state.analysisPendingSince = state.analysisPendingSince || Date.now();
            updateAnalysisPendingUi();
          }
          if (state.view === 'analysis') renderProgress();
          break;
        case 'songAnalysisUpdate':
          cacheAnalysis(data);
          if (state.view === 'analysis' && panelAnalysisMatches(data)) {
            state.analysis = data;
            state.analysisLoading = false;
            state.analysisProgress = null;
            render();
          }
          break;
        case 'nowPlayingUpdate':
          handleNowPlaying(data);
          break;
        case 'songAnalysisUnavailable':
          if (!data.songPath || samePath(data.songPath, state.currentSongPath)) {
            state.analysisPending = false;
            state.analysisPendingProgress = 0;
            state.analysisPendingSince = 0;
            updateAnalysisPendingUi();
          }
          break;
        case 'karaokeModeChanged':
          applyKaraokeMode(data.enabled === true);
          break;
        case 'karaokeGenerationProgress':
          handleKaraokeGeneration(data);
          break;
        case 'refresh':
          refreshStates();
          break;
      }
    });
  }

  function pathKey(value) {
    return String(value || '').replace(/\\/g, '/').toLowerCase();
  }

  function samePath(a, b) {
    var ka = pathKey(a);
    var kb = pathKey(b);
    if (!ka || !kb) return false;
    if (ka === kb) return true;

    // Desktop downloads can be stored as relative paths such as
    // "data/downloadedvideos/id.mp3", while analysis events contain the
    // absolute path. Mobile additionally uses the "~/" data-root prefix.
    var a2 = ka.replace(/^~\//, '').replace(/^\.\//, '');
    var b2 = kb.replace(/^~\//, '').replace(/^\.\//, '');
    if (a2 === b2) return true;
    var aAbs = ka.charAt(0) === '/';
    var bAbs = kb.charAt(0) === '/';
    if (aAbs !== bAbs) {
      return a2.endsWith('/' + b2) || b2.endsWith('/' + a2);
    }
    return false;
  }

  function panelAnalysisMatches(data) {
    if (!data) return false;
    var target = state.analysisTarget;
    if (!target) return true;
    if (target.songId) return true; // the panel requested this song explicitly
    return !target.songPath || samePath(target.songPath, data.songPath);
  }

  function cacheAnalysis(data) {
    if (!data || !data.songPath) return;
    state.analyses[pathKey(data.songPath)] = data;
    if (samePath(state.currentSongPath, data.songPath)) {
      if (state.currentSongPath) state.analyses[pathKey(state.currentSongPath)] = data;
      state.progressAnalysis = data;
      state.analysisPending = false;
      state.analysisPendingProgress = 1;
      renderTrackMarkers();
      updateBpmBadge();
      updateAnalysisPendingUi();
      decorateLyrics();
    }
  }

  function handleNowPlaying(data) {
    var path = data.currentSongPath || data.songPath || '';
    var changed = pathKey(path) !== pathKey(state.currentSongPath);
    if (changed) {
      state.currentSongPath = path;
      state.progressAnalysis = path ? (state.analyses[pathKey(path)] || null) : null;
      if (state.progressAnalysis) {
        state.analysisPending = false;
      } else if (path && state.autoAnalyzeSongs !== false) {
        startAnalysisPending();
      } else {
        clearAnalysisPending();
      }
      renderTrackMarkers();
      updateBpmBadge();
      if (path) {
        // Fetch a cached analysis (or the one auto-analysis just produced) for
        // this track so the chapters appear without opening the panel.
        request('getSongAnalysis', { songPath: path }).then(function (result) {
          if (result && result.songPath) cacheAnalysis(result);
        }).catch(function () { });
      }
    }
    updateBpmBadge();
    updateAnalysisPendingUi();
    decorateLyrics();
  }

  function startAnalysisPending() {
    state.analysisPending = true;
    state.analysisPendingProgress = 0;
    state.analysisPendingSince = Date.now();
    updateAnalysisPendingUi();
  }

  function clearAnalysisPending() {
    state.analysisPending = false;
    state.analysisPendingProgress = 0;
    state.analysisPendingSince = 0;
    updateAnalysisPendingUi();
  }

  function applyKaraokeMode(enabled) {
    var changed = state.karaokeMode !== !!enabled;
    state.karaokeMode = !!enabled;
    if (global.SongRequestKaraoke) global.SongRequestKaraoke.setEnabled(!!enabled);
    if (changed && state.karaokeMode) {
      // Re-request lyrics so the host can attach word timings derived from the
      // now-current analysis (the initial lyrics may have arrived before it).
      request('requestLyrics').catch(function () { });
    }
  }

  function refreshStates() {
    request('getSettings').then(function (cfg) {
      state.autoAnalyzeSongs = !cfg || cfg.autoAnalyzeSongs !== false;
      applyKaraokeMode(cfg && cfg.karaokeMode === true);
      if (state.autoAnalyzeSongs && state.currentSongPath && !state.progressAnalysis) {
        startAnalysisPending();
      } else if (!state.autoAnalyzeSongs) {
        clearAnalysisPending();
      }
    }).catch(function () { });

    request('getEqualizer').then(function (eq) {
      state.equalizer = eq;
      if (state.view === 'equalizer') render();
    }).catch(function () { });

    request('getSleepTimer').then(function (sleep) {
      state.sleep = sleep;
      updateSleepPill();
      if (state.view === 'sleep') render();
    }).catch(function () { });

    if (state.analysisTarget && state.view === 'analysis') {
      request('getSongAnalysis', state.analysisTarget).then(function (result) {
        if (result && result.songPath) {
          state.analysis = result;
          state.analysisLoading = false;
          cacheAnalysis(result);
          render();
        }
      }).catch(function () { });
    }

    if (state.currentSongPath) {
      request('getSongAnalysis', { songPath: state.currentSongPath }).then(function (result) {
        if (result && result.songPath) cacheAnalysis(result);
      }).catch(function () { });
    } else {
      request('getSongAnalysis', {}).then(function (result) {
        if (result && result.songPath) {
          state.currentSongPath = result.songPath;
          state.progressAnalysis = result;
          state.analyses[pathKey(result.songPath)] = result;
          renderTrackMarkers();
          updateBpmBadge();
        }
      }).catch(function () { });
    }
  }

  // ── Formatting helpers (exported for tests) ────────────────────────────
  function pad(n) { return (n < 10 ? '0' : '') + n; }

  function formatRemaining(seconds) {
    seconds = Math.max(0, Math.round(Number(seconds) || 0));
    var h = Math.floor(seconds / 3600);
    var m = Math.floor((seconds % 3600) / 60);
    var s = seconds % 60;
    return h > 0 ? h + ':' + pad(m) + ':' + pad(s) : m + ':' + pad(s);
  }

  function formatMinutes(seconds) {
    seconds = Math.max(0, Math.round(Number(seconds) || 0));
    if (seconds >= 3600) {
      var h = Math.floor(seconds / 3600);
      var m = Math.round((seconds % 3600) / 60);
      return h + ' h' + (m > 0 ? ' ' + m + ' min' : '');
    }
    return Math.max(1, Math.round(seconds / 60)) + ' min';
  }

  function esc(value) {
    return String(value == null ? '' : value)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
  }

  // ── DOM scaffolding ────────────────────────────────────────────────────
  function ensureDom() {
    if (dom) return dom;
    var doc = global.document;
    if (!doc) return null;

    var overlay = doc.getElementById('ad-overlay');
    if (!overlay) {
      overlay = doc.createElement('div');
      overlay.id = 'ad-overlay';
      overlay.className = 'ad-overlay';
      overlay.hidden = true;
      overlay.innerHTML =
        '<div id="ad-panel" class="ad-panel" role="dialog" aria-modal="true">' +
          '<div class="ad-handle"></div>' +
          '<header class="ad-head">' +
            '<div class="ad-head-title"><i id="ad-head-icon" class="fas fa-sliders"></i><span id="ad-head-text">Audio</span></div>' +
            '<button id="ad-close" class="ad-close" aria-label="Close"><i class="fas fa-times"></i></button>' +
          '</header>' +
          '<div id="ad-body" class="ad-body"></div>' +
        '</div>';
      doc.body.appendChild(overlay);
      overlay.addEventListener('click', function (event) {
        if (event.target === overlay) close();
      });
      overlay.querySelector('#ad-close').addEventListener('click', close);
    }

    var toast = doc.getElementById('ad-toast');
    if (!toast) {
      toast = doc.createElement('div');
      toast.id = 'ad-toast';
      toast.className = 'ad-toast';
      toast.hidden = true;
      doc.body.appendChild(toast);
    }

    dom = {
      overlay: overlay,
      panel: overlay.querySelector('#ad-panel'),
      icon: overlay.querySelector('#ad-head-icon'),
      title: overlay.querySelector('#ad-head-text'),
      body: overlay.querySelector('#ad-body'),
      toast: toast
    };
    return dom;
  }

  function open(view) {
    if (!ensureDom()) return;
    state.view = view;
    dom.overlay.hidden = false;
    global.requestAnimationFrame(function () { dom.overlay.classList.add('is-open'); });
    render();
    refreshStates();
  }

  function close() {
    if (!dom) return;
    stopSleepTicker();
    dom.overlay.classList.remove('is-open');
    setTimeout(function () {
      if (!dom.overlay.classList.contains('is-open')) dom.overlay.hidden = true;
    }, 220);
    state.view = null;
  }

  function toast(message, isError) {
    if (!ensureDom()) return;
    dom.toast.textContent = message;
    dom.toast.className = 'ad-toast' + (isError ? ' is-error' : '');
    dom.toast.hidden = false;
    clearTimeout(toast._timer);
    toast._timer = setTimeout(function () { dom.toast.hidden = true; }, 2600);
  }

  function setTitle(icon, text) {
    if (!dom) return;
    dom.icon.className = 'fas ' + icon;
    dom.title.textContent = text;
  }

  // ── Render dispatch ────────────────────────────────────────────────────
  function render() {
    if (!dom) return;
    if (dom.panel) dom.panel.classList.toggle('is-analysis', state.view === 'analysis');
    if (state.view === 'equalizer') renderEqualizer();
    else if (state.view === 'sleep') renderSleep();
    else if (state.view === 'analysis') renderAnalysis();
  }

  // ── Equalizer ──────────────────────────────────────────────────────────
  function renderEqualizer() {
    setTitle('fa-sliders', 'Equalizer');
    var eq = state.equalizer;
    if (!eq) {
      dom.body.innerHTML = '<div class="ad-empty"><i class="fas fa-circle-notch fa-spin"></i> Loading equalizer…</div>';
      return;
    }

    var presets = eq.presets || [];
    var selected = eq.preset || 'Flat';
    var options = presets.map(function (preset) {
      return '<option value="' + esc(preset.name) + '"' + (preset.name === selected ? ' selected' : '') + '>' +
        esc(preset.name) + (preset.builtIn ? '' : ' (user)') + '</option>';
    }).join('');

    var bands = (eq.bands || []).map(function (band) {
      return '<div class="ad-band" data-index="' + band.index + '">' +
        '<div class="ad-band-value" id="ad-band-value-' + band.index + '">' + formatGain(band.gainDb) + '</div>' +
        '<input class="ad-band-slider" data-index="' + band.index + '" type="range" min="-12" max="12" step="1" value="' + band.gainDb + '" aria-label="' + esc(band.label) + ' Hz">' +
        '<div class="ad-band-label">' + esc(band.label) + '</div>' +
      '</div>';
    }).join('');

    dom.body.innerHTML =
      '<div class="ad-eq-top">' +
        '<label class="ad-switch"><input id="ad-eq-enabled" type="checkbox"' + (eq.enabled ? ' checked' : '') + '><span class="ad-switch-track"></span><span class="ad-switch-label">' + (eq.enabled ? 'On' : 'Off') + '</span></label>' +
        '<div class="ad-field ad-preset-field"><label for="ad-eq-preset">Preset</label>' +
          '<select id="ad-eq-preset">' + options + '</select></div>' +
        '<button id="ad-eq-reset" class="ad-btn ad-quiet" title="Reset equalizer"><i class="fas fa-rotate-left"></i></button>' +
      '</div>' +
      '<div class="ad-eq-graph-wrap"><canvas id="ad-eq-graph" class="ad-graph ad-eq-graph"></canvas>' +
        '<div class="ad-eq-hint">Drag a band to shape the curve. Changes apply live.</div></div>' +
      '<div class="ad-bands">' + bands + '</div>' +
      '<div class="ad-row">' +
        '<div class="ad-field ad-preamp"><label for="ad-eq-preamp">Pre-amp <span id="ad-eq-preamp-value">' + formatGain(eq.preampDb) + '</span></label>' +
          '<input id="ad-eq-preamp" type="range" min="-12" max="12" step="1" value="' + eq.preampDb + '"></div>' +
      '</div>' +
      '<div class="ad-save-row">' +
        '<input id="ad-eq-preset-name" class="ad-input" maxlength="48" placeholder="Save current curve as…">' +
        '<button id="ad-eq-save" class="ad-btn"><i class="fas fa-floppy-disk"></i> Save</button>' +
        (isUserPreset(presets, selected)
          ? '<button id="ad-eq-delete" class="ad-btn ad-danger" title="Delete preset"><i class="fas fa-trash"></i></button>'
          : '') +
      '</div>';

    wireEqualizer(eq);
    drawEqualizerGraph(eq);
  }

  function isUserPreset(presets, name) {
    for (var i = 0; i < presets.length; i++) {
      if (presets[i].name === name && !presets[i].builtIn) return true;
    }
    return false;
  }

  function formatGain(value) {
    var n = Number(value) || 0;
    return (n > 0 ? '+' : '') + n.toFixed(0) + ' dB';
  }

  function wireEqualizer(eq) {
    var enabled = global.document.getElementById('ad-eq-enabled');
    if (enabled) enabled.addEventListener('change', function () {
      request('setEqualizerEnabled', { enabled: this.checked }).then(function (next) {
        state.equalizer = next; render();
      }).catch(function (e) { toast(e.message, true); });
    });

    var preset = global.document.getElementById('ad-eq-preset');
    if (preset) preset.addEventListener('change', function () {
      request('setEqualizerPreset', { preset: this.value }).then(function (next) {
        state.equalizer = next; render();
      }).catch(function (e) { toast(e.message, true); });
    });

    var reset = global.document.getElementById('ad-eq-reset');
    if (reset) reset.addEventListener('click', function () {
      request('resetEqualizer', {}).then(function (next) {
        state.equalizer = next; render(); toast('Equalizer reset');
      }).catch(function (e) { toast(e.message, true); });
    });

    var sliders = dom.body.querySelectorAll('.ad-band-slider');
    for (var i = 0; i < sliders.length; i++) {
      (function (slider) {
        slider.addEventListener('input', function () {
          var index = parseInt(slider.dataset.index, 10);
          var value = parseFloat(slider.value);
          var label = global.document.getElementById('ad-band-value-' + index);
          if (label) label.textContent = formatGain(value);
          var band = (state.equalizer.bands || []).filter(function (b) { return b.index === index; })[0];
          if (band) band.gainDb = value;
          drawEqualizerGraph(state.equalizer);
        });
        slider.addEventListener('change', function () {
          request('setEqualizerBand', {
            index: parseInt(slider.dataset.index, 10),
            gainDb: parseFloat(slider.value)
          }).then(function (next) {
            state.equalizer = next;
            var sel = global.document.getElementById('ad-eq-preset');
            if (sel) sel.value = next.preset;
          }).catch(function (e) { toast(e.message, true); });
        });
      })(sliders[i]);
    }

    var preamp = global.document.getElementById('ad-eq-preamp');
    if (preamp) {
      preamp.addEventListener('input', function () {
        var label = global.document.getElementById('ad-eq-preamp-value');
        if (label) label.textContent = formatGain(parseFloat(preamp.value));
      });
      preamp.addEventListener('change', function () {
        request('setEqualizer', { preampDb: parseFloat(preamp.value) }).then(function (next) {
          state.equalizer = next;
        }).catch(function (e) { toast(e.message, true); });
      });
    }

    var save = global.document.getElementById('ad-eq-save');
    if (save) save.addEventListener('click', function () {
      var input = global.document.getElementById('ad-eq-preset-name');
      var name = input ? input.value.trim() : '';
      if (!name) { toast('Enter a preset name', true); return; }
      request('saveEqualizerPreset', { name: name }).then(function (next) {
        state.equalizer = next; render(); toast('Preset saved');
      }).catch(function (e) { toast(e.message, true); });
    });

    var del = global.document.getElementById('ad-eq-delete');
    if (del) del.addEventListener('click', function () {
      var sel = global.document.getElementById('ad-eq-preset');
      var name = sel ? sel.value : '';
      if (!name) return;
      request('deleteEqualizerPreset', { name: name }).then(function (next) {
        state.equalizer = next; render(); toast('Preset deleted');
      }).catch(function (e) { toast(e.message, true); });
    });
  }

  function drawEqualizerGraph(eq) {
    var canvas = global.document.getElementById('ad-eq-graph');
    if (!canvas) return;

    var dpr = global.devicePixelRatio || 1;
    var rect = canvas.getBoundingClientRect();
    var width = Math.max(240, Math.round((rect.width || 520) * dpr));
    var height = Math.max(120, Math.round((rect.height || 150) * dpr));
    if (canvas.width !== width) canvas.width = width;
    if (canvas.height !== height) canvas.height = height;

    var ctx = canvas.getContext('2d');
    var w = width / dpr, h = height / dpr;
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    ctx.clearRect(0, 0, w, h);

    var styles = getComputedStyle(global.document.documentElement);
    var accent = styles.getPropertyValue('--ad-accent').trim() || '#d0bcff';
    var grid = styles.getPropertyValue('--ad-grid').trim() || 'rgba(255,255,255,0.10)';
    var text = styles.getPropertyValue('--ad-muted').trim() || 'rgba(255,255,255,0.55)';

    // dB grid.
    ctx.strokeStyle = grid;
    ctx.lineWidth = 1;
    for (var db = -12; db <= 12; db += 6) {
      var y = h / 2 - (db / 12) * (h / 2 - 12);
      ctx.beginPath(); ctx.moveTo(0, y); ctx.lineTo(w, y); ctx.stroke();
      ctx.fillStyle = text;
      ctx.font = '10px system-ui, sans-serif';
      ctx.textAlign = 'left';
      ctx.fillText((db > 0 ? '+' : '') + db, 4, y - 3);
    }

    var gains = (eq.bands || []).map(function (b) { return Number(b.gainDb) || 0; });
    if (gains.length === 0) return;

    // Approximate the response of the biquad cascade as a smooth curve over the
    // log frequency axis. This is a UI sketch, not the DSP coefficient engine.
    var points = [];
    var count = Math.max(80, Math.round(w / 3));
    for (var i = 0; i <= count; i++) {
      var t = i / count;
      var hz = 20 * Math.pow(1000, t); // 20 Hz .. 20 kHz
      var sum = 0;
      for (var b = 0; b < gains.length; b++) {
        var centre = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000][b] || 1000;
        var octaves = Math.log(hz / centre) / Math.LN2;
        sum += gains[b] * Math.exp(-(octaves * octaves) / (2 * 0.75 * 0.75));
      }
      var py = h / 2 - (sum / 12) * (h / 2 - 12);
      points.push([t * w, Math.max(3, Math.min(h - 3, py))]);
    }

    ctx.beginPath();
    ctx.moveTo(points[0][0], h / 2);
    for (var p = 0; p < points.length; p++) ctx.lineTo(points[p][0], points[p][1]);
    ctx.lineTo(points[points.length - 1][0], h / 2);
    ctx.closePath();
    var gradient = ctx.createLinearGradient(0, 0, 0, h);
    gradient.addColorStop(0, hexToRgba(accent, 0.36));
    gradient.addColorStop(1, hexToRgba(accent, 0.03));
    ctx.fillStyle = gradient;
    ctx.fill();

    ctx.beginPath();
    for (var q = 0; q < points.length; q++) {
      if (q === 0) ctx.moveTo(points[q][0], points[q][1]);
      else ctx.lineTo(points[q][0], points[q][1]);
    }
    ctx.strokeStyle = accent;
    ctx.lineWidth = 2.5;
    ctx.lineJoin = 'round';
    ctx.stroke();

    // Band handles on the curve.
    for (var k = 0; k < gains.length; k++) {
      var centreHz = [31, 62, 125, 250, 500, 1000, 2000, 4000, 8000, 16000][k];
      var x = Math.log(centreHz / 20) / Math.log(1000) * w;
      var y = h / 2 - (gains[k] / 12) * (h / 2 - 12);
      ctx.beginPath();
      ctx.arc(x, Math.max(3, Math.min(h - 3, y)), 3.5, 0, Math.PI * 2);
      ctx.fillStyle = accent;
      ctx.fill();
    }
  }

  function hexToRgba(hex, alpha) {
    var value = String(hex || '').trim();
    var m = /^#?([0-9a-f]{6})$/i.exec(value);
    if (!m) return 'rgba(208,188,255,' + alpha + ')';
    var n = parseInt(m[1], 16);
    return 'rgba(' + ((n >> 16) & 255) + ',' + ((n >> 8) & 255) + ',' + (n & 255) + ',' + alpha + ')';
  }

  // ── Sleep timer ────────────────────────────────────────────────────────
  function renderSleep() {
    setTitle('fa-moon', 'Sleep timer');
    var sleep = state.sleep;

    if (!sleep) {
      dom.body.innerHTML = '<div class="ad-empty"><i class="fas fa-circle-notch fa-spin"></i> Loading timer…</div>';
      return;
    }

    var active = !!sleep.isActive;
    var remaining = sleep.remainingSeconds || 0;
    var phaseText = sleep.phase === 'fading' ? 'Fading out'
      : sleep.phase === 'finishing-track' ? 'Finishing the last song'
      : 'Music stops in';

    var durationButtons = [15, 30, 45, 60, 90, 120].map(function (minutes) {
      return '<button class="ad-chip" data-sleep-minutes="' + minutes + '">' + minutes + ' min</button>';
    }).join('');

    var activeHtml = active
      ? '<div class="ad-sleep-active">' +
          '<div class="ad-sleep-phase">' + esc(phaseText) + '</div>' +
          '<div class="ad-sleep-time" id="ad-sleep-time">' + formatRemaining(remaining) + '</div>' +
          '<div class="ad-sleep-progress"><span id="ad-sleep-progress-fill" style="width:' + sleepProgress(sleep) + '%"></span></div>' +
          '<div class="ad-row ad-sleep-actions">' +
            '<button class="ad-chip" data-sleep-extend="5">+5 min</button>' +
            '<button class="ad-chip" data-sleep-extend="15">+15 min</button>' +
            '<button class="ad-btn ad-danger" data-sleep-cancel><i class="fas fa-stop"></i> Cancel</button>' +
          '</div>' +
        '</div>'
      : '<div class="ad-empty ad-sleep-idle"><i class="fas fa-moon"></i><div>No sleep timer running</div>' +
        '<small>Choose how long music should keep playing.</small></div>';

    var fadeOptions = [0, 5, 10, 15, 30, 60].map(function (seconds) {
      return '<option value="' + seconds + '"' + (sleep.fadeOutSeconds === seconds ? ' selected' : '') + '>' +
        (seconds === 0 ? 'No fade' : seconds + ' seconds') + '</option>';
    }).join('');

    dom.body.innerHTML =
      activeHtml +
      '<div class="ad-section-title">' + (active ? 'Start over' : 'Start timer') + '</div>' +
      '<div class="ad-chip-grid">' + durationButtons + '</div>' +
      '<div class="ad-row ad-custom-timer">' +
        '<input id="ad-sleep-custom" class="ad-input" type="number" min="1" max="600" step="1" placeholder="Custom minutes">' +
        '<button id="ad-sleep-start-custom" class="ad-btn"><i class="fas fa-play"></i> Start</button>' +
      '</div>' +
      '<div class="ad-section-title">Options</div>' +
      '<div class="ad-row ad-field"><label for="ad-sleep-fade">Fade out</label><select id="ad-sleep-fade">' + fadeOptions + '</select></div>' +
      '<label class="ad-check"><input id="ad-sleep-last-song" type="checkbox"' + (sleep.playLastSongToEnd ? ' checked' : '') + '>' +
        '<span>Play the last song to the end<small>Do not cut the current track off; fade over its final seconds.</small></span></label>';

    wireSleep(sleep);
    startSleepTicker();
  }

  function sleepProgress(sleep) {
    var total = Number(sleep.durationSeconds) || 0;
    var remaining = Number(sleep.remainingSeconds) || 0;
    if (total <= 0) return 0;
    return Math.max(0, Math.min(100, remaining / total * 100));
  }

  function wireSleep(sleep) {
    var chips = dom.body.querySelectorAll('[data-sleep-minutes]');
    for (var i = 0; i < chips.length; i++) {
      (function (chip) {
        chip.addEventListener('click', function () {
          startSleep(parseInt(chip.dataset.sleepMinutes, 10));
        });
      })(chips[i]);
    }

    var extendButtons = dom.body.querySelectorAll('[data-sleep-extend]');
    for (var e = 0; e < extendButtons.length; e++) {
      (function (button) {
        button.addEventListener('click', function () {
          request('extendSleepTimer', { minutes: parseInt(button.dataset.sleepExtend, 10) })
            .then(function (next) { state.sleep = next; render(); })
            .catch(function (err) { toast(err.message, true); });
        });
      })(extendButtons[e]);
    }

    var cancel = dom.body.querySelector('[data-sleep-cancel]');
    if (cancel) cancel.addEventListener('click', function () {
      request('cancelSleepTimer', {}).then(function (next) {
        state.sleep = next; render(); updateSleepPill(); toast('Sleep timer cancelled');
      }).catch(function (err) { toast(err.message, true); });
    });

    var startCustom = global.document.getElementById('ad-sleep-start-custom');
    if (startCustom) startCustom.addEventListener('click', function () {
      var input = global.document.getElementById('ad-sleep-custom');
      var minutes = input ? parseFloat(input.value) : 0;
      if (!isFinite(minutes) || minutes <= 0) { toast('Enter minutes', true); return; }
      startSleep(minutes);
    });

    var fade = global.document.getElementById('ad-sleep-fade');
    if (fade) fade.addEventListener('change', function () {
      request('setSleepTimerOptions', { fadeOutSeconds: parseFloat(this.value) })
        .then(function (next) { state.sleep = next; })
        .catch(function (err) { toast(err.message, true); });
    });

    var lastSong = global.document.getElementById('ad-sleep-last-song');
    if (lastSong) lastSong.addEventListener('change', function () {
      request('setSleepTimerOptions', { playLastSongToEnd: this.checked })
        .then(function (next) { state.sleep = next; })
        .catch(function (err) { toast(err.message, true); });
    });
  }

  function startSleep(minutes) {
    var fade = global.document.getElementById('ad-sleep-fade');
    var lastSong = global.document.getElementById('ad-sleep-last-song');
    request('startSleepTimer', {
      minutes: minutes,
      fadeOutSeconds: fade ? parseFloat(fade.value) : (state.sleep ? state.sleep.fadeOutSeconds : 10),
      playLastSongToEnd: lastSong ? lastSong.checked : (state.sleep ? state.sleep.playLastSongToEnd : true)
    }).then(function (next) {
      state.sleep = next;
      render();
      updateSleepPill();
      toast('Sleep timer set for ' + formatMinutes(minutes * 60));
    }).catch(function (err) { toast(err.message, true); });
  }

  function stopSleepTicker() {
    if (!state.sleepTimerHandle) return;
    clearInterval(state.sleepTimerHandle);
    state.sleepTimerHandle = null;
  }

  function startSleepTicker() {
    stopSleepTicker();
    if (!state.sleep || !state.sleep.isActive || !state.sleep.endsAtUtc) return;
    state.sleepTimerHandle = setInterval(function () {
      if (state.view !== 'sleep' || !state.sleep || !state.sleep.isActive || !state.sleep.endsAtUtc) {
        stopSleepTicker();
        return;
      }
      var remaining = (new Date(state.sleep.endsAtUtc).getTime() - Date.now()) / 1000;
      state.sleep.remainingSeconds = Math.max(0, remaining);
      updateSleepPill();
      var time = global.document.getElementById('ad-sleep-time');
      if (time) time.textContent = formatRemaining(remaining);
      var fill = global.document.getElementById('ad-sleep-progress-fill');
      if (fill) fill.style.width = sleepProgress(state.sleep) + '%';
    }, 1000);
  }

  function ensureSleepPill() {
    var doc = global.document;
    if (!doc || doc.getElementById('ad-sleep-pill')) return doc ? doc.getElementById('ad-sleep-pill') : null;

    var pill = doc.createElement('button');
    pill.id = 'ad-sleep-pill';
    pill.hidden = true;
    pill.innerHTML = '<i class="fas fa-moon"></i><span id="ad-sleep-pill-text">0:00</span>';
    pill.addEventListener('click', function () { open('sleep'); });

    if (isMobile()) {
      pill.className = 'mm-pill-btn ad-sleep-pill';
      var top = doc.querySelector('.mm-player-top');
      if (top) top.appendChild(pill);
      else doc.body.appendChild(pill);
    } else {
      pill.className = 'top-btn ad-sleep-pill';
      pill.title = 'Sleep timer';
      // The desktop top bar stays visible in collapsed and expanded playback.
      var actions = doc.getElementById('top-actions');
      var settings = doc.getElementById('btn-settings');
      if (actions) {
        if (settings) actions.insertBefore(pill, settings);
        else actions.appendChild(pill);
      } else {
        var right = doc.getElementById('player-bar-right');
        if (right) right.insertBefore(pill, right.firstChild);
        else doc.body.appendChild(pill);
      }
    }
    return pill;
  }

  function updateSleepPill() {
    var pill = ensureSleepPill();
    var doc = global.document;
    var toolbar = doc ? doc.getElementById('btn-sleep-timer') : null;
    if (!pill) return;
    var sleep = state.sleep;
    if (sleep && sleep.isActive) ensureMaintenanceTicker();
    if (!sleep || !sleep.isActive) {
      pill.hidden = true;
      if (toolbar) {
        toolbar.classList.remove('is-active');
        toolbar.classList.remove('ad-timer-running');
        toolbar.title = 'Sleep timer';
      }
      return;
    }

    var remaining = sleep.remainingSeconds;
    if (sleep.endsAtUtc) {
      remaining = (new Date(sleep.endsAtUtc).getTime() - Date.now()) / 1000;
      if (remaining < 0) remaining = 0;
    }
    var text = pill.querySelector('#ad-sleep-pill-text');
    if (text) text.textContent = formatRemaining(remaining);
    pill.hidden = false;
    pill.classList.toggle('is-fading', sleep.phase === 'fading');
    pill.classList.toggle('is-finishing', sleep.phase === 'finishing-track');
    pill.title = sleep.phase === 'finishing-track'
      ? 'Sleep timer: finishing the last song'
      : 'Sleep timer: ' + formatRemaining(remaining) + ' left (click to edit)';
    if (toolbar) {
      toolbar.classList.add('is-active', 'ad-timer-running');
      toolbar.title = pill.title;
    }
  }

  // ── Song analysis ──────────────────────────────────────────────────────
  function asNumber(value) {
    if (value === null || value === undefined || value === '') return null;
    var n = Number(value);
    return isFinite(n) ? n : null;
  }

  function fmtNum(value, digits, suffix) {
    var n = asNumber(value);
    if (n === null) return '—';
    return n.toFixed(digits == null ? 2 : digits) + (suffix || '');
  }

  function fmtInt(value, suffix) {
    var n = asNumber(value);
    if (n === null) return '—';
    return Math.round(n) + (suffix || '');
  }

  function fmtPercent(value, digits) {
    var n = asNumber(value);
    if (n === null) return '—';
    return (n * 100).toFixed(digits == null ? 0 : digits) + '%';
  }

  function fmtBool(value) {
    if (value === true) return 'true';
    if (value === false) return 'false';
    return '—';
  }

  function analysisLoudness(analysis) {
    var n = asNumber(analysis.loudnessLufs);
    if (n === null) n = asNumber(analysis.integratedLoudnessLufs);
    return n;
  }

  function formatAnalysisDate(value) {
    if (!value) return '—';
    var d = new Date(value);
    if (!isFinite(d.getTime())) return String(value);
    return d.toLocaleString(undefined, {
      year: 'numeric', month: '2-digit', day: '2-digit',
      hour: '2-digit', minute: '2-digit', second: '2-digit'
    });
  }

  function shortAnalysisPath(value) {
    var text = String(value || '');
    var parts = text.split(/[\\/]/).filter(Boolean);
    if (parts.length <= 2) return text;
    return '…/' + parts.slice(-2).join('/');
  }

  function partColor(type) {
    switch (String(type || '').toLowerCase()) {
      case 'intro': return '#8d8d99';
      case 'verse': return '#5b8def';
      case 'pre-chorus': return '#ffc107';
      case 'chorus': return '#c084fc';
      case 'bridge': return '#2dd4bf';
      case 'outro': return '#8d8d99';
      default: return '#8d8d99';
    }
  }

  function statCard(label, value, sub, key) {
    return '<div class="ad-stat"><div class="ad-stat-label">' + esc(label) +
      (key ? '<code>' + esc(key) + '</code>' : '') + '</div>' +
      '<div class="ad-stat-value">' + esc(value) + '</div>' +
      '<div class="ad-stat-sub">' + esc(sub || '') + '</div></div>';
  }

  function formatTimestamp(seconds) {
    seconds = Math.max(0, Number(seconds) || 0);
    var m = Math.floor(seconds / 60);
    var s = Math.floor(seconds % 60);
    return m + ':' + (s < 10 ? '0' : '') + s;
  }

  function analysisBadge(icon, text, key, tone) {
    return '<span class="ad-analysis-badge is-' + (tone || 'muted') + '" title="' + esc(key) + '">' +
      '<i class="fas ' + icon + '"></i><span>' + esc(text) + '</span>' +
      '<code>' + esc(key) + '</code></span>';
  }

  function renderAnalysisBadges(analysis) {
    var badges = [];
    badges.push(analysisBadge('fa-code-branch', 'v' + (analysis.algorithmVersion || '?'), 'algorithmVersion', 'accent'));
    badges.push(analysisBadge('fa-wave-square',
      analysis.hasBeatAnalysis ? 'Rich beat analysis' : 'Legacy beat analysis',
      'hasBeatAnalysis', analysis.hasBeatAnalysis ? 'good' : 'warn'));
    badges.push(analysisBadge('fa-drum',
      analysis.hasConstantBeat ? 'Constant beat' : 'No constant beat',
      'hasConstantBeat', analysis.hasConstantBeat ? 'good' : 'muted'));
    if (analysis.isLowConfidence) {
      badges.push(analysisBadge('fa-triangle-exclamation', 'Low tempo confidence', 'isLowConfidence', 'warn'));
    }
    if (analysis.lyricsUsedForParts) {
      badges.push(analysisBadge('fa-music', 'Lyrics refined parts', 'lyricsUsedForParts', 'good'));
    } else {
      badges.push(analysisBadge('fa-music', 'Audio-only parts', 'lyricsUsedForParts', 'muted'));
    }
    if (analysis.analyzedUtc) {
      badges.push(analysisBadge('fa-clock', formatAnalysisDate(analysis.analyzedUtc), 'analyzedUtc', 'muted'));
    }
    return badges.join('');
  }

  function analysisKv(label, value, key, sub, tone, wide) {
    var cls = 'ad-kv' + (wide ? ' is-wide' : '') + (tone ? ' is-' + tone : '');
    return '<div class="' + cls + '">' +
      '<div class="ad-kv-head"><span>' + esc(label) + '</span>' +
      (key ? '<code>' + esc(key) + '</code>' : '') + '</div>' +
      '<div class="ad-kv-value">' + esc(value == null || value === '' ? '—' : value) + '</div>' +
      (sub ? '<div class="ad-kv-sub">' + esc(sub) + '</div>' : '') +
      '</div>';
  }

  function analysisMeter(label, value, max, display, key, color) {
    var n = asNumber(value);
    var fraction = n === null ? 0 : Math.max(0, Math.min(1, n / (max || 1)));
    return '<div class="ad-meter" title="' + esc(key) + '">' +
      '<div class="ad-meter-head">' +
        '<span class="ad-meter-label">' + esc(label) + ' <code>' + esc(key) + '</code></span>' +
        '<strong class="ad-meter-value">' + esc(display) + '</strong>' +
      '</div>' +
      '<div class="ad-meter-track"><span class="ad-meter-fill" style="width:' +
        (fraction * 100).toFixed(1) + '%;--meter-color:' + color + '"></span></div>' +
      '</div>';
  }

  function miniMetric(label, value, max) {
    var pct = '';
    if (max != null) {
      var n = asNumber(value);
      var f = n === null ? 0 : Math.max(0, Math.min(1, n / max));
      pct = ' style="--fill:' + (f * 100).toFixed(1) + '%"';
    }
    return '<div class="ad-mini-metric"' + pct + '><span>' + esc(label) + '</span>' +
      '<strong>' + esc(value == null ? '—' : value) + '</strong></div>';
  }

  function renderRhythmProfile(analysis) {
    var beats = analysis.beats || [];
    var isolated = 0;
    for (var i = 0; i < beats.length; i++) if (beats[i].isolated === true) isolated++;
    var noteMax = Math.max(10, Math.ceil(Number(analysis.noteRate) || 0));
    var fastMax = Math.max(6, Math.ceil(Number(analysis.fastNoteRate) || 0));
    return '<div class="ad-panel-card">' +
      '<div class="ad-card-head"><div><div class="ad-card-title">Live rhythm profile</div>' +
      '<div class="ad-card-sub">Root-level metrics sent to QLC++ for scene and movement selection</div></div>' +
      '<span class="ad-card-chip"><i class="fas fa-drum"></i>' + beats.length + ' beats · ' + isolated + ' isolated</span></div>' +
      '<div class="ad-meter-grid">' +
        analysisMeter('Energy', analysis.energy, 1, fmtNum(analysis.energy, 3), 'energy', '#60a5fa') +
        analysisMeter('Speed', analysis.speed, 1, fmtNum(analysis.speed, 3), 'speed', '#c084fc') +
        analysisMeter('Beat strength', analysis.beatStrength, 1, fmtNum(analysis.beatStrength, 3), 'beatStrength', '#f59e0b') +
        analysisMeter('Beat regularity', analysis.beatRegularity, 1, fmtNum(analysis.beatRegularity, 3), 'beatRegularity', '#2dd4bf') +
        analysisMeter('Note rate', analysis.noteRate, noteMax, fmtNum(analysis.noteRate, 2) + ' /s', 'noteRate', '#34d399') +
        analysisMeter('Fast note rate', analysis.fastNoteRate, fastMax, fmtNum(analysis.fastNoteRate, 2) + ' /s', 'fastNoteRate', '#fb7185') +
      '</div>' +
      '<div class="ad-kv-grid ad-kv-grid-compact">' +
        analysisKv('Has beat analysis', fmtBool(analysis.hasBeatAnalysis), 'hasBeatAnalysis', '',
          analysis.hasBeatAnalysis ? 'good' : 'warn') +
        analysisKv('Has constant beat', fmtBool(analysis.hasConstantBeat), 'hasConstantBeat', '',
          analysis.hasConstantBeat ? 'good' : 'muted') +
        analysisKv('Beat offset', fmtNum(analysis.beatOffsetSeconds, 3) + ' s', 'beatOffsetSeconds', formatTimestamp(analysis.beatOffsetSeconds)) +
        analysisKv('Beat events', beats.length, 'beats.length', isolated + ' isolated') +
      '</div>' +
    '</div>';
  }

  function analysisTabs(analysis) {
    return [
      { id: 'overview', label: 'Overview', icon: 'fa-gauge-high' },
      { id: 'sections', label: 'Sections', icon: 'fa-layer-group', count: (analysis.parts || []).length },
      { id: 'rhythm', label: 'Rhythm & Beats', icon: 'fa-drum', count: (analysis.beats || []).length },
      { id: 'timeline', label: 'Timeline', icon: 'fa-wave-square', count: (analysis.timeline || []).length },
      { id: 'quality', label: 'Quality', icon: 'fa-award' },
      { id: 'raw', label: 'Raw JSON', icon: 'fa-code' }
    ];
  }

  function renderAnalysis() {
    setTitle('fa-chart-line', 'Song analysis');
    if (state.analysisLoading) {
      dom.body.innerHTML =
        '<div class="ad-analysis-loading">' +
          '<i class="fas fa-circle-notch fa-spin"></i>' +
          '<div id="ad-analysis-stage">Analysing audio…</div>' +
          '<div class="ad-progress"><span id="ad-analysis-progress-fill" style="width:' + progressPercent() + '%"></span></div>' +
        '</div>';
      return;
    }

    var analysis = state.analysis;
    if (!analysis) {
      dom.body.innerHTML =
        '<div class="ad-empty ad-analysis-intro"><i class="fas fa-wave-square"></i>' +
          '<div>Analyse the current track</div>' +
          '<small>BPM, loudness, dynamic range, quality, section rhythm, beat events, drops and risers — every detail QLC++ receives from the analysis pipeline.</small>' +
          '<button id="ad-analysis-start" class="ad-btn ad-primary"><i class="fas fa-play"></i> Analyse current track</button>' +
        '</div>';
      var start = global.document.getElementById('ad-analysis-start');
      if (start) start.addEventListener('click', function () { analyzeCurrent(false); });
      return;
    }

    var tabs = analysisTabs(analysis);
    var active = state.analysisTab || 'overview';
    var valid = false;
    for (var t = 0; t < tabs.length; t++) if (tabs[t].id === active) valid = true;
    if (!valid) active = 'overview';
    state.analysisTab = active;

    var tabButtons = tabs.map(function (tab) {
      return '<button class="ad-tab' + (tab.id === active ? ' is-active' : '') + '" role="tab" ' +
        'aria-selected="' + (tab.id === active ? 'true' : 'false') + '" data-analysis-tab="' + tab.id + '">' +
        '<i class="fas ' + tab.icon + '"></i><span>' + esc(tab.label) + '</span>' +
        (tab.count != null ? '<em>' + tab.count + '</em>' : '') + '</button>';
    }).join('');

    dom.body.innerHTML =
      '<div class="ad-analysis-head">' +
        '<div class="ad-analysis-id">' +
          '<div class="ad-analysis-title">' + esc(analysis.title || 'Current track') + '</div>' +
          '<div class="ad-analysis-artist">' + esc(analysis.artist || '') +
            (analysis.songPath ? '<span class="ad-analysis-path" title="' + esc(analysis.songPath) + '">' +
              esc(shortAnalysisPath(analysis.songPath)) + '</span>' : '') +
          '</div>' +
        '</div>' +
        '<div class="ad-analysis-actions">' +
          '<button id="ad-analysis-current" class="ad-btn ad-quiet" title="Analyse the song that is playing now"><i class="fas fa-music"></i> Current track</button>' +
          '<button id="ad-analysis-refresh" class="ad-btn ad-quiet" title="Analyse this song again"><i class="fas fa-rotate"></i></button>' +
        '</div>' +
      '</div>' +
      '<div class="ad-analysis-badges">' + renderAnalysisBadges(analysis) + '</div>' +
      '<div class="ad-analysis-tabs" role="tablist">' + tabButtons + '</div>' +
      '<div class="ad-analysis-tab-body" data-analysis-panel="' + active + '">' +
        renderAnalysisTab(analysis, active) +
      '</div>';

    wireAnalysis(analysis);
    drawAnalysisTab(analysis, active);
  }

  function renderAnalysisTab(analysis, tab) {
    switch (tab) {
      case 'sections': return renderSectionsTab(analysis);
      case 'rhythm': return renderRhythmTab(analysis);
      case 'timeline': return renderTimelineTab(analysis);
      case 'quality': return renderQualityTab(analysis);
      case 'raw': return renderRawTab(analysis);
      case 'overview':
      default: return renderOverviewTab(analysis);
    }
  }

  function renderStats(analysis) {
    var bpm = asNumber(analysis.bpm);
    var conf = asNumber(analysis.bpmConfidence);
    var loud = analysisLoudness(analysis);
    var lra = asNumber(analysis.loudnessRangeLu);
    var peak = asNumber(analysis.peakDb);
    var dr = asNumber(analysis.dynamicRangeDb);
    var energy = asNumber(analysis.energy);
    var speed = asNumber(analysis.speed);
    return '<div class="ad-stats ad-stats-wide">' +
      statCard('BPM', bpm !== null && bpm > 0 ? Math.round(bpm) : '—',
        conf !== null ? Math.round(conf * 100) + '% confidence' : 'tempo estimate', 'bpm') +
      statCard('Loudness', fmtNum(loud, 1), 'LUFS integrated', 'loudnessLufs') +
      statCard('Loudness range', fmtNum(lra, 1), 'LU', 'loudnessRangeLu') +
      statCard('True peak', fmtNum(peak, 2), 'dBFS', 'peakDb') +
      statCard('Dynamic range', fmtNum(dr, 1), 'dB', 'dynamicRangeDb') +
      statCard('Energy', fmtNum(energy, 3), 'normalized 0..1', 'energy') +
      statCard('Speed', fmtNum(speed, 3), 'tempo + note density', 'speed') +
      statCard('Beat strength', fmtNum(analysis.beatStrength, 3),
        analysis.hasConstantBeat ? 'constant beat' : 'no constant beat', 'beatStrength') +
    '</div>';
  }

  function renderOverviewTab(analysis) {
    var q = analysis.quality || {};
    var bpmConf = asNumber(analysis.bpmConfidence);
    var html = renderStats(analysis) + renderRhythmProfile(analysis) +
      '<div class="ad-section-title">Audio path</div>' +
      '<div class="ad-panel-card ad-chart-card">' +
        '<div class="ad-graph-box"><canvas id="ad-analysis-timeline" class="ad-graph ad-analysis-graph"></canvas></div>' +
        '<div class="ad-graph-legend">' +
          '<span class="ad-legend-low">Low</span><span class="ad-legend-mid">Mid</span>' +
          '<span class="ad-legend-high">High</span><span class="ad-legend-rms">RMS</span>' +
          '<span class="ad-legend-peak">Peak</span><span class="ad-legend-drop">Drop</span>' +
          '<span class="ad-legend-riser">Riser</span><span class="ad-legend-part">Parts</span>' +
        '</div>' +
      '</div>' +
      '<div class="ad-section-title">Quality snapshot</div>' +
      '<div class="ad-panel-card ad-kv-grid">' +
        analysisKv('Quality score', fmtNum(q.score, 0) + ' / 100', 'quality.score',
          q.tier || q.summary || '', asNumber(q.score) >= 80 ? 'good' : (asNumber(q.score) < 50 ? 'warn' : '')) +
        analysisKv('Codec', q.codec || '—', 'quality.codec', q.lossless ? 'lossless' : (fmtNum(q.bitrateKbps, 0) + ' kbps'), q.lossless ? 'good' : '') +
        analysisKv('Sample rate', q.sampleRate ? (q.sampleRate / 1000).toFixed(1) + ' kHz' : '—', 'quality.sampleRate', q.sampleRate ? q.sampleRate + ' Hz' : '') +
        analysisKv('Channels', q.channels != null ? q.channels : '—', 'quality.channels', '') +
        analysisKv('Clipping', q.clipping ? 'Yes (' + fmtNum(q.clippingPercent, 2) + '%)' : 'None', 'quality.clipping', '', q.clipping ? 'warn' : 'good') +
        analysisKv('Dynamic range', fmtNum(q.dynamicRangeDb, 2) + ' dB', 'quality.dynamicRangeDb', '') +
      '</div>' +
      renderAnalysisMetadata(analysis, bpmConf);
    return html;
  }

  function renderAnalysisMetadata(analysis, bpmConf) {
    var duration = asNumber(analysis.durationSeconds);
    var known = {
      success: 1, key: 1, songPath: 1, title: 1, artist: 1, bpm: 1, bpmConfidence: 1,
      bpmSegments: 1, risers: 1, beatOffsetSeconds: 1, loudnessLufs: 1, integratedLoudnessLufs: 1,
      loudnessRangeLu: 1, peakDb: 1, dynamicRangeDb: 1, durationSeconds: 1, isLowConfidence: 1,
      quality: 1, drops: 1, parts: 1, timeline: 1, beats: 1, energy: 1, noteRate: 1,
      fastNoteRate: 1, speed: 1, beatStrength: 1, beatRegularity: 1, hasConstantBeat: 1,
      hasBeatAnalysis: 1, analysisPath: 1, analyzedUtc: 1, algorithmVersion: 1,
      lyricsUsedForParts: 1, beatStrength: 1
    };
    var extra = [];
    var keys = Object.keys(analysis || {});
    for (var k = 0; k < keys.length; k++) {
      var key = keys[k];
      if (known[key]) continue;
      var v = analysis[key];
      if (v === null || typeof v !== 'object') extra.push(key);
    }
    var html = '<div class="ad-section-title">Analysis metadata</div>' +
      '<div class="ad-panel-card ad-kv-grid">' +
        analysisKv('Algorithm version', analysis.algorithmVersion || '—', 'algorithmVersion') +
        analysisKv('Analyzed UTC', formatAnalysisDate(analysis.analyzedUtc), 'analyzedUtc', String(analysis.analyzedUtc || '')) +
        analysisKv('Analysis key', analysis.key || '—', 'key') +
        analysisKv('Duration', formatTimestamp(duration), 'durationSeconds', duration !== null ? duration.toFixed(3) + ' s' : '') +
        analysisKv('BPM confidence', fmtPercent(bpmConf, 1), 'bpmConfidence', '') +
        analysisKv('Is low confidence', fmtBool(analysis.isLowConfidence), 'isLowConfidence',
          '', analysis.isLowConfidence ? 'warn' : 'good') +
        analysisKv('Has beat analysis', fmtBool(analysis.hasBeatAnalysis), 'hasBeatAnalysis',
          '', analysis.hasBeatAnalysis ? 'good' : 'warn') +
        analysisKv('Has constant beat', fmtBool(analysis.hasConstantBeat), 'hasConstantBeat',
          '', analysis.hasConstantBeat ? 'good' : 'muted') +
        analysisKv('Lyrics used for parts', fmtBool(analysis.lyricsUsedForParts), 'lyricsUsedForParts',
          '', analysis.lyricsUsedForParts ? 'good' : 'muted') +
        analysisKv('Success', analysis.success === undefined ? '—' : fmtBool(analysis.success), 'success', '') +
        analysisKv('Title', analysis.title || '—', 'title') +
        analysisKv('Artist', analysis.artist || '—', 'artist') +
        analysisKv('Song path', analysis.songPath || '—', 'songPath', '', '', true) +
        analysisKv('Decoder / analysis path', analysis.analysisPath || '—', 'analysisPath', '', '', true);
    for (var e = 0; e < extra.length; e++) {
      var name = extra[e];
      html += analysisKv(name, String(analysis[name]), name, 'extra field');
    }
    html += '</div>';
    return html;
  }

  function renderSectionsTab(analysis) {
    var parts = analysis.parts || [];
    var drops = analysis.drops || [];
    var risers = analysis.risers || [];
    var segments = analysis.bpmSegments || [];
    var html = '';

    if (segments.length) {
      var bpmRows = segments.map(function (seg) {
        return '<tr data-seek-time="' + seg.startSeconds + '" data-seek-label="BPM segment ' +
          fmtNum(seg.bpm, 1) + '">' +
          '<td>' + fmtNum(seg.startSeconds, 2) + '</td>' +
          '<td>' + fmtNum(seg.endSeconds, 2) + '</td>' +
          '<td>' + fmtNum(seg.bpm, 2) + '</td>' +
          '<td>' + fmtPercent(seg.confidence, 1) + '</td></tr>';
      }).join('');
      html += '<div class="ad-section-title">Tempo map / bpmSegments <span class="ad-count-pill">' +
        segments.length + '</span></div>' +
        '<div class="ad-panel-card ad-chart-card">' +
          '<div class="ad-graph-box"><canvas id="ad-analysis-bpm" class="ad-graph ad-analysis-graph"></canvas></div>' +
          '<div class="ad-chart-caption">Global BPM ' + fmtNum(analysis.bpm, 1) + ' · local tempo windows with confidence</div>' +
          '<div class="ad-table-wrap"><table class="ad-data-table"><thead><tr>' +
            '<th>startSeconds</th><th>endSeconds</th><th>bpm</th><th>confidence</th>' +
          '</tr></thead><tbody>' + bpmRows + '</tbody></table></div>' +
        '</div>';
    }

    html += '<div class="ad-section-title">Song parts / chapters <span class="ad-count-pill">' +
      parts.length + '</span></div>';
    if (parts.length) {
      html += '<div class="ad-part-list">' + parts.map(function (part) {
        return renderPartCard(part);
      }).join('') + '</div>';
    } else {
      html += '<div class="ad-empty-inline">No song parts detected.</div>';
    }

    html += '<div class="ad-section-title">Detected drops <span class="ad-count-pill">' +
      drops.length + '</span></div>';
    if (drops.length) {
      html += '<div class="ad-drop-list">' + drops.map(function (drop) {
        return '<button class="ad-drop-row" data-drop-time="' + drop.time + '" ' +
          'data-seek-label="' + esc(drop.label || drop.type || 'Drop') + '">' +
          '<span class="ad-drop-dot ' + esc(drop.type || '') + '"></span>' +
          '<span class="ad-drop-label">' + esc(drop.label || drop.type || 'Drop') +
            '<small class="ad-drop-type">type: ' + esc(drop.type || '—') + '</small></span>' +
          '<span class="ad-drop-time-label" title="time">' + formatTimestamp(drop.time) +
            ' <small>' + fmtNum(drop.time, 2) + 's</small></span>' +
          '<span class="ad-drop-confidence" title="confidence">' + fmtPercent(drop.confidence, 0) + '</span>' +
          '</button>';
      }).join('') + '</div>';
    } else {
      html += '<div class="ad-empty-inline">No confident drops detected.</div>';
    }

    html += '<div class="ad-section-title">Risers / build-ups <span class="ad-count-pill">' +
      risers.length + '</span></div>';
    if (risers.length) {
      html += '<div class="ad-rise-list">' + risers.map(function (r) {
        return '<button class="ad-rise-row" data-seek-time="' + r.startSeconds + '" ' +
          'data-seek-label="Riser at ' + formatTimestamp(r.startSeconds) + '">' +
          '<span class="ad-rise-icon"><i class="fas fa-arrow-trend-up"></i></span>' +
          '<span class="ad-rise-time"><strong>' + formatTimestamp(r.startSeconds) + ' → ' +
            formatTimestamp(r.peakSeconds) + ' → ' + formatTimestamp(r.endSeconds) + '</strong>' +
            '<small>startSeconds ' + fmtNum(r.startSeconds, 2) + ' · peakSeconds ' +
            fmtNum(r.peakSeconds, 2) + ' · endSeconds ' + fmtNum(r.endSeconds, 2) + '</small>' +
            '<small>startBpm ' + fmtNum(r.startBpm, 2) + ' · peakBpm ' +
            fmtNum(r.peakBpm, 2) + ' · endBpm ' + fmtNum(r.endBpm, 2) + '</small></span>' +
          '<span class="ad-rise-bpm">' + fmtNum(r.startBpm, 1) + ' → <b>' +
            fmtNum(r.peakBpm, 1) + '</b> → ' + fmtNum(r.endBpm, 1) + ' <small>BPM</small></span>' +
          '<span class="ad-drop-confidence">' + fmtPercent(r.confidence, 0) + '</span>' +
          '</button>';
      }).join('') + '</div>';
    } else {
      html += '<div class="ad-empty-inline">No risers detected.</div>';
    }

    return html;
  }

  function renderPartCard(part) {
    var cls = partClass(part.type);
    var noteMax = Math.max(10, Math.ceil(Number(part.noteRate) || 0));
    var fastMax = Math.max(6, Math.ceil(Number(part.fastNoteRate) || 0));
    var metrics =
      miniMetric('energyDb', fmtNum(part.energyDb, 2) + ' dB') +
      miniMetric('energy', fmtNum(part.energy, 3), 1) +
      miniMetric('lowEnergy', fmtNum(part.lowEnergy, 3), 1) +
      miniMetric('brightness', fmtNum(part.brightness, 3), 1) +
      miniMetric('bpm', fmtNum(part.bpm, 1)) +
      miniMetric('noteRate', fmtNum(part.noteRate, 2) + ' /s', noteMax) +
      miniMetric('fastNoteRate', fmtNum(part.fastNoteRate, 2) + ' /s', fastMax) +
      miniMetric('speed', fmtNum(part.speed, 3), 1) +
      miniMetric('beatStrength', fmtNum(part.beatStrength, 3), 1) +
      miniMetric('beatRegularity', fmtNum(part.beatRegularity, 3), 1) +
      miniMetric('hasConstantBeat', fmtBool(part.hasConstantBeat)) +
      miniMetric('isolatedBeats', fmtInt(part.isolatedBeats));
    return '<button class="ad-part-card ' + cls + '" data-part-time="' + part.startSeconds + '" ' +
      'data-seek-label="' + esc(part.label || part.type || 'Part') + '">' +
      '<div class="ad-part-head">' +
        '<span class="ad-part-dot ' + cls + '"></span>' +
        '<span class="ad-part-name">' + esc(part.label || part.type || 'Part') + '</span>' +
        '<span class="ad-part-type">' + esc(part.type || '—') + '</span>' +
        '<span class="ad-part-range">' + formatTimestamp(part.startSeconds) + ' – ' +
          formatTimestamp(part.endSeconds) + '</span>' +
        '<span class="ad-part-duration">' + fmtNum(part.durationSeconds, 2) + ' s</span>' +
        '<span class="ad-part-confidence">' + fmtPercent(part.confidence, 0) + ' conf</span>' +
      '</div>' +
      '<div class="ad-mini-grid">' + metrics + '</div>' +
      '</button>';
  }

  function renderRhythmTab(analysis) {
    var beats = analysis.beats || [];
    var isolated = 0, regular = 0, sumStrength = 0, sumConfidence = 0;
    for (var i = 0; i < beats.length; i++) {
      if (beats[i].isolated === true) isolated++; else regular++;
      sumStrength += Number(beats[i].strength) || 0;
      sumConfidence += Number(beats[i].confidence) || 0;
    }
    var filter = state.analysisBeatFilter || 'all';
    if (filter !== 'all' && filter !== 'isolated' && filter !== 'regular') filter = 'all';
    var filtered = beats.filter(function (beat) {
      if (filter === 'isolated') return beat.isolated === true;
      if (filter === 'regular') return beat.isolated !== true;
      return true;
    });
    var filterButtons = [
      ['all', 'All', beats.length],
      ['isolated', 'Isolated only', isolated],
      ['regular', 'Regular grid', regular]
    ].map(function (entry) {
      return '<button class="ad-filter-pill' + (filter === entry[0] ? ' is-active' : '') +
        '" data-beat-filter="' + entry[0] + '">' + esc(entry[1]) +
        ' <em>' + entry[2] + '</em></button>';
    }).join('');

    var beatRows = filtered.map(function (beat) {
      return '<tr data-seek-time="' + beat.time + '" data-seek-label="Beat at ' +
          formatTimestamp(beat.time) + '">' +
        '<td>' + fmtNum(beat.time, 3) + '</td>' +
        '<td>' + fmtNum(beat.strength, 3) + '</td>' +
        '<td>' + fmtNum(beat.confidence, 3) + '</td>' +
        '<td><span class="ad-bool ' + (beat.isolated ? 'is-true' : 'is-false') + '">' +
          fmtBool(beat.isolated) + '</span></td></tr>';
    }).join('');

    return renderRhythmProfile(analysis) +
      '<div class="ad-section-title">Beat events <span class="ad-count-pill">' + beats.length + '</span></div>' +
      '<div class="ad-panel-card ad-chart-card">' +
        '<div class="ad-kv-grid ad-kv-grid-compact">' +
          analysisKv('Total beats', beats.length, 'beats.length') +
          analysisKv('Regular beats', regular, 'beats[isolated=false]', '', '') +
          analysisKv('Isolated beats', isolated, 'beats[isolated=true]', '', isolated ? 'warn' : '') +
          analysisKv('Average strength', beats.length ? fmtNum(sumStrength / beats.length, 3) : '—', 'computed', 'from beats[].strength') +
          analysisKv('Average confidence', beats.length ? fmtNum(sumConfidence / beats.length, 3) : '—', 'computed', 'from beats[].confidence') +
          analysisKv('Beat count field', fmtInt(analysis.beatsDetected != null ? analysis.beatsDetected : beats.length),
            analysis.beatsDetected != null ? 'beatsDetected' : 'beats.length') +
        '</div>' +
        '<div class="ad-graph-box"><canvas id="ad-analysis-beats" class="ad-graph ad-analysis-graph"></canvas></div>' +
        '<div class="ad-graph-legend">' +
          '<span class="ad-legend-beat-regular">Regular beat</span>' +
          '<span class="ad-legend-beat-isolated">Isolated beat</span>' +
          '<span class="ad-legend-drop">Drop</span><span class="ad-legend-riser">Riser</span>' +
        '</div>' +
      '</div>' +
      '<div class="ad-section-title">Beat events table <span class="ad-count-pill">' +
        filtered.length + ' / ' + beats.length + '</span></div>' +
      '<div class="ad-filter-row">' + filterButtons + '</div>' +
      '<div class="ad-table-wrap ad-table-wrap-tall"><table class="ad-data-table"><thead><tr>' +
        '<th>time</th><th>strength</th><th>confidence</th><th>isolated</th>' +
      '</tr></thead><tbody>' +
        (beatRows || '<tr><td colspan="4" class="ad-table-empty">No beats match this filter.</td></tr>') +
      '</tbody></table></div>';
  }

  function renderTimelineTab(analysis) {
    var timeline = analysis.timeline || [];
    var duration = asNumber(analysis.durationSeconds) ||
      (timeline.length ? asNumber(timeline[timeline.length - 1].time) : 0) || 0;
    var rmsMin = null, rmsMax = null, peakMax = null;
    for (var i = 0; i < timeline.length; i++) {
      var rms = asNumber(timeline[i].rmsDb);
      var peak = asNumber(timeline[i].peakDb);
      if (rms !== null) {
        if (rmsMin === null || rms < rmsMin) rmsMin = rms;
        if (rmsMax === null || rms > rmsMax) rmsMax = rms;
      }
      if (peak !== null && (peakMax === null || peak > peakMax)) peakMax = peak;
    }
    var step = timeline.length > 1
      ? (Number(timeline[timeline.length - 1].time) - Number(timeline[0].time)) / (timeline.length - 1)
      : null;

    var rows = timeline.map(function (frame) {
      return '<tr>' +
        '<td>' + fmtNum(frame.time, 2) + '</td>' +
        '<td>' + fmtNum(frame.rmsDb, 2) + '</td>' +
        '<td>' + fmtNum(frame.peakDb, 2) + '</td>' +
        '<td>' + fmtNum(frame.lowEnergy, 4) + '</td>' +
        '<td>' + fmtNum(frame.midEnergy, 4) + '</td>' +
        '<td>' + fmtNum(frame.highEnergy, 4) + '</td>' +
        '<td>' + fmtNum(frame.novelty, 4) + '</td>' +
        '<td>' + fmtNum(frame.beatStrength, 4) + '</td>' +
        '<td>' + fmtNum(frame.noteRate, 3) + '</td>' +
        '<td>' + fmtNum(frame.fastNoteRate, 3) + '</td></tr>';
    }).join('');

    var maxNote = 1e-9, maxFast = 1e-9, maxNovelty = 1e-9;
    for (var j = 0; j < timeline.length; j++) {
      maxNote = Math.max(maxNote, Number(timeline[j].noteRate) || 0);
      maxFast = Math.max(maxFast, Number(timeline[j].fastNoteRate) || 0);
      maxNovelty = Math.max(maxNovelty, Number(timeline[j].novelty) || 0);
    }

    return '<div class="ad-section-title">Timeline overview <span class="ad-count-pill">' +
        timeline.length + ' frames</span></div>' +
      '<div class="ad-panel-card ad-kv-grid">' +
        analysisKv('Frames', timeline.length, 'timeline.length') +
        analysisKv('Duration', formatTimestamp(duration), 'durationSeconds', fmtNum(duration, 2) + ' s') +
        analysisKv('Frame step', step === null ? '—' : fmtNum(step, 3) + ' s', 'computed', 'average spacing') +
        analysisKv('RMS range', rmsMin === null ? '—' : fmtNum(rmsMin, 1) + ' … ' + fmtNum(rmsMax, 1) + ' dB', 'rmsDb') +
        analysisKv('Peak maximum', peakMax === null ? '—' : fmtNum(peakMax, 2) + ' dB', 'peakDb') +
        analysisKv('Novelty maximum', fmtNum(maxNovelty, 4), 'novelty') +
      '</div>' +
      '<div class="ad-section-title">Audio levels</div>' +
      '<div class="ad-panel-card ad-chart-card">' +
        '<div class="ad-graph-box"><canvas id="ad-analysis-detail-levels" class="ad-graph ad-analysis-graph is-tall"></canvas></div>' +
        '<div class="ad-graph-legend">' +
          '<span class="ad-legend-low">Low</span><span class="ad-legend-mid">Mid</span>' +
          '<span class="ad-legend-high">High</span><span class="ad-legend-rms">RMS</span>' +
          '<span class="ad-legend-peak">Peak</span><span class="ad-legend-novelty">Novelty</span>' +
          '<span class="ad-legend-drop">Drop</span><span class="ad-legend-riser">Riser</span>' +
          '<span class="ad-legend-part">Parts</span>' +
        '</div>' +
      '</div>' +
      '<div class="ad-section-title">Rhythm timeline</div>' +
      '<div class="ad-panel-card ad-chart-card">' +
        '<div class="ad-graph-box"><canvas id="ad-analysis-detail-rhythm" class="ad-graph ad-analysis-graph is-tall"></canvas></div>' +
        '<div class="ad-graph-legend">' +
          '<span class="ad-legend-beat">beatStrength</span>' +
          '<span class="ad-legend-note">noteRate (max ' + fmtNum(maxNote, 2) + '/s)</span>' +
          '<span class="ad-legend-fastnote">fastNoteRate (max ' + fmtNum(maxFast, 2) + '/s)</span>' +
          '<span class="ad-legend-novelty">novelty (max ' + fmtNum(maxNovelty, 4) + ')</span>' +
        '</div>' +
      '</div>' +
      '<div class="ad-section-title">Timeline data <span class="ad-count-pill">' +
        timeline.length + ' rows</span></div>' +
      '<div class="ad-table-wrap ad-table-wrap-tall"><table class="ad-data-table"><thead><tr>' +
        '<th>time</th><th>rmsDb</th><th>peakDb</th><th>lowEnergy</th><th>midEnergy</th>' +
        '<th>highEnergy</th><th>novelty</th><th>beatStrength</th><th>noteRate</th><th>fastNoteRate</th>' +
      '</tr></thead><tbody>' +
        (rows || '<tr><td colspan="10" class="ad-table-empty">No timeline frames.</td></tr>') +
      '</tbody></table></div>';
  }

  function renderQualityTab(analysis) {
    var q = analysis.quality || {};
    return '<div class="ad-section-title">Quality report</div>' +
      '<div class="ad-panel-card">' +
        '<div class="ad-quality-box">' +
          '<canvas id="ad-analysis-quality" class="ad-graph ad-quality-graph"></canvas>' +
          '<div class="ad-kv-grid ad-kv-grid-compact">' +
            analysisKv('Codec', q.codec || '—', 'quality.codec') +
            analysisKv('Sample rate', q.sampleRate ? fmtInt(q.sampleRate, ' Hz') : '—', 'quality.sampleRate',
              q.sampleRate ? (q.sampleRate / 1000).toFixed(1) + ' kHz' : '') +
            analysisKv('Channels', q.channels != null ? q.channels : '—', 'quality.channels') +
            analysisKv('Lossless', fmtBool(q.lossless), 'quality.lossless', '', q.lossless ? 'good' : '') +
            analysisKv('Bitrate', q.lossless ? 'Lossless' : fmtInt(q.bitrateKbps, ' kbps'), 'quality.bitrateKbps') +
            analysisKv('Dynamic range', fmtNum(q.dynamicRangeDb, 2) + ' dB', 'quality.dynamicRangeDb') +
            analysisKv('True peak', fmtNum(q.truePeakDb, 2) + ' dBFS', 'quality.truePeakDb') +
            analysisKv('Clipping', fmtBool(q.clipping), 'quality.clipping',
              q.clipping ? fmtNum(q.clippingPercent, 3) + '% clipped' : 'none', q.clipping ? 'warn' : 'good') +
            analysisKv('Clipping %', fmtNum(q.clippingPercent, 3) + '%', 'quality.clippingPercent') +
            analysisKv('Score', fmtNum(q.score, 1) + ' / 100', 'quality.score', '', asNumber(q.score) >= 80 ? 'good' : '') +
            analysisKv('Tier', q.tier || '—', 'quality.tier') +
            analysisKv('Summary', q.summary || '—', 'quality.summary', '', '', true) +
          '</div>' +
        '</div>' +
      '</div>' +
      '<div class="ad-section-title">Decoder pipeline</div>' +
      '<div class="ad-panel-card"><div class="ad-pipeline-text">' +
        esc(analysis.analysisPath || '—') + '</div>' +
        '<div class="ad-pipeline-meta">analysisPath · ' +
        (analysis.analyzedUtc ? esc(formatAnalysisDate(analysis.analyzedUtc)) : '—') +
        ' · algorithm ' + esc(analysis.algorithmVersion || '—') + '</div></div>';
  }

  function renderRawTab(analysis) {
    var jsonText = JSON.stringify(analysis, null, 2) || '{}';
    var keys = Object.keys(analysis || {});
    var chips = keys.map(function (key) {
      return '<code>' + esc(key) + '</code>';
    }).join('');
    return '<div class="ad-json-toolbar">' +
        '<div><strong>QLC++ analysis payload</strong>' +
          '<small>Exact JSON received from the host and consumed by QLC++ (' +
            keys.length + ' top-level fields · ' + (jsonText.length / 1024).toFixed(1) + ' KB)</small></div>' +
        '<button id="ad-analysis-copy-json" class="ad-btn ad-quiet"><i class="fas fa-copy"></i> Copy JSON</button>' +
      '</div>' +
      '<div class="ad-json-keys">' + chips + '</div>' +
      '<pre id="ad-analysis-json" class="ad-json">' + esc(jsonText) + '</pre>';
  }

  function wireAnalysis(analysis) {
    var tabButtons = dom.body.querySelectorAll('[data-analysis-tab]');
    for (var t = 0; t < tabButtons.length; t++) {
      (function (button) {
        button.addEventListener('click', function () {
          state.analysisTab = button.dataset.analysisTab || 'overview';
          render();
          if (dom.body) dom.body.scrollTop = 0;
        });
      })(tabButtons[t]);
    }

    var filterButtons = dom.body.querySelectorAll('[data-beat-filter]');
    for (var f = 0; f < filterButtons.length; f++) {
      (function (button) {
        button.addEventListener('click', function () {
          state.analysisBeatFilter = button.dataset.beatFilter || 'all';
          render();
        });
      })(filterButtons[f]);
    }

    var refresh = global.document.getElementById('ad-analysis-refresh');
    if (refresh) refresh.addEventListener('click', function () { analyzeCurrent(true); });

    var currentTrack = global.document.getElementById('ad-analysis-current');
    if (currentTrack) currentTrack.addEventListener('click', function () {
      // Start a fresh analysis of whatever is playing now, even when this
      // result belongs to an older track or a library song chosen earlier.
      state.analysisTarget = null;
      state.analysis = null;
      analyzeCurrent(false);
    });

    var copyButton = global.document.getElementById('ad-analysis-copy-json');
    if (copyButton) copyButton.addEventListener('click', function () {
      copyAnalysisJson(analysis);
    });

    var seekRows = dom.body.querySelectorAll('[data-drop-time],[data-part-time],[data-seek-time]');
    var duration = Number(analysis.durationSeconds) || 0;
    for (var s = 0; s < seekRows.length; s++) {
      (function (row) {
        row.addEventListener('click', function () {
          var raw = row.dataset.seekTime;
          if (raw == null) raw = row.dataset.dropTime;
          if (raw == null) raw = row.dataset.partTime;
          var time = parseFloat(raw);
          if (!isFinite(time) || duration <= 0) return;
          var label = row.dataset.seekLabel || row.textContent.trim().slice(0, 48);
          request('seek', { position: Math.max(0, Math.min(1, time / duration)) })
            .then(function () { toast('Jumped to ' + (label || formatTimestamp(time))); })
            .catch(function (error) { toast(error.message, true); });
        });
      })(seekRows[s]);
    }
  }

  function copyAnalysisJson(analysis) {
    var text = JSON.stringify(analysis, null, 2) || '{}';
    function done(ok) { toast(ok ? 'Analysis JSON copied' : 'Copy failed', !ok); }
    try {
      if (global.navigator && global.navigator.clipboard && global.navigator.clipboard.writeText) {
        global.navigator.clipboard.writeText(text).then(function () { done(true); },
          function () { done(false); });
        return;
      }
    } catch (e) { }
    try {
      var area = global.document.createElement('textarea');
      area.value = text;
      area.style.position = 'fixed';
      area.style.opacity = '0';
      global.document.body.appendChild(area);
      area.select();
      var ok = global.document.execCommand && global.document.execCommand('copy');
      global.document.body.removeChild(area);
      done(!!ok);
    } catch (e2) { done(false); }
  }

  function progressPercent() {
    var progress = state.analysisProgress;
    return progress ? Math.max(0, Math.min(100, Math.round((progress.progress || 0) * 100))) : 0;
  }

  function renderProgress() {
    if (!dom || state.view !== 'analysis') return;
    if (!state.analysisLoading) return;
    var fill = global.document.getElementById('ad-analysis-progress-fill');
    if (fill) fill.style.width = progressPercent() + '%';
    var stage = global.document.getElementById('ad-analysis-stage');
    if (stage && state.analysisProgress) stage.textContent = state.analysisProgress.stage || 'Analysing audio…';
  }

  function analyzeCurrent(force) {
    state.analysisLoading = true;
    state.analysisProgress = null;
    render();

    var target = state.analysisTarget;
    var params = force ? { force: true } : {};
    if (target && target.songId) params.songId = target.songId;
    else if (target && target.songPath) params.songPath = target.songPath;

    request('analyzeSong', params, 10 * 60 * 1000).then(function (result) {
      state.analysisLoading = false;
      state.analysisProgress = null;
      if (!result || result.success === false) {
        toast((result && result.error) || 'Analysis failed', true);
        state.analysis = null;
        render();
        return;
      }
      state.analysis = result;
      if (result.songPath) {
        if (!state.analysisTarget) state.analysisTarget = {};
        state.analysisTarget.songPath = result.songPath;
        if (result.title) state.analysisTarget.title = result.title;
        cacheAnalysis(result);
      }
      render();
    }).catch(function (error) {
      state.analysisLoading = false;
      toast(error.message, true);
      render();
    });
  }

  function canvasSize(canvas, fallbackW, fallbackH) {
    var dpr = global.devicePixelRatio || 1;
    var rect = canvas.getBoundingClientRect();
    var width = Math.max(fallbackW, Math.round((rect.width || fallbackW) * dpr));
    var height = Math.max(fallbackH, Math.round((rect.height || fallbackH) * dpr));
    if (canvas.width !== width) canvas.width = width;
    if (canvas.height !== height) canvas.height = height;
    var ctx = canvas.getContext('2d');
    ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
    return { ctx: ctx, w: width / dpr, h: height / dpr };
  }

  function drawAnalysisTab(analysis, tab) {
    if (tab === 'overview') drawAnalysisTimeline(analysis);
    else if (tab === 'sections') drawBpmSegmentsGraph(analysis);
    else if (tab === 'rhythm') drawBeatEventsGraph(analysis);
    else if (tab === 'timeline') {
      drawDetailLevelsGraph(analysis);
      drawDetailRhythmGraph(analysis);
    } else if (tab === 'quality') drawQualityRadar(analysis);
  }

  function analysisGraphContext(canvas, fallbackW, fallbackH) {
    var size = canvasSize(canvas, fallbackW, fallbackH);
    var styles = getComputedStyle(global.document.documentElement);
    return {
      ctx: size.ctx,
      w: size.w,
      h: size.h,
      accent: styles.getPropertyValue('--ad-accent').trim() || '#d0bcff',
      grid: styles.getPropertyValue('--ad-grid').trim() || 'rgba(255,255,255,0.10)',
      muted: styles.getPropertyValue('--ad-muted').trim() || 'rgba(255,255,255,0.55)'
    };
  }

  function drawAnalysisParts(ctx, analysis, xFor, padT, plotH) {
    (analysis.parts || []).forEach(function (part) {
      var x0 = xFor(part.startSeconds);
      var x1 = xFor(part.endSeconds);
      var width = Math.max(1, x1 - x0);
      ctx.fillStyle = hexToRgba(partColor(part.type), 0.075);
      ctx.fillRect(x0, padT, width, plotH);
      ctx.fillStyle = hexToRgba(partColor(part.type), 0.55);
      ctx.fillRect(x0, padT, width, 2);
    });
  }

  function drawAnalysisMarkers(ctx, analysis, xFor, padT, plotH) {
    (analysis.risers || []).forEach(function (riser) {
      var x0 = xFor(riser.startSeconds);
      var xPeak = xFor(riser.peakSeconds);
      var x1 = xFor(riser.endSeconds);
      ctx.fillStyle = 'rgba(251,191,36,0.10)';
      ctx.fillRect(x0, padT, Math.max(1, x1 - x0), plotH);
      ctx.strokeStyle = 'rgba(251,191,36,0.85)';
      ctx.lineWidth = 1;
      ctx.beginPath();
      ctx.moveTo(xPeak, padT);
      ctx.lineTo(xPeak, padT + plotH);
      ctx.stroke();
    });
    (analysis.drops || []).forEach(function (drop) {
      var dx = xFor(drop.time);
      ctx.strokeStyle = '#ff6b6b';
      ctx.lineWidth = 1.5;
      ctx.setLineDash([3, 3]);
      ctx.beginPath();
      ctx.moveTo(dx, padT);
      ctx.lineTo(dx, padT + plotH);
      ctx.stroke();
      ctx.setLineDash([]);
      ctx.fillStyle = '#ff6b6b';
      ctx.beginPath();
      ctx.arc(dx, padT + 4, 3, 0, Math.PI * 2);
      ctx.fill();
    });
  }

  function drawTimeAxis(ctx, duration, xFor, h, padL, plotW, muted) {
    ctx.fillStyle = muted;
    ctx.font = '10px system-ui, sans-serif';
    ctx.textAlign = 'center';
    var step = Math.max(30, Math.round(duration / 6));
    for (var t = 0; t <= duration; t += step) {
      var x = padL + (t / duration) * plotW;
      ctx.fillText(formatTimestamp(t), x, h - 4);
    }
  }

  function drawBeatGrid(ctx, analysis, duration, xFor, padT, plotH) {
    var bpm = Number(analysis.bpm) || 0;
    if (bpm <= 0) return;
    var beat = 60 / bpm;
    var offset = Number(analysis.beatOffsetSeconds) || 0;
    var beatPixels = (beat / duration) * Math.abs(xFor(1) - xFor(0));
    var stride = beatPixels >= 5 ? 1 : (beatPixels * 4 >= 5 ? 4 : 16);
    ctx.strokeStyle = 'rgba(255,255,255,0.07)';
    ctx.lineWidth = 1;
    for (var time = offset; time < duration; time += beat * stride) {
      var bx = xFor(time);
      ctx.beginPath();
      ctx.moveTo(bx, padT);
      ctx.lineTo(bx, padT + plotH);
      ctx.stroke();
    }
  }

  function drawAudioLevelGraph(analysis, canvasId, showNovelty) {
    var canvas = global.document.getElementById(canvasId);
    if (!canvas) return;
    var g = analysisGraphContext(canvas, 520, showNovelty ? 230 : 200);
    var ctx = g.ctx, w = g.w, h = g.h, accent = g.accent, grid = g.grid, muted = g.muted;
    ctx.clearRect(0, 0, w, h);

    var timeline = analysis.timeline || [];
    if (!timeline.length) {
      ctx.fillStyle = muted;
      ctx.font = '12px system-ui, sans-serif';
      ctx.textAlign = 'center';
      ctx.fillText('No timeline data', w / 2, h / 2);
      return;
    }
    var duration = Number(analysis.durationSeconds) || Number(timeline[timeline.length - 1].time) || 1;
    if (duration <= 0) duration = 1;
    var padL = 36, padB = 20, padT = 12, padR = 10;
    var plotW = Math.max(10, w - padL - padR);
    var plotH = Math.max(10, h - padB - padT);
    function xFor(time) { return padL + Math.max(0, Math.min(1, time / duration)) * plotW; }
    function yFor(db) {
      var f = Math.max(0, Math.min(1, ((Number(db) || -60) + 60) / 60));
      return padT + (1 - f) * plotH;
    }

    ctx.strokeStyle = grid;
    ctx.fillStyle = muted;
    ctx.font = '10px system-ui, sans-serif';
    ctx.textAlign = 'right';
    [-60, -40, -20, 0].forEach(function (db) {
      var y = padT + (1 - (db + 60) / 60) * plotH;
      ctx.beginPath(); ctx.moveTo(padL, y); ctx.lineTo(padL + plotW, y); ctx.stroke();
      ctx.fillText(db + '', padL - 4, y + 3);
    });

    drawAnalysisParts(ctx, analysis, xFor, padT, plotH);

    var bands = [
      { key: 'lowEnergy', color: 'rgba(91,141,239,0.22)', bottom: 0.18 },
      { key: 'midEnergy', color: 'rgba(208,188,255,0.20)' },
      { key: 'highEnergy', color: 'rgba(255,193,7,0.18)' }
    ];
    bands.forEach(function (band) {
      ctx.beginPath();
      ctx.moveTo(xFor(timeline[0].time), padT + plotH);
      for (var i = 0; i < timeline.length; i++) {
        var frame = timeline[i];
        var value = Math.max(0, Math.min(1, Number(frame[band.key]) || 0));
        ctx.lineTo(xFor(frame.time), padT + plotH - value * plotH * 0.92);
      }
      ctx.lineTo(xFor(timeline[timeline.length - 1].time), padT + plotH);
      ctx.closePath();
      ctx.fillStyle = band.color;
      ctx.fill();
    });

    drawBeatGrid(ctx, analysis, duration, xFor, padT, plotH);

    // Peak curve (subtle) and RMS curve.
    ctx.beginPath();
    for (var p = 0; p < timeline.length; p++) {
      var px = xFor(timeline[p].time);
      var py = yFor(timeline[p].peakDb);
      if (p === 0) ctx.moveTo(px, py); else ctx.lineTo(px, py);
    }
    ctx.strokeStyle = 'rgba(248,113,113,0.70)';
    ctx.lineWidth = 1.2;
    ctx.lineJoin = 'round';
    ctx.stroke();

    if (showNovelty) {
      var maxNov = 1e-9;
      for (var n = 0; n < timeline.length; n++)
        maxNov = Math.max(maxNov, Number(timeline[n].novelty) || 0);
      var noveltyScale = maxNov > 1.5 ? maxNov : 1;
      ctx.beginPath();
      for (var q = 0; q < timeline.length; q++) {
        var nx = xFor(timeline[q].time);
        var nv = Math.max(0, Math.min(1, (Number(timeline[q].novelty) || 0) / noveltyScale));
        var ny = padT + plotH - nv * plotH;
        if (q === 0) ctx.moveTo(nx, ny); else ctx.lineTo(nx, ny);
      }
      ctx.strokeStyle = 'rgba(52,211,153,0.85)';
      ctx.lineWidth = 1.3;
      ctx.stroke();
    }

    ctx.beginPath();
    for (var r = 0; r < timeline.length; r++) {
      var rx = xFor(timeline[r].time);
      var ry = yFor(timeline[r].rmsDb);
      if (r === 0) ctx.moveTo(rx, ry); else ctx.lineTo(rx, ry);
    }
    ctx.strokeStyle = accent;
    ctx.lineWidth = 2.2;
    ctx.lineJoin = 'round';
    ctx.stroke();

    drawAnalysisMarkers(ctx, analysis, xFor, padT, plotH);
    drawTimeAxis(ctx, duration, xFor, h, padL, plotW, muted);
  }

  function drawAnalysisTimeline(analysis) {
    drawAudioLevelGraph(analysis, 'ad-analysis-timeline', false);
  }

  function drawDetailLevelsGraph(analysis) {
    drawAudioLevelGraph(analysis, 'ad-analysis-detail-levels', true);
  }

  function drawDetailRhythmGraph(analysis) {
    var canvas = global.document.getElementById('ad-analysis-detail-rhythm');
    if (!canvas) return;
    var g = analysisGraphContext(canvas, 520, 230);
    var ctx = g.ctx, w = g.w, h = g.h, grid = g.grid, muted = g.muted;
    ctx.clearRect(0, 0, w, h);
    var timeline = analysis.timeline || [];
    if (!timeline.length) {
      ctx.fillStyle = muted;
      ctx.font = '12px system-ui, sans-serif';
      ctx.textAlign = 'center';
      ctx.fillText('No timeline data', w / 2, h / 2);
      return;
    }
    var duration = Number(analysis.durationSeconds) || Number(timeline[timeline.length - 1].time) || 1;
    var padL = 36, padB = 20, padT = 12, padR = 10;
    var plotW = Math.max(10, w - padL - padR);
    var plotH = Math.max(10, h - padB - padT);
    function xFor(time) { return padL + Math.max(0, Math.min(1, time / duration)) * plotW; }
    function yFor(value) { return padT + (1 - Math.max(0, Math.min(1, value))) * plotH; }

    var maxNote = 1e-9, maxFast = 1e-9, maxNovelty = 1e-9;
    for (var i = 0; i < timeline.length; i++) {
      maxNote = Math.max(maxNote, Number(timeline[i].noteRate) || 0);
      maxFast = Math.max(maxFast, Number(timeline[i].fastNoteRate) || 0);
      maxNovelty = Math.max(maxNovelty, Number(timeline[i].novelty) || 0);
    }

    ctx.strokeStyle = grid;
    ctx.fillStyle = muted;
    ctx.font = '10px system-ui, sans-serif';
    ctx.textAlign = 'right';
    for (var gv = 0; gv <= 1.0001; gv += 0.25) {
      var gy = yFor(gv);
      ctx.beginPath(); ctx.moveTo(padL, gy); ctx.lineTo(padL + plotW, gy); ctx.stroke();
      ctx.fillText(Math.round(gv * 100) + '%', padL - 4, gy + 3);
    }

    drawAnalysisParts(ctx, analysis, xFor, padT, plotH);
    drawBeatGrid(ctx, analysis, duration, xFor, padT, plotH);

    function drawSeries(key, maxValue, color, width) {
      ctx.beginPath();
      for (var j = 0; j < timeline.length; j++) {
        var val = Number(timeline[j][key]) || 0;
        if (key === 'noteRate' || key === 'fastNoteRate' || key === 'novelty') {
          if (key === 'novelty' && maxValue <= 1.5) val = val;
          else val = val / maxValue;
        }
        var x = xFor(timeline[j].time);
        var y = yFor(Math.max(0, Math.min(1, val)));
        if (j === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
      }
      ctx.strokeStyle = color;
      ctx.lineWidth = width;
      ctx.lineJoin = 'round';
      ctx.stroke();
    }

    drawSeries('noteRate', maxNote, 'rgba(96,165,250,0.88)', 1.8);
    drawSeries('fastNoteRate', maxFast, 'rgba(251,113,133,0.82)', 1.4);
    drawSeries('novelty', maxNovelty > 1.5 ? maxNovelty : 1, 'rgba(52,211,153,0.80)', 1.3);
    drawSeries('beatStrength', 1, 'rgba(245,158,11,0.95)', 2.0);

    drawAnalysisMarkers(ctx, analysis, xFor, padT, plotH);
    drawTimeAxis(ctx, duration, xFor, h, padL, plotW, muted);
  }

  function drawBeatEventsGraph(analysis) {
    var canvas = global.document.getElementById('ad-analysis-beats');
    if (!canvas) return;
    var g = analysisGraphContext(canvas, 520, 200);
    var ctx = g.ctx, w = g.w, h = g.h, grid = g.grid, muted = g.muted;
    ctx.clearRect(0, 0, w, h);
    var beats = analysis.beats || [];
    var timeline = analysis.timeline || [];
    var duration = Number(analysis.durationSeconds) ||
      (timeline.length ? Number(timeline[timeline.length - 1].time) : 0) || 1;
    var padL = 36, padB = 20, padT = 12, padR = 10;
    var plotW = Math.max(10, w - padL - padR);
    var plotH = Math.max(10, h - padB - padT);
    function xFor(time) { return padL + Math.max(0, Math.min(1, time / duration)) * plotW; }
    function yFor(value) { return padT + (1 - Math.max(0, Math.min(1, value))) * plotH; }

    ctx.strokeStyle = grid;
    ctx.fillStyle = muted;
    ctx.font = '10px system-ui, sans-serif';
    ctx.textAlign = 'right';
    for (var gy = 0; gy <= 1.0001; gy += 0.25) {
      var y = yFor(gy);
      ctx.beginPath(); ctx.moveTo(padL, y); ctx.lineTo(padL + plotW, y); ctx.stroke();
      ctx.fillText(gy.toFixed(2), padL - 4, y + 3);
    }
    drawAnalysisParts(ctx, analysis, xFor, padT, plotH);

    for (var i = 0; i < beats.length; i++) {
      var beat = beats[i];
      if (beat.isolated === true) continue;
      var strength = Math.max(0, Math.min(1, Number(beat.strength) || 0));
      var conf = Math.max(0, Math.min(1, Number(beat.confidence) || 0));
      ctx.beginPath();
      ctx.arc(xFor(beat.time), yFor(strength), 1.5 + conf * 1.7, 0, Math.PI * 2);
      ctx.fillStyle = 'rgba(96,165,250,' + (0.28 + 0.42 * conf).toFixed(2) + ')';
      ctx.fill();
    }
    for (var j = 0; j < beats.length; j++) {
      var iso = beats[j];
      if (iso.isolated !== true) continue;
      var s = Math.max(0, Math.min(1, Number(iso.strength) || 0));
      var c = Math.max(0, Math.min(1, Number(iso.confidence) || 0));
      var bx = xFor(iso.time);
      var by = yFor(s);
      ctx.beginPath();
      ctx.arc(bx, by, 2.5 + s * 2.8, 0, Math.PI * 2);
      ctx.fillStyle = 'rgba(255,138,76,' + (0.55 + 0.40 * c).toFixed(2) + ')';
      ctx.fill();
      ctx.strokeStyle = 'rgba(255,210,160,0.85)';
      ctx.lineWidth = 1;
      ctx.stroke();
    }
    drawAnalysisMarkers(ctx, analysis, xFor, padT, plotH);
    drawTimeAxis(ctx, duration, xFor, h, padL, plotW, muted);
  }

  function drawBpmSegmentsGraph(analysis) {
    var canvas = global.document.getElementById('ad-analysis-bpm');
    if (!canvas) return;
    var g = analysisGraphContext(canvas, 520, 200);
    var ctx = g.ctx, w = g.w, h = g.h, accent = g.accent, grid = g.grid, muted = g.muted;
    ctx.clearRect(0, 0, w, h);
    var segments = analysis.bpmSegments || [];
    if (!segments.length) {
      ctx.fillStyle = muted;
      ctx.font = '12px system-ui, sans-serif';
      ctx.textAlign = 'center';
      ctx.fillText('No BPM segments', w / 2, h / 2);
      return;
    }
    var duration = Number(analysis.durationSeconds) ||
      Math.max.apply(null, segments.map(function (s) { return Number(s.endSeconds) || 0; })) || 1;
    var minBpm = Number(analysis.bpm) || 1e9;
    var maxBpm = Number(analysis.bpm) || -1e9;
    segments.forEach(function (s) {
      var b = Number(s.bpm) || 0;
      if (b > 0) { minBpm = Math.min(minBpm, b); maxBpm = Math.max(maxBpm, b); }
    });
    if (minBpm > 1e8 || maxBpm < -1e8) { minBpm = 60; maxBpm = 180; }
    var range = Math.max(10, maxBpm - minBpm);
    minBpm = Math.max(0, minBpm - range * 0.18);
    maxBpm = maxBpm + range * 0.18;
    var padL = 42, padB = 20, padT = 12, padR = 10;
    var plotW = Math.max(10, w - padL - padR);
    var plotH = Math.max(10, h - padB - padT);
    function xFor(time) { return padL + Math.max(0, Math.min(1, time / duration)) * plotW; }
    function yFor(bpm) { return padT + (1 - (bpm - minBpm) / (maxBpm - minBpm)) * plotH; }

    ctx.strokeStyle = grid;
    ctx.fillStyle = muted;
    ctx.font = '10px system-ui, sans-serif';
    ctx.textAlign = 'right';
    for (var i = 0; i <= 4; i++) {
      var val = minBpm + (maxBpm - minBpm) * i / 4;
      var y = yFor(val);
      ctx.beginPath(); ctx.moveTo(padL, y); ctx.lineTo(padL + plotW, y); ctx.stroke();
      ctx.fillText(val.toFixed(0), padL - 5, y + 3);
    }
    drawAnalysisParts(ctx, analysis, xFor, padT, plotH);

    var globalBpm = Number(analysis.bpm) || 0;
    if (globalBpm > 0) {
      var gy = yFor(globalBpm);
      ctx.strokeStyle = hexToRgba(accent, 0.65);
      ctx.setLineDash([4, 4]);
      ctx.lineWidth = 1.2;
      ctx.beginPath(); ctx.moveTo(padL, gy); ctx.lineTo(padL + plotW, gy); ctx.stroke();
      ctx.setLineDash([]);
    }

    segments.forEach(function (seg) {
      var conf = Math.max(0, Math.min(1, Number(seg.confidence) || 0));
      var x0 = xFor(seg.startSeconds);
      var x1 = xFor(seg.endSeconds);
      var y = yFor(Number(seg.bpm) || 0);
      ctx.strokeStyle = hexToRgba(accent, 0.25 + 0.75 * conf);
      ctx.lineWidth = 3.2;
      ctx.lineCap = 'round';
      ctx.beginPath();
      ctx.moveTo(x0, y);
      ctx.lineTo(Math.max(x0 + 0.5, x1), y);
      ctx.stroke();
      ctx.fillStyle = hexToRgba(accent, 0.35 + 0.65 * conf);
      ctx.beginPath();
      ctx.arc(x0, y, 2.4, 0, Math.PI * 2);
      ctx.fill();
    });
    drawAnalysisMarkers(ctx, analysis, xFor, padT, plotH);
    drawTimeAxis(ctx, duration, xFor, h, padL, plotW, muted);
  }

  function drawQualityRadar(analysis) {
    var canvas = global.document.getElementById('ad-analysis-quality');
    if (!canvas) return;
    var g = analysisGraphContext(canvas, 220, 190);
    var ctx = g.ctx, w = g.w, h = g.h, accent = g.accent, grid = g.grid, muted = g.muted;
    ctx.clearRect(0, 0, w, h);

    var q = analysis.quality || {};
    var bitrateScore = q.lossless ? 1 : Math.max(0, Math.min(1, (Number(q.bitrateKbps) || 0) / 320));
    var resolutionScore = Math.max(0, Math.min(1, (Number(q.sampleRate) || 0) / 96000));
    var dynamicsScore = Math.max(0, Math.min(1, (Number(q.dynamicRangeDb) || 0) / 20));
    var clipScore = q.clipping ? 0.2 : 1;
    var overall = Math.max(0, Math.min(1, (Number(q.score) || 0) / 100));
    var values = [bitrateScore, resolutionScore, dynamicsScore, clipScore, overall];
    var labels = ['Bitrate', 'Resolution', 'Dynamics', 'Clean', 'Score'];

    var cx = w / 2, cy = h / 2 + 4;
    var radius = Math.max(24, Math.min(w, h) * 0.34);

    for (var ring = 1; ring <= 4; ring++) {
      ctx.beginPath();
      for (var i = 0; i <= values.length; i++) {
        var angle = -Math.PI / 2 + (i % values.length) * (Math.PI * 2 / values.length);
        var rr = radius * ring / 4;
        var x = cx + Math.cos(angle) * rr;
        var y = cy + Math.sin(angle) * rr;
        if (i === 0) ctx.moveTo(x, y); else ctx.lineTo(x, y);
      }
      ctx.strokeStyle = grid;
      ctx.lineWidth = 1;
      ctx.stroke();
    }

    // Confidence additionally encoded as dashed inner polygon and center value.
    ctx.beginPath();
    for (var v = 0; v < values.length; v++) {
      var va = -Math.PI / 2 + v * (Math.PI * 2 / values.length);
      var vr = radius * values[v];
      var vx = cx + Math.cos(va) * vr;
      var vy = cy + Math.sin(va) * vr;
      if (v === 0) ctx.moveTo(vx, vy); else ctx.lineTo(vx, vy);
    }
    ctx.closePath();
    ctx.fillStyle = hexToRgba(accent, 0.25);
    ctx.fill();
    ctx.strokeStyle = accent;
    ctx.lineWidth = 2;
    ctx.stroke();

    ctx.fillStyle = muted;
    ctx.font = '10px system-ui, sans-serif';
    ctx.textAlign = 'center';
    for (var l = 0; l < labels.length; l++) {
      var la = -Math.PI / 2 + l * (Math.PI * 2 / labels.length);
      ctx.fillText(labels[l], cx + Math.cos(la) * (radius + 14), cy + Math.sin(la) * (radius + 14) + 3);
    }
  }

  // ── Progress-bar chapters, drops and BPM badge ──────────────────────────
  function partClass(type) {
    switch (String(type || '').toLowerCase()) {
      case 'intro': return 'is-intro';
      case 'verse': return 'is-verse';
      case 'pre-chorus': return 'is-prechorus';
      case 'chorus': return 'is-chorus';
      case 'bridge': return 'is-bridge';
      case 'outro': return 'is-outro';
      default: return 'is-full';
    }
  }

  function clampPercent(value) {
    return Math.max(0, Math.min(100, Number(value) || 0));
  }

  function seekTo(seconds, duration) {
    if (!isFinite(seconds) || !isFinite(duration) || duration <= 0) return;
    request('seek', { position: clampPercent(seconds / duration * 100) / 100 })
      .catch(function () { });
  }

  function renderTrackMarkers() {
    var analysis = state.progressAnalysis;
    if (analysis && state.currentSongPath && !samePath(analysis.songPath, state.currentSongPath))
      analysis = null;

    renderMarkerLayer('progress-track', 'ad-progress-markers', analysis);
    renderMarkerLayer('exp-progress-track', 'ad-exp-progress-markers', analysis);
    renderMobileMarkers(analysis);
  }

  function renderMarkerLayer(trackId, layerId, analysis) {
    var doc = global.document;
    if (!doc) return;
    var track = doc.getElementById(trackId);
    if (!track) return;

    var layer = doc.getElementById(layerId);
    if (!layer) {
      layer = doc.createElement('div');
      layer.id = layerId;
      layer.className = 'ad-progress-markers';
      track.appendChild(layer);
    }
    populateMarkerLayer(layer, analysis);
  }

  function renderMobileMarkers(analysis) {
    var doc = global.document;
    if (!doc) return;
    var seek = doc.getElementById('mm-seek');
    if (!seek) return;

    var wrap = doc.getElementById('ad-mm-seek-wrap');
    if (!wrap) {
      wrap = doc.createElement('div');
      wrap.id = 'ad-mm-seek-wrap';
      wrap.className = 'ad-mm-seek-wrap';
      seek.parentNode.insertBefore(wrap, seek);
      wrap.appendChild(seek);
      var layer = doc.createElement('div');
      layer.id = 'ad-mm-markers';
      layer.className = 'ad-progress-markers ad-mobile-markers';
      wrap.appendChild(layer);
    }
    populateMarkerLayer(doc.getElementById('ad-mm-markers'), analysis);
  }

  function populateMarkerLayer(layer, analysis) {
    if (!layer) return;
    layer.innerHTML = '';

    var duration = analysis ? Number(analysis.durationSeconds) || 0 : 0;
    if (!analysis || duration <= 0) {
      layer.hidden = true;
      return;
    }
    layer.hidden = false;

    var parts = analysis.parts || [];
    for (var i = 0; i < parts.length; i++) {
      var part = parts[i];
      var start = clampPercent((Number(part.startSeconds) || 0) / duration * 100);
      var end = clampPercent((Number(part.endSeconds) || 0) / duration * 100);
      var cls = partClass(part.type);

      var band = global.document.createElement('div');
      band.className = 'ad-chapter-band ' + cls;
      band.style.left = start + '%';
      band.style.width = Math.max(0.3, end - start) + '%';
      band.title = (part.label || part.type) + ' · ' + formatTimestamp(part.startSeconds) + '–' + formatTimestamp(part.endSeconds);
      layer.appendChild(band);

      var chapter = global.document.createElement('button');
      chapter.type = 'button';
      chapter.className = 'ad-chapter ' + cls;
      chapter.style.left = start + '%';
      chapter.dataset.time = part.startSeconds;
      chapter.title = band.title;
      chapter.innerHTML = '<span class="ad-marker-label' + labelEdgeClass(start) + '">' +
        esc(part.label || part.type) + ' · ' + formatTimestamp(part.startSeconds) + '</span>';
      bindMarkerHover(chapter, layer);
      chapter.addEventListener('mousedown', function (event) { event.stopPropagation(); });
      chapter.addEventListener('touchstart', function (event) { event.stopPropagation(); }, { passive: true });
      chapter.addEventListener('click', function (event) {
        event.stopPropagation();
        seekTo(parseFloat(this.dataset.time), duration);
      });
      layer.appendChild(chapter);
    }

    var drops = analysis.drops || [];
    for (var d = 0; d < drops.length; d++) {
      var drop = drops[d];
      var at = clampPercent((Number(drop.time) || 0) / duration * 100);
      var pin = global.document.createElement('button');
      pin.type = 'button';
      pin.className = 'ad-drop-pin';
      pin.style.left = at + '%';
      pin.dataset.time = drop.time;
      pin.title = (drop.label || 'Drop') + ' · ' + formatTimestamp(drop.time);
      pin.innerHTML = '<span class="ad-marker-label' + labelEdgeClass(at) + '">' +
        esc(drop.label || 'Drop') + ' · ' + formatTimestamp(drop.time) + '</span>';
      bindMarkerHover(pin, layer);
      pin.addEventListener('mousedown', function (event) { event.stopPropagation(); });
      pin.addEventListener('touchstart', function (event) { event.stopPropagation(); }, { passive: true });
      pin.addEventListener('click', function (event) {
        event.stopPropagation();
        seekTo(parseFloat(this.dataset.time), duration);
      });
      layer.appendChild(pin);
    }
  }

  // Keep tooltips inside the bar at the edges (otherwise the first chapter's
  // label sat over the current-time text on the left).
  function labelEdgeClass(percent) {
    if (percent < 12) return ' is-start';
    if (percent > 88) return ' is-end';
    return '';
  }

  function bindMarkerHover(marker, layer) {
    var track = layer.parentElement;
    function enter() { if (track) track.classList.add('ad-marker-hover'); }
    function leave() { if (track) track.classList.remove('ad-marker-hover'); }
    marker.addEventListener('mouseenter', enter);
    marker.addEventListener('mouseleave', leave);
    marker.addEventListener('focus', enter);
    marker.addEventListener('blur', leave);
  }

  function updateBpmBadge() {
    var bpm = state.progressAnalysis ? Math.round(Number(state.progressAnalysis.bpm) || 0) : 0;
    if (bpm <= 0) bpm = 0;

    upsertBpmPill('player-bar-quality', 'ad-bpm-player', bpm);
    upsertBpmPill('expanded-quality', 'ad-bpm-expanded', bpm);
    updateMobileBpmBadge(bpm);
  }

  function handleKaraokeGeneration(data) {
    if (!data) return;
    if (state.karaokeClearTimer) {
      clearTimeout(state.karaokeClearTimer);
      state.karaokeClearTimer = null;
    }

    state.karaokeTitle = data.title || state.karaokeTitle || '';
    if (data.error) {
      state.karaokeGenerating = false;
      state.karaokeProgress = 0;
      state.karaokeError = data.error;
      state.karaokeStage = 'Karaoke generation failed';
    } else if ((Number(data.progress) || 0) >= 1) {
      state.karaokeGenerating = false;
      state.karaokeProgress = 1;
      state.karaokeError = '';
      state.karaokeStage = 'Karaoke ready';
      state.karaokeClearTimer = setTimeout(function () {
        state.karaokeProgress = 0;
        state.karaokeStage = '';
        updateKaraokePill();
      }, 2500);
    } else if ((Number(data.progress) || 0) > 0 || data.stage) {
      state.karaokeGenerating = true;
      state.karaokeProgress = Number(data.progress) || 0;
      state.karaokeError = '';
      state.karaokeStage = data.stage || 'Creating karaoke version';
    } else {
      state.karaokeGenerating = false;
      state.karaokeProgress = 0;
      state.karaokeError = '';
      state.karaokeStage = '';
    }
    updateKaraokePill();
  }

  function updateKaraokePill() {
    var progress = Math.max(0, Math.min(100, Math.round((state.karaokeProgress || 0) * 100)));
    var visible = state.karaokeGenerating || !!state.karaokeError || progress >= 100;
    var html;
    if (state.karaokeError) {
      html = '<i class="fas fa-triangle-exclamation"></i> Karaoke failed';
    } else if (state.karaokeGenerating) {
      html = '<i class="fas fa-circle-notch fa-spin"></i> Karaoke ' + progress + '%';
    } else {
      html = '<i class="fas fa-check"></i> Karaoke ready';
    }
    var title = state.karaokeError || (state.karaokeTitle
      ? state.karaokeTitle + ' · ' + (state.karaokeStage || 'Creating karaoke version')
      : (state.karaokeStage || 'Creating karaoke version'));

    upsertKaraokePill('player-bar-quality', 'ad-karaoke-player', visible, html, title);
    upsertKaraokePill('expanded-quality', 'ad-karaoke-expanded', visible, html, title);
    updateMobileKaraoke(visible, html, title);
  }

  function upsertKaraokePill(anchorId, id, visible, html, title) {
    var doc = global.document;
    if (!doc) return;
    var anchor = doc.getElementById(anchorId);
    if (!anchor) return;
    var pill = doc.getElementById(id);
    if (!visible) {
      if (pill) pill.remove();
      return;
    }
    if (!pill) {
      pill = doc.createElement('span');
      pill.id = id;
      pill.className = 'pill ad-karaoke-pending' + (state.karaokeError ? ' is-error' : '');
      if (anchor.parentNode) anchor.parentNode.insertBefore(pill, anchor.nextSibling);
    }
    pill.classList.toggle('is-error', !!state.karaokeError);
    if (pill.innerHTML !== html) pill.innerHTML = html;
    pill.title = title;
  }

  function updateMobileKaraoke(visible, html, title) {
    var doc = global.document;
    if (!doc) return;
    if (doc.documentElement.getAttribute('data-shell') !== 'mobile') return;
    var top = doc.querySelector('.mm-player-top');
    var pill = doc.getElementById('ad-karaoke-pill');
    if (top) {
      if (!pill) {
        pill = doc.createElement('span');
        pill.id = 'ad-karaoke-pill';
        pill.className = 'mm-pill-btn ad-karaoke-pending';
        top.appendChild(pill);
      }
      pill.hidden = !visible;
      if (visible && pill.innerHTML !== html) pill.innerHTML = html;
      pill.title = title;
      pill.classList.toggle('is-error', !!state.karaokeError);
    }

    // On mobile the player tab may not be the visible tab (e.g. starting a song
    // from the library). Keep a floating indicator visible during the delayed
    // start as well.
    var globalPill = doc.getElementById('ad-karaoke-global');
    if (!globalPill) {
      globalPill = doc.createElement('div');
      globalPill.id = 'ad-karaoke-global';
      globalPill.className = 'ad-karaoke-global ad-karaoke-pending';
      doc.body.appendChild(globalPill);
    }
    var playerView = doc.getElementById('mm-view-player');
    var playerVisible = playerView && !playerView.hidden;
    globalPill.hidden = !visible || playerVisible;
    if (visible && globalPill.innerHTML !== html) globalPill.innerHTML = html;
    globalPill.title = title;
    globalPill.classList.toggle('is-error', !!state.karaokeError);

    var meta = doc.getElementById('mm-options-meta');
    if (meta) {
      var badge = doc.getElementById('ad-karaoke-mobile');
      if (!visible) {
        if (badge) badge.remove();
      } else {
        if (!badge) {
          badge = doc.createElement('span');
          badge.id = 'ad-karaoke-mobile';
          badge.className = 'mm-badge ad-karaoke-pending';
          meta.appendChild(badge);
        }
        badge.classList.toggle('is-error', !!state.karaokeError);
        if (badge.innerHTML !== html) badge.innerHTML = html;
        badge.title = title;
      }
    }
  }

  function updateAnalysisPendingUi() {
    if (state.analysisPending && state.analysisPendingSince &&
        Date.now() - state.analysisPendingSince > 180000) {
      state.analysisPending = false;
      state.analysisPendingProgress = 0;
      state.analysisPendingSince = 0;
    }

    var pending = !!state.analysisPending && !!state.currentSongPath;
    if (pending) ensureMaintenanceTicker();
    var progress = Math.max(0, Math.min(100, Math.round((state.analysisPendingProgress || 0) * 100)));
    var label = progress > 0 ? 'Analyzing ' + progress + '%' : 'Analyzing';
    var html = '<i class="fas fa-circle-notch fa-spin"></i> ' + label;

    upsertAnalysisPendingPill('player-bar-quality', 'ad-analysis-pending-player', pending, html);
    upsertAnalysisPendingPill('expanded-quality', 'ad-analysis-pending-expanded', pending, html);
    updateMobileAnalysisPending(pending, html);
  }

  function upsertAnalysisPendingPill(anchorId, id, pending, html) {
    var doc = global.document;
    if (!doc) return;
    var anchor = doc.getElementById(anchorId);
    if (!anchor) return;
    var pill = doc.getElementById(id);

    if (!pending) {
      if (pill) pill.remove();
      return;
    }

    if (!pill) {
      pill = doc.createElement('span');
      pill.id = id;
      pill.className = 'pill ad-analysis-pending';
      if (anchor.parentNode) anchor.parentNode.insertBefore(pill, anchor.nextSibling);
    }
    if (pill.innerHTML !== html) pill.innerHTML = html;
    pill.title = 'Automatic song analysis is running';
  }

  function updateMobileAnalysisPending(pending, html) {
    var doc = global.document;
    if (!doc) return;

    var top = doc.querySelector('.mm-player-top');
    var pill = doc.getElementById('ad-analysis-pill');
    if (top) {
      if (!pill) {
        pill = doc.createElement('span');
        pill.id = 'ad-analysis-pill';
        pill.className = 'mm-pill-btn ad-analysis-pending ad-analysis-pill';
        top.appendChild(pill);
      }
      pill.hidden = !pending;
      if (pending && pill.innerHTML !== html) pill.innerHTML = html;
    }

    var meta = doc.getElementById('mm-options-meta');
    if (meta) {
      var badge = doc.getElementById('ad-analysis-pending-mobile');
      if (!pending) {
        if (badge) badge.remove();
      } else {
        if (!badge) {
          badge = doc.createElement('span');
          badge.id = 'ad-analysis-pending-mobile';
          badge.className = 'mm-badge ad-analysis-pending';
          meta.appendChild(badge);
        }
        if (badge.innerHTML !== html) badge.innerHTML = html;
      }
    }
  }

  function upsertBpmPill(anchorId, id, bpm) {
    var doc = global.document;
    if (!doc) return;
    var anchor = doc.getElementById(anchorId);
    if (!anchor) return;
    var pill = doc.getElementById(id);

    if (bpm <= 0) {
      if (pill) pill.remove();
      return;
    }

    if (!pill) {
      pill = doc.createElement('span');
      pill.id = id;
      pill.className = 'pill ad-bpm-pill';
      if (anchor.parentNode) anchor.parentNode.insertBefore(pill, anchor.nextSibling);
    }
    var text = '<i class="fas fa-wave-square"></i> ' + bpm + ' BPM';
    if (pill.innerHTML !== text) pill.innerHTML = text;
    pill.title = bpm + ' BPM (detected from the audio)';
  }

  function updateMobileBpmBadge(bpm) {
    var doc = global.document;
    if (!doc) return;
    var hostEl = doc.getElementById('mm-options-meta');
    if (!hostEl) return;
    var badge = doc.getElementById('ad-bpm-mobile');

    if (bpm <= 0) {
      if (badge) badge.remove();
      return;
    }

    if (!badge) {
      badge = doc.createElement('span');
      badge.id = 'ad-bpm-mobile';
      badge.className = 'mm-badge ad-bpm-badge';
      hostEl.appendChild(badge);
    }
    var text = '<i class="fas fa-wave-square"></i><span>' + bpm + ' BPM</span>';
    if (badge.innerHTML !== text) badge.innerHTML = text;
  }

  // ── Chapter markers in the lyrics views ────────────────────────────────
  function decorateLyrics() {
    var doc = global.document;
    if (!doc) return;
    var parts = state.progressAnalysis && state.progressAnalysis.parts
      ? state.progressAnalysis.parts
      : [];

    decorateLyricsContainer(doc.getElementById('expanded-lyrics'), '.lyrics-line', parts);
    decorateLyricsContainer(doc.getElementById('mm-lyrics'), '.mm-line', parts);
  }

  function decorateLyricsContainer(container, lineSelector, parts) {
    if (!container) return;

    var oldMarkers = container.querySelectorAll('.lyrics-chapter-marker');
    for (var m = 0; m < oldMarkers.length; m++) oldMarkers[m].remove();

    var lines = container.querySelectorAll(lineSelector + '[data-time]');
    for (var i = 0; i < lines.length; i++) lines[i].removeAttribute('data-part');

    if (!parts.length || lines.length === 0) return;

    var sorted = parts.slice().sort(function (a, b) { return a.startSeconds - b.startSeconds; });

    for (var p = 0; p < sorted.length; p++) {
      var part = sorted[p];
      var target = global.SongRequestKaraoke &&
        global.SongRequestKaraoke.chooseLineForTime
        ? global.SongRequestKaraoke.chooseLineForTime(container, part.startSeconds)
        : null;
      if (!target) continue;

      var marker = global.document.createElement('div');
      marker.className = 'lyrics-chapter-marker ' + partClass(part.type);
      marker.innerHTML = '<span class="lyrics-chapter-label">' + esc(part.label || part.type) + '</span>' +
        '<small>' + formatTimestamp(part.startSeconds) + '</small>';
      target.parentNode.insertBefore(marker, target);
    }

    // Tint every synced line by its chapter (persistent data attribute survives
    // the players rewriting className for the active-line highlight).
    for (var n = 0; n < lines.length; n++) {
      var lineTime = Number(lines[n].dataset.time);
      if (!isFinite(lineTime)) continue;
      var current = null;
      for (var c = 0; c < sorted.length; c++) {
        if (sorted[c].startSeconds <= lineTime + 0.01) current = sorted[c];
        else break;
      }
      if (current) lines[n].dataset.part = current.type;
    }
  }

  function setAnalysisTarget(target) {
    state.analysisTarget = target || null;
    state.analysis = null;
    state.analysisLoading = false;
    state.analysisTab = 'overview';
    state.analysisBeatFilter = 'all';
  }

  // ── Bootstrap ──────────────────────────────────────────────────────────
  registerHandler();

  var api = {
    openEqualizer: function () { open('equalizer'); },
    openSleepTimer: function () { open('sleep'); },
    openAnalysis: function (target) { setAnalysisTarget(target); open('analysis'); },
    close: close,
    formatRemaining: formatRemaining,
    refresh: refreshStates,
    getChapters: function () {
      return state.progressAnalysis && state.progressAnalysis.parts
        ? state.progressAnalysis.parts
        : [];
    },
    decorateLyrics: decorateLyrics,
    _state: state
  };
  global.SongRequestAdvancedAudio = api;

  function bindToolbarButtons() {
    var doc = global.document;
    if (!doc) return;
    var bindings = [
      ['btn-equalizer', function () { open('equalizer'); }],
      ['btn-sleep-timer', function () { open('sleep'); }],
      ['btn-analysis', function () { api.openAnalysis(); }]
    ];
    bindings.forEach(function (entry) {
      var button = doc.getElementById(entry[0]);
      if (button && !button.dataset.adBound) {
        button.dataset.adBound = '1';
        button.addEventListener('click', entry[1]);
      }
    });
  }
  bindToolbarButtons();

  // Idle maintenance timer: only runs while a sleep timer countdown or a pending
  // song analysis is actually displayed, instead of waking the page every second
  // for the whole session.
  var maintenanceTimer = null;

  function tickMaintenance() {
    updateSleepPill();
    updateAnalysisPendingUi();
    var sleepActive = !!(state.sleep && state.sleep.isActive);
    var pendingActive = !!(state.analysisPending && state.currentSongPath);
    if (sleepActive || pendingActive) return;
    if (maintenanceTimer) {
      clearInterval(maintenanceTimer);
      maintenanceTimer = null;
    }
  }

  function ensureMaintenanceTicker() {
    if (maintenanceTimer) return;
    maintenanceTimer = setInterval(tickMaintenance, 1000);
  }

  // Pick up an already-running timer when the page loads/reloads. Deferring lets
  // the page register its own music bridge first.
  setTimeout(function () { refreshStates(); }, 400);

})(typeof window !== 'undefined' ? window : globalThis);
