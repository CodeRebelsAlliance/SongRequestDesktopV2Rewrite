(function () {
  'use strict';

  // ── Small helpers ────────────────────────────────────────
  function $(id) { return document.getElementById(id); }

  function esc(value) {
    return String(value == null ? '' : value)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
  }

  function formatTime(seconds) {
    if (!isFinite(seconds) || seconds < 0) seconds = 0;
    var total = Math.floor(seconds);
    var h = Math.floor(total / 3600);
    var m = Math.floor((total % 3600) / 60);
    var s = total % 60;
    if (h > 0) return h + ':' + (m < 10 ? '0' : '') + m + ':' + (s < 10 ? '0' : '') + s;
    return m + ':' + (s < 10 ? '0' : '') + s;
  }

  function parseDuration(text) {
    if (!text) return 0;
    var parts = String(text).split(':').map(function (p) { return parseInt(p, 10) || 0; });
    if (parts.length === 3) return parts[0] * 3600 + parts[1] * 60 + parts[2];
    if (parts.length === 2) return parts[0] * 60 + parts[1];
    return parts[0] || 0;
  }

  function relativeTime(value) {
    if (!value) return '';
    var then = new Date(value);
    if (isNaN(then.getTime())) return '';
    var secs = Math.max(0, Math.round((Date.now() - then.getTime()) / 1000));
    if (secs < 60) return 'just now';
    var mins = Math.round(secs / 60);
    if (mins < 60) return mins + 'm ago';
    var hours = Math.round(mins / 60);
    if (hours < 24) return hours + 'h ago';
    var days = Math.round(hours / 24);
    if (days < 7) return days + 'd ago';
    return then.toLocaleDateString(undefined, { month: 'short', day: 'numeric' });
  }

  // Small transient message (no external library).
  function toast(message, type) {
    var host = $('mm-toasts');
    if (!host) {
      host = document.createElement('div');
      host.id = 'mm-toasts';
      document.body.appendChild(host);
    }

    var el = document.createElement('div');
    el.className = 'mm-toast' + (type ? ' is-' + type : '');
    el.textContent = message;
    host.appendChild(el);

    setTimeout(function () { el.classList.add('is-out'); }, 2200);
    setTimeout(function () { if (el.parentNode) el.remove(); }, 2700);
  }

  function plIconName(name) {
    return window.SongRequestPlaylistIcons
      ? window.SongRequestPlaylistIcons.normalize(name)
      : (name && /^fa-[a-z0-9-]+$/.test(name) ? name : 'fa-list');
  }

  function plIconHtml(name) {
    return '<i class="fas ' + plIconName(name) + '"></i>';
  }

  // ── Host bridge ──────────────────────────────────────────
  var pending = {};
  var requestId = 0;

  function request(method, params, timeoutMs) {
    return new Promise(function (resolve, reject) {
      var id = ++requestId;
      var timer = setTimeout(function () {
        delete pending[id];
        reject(new Error('timeout: ' + method));
      }, timeoutMs || 30000);
      pending[id] = { resolve: resolve, timer: timer };

      var message = { type: 'request', id: id, method: method };
      if (params) for (var key in params) message[key] = params[key];

      if (!SongRequestHost.sendToHost(JSON.stringify(message))) {
        clearTimeout(timer);
        delete pending[id];
        reject(new Error('no host channel'));
      }
    });
  }

  function send(method, params) {
    var message = { type: 'request', id: 0, method: method };
    if (params) for (var key in params) message[key] = params[key];
    SongRequestHost.sendToHost(JSON.stringify(message));
  }

  SongRequestHost.registerHostMessageHandler(function (raw) {
    try {
      var message = JSON.parse(raw);

      if (message.type === 'response') {
        var entry = pending[message.id];
        if (entry) {
          clearTimeout(entry.timer);
          delete pending[message.id];
          entry.resolve(message.result);
        }
        return;
      }

      if (message.type === 'event') onEvent(message.eventName, message.data || {});
    } catch (error) { /* ignore malformed host messages */ }
  });

  // ── State ────────────────────────────────────────────────
  var currentTab = 'home';
  var lyricsOpen = false;
  var settingsReturnTab = 'home';
  var mobilePlayerSettings = null;

  var now = { title: '', artist: '', art: '', playing: false, time: 0, total: 0, quality: null, lyricsSource: '', analysis: null, karaokeReady: false, karaokeMode: false };
  var seekDragging = false;

  var queue = [];
  var playlistQueue = [];
  var autoplayQueue = [];
  var autoplayEnabled = false;
  var queueHistory = [];
  var queueScrollPending = true;
  var queueCurrentPath = null;
  var queueRenderLimit = 150;
  var currentPlaylist = null;
  var playlistReturnTab = 'library';
  var playlistIconSelection = 'fa-list';
  var playlistRenderToken = 0;
  var playlistSelecting = false;
  var playlistSelection = {};
  var currentAlbum = null;
  var albumReturnTab = 'home';
  var albumLoadToken = 0;
  var currentArtist = null;
  var artistReturnTab = 'home';
  var artistLoadToken = 0;
  var playerReturnTab = 'home';
  var playerOpenedLocally = false;
  // The queue sheet is usually closed. Rendering it on every host update was a
  // large part of the input lag while queuing; only build it when visible.
  var queueDirty = true;
  var queueSignature = '';
  var queueSelecting = false;
  var queueSelection = {};

  var feed = null;
  var feedAt = 0;

  var lib = { mode: 'overview', page: 0, total: 0, loading: false, query: '', sortBy: 'title', descending: false };
  var libSongs = [];
  var recentSongs = [];
  var playlists = [];
  var overviewPlaylists = [];
  var overviewRecent = [];
  var overviewAt = 0;
  var recentAt = 0;
  var playlistsAt = 0;
  var libAt = 0;
  var libKey = '';
  var libSelecting = false;
  var selectedSongIds = {};
  var LIB_SORTS = [
    { id: 'title', label: 'Title', descending: false },
    { id: 'artist', label: 'Artist', descending: false },
    { id: 'dateAdded', label: 'Recently added', descending: true },
    { id: 'playCount', label: 'Most played', descending: true }
  ];
  (function restoreLibrarySort() {
    try {
      var saved = JSON.parse(localStorage.getItem('sr-mobile-library-sort') || 'null');
      if (saved && LIB_SORTS.some(function (s) { return s.id === saved.id; })) {
        lib.sortBy = saved.id;
        lib.descending = !!saved.descending;
      }
    } catch (_) { }
  })();

  var lyrics = { synced: [], plain: [], active: -1, syncOffset: 0, fontScale: 1, hidden: false };
  var lastLyricHighlightTime = -1;
  // Lyrics are only turned into DOM while the lyrics view is open. The payload
  // is kept so opening the view is instant.
  var lyricData = null;
  var lyricLineEls = [];
  var lyricTimeline = [];
  var lyricsDirty = true;
  var karaokeSettingFromPayload = false;
  var lastColors = '';
  var viewAnimTimer = null;
  var nativeMiniVisible = null;
  var nativePlayerExpanded = false;
  var stateResyncTimer = null;

  // First-load veil on the music page. It continues the cinematic launch into
  // the actual Home/Library content instead of showing an empty list.
  var bootEl = $('mm-boot');
  var bootActivated = false;
  var bootShown = false;
  var bootReady = false;
  var bootMinUntil = 0;
  var bootTimer = null;
  setTimeout(function () {
    if (bootEl && !bootEl.hidden) {
      bootShown = true;
      bootReady = true;
      maybeFinishBoot();
    }
  }, 4500);

  // ── Element refs ─────────────────────────────────────────
  var appEl = $('mm-app');
  var views = {
    home: $('mm-view-home'),
    library: $('mm-view-library'),
    player: $('mm-view-player'),
    settings: $('mm-view-settings'),
    share: $('mm-view-share'),
    playlist: $('mm-view-playlist'),
    album: $('mm-view-album'),
    artist: $('mm-view-artist'),
  };

  var playback = { volume: 0.8, crossfade: 4 };
  var share = { sharing: false, receiving: false, status: 'idle', sessionId: null, volume: 1 };
  var lastQuery = '';
  var repeatEnabled = false;

  var playerView = views.player;
  var artWrap = $('mm-art-wrap');
  var artEl = $('mm-art');
  var titleEl = $('mm-title');
  var artistEl = $('mm-artist');
  var mmAiBadge = $('mm-ai-badge');
  var lyricsEl = $('mm-lyrics');
  var lyricsToggle = $('mm-lyrics-toggle');
  var lyricsSettingsToggle = $('mm-lyrics-settings-toggle');
  var lyricsSheetOpen = false;
  var playBtn = $('mm-play');
  var repeatBtn = $('mm-repeat');
  var queueToggle = $('mm-queue-toggle');
  var seekEl = $('mm-seek');
  var curEl = $('mm-cur');
  var totalEl = $('mm-total');

  function applyMobileAiBadge(active, modelName) {
    if (!mmAiBadge) return;
    mmAiBadge.hidden = !active;
    mmAiBadge.title = active
      ? 'AI vocal removal active' + (modelName ? ' · ' + modelName : '')
      : 'AI vocal removal is not active';
  }

  var miniEl = $('mm-mini');
  var miniArt = $('mm-mini-art');
  var miniTitle = $('mm-mini-title');
  var miniArtist = $('mm-mini-artist');
  var miniPlay = $('mm-mini-play');

  var queueEl = $('mm-queue');
  var queueScrim = $('mm-queue-scrim');
  var queueListEl = $('mm-queue-list');

  function setNativePlayerExpanded(expanded) {
    expanded = !!expanded;
    if (nativePlayerExpanded === expanded) return;
    nativePlayerExpanded = expanded;
    send('mobilePlayerExpanded', { expanded: expanded });
  }

  function syncNativeMiniVisibility(show) {
    show = !!show;
    if (nativeMiniVisible === show) return;
    nativeMiniVisible = show;
    send('mobileMiniVisible', { visible: show });
  }

  function scheduleStateResync() {
    if (stateResyncTimer) return;
    stateResyncTimer = setTimeout(function () {
      stateResyncTimer = null;
      send('musicPlayerReady');
      if (currentTab === 'home') loadHomeFeed(false);
      if (currentTab === 'library') loadLibrary(false);
      if (currentTab === 'playlist') reloadPlaylist();
    }, 200);
  }

  function focusHomeSearch() {
    if (currentTab !== 'home') setTab('home');
    var input = $('mm-home-search');
    if (!input) return;
    // Focus after the home view has been shown so the keyboard opens reliably.
    requestAnimationFrame(function () {
      try {
        input.focus();
        if (input.setSelectionRange) input.setSelectionRange(input.value.length, input.value.length);
      } catch (_) { }
    });
  }

  // Mini player -> full player. When the music page is already the visible
  // native page this is a local view switch, so album/artist/playlist detail
  // views (which are not native tabs) can be returned to on swipe-down.
  function openPlayerFromMini() {
    if (currentTab !== 'player') playerReturnTab = currentTab;
    playerOpenedLocally = true;
    setNativePlayerExpanded(true);
    setTab('player');
  }

  function closePlayerView() {
    if (playerOpenedLocally) {
      playerOpenedLocally = false;
      setTab(playerReturnTab || 'home');
      return;
    }
    send('mobileClosePlayer');
  }

  // A short transform/opacity enter keeps tab changes feeling connected without
  // animating layout (which is what made the old player stutter).
  function animateView(tab) {
    var el = views[tab];
    if (!el) return;
    el.classList.remove('is-entering');
    // Restart the animation even when switching back to the same view.
    void el.offsetWidth;
    el.classList.add('is-entering');
    clearTimeout(viewAnimTimer);
    viewAnimTimer = setTimeout(function () { el.classList.remove('is-entering'); }, 220);
  }

  function bootNow() {
    return (window.performance && performance.now) ? performance.now() : Date.now();
  }

  function activateBoot() {
    if (!bootEl || bootActivated) return;
    bootActivated = true;
    bootMinUntil = bootNow() + 480;
    maybeFinishBoot();
  }

  function markBootReady() {
    if (!bootEl) return;
    // The first mobileTab message can be sent before this page's host handler is
    // registered (especially for a prewarmed page), leaving the veil stuck until
    // the user taps the navbar. Content being rendered is enough to show/hide it.
    if (!bootShown) {
      bootShown = true;
      bootMinUntil = bootNow() + 180;
    }
    bootReady = true;
    maybeFinishBoot();
  }

  function forceFinishBoot() {
    if (!bootShown) return;
    bootReady = true;
    maybeFinishBoot();
  }

  function showBoot() {
    if (bootEl && bootEl.hidden) return;
    if (!bootShown) bootMinUntil = bootNow() + 480;
    bootShown = true;
    activateBoot();
    // A page that is visible but slow (or has no data) must not keep the veil
    // forever; the skeleton/empty state is already behind it.
    setTimeout(forceFinishBoot, 2400);
    maybeFinishBoot();
  }

  function maybeFinishBoot() {
    if (!bootEl || bootEl.hidden || !bootShown || !bootActivated || !bootReady) return;
    var wait = bootMinUntil - bootNow();
    if (wait > 0) {
      if (!bootTimer) {
        bootTimer = setTimeout(function () {
          bootTimer = null;
          maybeFinishBoot();
        }, wait);
      }
      return;
    }
    bootEl.classList.add('is-leaving');
    setTimeout(function () { bootEl.hidden = true; }, 480);
  }

  function setTab(tab) {
    if (tab === 'queue') {
      openQueue();
      return;
    }

    // The car navigation exposes Playlists as its own tab; it reuses the
    // library view so the same list/search code serves both destinations.
    var libraryMode = null;
    if (tab === 'playlists') {
      libraryMode = 'playlists';
      tab = 'library';
    }

    if (!views[tab]) tab = 'home';
    // Player settings opened from the expanded player is still presented over
    // that full-screen player, so the native navigation bar must stay hidden
    // until we actually leave the player/settings flow.
    var keepPlayerExpanded = tab === 'settings' && currentTab === 'player' && nativePlayerExpanded;
    if (tab !== 'playlist') playlistRenderToken++;
    if (tab !== 'playlist' && playlistSelecting) setPlaylistSelecting(false);
    if (tab !== 'player') playerOpenedLocally = false;
    if (libSelecting && tab !== 'library') setLibrarySelecting(false);
    currentTab = tab;
    activateBoot();
    updateLyricsScreenAwake();

    for (var name in views) views[name].hidden = name !== tab;
    animateView(tab);

    closeQueue(false);
    updateMini();
    if (tab !== 'player' && !keepPlayerExpanded && nativePlayerExpanded) setNativePlayerExpanded(false);

    if (tab === 'home') loadHomeFeed(false);
    if (tab === 'library') {
      if (libraryMode) {
        if (lib.mode === libraryMode) loadLibrary(false);
        else setLibraryMode(libraryMode);
      } else if (document.documentElement.getAttribute('data-car') === '1') {
        // The car's Library tab is the searchable song list; Playlists has its
        // own tab, so do not inherit the previous chip selection here.
        if (lib.mode !== 'songs') setLibraryMode('songs');
        else loadLibrary(false);
      } else {
        loadLibrary(false);
      }
    }
    if (tab === 'player') { updatePlayer(); markBootReady(); }
    if (tab === 'settings') openPlayerSettingsTab(false);
    if (tab === 'share') loadShareStatus();
  }

  function openPlayerSettingsTab(returnToPrevious) {
    if (returnToPrevious !== false && currentTab !== 'settings') settingsReturnTab = currentTab;
    if (currentTab !== 'settings') {
      var wasLocalPlayer = playerOpenedLocally;
      setTab('settings');
      playerOpenedLocally = wasLocalPlayer;
      return;
    }
    renderSettingsBadges();
    if (!mobilePlayerSettings && window.SongRequestPlayerSettings) {
      mobilePlayerSettings = window.SongRequestPlayerSettings.mount({
        container: $('mm-player-settings'),
        request: request,
        send: send,
        toast: toast,
        getPlayback: function () {
          return { volume: playback.volume, crossfade: playback.crossfade };
        },
        onVolume: function (value) { playback.volume = value; },
        onCrossfade: function (value) { playback.crossfade = value; },
        onKaraokeMode: function (enabled) {
          karaokeSettingFromPayload = true;
          if (window.SongRequestKaraoke) window.SongRequestKaraoke.setEnabled(enabled);
        },
        onLyricsChanged: function (scale, hidden) {
          lyrics.fontScale = scale;
          lyrics.hidden = hidden;
          applyLyricsFontScale();
          if (hidden && lyricsOpen) toggleLyrics(false);
        },
        openEqualizer: function () { if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.openEqualizer(); },
        openSleepTimer: function () { if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.openSleepTimer(); },
        openAnalysis: function () { if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.openAnalysis({}); },
        onMusicShare: function () { setTab('share'); },
      });
    } else if (mobilePlayerSettings) {
      mobilePlayerSettings.refresh();
    }
  }

  function openQueue() {
    queueScrollPending = true;
    if (queueDirty) renderQueue();
    else scrollQueueToCurrent();
    queueScrim.hidden = false;
    queueEl.hidden = false;
    updateQueueToggle(true);
    // Next frame so the transform transition runs.
    requestAnimationFrame(function () {
      queueScrim.classList.add('is-open');
      queueEl.classList.add('is-open');
    });
  }

  function closeQueue(notifyHost) {
    if (queueEl.hidden) return;
    if (queueSelecting) setQueueSelecting(false);

    queueScrim.classList.remove('is-open');
    queueEl.classList.remove('is-open');
    updateQueueToggle(false);
    setTimeout(function () {
      if (!queueEl.classList.contains('is-open')) {
        queueScrim.hidden = true;
        queueEl.hidden = true;
      }
    }, 280);

    if (notifyHost !== false) send('mobileQueueClosed');
  }

  function updateQueueToggle(open) {
    if (!queueToggle) return;
    queueToggle.classList.toggle('is-active', !!open);
    queueToggle.setAttribute('aria-pressed', open ? 'true' : 'false');
  }

  // ── Home feed ────────────────────────────────────────────
  function loadHomeFeed(force) {
    // The DOM is kept alive between tab switches, so a fresh feed needs no
    // rebuild at all (rebuilding reset the scroll position).
    if (!force && feed && Date.now() - feedAt < 8000) { markBootReady(); return; }

    $('mm-home-loading').hidden = false;
    $('mm-home-empty').hidden = true;

    request('getHomeFeed', { count: 24 }).then(function (data) {
      feed = data || {};
      feedAt = Date.now();
      renderHome();
    }).catch(function () {
      $('mm-home-loading').hidden = true;
      if (!feed) $('mm-home-empty').hidden = false;
      markBootReady();
    });
  }

  function renderHome() {
    $('mm-home-loading').hidden = true;

    var stats = (feed && feed.stats) || {};
    var empty = !stats.totalSongs && !(feed && feed.newlyAdded && feed.newlyAdded.length);
    $('mm-home-empty').hidden = !empty;

    var recent = (feed && feed.recentlyPlayed) || [];
    $('mm-row-recent').hidden = recent.length === 0;
    $('mm-recent').innerHTML = recent.map(songCard).join('');

    var lists = (feed && feed.playlists) || [];
    $('mm-row-playlists').hidden = lists.length === 0;
    $('mm-playlists').innerHTML = lists.map(playlistCard).join('');

    var albums = (feed && feed.albums) || [];
    $('mm-row-albums').hidden = albums.length === 0;
    $('mm-albums').innerHTML = albums.map(albumCard).join('');

    var artists = (feed && feed.artists) || [];
    $('mm-row-artists').hidden = artists.length === 0;
    $('mm-artists').innerHTML = artists.map(artistCard).join('');

    var recommended = (feed && feed.recommended) || [];
    $('mm-row-recommended').hidden = recommended.length === 0;
    $('mm-recommended').innerHTML = recommended.map(songCard).join('');

    var recommendedAlbums = (feed && feed.recommendedAlbums) || [];
    $('mm-row-album-recommended').hidden = recommendedAlbums.length === 0;
    $('mm-album-recommended').innerHTML = recommendedAlbums.map(albumCard).join('');

    var recommendedArtists = (feed && feed.recommendedArtists) || [];
    $('mm-row-artist-recommended').hidden = recommendedArtists.length === 0;
    $('mm-artist-recommended').innerHTML = recommendedArtists.map(artistCard).join('');

    var added = (feed && feed.newlyAdded) || [];
    $('mm-row-new').hidden = added.length === 0;
    $('mm-new').innerHTML = added.map(songCard).join('');

    patchThumbnails($('mm-home-feed'), 0);
    markBootReady();
  }

  function songCard(song) {
    var id = song.songId || song.id || '';
    var artClass = 'mm-card-art' + (song.thumbnail ? '' : ' thumb-pending');
    return '<button class="mm-card" data-song-id="' + esc(id) + '">' +
      '<div class="' + artClass + '" data-songid="' + esc(id) + '">' + (song.thumbnail ? '<img src="' + esc(song.thumbnail) + '" alt="" loading="lazy" decoding="async">' : '<i class="fas fa-music"></i>') + '</div>' +
      '<div class="mm-card-title">' + esc(song.title || 'Unknown') + '</div>' +
      '<div class="mm-card-sub">' + esc(song.artist || '—') + '</div>' +
      '</button>';
  }

  // Big playlist cards use a 2x2 artwork mosaic for manual playlists. Dynamic
  // (auto-generated) playlists stay icon-only.
  function playlistMoreFontSize(label) {
    var length = String(label || '').length || 1;
    return Math.max(11, Math.min(20, Math.floor(52 / length)));
  }

  function playlistTileHtml(tile) {
    tile = tile || {};
    var songId = tile.songId || '';
    var thumb = tile.thumbnail || '';
    var pending = !thumb && songId;
    return '<div class="mm-playlist-tile' + (pending ? ' thumb-pending' : '') + '"' +
      (songId ? ' data-songid="' + esc(songId) + '"' : '') + '>' +
      (thumb ? '<img src="' + esc(thumb) + '" alt="" loading="lazy" decoding="async">' : '<i class="fas fa-music"></i>') +
      '</div>';
  }

  function playlistArtHtml(list) {
    if (list.isDynamic) return '<div class="mm-card-art">' + plIconHtml(list.icon) + '</div>';

    var count = Math.max(0, Number(list.songCount) || 0);
    var tiles = Array.isArray(list.thumbnails) ? list.thumbnails.filter(Boolean) : [];
    if (!tiles.length && list.thumbnail) tiles = [{ songId: '', thumbnail: list.thumbnail }];

    if (!tiles.length || count < 1) {
      return '<div class="mm-card-art mm-playlist-art is-empty">' +
        '<span class="mm-playlist-mosaic-icon">' + plIconHtml(list.icon) + '</span></div>';
    }

    var cells = '';
    if (count === 1) {
      cells = playlistTileHtml(tiles[0]);
    } else if (count > 4) {
      for (var i = 0; i < 3; i++) cells += playlistTileHtml(tiles[i]);
      var moreLabel = '+' + (count - 3);
      cells += '<div class="mm-playlist-tile mm-playlist-more" aria-label="' +
        esc((count - 3) + ' more songs') + '" style="font-size:' +
        playlistMoreFontSize(moreLabel) + 'px">' + esc(moreLabel) + '</div>';
    } else {
      var slots = Math.min(Math.max(tiles.length, count), 4);
      for (var j = 0; j < slots; j++) cells += playlistTileHtml(tiles[j]);
    }

    return '<div class="mm-card-art mm-playlist-art">' +
      '<div class="mm-playlist-mosaic' + (count === 1 ? ' is-single' : '') + '">' + cells + '</div>' +
      '<span class="mm-playlist-mosaic-icon" aria-hidden="true">' + plIconHtml(list.icon) + '</span>' +
      '</div>';
  }

  function playlistCard(list) {
    return '<button class="mm-card' + (list.isDynamic ? ' is-dynamic' : '') + '" data-playlist-id="' + esc(list.id || '') + '">' +
      playlistArtHtml(list) +
      '<div class="mm-card-title">' + esc(list.name || 'Playlist') + '</div>' +
      '<div class="mm-card-sub">' + (list.songCount || 0) + ' songs' + (list.isDynamic ? ' · Auto' : '') + '</div>' +
      '</button>';
  }

  function albumCard(album) {
    var isLocal = album.isLocal !== false;
    var art = album.artwork || '';
    var meta = isLocal
      ? (album.localTrackCount || 0) + ' track' + (album.localTrackCount === 1 ? '' : 's')
      : 'Not in your library';
    if (isLocal && album.missingTrackCount > 0) meta += ' · ' + album.missingTrackCount + ' missing';
    var sub = album.hideArtist ? '' : (album.artist || album.albumArtist || 'Unknown artist');
    if (album.year) sub += (sub ? ' · ' : '') + album.year;
    if (!sub) sub = isLocal ? 'Album' : 'Not in your library';
    var attrs = isLocal ? ' data-album-id="' + esc(album.id || '') + '"' : ' data-missing-album="1"';
    return '<button class="mm-card mm-album-card' + (isLocal ? '' : ' is-missing') + '"' + attrs + '>' +
      '<div class="mm-card-art">' + (art
        ? '<img src="' + esc(art) + '" alt="" loading="lazy" decoding="async">'
        : '<i class="fas fa-compact-disc"></i>') + '</div>' +
      '<div class="mm-card-title">' + esc(album.title || 'Album') + '</div>' +
      '<div class="mm-card-sub">' + esc(sub) + '</div>' +
      '<div class="mm-card-sub">' + esc(meta) + '</div>' +
      '</button>';
  }

  function artistCard(artist) {
    var art = artist.artwork || '';
    var meta = (artist.localTrackCount || 0) + ' track' + (artist.localTrackCount === 1 ? '' : 's');
    if (artist.albumCount) meta += ' · ' + artist.albumCount + ' album' + (artist.albumCount === 1 ? '' : 's');
    var sub = artist.genre || artist.reason || 'Artist';
    return '<button class="mm-card mm-artist-card" data-artist-id="' + esc(artist.id || '') + '">' +
      '<div class="mm-card-art mm-artist-art">' + (art
        ? '<img src="' + esc(art) + '" alt="" loading="lazy" decoding="async">'
        : '<i class="fas fa-user-music"></i>') + '</div>' +
      '<div class="mm-card-title">' + esc(artist.name || 'Artist') + '</div>' +
      '<div class="mm-card-sub">' + esc(sub) + '</div>' +
      '<div class="mm-card-sub">' + esc(meta) + '</div>' +
      '</button>';
  }

  // ── Library ──────────────────────────────────────────────
  function setLibraryMode(mode) {
    if (libSelecting) setLibrarySelecting(false);
    lib.mode = mode;
    lib.page = 0;
    lib.query = '';
    var filter = $('mm-lib-search');
    if (filter) filter.value = '';
    var clear = $('mm-lib-clear');
    if (clear) clear.hidden = true;

    var chips = document.querySelectorAll('.mm-chip');
    chips.forEach(function (chip) { chip.classList.toggle('is-active', chip.dataset.lib === mode); });

    var title = $('mm-library-title');
    if (title) {
      title.textContent = mode === 'playlists' ? 'Playlists'
        : mode === 'recent' ? 'Recently Played'
        : mode === 'overview' ? 'Library'
        : 'Songs';
    }

    // On a car screen the search field stays visible even while playlists are
    // shown, so there is always a way to search; typing switches to songs.
    var car = document.documentElement.getAttribute('data-car') === '1';
    $('mm-lib-search-wrap').hidden = mode !== 'songs' && !car;
    $('mm-lib-overview').hidden = mode !== 'overview';
    $('mm-lib-songs').hidden = mode !== 'songs';
    $('mm-lib-recent').hidden = mode !== 'recent';
    $('mm-lib-playlists').hidden = mode !== 'playlists';
    $('mm-lib-more-wrap').hidden = true;
    $('mm-playlist-new-wrap').hidden = mode !== 'playlists';
    $('mm-library-scroll').scrollTop = 0;
    updateLibraryTools();

    loadLibrary(true);
  }

  function updateLibraryTools() {
    var sort = $('mm-library-sort');
    var select = $('mm-library-select');
    if (sort) sort.hidden = lib.mode !== 'songs';
    if (select) select.hidden = lib.mode === 'playlists' || lib.mode === 'overview';
    if ((lib.mode === 'playlists' || lib.mode === 'overview') && libSelecting) setLibrarySelecting(false);
  }

  // Switches the library to the song list without clearing a query the user is
  // currently typing (used by the always-visible car search field).
  function ensureSongsMode() {
    if (lib.mode === 'songs') return;
    lib.mode = 'songs';
    lib.page = 0;
    document.querySelectorAll('.mm-chip').forEach(function (chip) {
      chip.classList.toggle('is-active', chip.dataset.lib === 'songs');
    });
    var title = $('mm-library-title');
    if (title) title.textContent = 'Library';
    $('mm-lib-search-wrap').hidden = false;
    $('mm-lib-overview').hidden = true;
    $('mm-lib-songs').hidden = false;
    $('mm-lib-recent').hidden = true;
    $('mm-lib-playlists').hidden = true;
    $('mm-lib-more-wrap').hidden = true;
    $('mm-playlist-new-wrap').hidden = true;
    updateLibraryTools();
  }

  function loadLibrary(force, more) {
    var key = lib.mode + '|' + lib.query + '|' + lib.sortBy + '|' + lib.descending;
    var fresh = libAt > 0 && key === libKey && Date.now() - libAt < 20000;

    if (lib.mode === 'overview') {
      if (!force && overviewAt > 0 && Date.now() - overviewAt < 15000) { markBootReady(); return; }
      request('getPlaylists', {
        includeThumbnails: true,
        limit: 6,
        manualFirst: true,
        sort: 'newest'
      }).then(function (data) {
        overviewPlaylists = (data && data.playlists) || [];
        return request('getPlayHistory', { count: 12 });
      }).then(function (data) {
        overviewRecent = (data && data.history) || [];
        overviewAt = Date.now();
        renderLibraryOverview();
      }).catch(function () { renderLibraryOverview(); });
      return;
    }

    if (lib.mode === 'recent') {
      // Tab switches reuse the list that is already in the DOM.
      if (!force && !more && recentAt > 0 && Date.now() - recentAt < 15000) { markBootReady(); return; }
      request('getPlayHistory', { count: 60 }).then(function (data) {
        recentSongs = (data && data.history) || [];
        recentAt = Date.now();
        renderRecent();
      }).catch(function () { renderRecent(); });
      return;
    }

    if (lib.mode === 'playlists') {
      if (!force && !more && playlistsAt > 0 && Date.now() - playlistsAt < 15000) { markBootReady(); return; }
      request('getPlaylists').then(function (data) {
        playlists = (data && data.playlists) || [];
        playlistsAt = Date.now();
        renderPlaylists();
      }).catch(function () { renderPlaylists(); });
      return;
    }

    if (!more && !force && fresh) { markBootReady(); return; }

    if (lib.query) {
      request('searchLibrary', { query: lib.query, maxResults: 100 }).then(function (data) {
        libSongs = (data && data.results) || [];
        lib.total = libSongs.length;
        lib.page = 1;
        libAt = Date.now();
        libKey = key;
        renderSongs();
      }).catch(function () { renderSongs(); });
      return;
    }

    if (lib.loading) return;
    lib.loading = true;
    var page = more && !force ? lib.page + 1 : 1;
    if (page === 1 && !libSongs.length) {
      var list = $('mm-lib-songs');
      if (list) list.innerHTML = skeletonRows(8);
    }

    request('getLibrarySongs', {
      page: page,
      pageSize: 60,
      sortBy: lib.sortBy,
      descending: lib.descending,
      filterMissing: true
    }).then(function (data) {
      var songs = (data && data.songs) || [];
      libSongs = page === 1 ? songs : libSongs.concat(songs);
      lib.page = page;
      lib.total = (data && data.total) || libSongs.length;
      libAt = Date.now();
      libKey = key;
      renderSongs();
    }).catch(function () {
      renderSongs();
    }).finally(function () {
      lib.loading = false;
    });
  }

  function fadeInList(el) {
    if (!el) return;
    el.classList.remove('is-fresh');
    void el.offsetWidth;
    el.classList.add('is-fresh');
    setTimeout(function () { el.classList.remove('is-fresh'); }, 320);
  }

  function skeletonRows(count) {
    var html = '';
    for (var i = 0; i < count; i++) {
      html += '<div class="mm-song mm-skeleton-row">' +
        '<div class="mm-thumb mm-skeleton"></div>' +
        '<div class="mm-song-text"><div class="mm-skeleton mm-skeleton-title"></div>' +
        '<div class="mm-skeleton mm-skeleton-sub"></div></div></div>';
    }
    return html;
  }

  function renderSongs() {
    $('mm-lib-songs').innerHTML = libSongs.length
      ? libSongs.map(songRow).join('')
      : '<div class="mm-empty"><i class="fas fa-compact-disc"></i><span>No songs found</span></div>';

    $('mm-lib-more-wrap').hidden = libSongs.length >= lib.total || !!lib.query;
    patchThumbnails($('mm-lib-songs'), 0);
    applyLibrarySelection();
    fadeInList($('mm-lib-songs'));
    markBootReady();
  }

  function renderRecent() {
    $('mm-lib-recent').innerHTML = recentSongs.length
      ? recentSongs.map(function (entry) {
          return songRow({
            id: entry.songId,
            title: entry.title,
            artist: entry.artist,
            thumbnail: entry.thumbnail,
            durationDisplay: entry.durationDisplay,
            playedUtc: entry.playedUtc
          });
        }).join('')
      : '<div class="mm-empty"><i class="fas fa-clock-rotate-left"></i><span>Nothing played yet</span></div>';
    patchThumbnails($('mm-lib-recent'), 0);
    applyLibrarySelection();
    fadeInList($('mm-lib-recent'));
    markBootReady();
  }

  function renderPlaylists() {
    $('mm-lib-playlists').innerHTML = playlists.length
      ? playlists.map(function (list) {
          return '<button class="mm-song' + (list.isDynamic ? ' is-dynamic' : '') + '" data-playlist-id="' + esc(list.id || '') + '">' +
            '<div class="mm-thumb mm-playlist-icon">' + plIconHtml(list.icon) + '</div>' +
            '<div class="mm-song-text">' +
              '<div class="mm-song-title">' + esc(list.name || 'Playlist') + '</div>' +
              '<div class="mm-song-sub">' + (list.songCount || 0) + ' songs' + (list.isDynamic ? ' · Auto' : '') + '</div>' +
            '</div>' +
            '<i class="fas fa-play mm-song-dur"></i>' +
            '</button>';
        }).join('')
      : '<div class="mm-empty"><i class="fas fa-list"></i><span>No playlists yet</span></div>';
    markBootReady();
  }

  function playlistNewestTimestamp(list) {
    if (!list) return 0;
    var values = [list.createdUtc, list.lastModifiedUtc];
    for (var i = 0; i < values.length; i++) {
      if (!values[i]) continue;
      var parsed = Date.parse(values[i]);
      if (!isNaN(parsed)) return parsed;
    }
    return 0;
  }

  function orderOverviewPlaylists(lists) {
    return (lists || []).slice().sort(function (a, b) {
      var aAuto = a && a.isDynamic ? 1 : 0;
      var bAuto = b && b.isDynamic ? 1 : 0;
      if (aAuto !== bAuto) return aAuto - bAuto;
      return playlistNewestTimestamp(b) - playlistNewestTimestamp(a);
    });
  }

  function renderLibraryOverview() {
    var host = $('mm-lib-overview');
    if (!host) return;

    var lists = orderOverviewPlaylists(overviewPlaylists).slice(0, 6);
    var recent = overviewRecent.slice(0, 6);
    var html = '';

    if (lists.length) {
      html += '<section class="mm-row">' +
        '<h3>Playlists</h3>' +
        '<div class="mm-scroller">' + lists.map(playlistCard).join('') + '</div>' +
        '</section>';
    }

    if (recent.length) {
      html += '<section class="mm-row">' +
        '<h3>Recently played</h3>' +
        '<div class="mm-list">' + recent.map(songRow).join('') + '</div>' +
        '</section>';
    }

    if (!html) {
      html = '<div class="mm-empty"><i class="fas fa-compact-disc"></i>' +
        '<span>Your library is empty</span>' +
        '<button class="mm-btn" id="mm-overview-import"><i class="fas fa-folder-plus"></i> Import music</button></div>';
    }

    host.innerHTML = html;
    patchThumbnails(host, 0);
    markBootReady();
  }

  function songRow(song) {
    var id = song.songId || song.id || '';
    var duration = song.durationDisplay || formatTime(song.duration || 0);
    var sub = esc(song.artist || '—');
    if (song.playedUtc) {
      var played = relativeTime(song.playedUtc);
      if (played) sub += ' · Played ' + esc(played);
    }
    var thumbClass = 'mm-thumb' + (song.thumbnail ? '' : ' thumb-pending');
    return '<button class="mm-song" data-song-id="' + esc(id) + '">' +
      '<span class="mm-select-check" aria-hidden="true"><i class="fas fa-check"></i></span>' +
      '<div class="' + thumbClass + '" data-songid="' + esc(id) + '">' + (song.thumbnail ? '<img src="' + esc(song.thumbnail) + '" alt="" loading="lazy" decoding="async">' : '<i class="fas fa-music"></i>') + '</div>' +
      '<div class="mm-song-text">' +
        '<div class="mm-song-title">' + esc(song.title || 'Unknown') + '</div>' +
        '<div class="mm-song-sub">' + sub + '</div>' +
      '</div>' +
      '<span class="mm-song-dur">' + esc(duration) + '</span>' +
      '</button>';
  }

  // Artwork that the host has not downscaled yet arrives as a placeholder.
  // Ask for it again shortly and patch only the image, without re-rendering
  // the whole list (which would reset its scroll position).
  var _thumbTimers = [];
  function patchThumbnails(root, attempt) {
    if (!root) return;
    attempt = attempt || 0;
    if (attempt > 8) return;

    var pending = root.querySelectorAll('.thumb-pending[data-songid]');
    if (!pending.length) return;

    var ids = [];
    for (var i = 0; i < pending.length && ids.length < 24; i++) {
      var id = pending[i].dataset.songid;
      if (id && ids.indexOf(id) < 0) ids.push(id);
    }
    if (!ids.length) return;

    request('getThumbnails', { songIds: ids }).then(function (result) {
      var thumbs = (result && result.thumbs) || {};
      var patched = 0;
      for (var i = 0; i < pending.length; i++) {
        var el = pending[i];
        var url = thumbs[el.dataset.songid];
        if (!url) continue;
        el.classList.remove('thumb-pending');
        var icon = el.querySelector('i');
        if (icon) icon.remove();
        var play = el.querySelector('.mm-card-play');
        var img = document.createElement('img');
        img.src = url;
        img.alt = '';
        img.loading = 'lazy';
        if (play) el.insertBefore(img, play); else el.insertBefore(img, el.firstChild);
        patched++;
      }
      if (patched < pending.length) scheduleThumbPatch(root, attempt + 1);
    }).catch(function () { scheduleThumbPatch(root, attempt + 1); });
  }

  function scheduleThumbPatch(root, attempt) {
    var timer = setTimeout(function () { patchThumbnails(root, attempt); }, 700 + attempt * 400);
    _thumbTimers.push(timer);
    if (_thumbTimers.length > 40) _thumbTimers.splice(0, 20);
  }

  // ── Playlist detail (browse + modify) ────────────────────
  function openPlaylist(id) {
    if (!id) return;
    if (libSelecting) setLibrarySelecting(false);
    if (playlistSelecting) setPlaylistSelecting(false);
    if (currentTab !== 'playlist') playlistReturnTab = currentTab;

    request('getPlaylist', { playlistId: id }).then(function (data) {
      if (!data || data.error) { toast((data && data.error) || 'Playlist not found', 'error'); return; }

      currentPlaylist = data;
      currentTab = 'playlist';
      updateLyricsScreenAwake();
      for (var name in views) views[name].hidden = name !== 'playlist';
      animateView('playlist');
      closeQueue(false);
      updateMini();
      renderPlaylist();
    }).catch(function (error) { toast(error.message, 'error'); });
  }

  function renderPlaylist() {
    if (!currentPlaylist) return;

    $('mm-playlist-title').innerHTML = plIconHtml(currentPlaylist.icon) + ' ' + esc(currentPlaylist.name || 'Playlist');
    var subtitle = (currentPlaylist.songs ? currentPlaylist.songs.length : 0) + ' songs';
    if (currentPlaylist.isDynamic && currentPlaylist.description) subtitle += ' · ' + currentPlaylist.description;
    $('mm-playlist-sub').textContent = subtitle;

    var songs = currentPlaylist.songs || [];
    var editable = !currentPlaylist.isDynamic;
    var selectBtn = $('mm-playlist-select');
    if (selectBtn) selectBtn.hidden = !editable;
    if (!editable && playlistSelecting) setPlaylistSelecting(false);
    var list = $('mm-playlist-list');
    var token = ++playlistRenderToken;
    markBootReady();
    list.classList.toggle('is-selecting', playlistSelecting);

    if (!songs.length) {
      list.innerHTML = '<div class="mm-empty"><i class="fas fa-list"></i><span>This playlist is empty</span>' +
        (editable ? '<button class="mm-btn" data-playlist-action="add"><i class="fas fa-plus"></i> Add songs</button>' : '') +
        '</div>';
      applyPlaylistSelection();
      return;
    }

    // Large playlists are appended in frames instead of building thousands of
    // rows in one blocking innerHTML call.
    list.innerHTML = '<div class="mm-playlist-chunk-anchor"></div>';
    var index = 0;
    function appendChunk() {
      if (token !== playlistRenderToken) return;
      var end = Math.min(index + 120, songs.length);
      var anchor = list.querySelector('.mm-playlist-chunk-anchor');
      var html = '';
      for (var i = index; i < end; i++) html += playlistSongRow(songs[i], i, songs.length, editable);
      if (anchor) anchor.insertAdjacentHTML('beforebegin', html);
      else list.insertAdjacentHTML('beforeend', html);
      index = end;
      if (index <= 120 || index >= songs.length) patchThumbnails(list, 0);
      applyPlaylistSelection();
      if (index < songs.length) {
        requestAnimationFrame(appendChunk);
      } else if (anchor) {
        anchor.remove();
      }
    }
    requestAnimationFrame(appendChunk);
  }

  // ── Playlist multi-select ────────────────────────────────
  function setPlaylistSelecting(on) {
    playlistSelecting = !!on;
    playlistSelection = {};

    var button = $('mm-playlist-select');
    if (button) {
      button.classList.toggle('is-active', playlistSelecting);
      button.setAttribute('aria-pressed', playlistSelecting ? 'true' : 'false');
      button.setAttribute('aria-label', playlistSelecting ? 'Finish selecting songs' : 'Select songs in playlist');
    }

    var bar = $('mm-playlist-multi');
    if (bar) {
      bar.hidden = !playlistSelecting;
      if (playlistSelecting) {
        bar.classList.remove('is-enter');
        void bar.offsetWidth;
        bar.classList.add('is-enter');
      }
    }

    var list = $('mm-playlist-list');
    if (list) list.classList.toggle('is-selecting', playlistSelecting);
    if (views.playlist) views.playlist.classList.toggle('is-selecting', playlistSelecting);
    applyPlaylistSelection();
  }

  function applyPlaylistSelection() {
    var count = 0;
    var list = $('mm-playlist-list');
    if (list) {
      var rows = list.querySelectorAll('.mm-playlist-song[data-entry-id]');
      for (var i = 0; i < rows.length; i++) {
        var entryId = rows[i].dataset.entryId;
        var selected = !!(playlistSelecting && playlistSelection[entryId]);
        rows[i].classList.toggle('is-selected', selected);
        if (selected) count++;
      }
    }

    var countEl = $('mm-playlist-multi-count');
    if (countEl) countEl.textContent = count + ' selected';
    var actions = document.querySelectorAll('#mm-playlist-multi .mm-multi-btn');
    for (var a = 0; a < actions.length; a++) actions[a].disabled = count === 0;
  }

  function togglePlaylistSelection(entryId) {
    if (!entryId) return;
    if (playlistSelection[entryId]) delete playlistSelection[entryId];
    else playlistSelection[entryId] = true;
    applyPlaylistSelection();
  }

  function selectedPlaylistEntries() {
    var songs = (currentPlaylist && currentPlaylist.songs) || [];
    return songs.filter(function (entry) {
      return entry && entry.entryId && playlistSelection[entry.entryId];
    });
  }

  function runPlaylistMultiAction(action) {
    if (!currentPlaylist) return;
    var entries = selectedPlaylistEntries();
    if (!entries.length) return;

    if (action === 'queue') {
      var songIds = entries.map(function (entry) { return entry.songId; }).filter(Boolean);
      if (!songIds.length) return;
      send('queueLibrarySongs', { songIds: songIds });
      toast(songIds.length + (songIds.length === 1 ? ' song queued' : ' songs queued'), 'success');
      setPlaylistSelecting(false);
      return;
    }

    if (action === 'playlist') {
      var ids = entries.map(function (entry) { return entry.songId; }).filter(Boolean);
      if (ids.length) openPlaylistPicker(null, ids);
      return;
    }

    if (action === 'remove') {
      var playlistId = currentPlaylist.id;
      var entryIds = entries.map(function (entry) { return entry.entryId; }).filter(Boolean);
      if (!entryIds.length) return;
      Promise.all(entryIds.map(function (entryId) {
        return request('removePlaylistEntry', { playlistId: playlistId, entryId: entryId });
      })).then(function (results) {
        var failed = results.some(function (result) { return result && result.error; });
        if (failed) { toast('Some songs could not be removed', 'error'); }
        else { toast('Removed ' + entryIds.length + (entryIds.length === 1 ? ' song' : ' songs') + ' from playlist', 'success'); }
        setPlaylistSelecting(false);
        reloadPlaylist();
      }).catch(function (error) { toast(error.message, 'error'); });
    }
  }

  function playlistSongRow(entry, index, total, editable) {
    var duration = entry.durationDisplay || formatTime(entry.duration || 0);
    var controls = editable
      ? '<div class="mm-entry-controls">' +
          '<button class="mm-icon-btn" data-entry-move="up" data-index="' + index + '" aria-label="Move up"' +
            (index === 0 ? ' disabled' : '') + '><i class="fas fa-chevron-up"></i></button>' +
          '<button class="mm-icon-btn" data-entry-move="down" data-index="' + index + '" aria-label="Move down"' +
            (index >= total - 1 ? ' disabled' : '') + '><i class="fas fa-chevron-down"></i></button>' +
          '<button class="mm-icon-btn" data-entry-remove data-index="' + index + '" aria-label="Remove from playlist">' +
            '<i class="fas fa-times"></i></button>' +
        '</div>'
      : '';

    return '<div class="mm-playlist-song" data-entry-id="' + esc(entry.entryId || '') + '">' +
      '<button class="mm-song mm-song-main" data-song-id="' + esc(entry.songId || '') + '">' +
        '<span class="mm-select-check" aria-hidden="true"><i class="fas fa-check"></i></span>' +
        '<div class="mm-thumb' + (entry.thumbnail ? '' : ' thumb-pending') + '" data-songid="' + esc(entry.songId || '') + '">' + (entry.thumbnail ? '<img src="' + esc(entry.thumbnail) + '" alt="" loading="lazy" decoding="async">' : '<i class="fas fa-music"></i>') + '</div>' +
        '<div class="mm-song-text">' +
          '<div class="mm-song-title">' + esc(entry.title || 'Unknown') + '</div>' +
          '<div class="mm-song-sub">' + esc(entry.artist || '—') + '</div>' +
        '</div>' +
        '<span class="mm-song-dur">' + esc(duration) + '</span>' +
      '</button>' +
      controls +
      '</div>';
  }

  function closePlaylist() {
    if (playlistSelecting) setPlaylistSelecting(false);
    playlistRenderToken++;
    currentPlaylist = null;
    setTab(playlistReturnTab || 'library');
  }

  function reloadPlaylist() {
    if (!currentPlaylist) return;
    var id = currentPlaylist.id;
    request('getPlaylist', { playlistId: id }).then(function (data) {
      if (!data || data.error) { toast((data && data.error) || 'Playlist not found', 'error'); closePlaylist(); return; }
      currentPlaylist = data;
      renderPlaylist();
      feed = null;
      feedAt = 0;
      if (lib.mode === 'playlists') loadLibrary(true);
    }).catch(function (error) { toast(error.message, 'error'); });
  }

  // ── Album detail ─────────────────────────────────────────
  function setDetailLoading(kind, loading) {
    var el = $(kind === 'album' ? 'mm-album-loading' : 'mm-artist-loading');
    if (el) el.hidden = !loading;
  }

  function beginAlbumLoad() {
    if (playlistSelecting) setPlaylistSelecting(false);
    if (currentTab !== 'album') albumReturnTab = currentTab;
    currentTab = 'album';
    for (var name in views) views[name].hidden = name !== 'album';
    animateView('album');
    closeQueue(false);
    updateMini();
    setDetailLoading('album', true);
    if (!currentAlbum) {
      $('mm-album-title').textContent = 'Album';
      $('mm-album-sub').textContent = 'Loading…';
      $('mm-album-meta').textContent = '';
      $('mm-album-art').innerHTML = '<i class="fas fa-compact-disc"></i>';
      $('mm-album-list').innerHTML = '<div class="mm-empty"><i class="fas fa-circle-notch fa-spin"></i><span>Loading album…</span></div>';
      ['mm-album-play', 'mm-album-shuffle', 'mm-album-queue'].forEach(function (id) {
        var btn = $(id);
        if (btn) btn.disabled = true;
      });
    }
    return ++albumLoadToken;
  }

  function beginArtistLoad() {
    if (currentTab !== 'artist') artistReturnTab = currentTab;
    currentTab = 'artist';
    for (var name in views) views[name].hidden = name !== 'artist';
    animateView('artist');
    closeQueue(false);
    updateMini();
    setDetailLoading('artist', true);
    if (!currentArtist) {
      $('mm-artist-title').textContent = 'Artist';
      $('mm-artist-sub').textContent = 'Loading…';
      $('mm-artist-meta').textContent = '';
      $('mm-artist-art').innerHTML = '<i class="fas fa-user-music"></i>';
      $('mm-artist-bio').hidden = true;
      $('mm-artist-albums').innerHTML = '<div class="mm-empty"><i class="fas fa-circle-notch fa-spin"></i><span>Loading artist…</span></div>';
      $('mm-artist-tracks').innerHTML = '';
      ['mm-artist-play', 'mm-artist-shuffle', 'mm-artist-queue'].forEach(function (id) {
        var btn = $(id);
        if (btn) btn.disabled = true;
      });
    }
    return ++artistLoadToken;
  }

  function openAlbum(id, refresh) {
    if (!id) return;
    var query = { albumId: id };
    if (refresh) { query.refresh = true; toast('Refreshing album metadata…', 'info'); }
    var token = beginAlbumLoad();
    request('getAlbum', query, 60000).then(function (data) {
      if (token !== albumLoadToken) return;
      setDetailLoading('album', false);
      if (!data || data.error) { toast((data && data.error) || 'Album not found', 'error'); if (!currentAlbum) closeAlbum(); return; }
      showAlbum(data);
    }).catch(function (error) {
      if (token !== albumLoadToken) return;
      setDetailLoading('album', false);
      toast(error.message, 'error');
      if (!currentAlbum) closeAlbum();
    });
  }

  function openAlbumForSong(songId) {
    if (!songId) return;
    var token = beginAlbumLoad();
    request('getAlbum', { songId: songId }, 60000).then(function (data) {
      if (token !== albumLoadToken) return;
      setDetailLoading('album', false);
      if (!data || data.error) { toast((data && data.error) || 'Album not found', 'error'); if (!currentAlbum) closeAlbum(); return; }
      showAlbum(data);
    }).catch(function (error) {
      if (token !== albumLoadToken) return;
      setDetailLoading('album', false);
      toast(error.message, 'error');
      if (!currentAlbum) closeAlbum();
    });
  }

  function showAlbum(data) {
    setDetailLoading('album', false);
    if (libSelecting) setLibrarySelecting(false);
    if (currentTab !== 'album') albumReturnTab = currentTab;
    currentAlbum = data;
    currentTab = 'album';
    updateLyricsScreenAwake();
    for (var name in views) views[name].hidden = name !== 'album';
    animateView('album');
    closeQueue(false);
    updateMini();
    renderAlbum();
  }

  function renderAlbum() {
    if (!currentAlbum) return;
    $('mm-album-title').textContent = currentAlbum.title || 'Album';

    var sub = [];
    if (currentAlbum.artist || currentAlbum.albumArtist) sub.push(currentAlbum.artist || currentAlbum.albumArtist);
    if (currentAlbum.year) sub.push(String(currentAlbum.year));
    $('mm-album-sub').textContent = sub.join(' · ') || 'Album';

    var meta = [];
    if (currentAlbum.genre) meta.push(currentAlbum.genre);
    meta.push((currentAlbum.localTrackCount || 0) + ' local track' + (currentAlbum.localTrackCount === 1 ? '' : 's'));
    if (currentAlbum.missingTrackCount > 0) meta.push(currentAlbum.missingTrackCount + ' not in library');
    if (currentAlbum.provider) meta.push('Metadata: ' + currentAlbum.provider);
    $('mm-album-meta').textContent = meta.join(' · ');

    var art = $('mm-album-art');
    art.innerHTML = currentAlbum.artwork
      ? '<img src="' + esc(currentAlbum.artwork) + '" alt="" loading="lazy" decoding="async">'
      : '<i class="fas fa-compact-disc"></i>';

    var tracks = currentAlbum.tracks || [];
    $('mm-album-list').innerHTML = tracks.length
      ? tracks.map(albumTrackRow).join('')
      : '<div class="mm-empty"><i class="fas fa-compact-disc"></i><span>No tracks in this album</span></div>';

    var hasLocal = (currentAlbum.localTrackCount || 0) > 0;
    ['mm-album-play', 'mm-album-shuffle', 'mm-album-queue'].forEach(function (id) {
      var btn = $(id);
      if (btn) btn.disabled = !hasLocal;
    });
    patchThumbnails($('mm-album-list'), 0);
    markBootReady();
  }

  function albumTrackRow(track) {
    var number = track.track
      ? (track.disc > 1 ? track.disc + '·' + track.track : String(track.track))
      : '';
    var meta = esc(track.artist || '');
    if (track.isMissing) meta += (meta ? ' · ' : '') + '<span class="mm-album-missing">Not in your library</span>';

    if (track.isMissing || !track.songId) {
      return '<div class="mm-song is-missing">' +
        '<span class="mm-album-track-num">' + esc(number) + '</span>' +
        '<div class="mm-song-text">' +
          '<div class="mm-song-title">' + esc(track.title || 'Unknown track') + '</div>' +
          '<div class="mm-song-sub">' + meta + '</div>' +
        '</div>' +
        '<span class="mm-song-dur">' + esc(track.durationDisplay || '') + '</span>' +
        '</div>';
    }

    return '<button class="mm-song" data-song-id="' + esc(track.songId) + '">' +
      '<span class="mm-album-track-num">' + esc(number) + '</span>' +
      '<div class="mm-thumb' + (track.thumbnail ? '' : ' thumb-pending') + '" data-songid="' + esc(track.songId) + '">' +
        (track.thumbnail
          ? '<img src="' + esc(track.thumbnail) + '" alt="" loading="lazy" decoding="async">'
          : '<i class="fas fa-music"></i>') +
      '</div>' +
      '<div class="mm-song-text">' +
        '<div class="mm-song-title">' + esc(track.title || 'Unknown track') + '</div>' +
        '<div class="mm-song-sub">' + meta + '</div>' +
      '</div>' +
      '<span class="mm-song-dur">' + esc(track.durationDisplay || '') + '</span>' +
      '</button>';
  }

  function closeAlbum() {
    albumLoadToken++;
    setDetailLoading('album', false);
    currentAlbum = null;
    setTab(albumReturnTab || 'home');
  }

  // ── Artist detail ────────────────────────────────────────
  function openArtist(id, refresh) {
    if (!id) return;
    var query = { artistId: id };
    if (refresh) { query.refresh = true; toast('Refreshing artist metadata…', 'info'); }
    var token = beginArtistLoad();
    request('getArtist', query, 60000).then(function (data) {
      if (token !== artistLoadToken) return;
      setDetailLoading('artist', false);
      if (!data || data.error) { toast((data && data.error) || 'Artist not found', 'error'); if (!currentArtist) closeArtist(); return; }
      showArtist(data);
    }).catch(function (error) {
      if (token !== artistLoadToken) return;
      setDetailLoading('artist', false);
      toast(error.message, 'error');
      if (!currentArtist) closeArtist();
    });
  }

  function openArtistForSong(songId) {
    if (!songId) return;
    var token = beginArtistLoad();
    request('getArtist', { songId: songId }, 60000).then(function (data) {
      if (token !== artistLoadToken) return;
      setDetailLoading('artist', false);
      if (!data || data.error) { toast((data && data.error) || 'Artist not found', 'error'); if (!currentArtist) closeArtist(); return; }
      showArtist(data);
    }).catch(function (error) {
      if (token !== artistLoadToken) return;
      setDetailLoading('artist', false);
      toast(error.message, 'error');
      if (!currentArtist) closeArtist();
    });
  }

  function showArtist(data) {
    setDetailLoading('artist', false);
    if (libSelecting) setLibrarySelecting(false);
    if (playlistSelecting) setPlaylistSelecting(false);
    if (currentTab !== 'artist') artistReturnTab = currentTab;
    currentArtist = data;
    currentTab = 'artist';
    updateLyricsScreenAwake();
    for (var name in views) views[name].hidden = name !== 'artist';
    animateView('artist');
    closeQueue(false);
    updateMini();
    renderArtist();
  }

  function renderArtist() {
    if (!currentArtist) return;
    $('mm-artist-title').textContent = currentArtist.name || 'Artist';

    var sub = [];
    if (currentArtist.genre) sub.push(currentArtist.genre);
    if (currentArtist.country) sub.push(currentArtist.country);
    $('mm-artist-sub').textContent = sub.join(' · ') || 'Artist';

    var meta = [];
    meta.push((currentArtist.localTrackCount || 0) + ' track' + (currentArtist.localTrackCount === 1 ? '' : 's'));
    if (currentArtist.albumCount) meta.push(currentArtist.albumCount + ' album' + (currentArtist.albumCount === 1 ? '' : 's'));
    if (currentArtist.missingAlbumCount) meta.push(currentArtist.missingAlbumCount + ' not in library');
    if (currentArtist.playCount) meta.push(currentArtist.playCount + ' play' + (currentArtist.playCount === 1 ? '' : 's'));
    if (currentArtist.provider) meta.push('Metadata: ' + currentArtist.provider);
    $('mm-artist-meta').textContent = meta.join(' · ');

    var art = $('mm-artist-art');
    art.innerHTML = currentArtist.artwork
      ? '<img src="' + esc(currentArtist.artwork) + '" alt="" loading="lazy" decoding="async">'
      : '<i class="fas fa-user-music"></i>';

    var bio = $('mm-artist-bio');
    bio.textContent = currentArtist.description || '';
    bio.hidden = !currentArtist.description;

    var albums = currentArtist.albums || [];
    $('mm-artist-album-count').textContent = albums.length;
    $('mm-artist-albums').innerHTML = albums.length
      ? albums.map(albumSearchRow).join('')
      : '<div class="mm-empty"><i class="fas fa-compact-disc"></i><span>No albums in your library</span></div>';

    var tracks = currentArtist.tracks || [];
    $('mm-artist-track-count').textContent = tracks.length;
    $('mm-artist-tracks').innerHTML = tracks.length
      ? tracks.map(artistTrackRow).join('')
      : '<div class="mm-empty"><i class="fas fa-music"></i><span>No tracks in your library</span></div>';

    var hasLocal = (currentArtist.localTrackCount || 0) > 0;
    ['mm-artist-play', 'mm-artist-shuffle', 'mm-artist-queue'].forEach(function (id) {
      var btn = $(id);
      if (btn) btn.disabled = !hasLocal;
    });
    patchThumbnails($('mm-artist-tracks'), 0);
    markBootReady();
  }

  function artistTrackRow(track) {
    var detail = track.album || '';
    if (track.year) detail += (detail ? ' · ' : '') + track.year;
    if (track.playCount) detail += (detail ? ' · ' : '') + track.playCount + ' play' + (track.playCount === 1 ? '' : 's');
    return '<button class="mm-song" data-song-id="' + esc(track.songId || '') + '">' +
      '<div class="mm-thumb' + (track.thumbnail ? '' : ' thumb-pending') + '" data-songid="' + esc(track.songId || '') + '">' +
        (track.thumbnail
          ? '<img src="' + esc(track.thumbnail) + '" alt="" loading="lazy" decoding="async">'
          : '<i class="fas fa-music"></i>') +
      '</div>' +
      '<div class="mm-song-text">' +
        '<div class="mm-song-title">' + esc(track.title || 'Unknown track') + '</div>' +
        '<div class="mm-song-sub">' + esc(detail) + '</div>' +
      '</div>' +
      '<span class="mm-song-dur">' + esc(track.durationDisplay || '') + '</span>' +
      '</button>';
  }

  function closeArtist() {
    artistLoadToken++;
    setDetailLoading('artist', false);
    currentArtist = null;
    setTab(artistReturnTab || 'home');
  }

  function openPlaylistMenu() {
    if (!currentPlaylist) return;
    var dynamic = !!currentPlaylist.isDynamic;
    openSheet(
      '<h3>' + plIconHtml(currentPlaylist.icon) + ' ' + esc(currentPlaylist.name || 'Playlist') + '</h3>' +
      '<button class="mm-sheet-action" data-playlist-action="queue"><i class="fas fa-list"></i> Queue playlist</button>' +
      (dynamic
        ? '<div class="mm-sheet-empty">' + esc(currentPlaylist.description || 'This playlist updates automatically.') + '</div>'
        : '<button class="mm-sheet-action" data-playlist-action="rename"><i class="fas fa-pen"></i> Rename playlist</button>' +
          '<button class="mm-sheet-action" data-playlist-action="icon"><i class="fas fa-icons"></i> Change icon</button>' +
          '<button class="mm-sheet-action" data-playlist-action="add"><i class="fas fa-plus"></i> Add songs from library</button>' +
          '<button class="mm-sheet-action is-danger" data-playlist-action="delete"><i class="fas fa-trash-alt"></i> Delete playlist</button>')
    );
  }

  function renderPlaylistIconPicker() {
    var picker = $('mm-playlist-icon-picker');
    if (!picker) return;
    if (!window.SongRequestPlaylistIcons) {
      picker.innerHTML = '<div class="mm-sheet-empty">Icon browser unavailable.</div>';
      return;
    }
    window.SongRequestPlaylistIcons.renderPicker(picker, playlistIconSelection, function (name) {
      playlistIconSelection = name;
    });
  }

  function onPlaylistAction(action) {
    if (!currentPlaylist) return;

    if (action === 'queue') {
      send('queuePlaylist', { playlistId: currentPlaylist.id });
      toast('Playlist added to the queue', 'success');
      closeSheet();
      return;
    }

    if (currentPlaylist.isDynamic) return;

    if (action === 'add') {
      closeSheet();
      closePlaylist();
      setTab('library');
      setLibraryMode('songs');
      toast('Long-press a song, then choose “Add to playlist”', 'info');
      return;
    }

    if (action === 'rename') {
      playlistIconSelection = plIconName(currentPlaylist.icon);
      openSheet(
        '<h3>Edit playlist</h3>' +
        '<input id="mm-playlist-rename" class="mm-sheet-input" value="' + esc(currentPlaylist.name || '') + '" placeholder="Playlist name">' +
        '<div class="mm-icon-heading">Icon</div>' +
        '<div id="mm-playlist-icon-picker" class="mm-icon-picker"></div>' +
        '<button id="mm-playlist-rename-save" class="mm-btn mm-share-primary" style="width:100%;margin-top:12px">Save changes</button>'
      );
      renderPlaylistIconPicker();
      return;
    }

    if (action === 'icon') {
      playlistIconSelection = plIconName(currentPlaylist.icon);
      openSheet(
        '<h3>Playlist icon</h3>' +
        '<div id="mm-playlist-icon-picker" class="mm-icon-picker"></div>' +
        '<button id="mm-playlist-icon-save" class="mm-btn mm-share-primary" style="width:100%;margin-top:12px">Save icon</button>'
      );
      renderPlaylistIconPicker();
      return;
    }

    if (action === 'delete') {
      var id = currentPlaylist.id;
      openConfirmSheet(
        'Delete playlist',
        'Delete “' + (currentPlaylist.name || 'Playlist') + '”? The songs stay in your library.',
        'Delete',
        function () {
          request('deletePlaylist', { playlistId: id }).then(function (result) {
            if (result && result.error) { toast(result.error, 'error'); return; }
            toast('Playlist deleted', 'success');
            currentPlaylist = null;
            feed = null;
            feedAt = 0;
            lib.page = 0;
            setTab('library');
            setLibraryMode('playlists');
          }).catch(function (error) { toast(error.message, 'error'); });
        }
      );
    }
  }

  // ── Player ───────────────────────────────────────────────
  function setArt(src) {
    if (!src) return;
    if (now.art === src) return;
    now.art = src;

    artEl.src = src;
    artEl.hidden = false;
    $('mm-art-placeholder').hidden = true;

    miniArt.src = src;
    miniArt.hidden = false;

    extractColors(src).then(applyMusicColors);
  }

  function updatePlayer() {
    titleEl.textContent = now.title || 'Nothing playing';
    artistEl.textContent = now.artist || '—';
    updateSeekUi();
    setPlayingUi(now.playing);
  }

  function formatFromPath(path) {
    if (!path) return '';
    var clean = String(path).split('?')[0];
    var dot = clean.lastIndexOf('.');
    if (dot < 0) return '';
    return clean.slice(dot + 1).toUpperCase();
  }

  function setQuality(fileType, bitrateKbps, songPath) {
    var format = String(fileType || '').trim().toUpperCase();
    if (!format) format = formatFromPath(songPath);
    var bitrate = Number(bitrateKbps) || 0;

    if (!format && bitrate <= 0) {
      now.quality = null;
      refreshOptionsMeta();
      return;
    }

    var lossless = ['FLAC', 'WAV', 'ALAC', 'AIFF', 'APE', 'DSF'].indexOf(format) >= 0;
    var text = format || 'Audio';
    if (lossless) text += ' · Lossless';
    else if (bitrate > 0) text += ' · ' + bitrate + ' kbps';

    var tier = 'is-unknown';
    if (lossless) tier = 'is-lossless';
    else if (bitrate >= 256) tier = 'is-high';
    else if (bitrate >= 160) tier = 'is-good';
    else if (bitrate > 0) tier = 'is-low';

    now.quality = { text: text, tier: tier };
    refreshOptionsMeta();
  }

  function setLyricsSource(provider) {
    now.lyricsSource = String(provider || '').trim();
    refreshOptionsMeta();
  }

  function qualityBadgeHtml() {
    if (!now.quality) return '';
    return '<span class="mm-badge mm-quality ' + now.quality.tier + '">' +
      '<i class="fas fa-signal"></i><span>' + esc(now.quality.text) + '</span></span>';
  }

  function lyricsBadgeHtml() {
    if (!now.lyricsSource) return '';
    return '<span class="mm-badge mm-lyrics-source">' +
      '<i class="fas fa-align-left"></i><span>' + esc(now.lyricsSource) + '</span></span>';
  }

  function optionsMetaHtml() {
    var html = qualityBadgeHtml() + lyricsBadgeHtml();
    return html || '<div class="mm-sheet-empty">No audio metadata available yet.</div>';
  }

  function settingsBadgesHtml() {
    var analysis = now.analysis;
    var parts = [];

    parts.push(qualityBadgeHtml() ||
      '<span class="mm-badge mm-quality is-unknown is-muted"><i class="fas fa-signal"></i><span>Audio</span></span>');

    parts.push(lyricsBadgeHtml() ||
      '<span class="mm-badge is-muted"><i class="fas fa-align-left"></i><span>No lyrics</span></span>');

    parts.push('<span class="mm-badge ' + (now.karaokeReady ? 'is-on' : 'is-muted') + '">' +
      '<i class="fas fa-microphone-lines"></i><span>' +
      (now.karaokeReady ? 'Karaoke' + (now.karaokeMode ? ' · On' : ' · Ready') : 'Karaoke') +
      '</span></span>');

    var analysisText = 'Analysis';
    var analysisClass = 'is-muted';
    if (analysis) {
      var bpm = Number(analysis.bpm);
      var count = (analysis.parts || []).length;
      analysisText = isFinite(bpm) && bpm > 0 ? 'BPM ' + Math.round(bpm) : 'Analysed';
      if (count > 0) analysisText += ' · ' + count + ' parts';
      analysisClass = 'is-on';
    }
    parts.push('<span class="mm-badge ' + analysisClass + '"><i class="fas fa-chart-simple"></i><span>' +
      esc(analysisText) + '</span></span>');

    return parts.join('');
  }

  function renderSettingsBadges() {
    var host = $('mm-settings-badges');
    if (host) host.innerHTML = settingsBadgesHtml();
  }

  function refreshOptionsMeta() {
    var host = $('mm-options-meta');
    if (host) host.innerHTML = optionsMetaHtml();
    renderSettingsBadges();
  }

  function updateMini() {
    var show = !!(now.title && (currentTab === 'home' || currentTab === 'library' ||
      currentTab === 'playlist' || currentTab === 'album' || currentTab === 'artist' ||
      currentTab === 'share'));
    if (show && miniEl.hidden) {
      miniEl.classList.remove('is-entering');
      void miniEl.offsetWidth;
      miniEl.classList.add('is-entering');
    }
    miniEl.hidden = !show;
    syncNativeMiniVisibility(show);

    if (!show) return;
    if (miniTitle.textContent !== now.title) miniTitle.textContent = now.title;
    var artist = now.artist || '—';
    if (miniArtist.textContent !== artist) miniArtist.textContent = artist;
    if (now.art && miniArt.getAttribute('src') !== now.art) {
      miniArt.src = now.art;
      miniArt.hidden = false;
    }
    setMiniPlayIcon(now.playing);
  }

  function setPlayingUi(playing) {
    playing = !!playing;
    if (playBtn.dataset.playing === (playing ? '1' : '0')) return;
    playBtn.dataset.playing = playing ? '1' : '0';
    playBtn.innerHTML = playing ? '<i class="fas fa-pause"></i>' : '<i class="fas fa-play"></i>';
    playBtn.setAttribute('aria-label', playing ? 'Pause' : 'Play');
    setMiniPlayIcon(playing);
  }

  function setRepeatState(on) {
    repeatEnabled = !!on;
    if (!repeatBtn) return;
    repeatBtn.classList.toggle('is-active', repeatEnabled);
    repeatBtn.setAttribute('aria-pressed', repeatEnabled ? 'true' : 'false');
    repeatBtn.setAttribute('aria-label', repeatEnabled ? 'Repeat on' : 'Repeat off');
  }

  function setMiniPlayIcon(playing) {
    playing = !!playing;
    if (miniPlay.dataset.playing === (playing ? '1' : '0')) return;
    miniPlay.dataset.playing = playing ? '1' : '0';
    miniPlay.innerHTML = playing ? '<i class="fas fa-pause"></i>' : '<i class="fas fa-play"></i>';
    miniPlay.setAttribute('aria-label', playing ? 'Pause' : 'Play');
  }

  function updateSeekUi() {
    var total = now.total || 0;
    var pct = total > 0 ? Math.min(1000, Math.max(0, now.time / total * 1000)) : 0;
    var value = String(Math.round(pct));
    if (!seekDragging && seekEl.value !== value) seekEl.value = value;
    var current = formatTime(now.time);
    if (curEl.textContent !== current) curEl.textContent = current;
    var totalText = formatTime(total);
    if (totalEl.textContent !== totalText) totalEl.textContent = totalText;
  }

  // Keep the phone awake only while the lyrics view is actually visible on the
  // player tab. The host also releases this when the app is backgrounded.
  function updateLyricsScreenAwake() {
    send('setLyricsScreenAwake', { enabled: lyricsOpen && currentTab === 'player' });
  }

  function toggleLyrics(force) {
    lyricsOpen = force == null ? !lyricsOpen : !!force;
    playerView.classList.toggle('is-lyrics', lyricsOpen);
    lyricsEl.hidden = !lyricsOpen;
    lyricsToggle.setAttribute('aria-pressed', lyricsOpen ? 'true' : 'false');

    // The chips keep their labels in lyrics mode; only the extra settings chip
    // is revealed (and hidden again when lyrics are closed).
    if (lyricsSettingsToggle) {
      lyricsSettingsToggle.hidden = !lyricsOpen;
      if (!lyricsOpen) closeLyricsSettings();
    }

    updateLyricsScreenAwake();

    if (lyricsOpen) {
      lyricsEl.classList.remove('is-opening');
      void lyricsEl.offsetWidth;
      lyricsEl.classList.add('is-opening');
      if (lyricsDirty) renderLyricsNow();
      applyLyricsFontScale();
      highlightLyrics(now.time, true);
    }
  }

  function setLyricsSettingsChipActive(active) {
    if (!lyricsSettingsToggle) return;
    lyricsSettingsToggle.classList.toggle('is-active', !!active);
    lyricsSettingsToggle.setAttribute('aria-expanded', active ? 'true' : 'false');
  }

  function toggleLyricsSettings() {
    if (lyricsSheetOpen) closeLyricsSettings(); else openLyricsSettings();
  }

  // The lyrics panel uses the same bottom sheet as the Options chip, so both
  // player menus look and behave the same way.
  function openLyricsSettings() {
    lyricsSheetOpen = true;
    setLyricsSettingsChipActive(true);
    openSheet(lyricsSettingsSheetHtml(), 'lyrics');
    wireLyricsSettingsSheet();
  }

  function closeLyricsSettings() {
    lyricsSheetOpen = false;
    setLyricsSettingsChipActive(false);
    var body = $('mm-sheet-body');
    if (body && body.dataset.sheet === 'lyrics') closeSheet();
  }

  function registerLyricsHelpTopics() {
    if (!window.SongRequestHelp) return;
    window.SongRequestHelp.register('lyrics.sync', {
      title: 'Lyrics synchronization',
      icon: 'fa-align-left',
      summary: 'Match the lyrics to the song when lines appear early or late.',
      sections: [
        { title: 'Earlier / Later', text: 'Minus shows lyrics earlier and plus shows them later in small steps.' },
        { title: 'Reset', text: 'Resets the offset for the current song to 0.00 seconds. The offset is cleared when the next song starts.' }
      ]
    });
    window.SongRequestHelp.register('lyrics.size', {
      title: 'Lyrics text size',
      icon: 'fa-font',
      summary: 'Scales the lyrics text in the player for easier reading.',
      sections: [
        { title: 'A- / A+', text: 'Decreases or increases the lyrics text size between 50% and 200%.' },
        { title: 'Reset', text: 'Restores the default 100% text size. The chosen size is saved for later.' }
      ]
    });
  }

  function lyricsHelpButton(topic, label) {
    return window.SongRequestHelp ? window.SongRequestHelp.button(topic, 'About ' + label) : '';
  }

  function lyricsSettingsSheetHtml() {
    registerLyricsHelpTopics();
    return '<h3>Lyrics</h3>' +
      '<div class="mm-sheet-row">' +
        '<div class="mm-sheet-label"><span class="mm-sheet-label-line">Sync' +
          lyricsHelpButton('lyrics.sync', 'lyrics synchronization') + '</span></div>' +
        '<button id="mm-sync-back" class="mm-settings-btn" aria-label="Show lyrics earlier" title="Earlier"><i class="fas fa-minus"></i></button>' +
        '<span id="mm-sync-value" class="mm-settings-value">0.00s</span>' +
        '<button id="mm-sync-forward" class="mm-settings-btn" aria-label="Show lyrics later" title="Later"><i class="fas fa-plus"></i></button>' +
        '<button id="mm-sync-reset" class="mm-settings-btn" aria-label="Reset lyrics synchronization" title="Reset sync"><i class="fas fa-undo"></i></button>' +
      '</div>' +
      '<div class="mm-sheet-row">' +
        '<div class="mm-sheet-label"><span class="mm-sheet-label-line">Size' +
          lyricsHelpButton('lyrics.size', 'lyrics text size') + '</span></div>' +
        '<button id="mm-font-decrease" class="mm-settings-btn mm-font-btn" aria-label="Decrease lyrics size" title="Smaller">A<span>-</span></button>' +
        '<span id="mm-font-value" class="mm-settings-value">100%</span>' +
        '<button id="mm-font-increase" class="mm-settings-btn mm-font-btn" aria-label="Increase lyrics size" title="Larger">A<span>+</span></button>' +
        '<button id="mm-font-reset" class="mm-settings-btn" aria-label="Reset lyrics size" title="Reset size"><i class="fas fa-undo"></i></button>' +
      '</div>';
  }

  function wireLyricsSettingsSheet() {
    var back = $('mm-sync-back');
    var forward = $('mm-sync-forward');
    var syncReset = $('mm-sync-reset');
    var fontDecrease = $('mm-font-decrease');
    var fontIncrease = $('mm-font-increase');
    var fontReset = $('mm-font-reset');

    if (back) back.addEventListener('click', function () { setLyricsSyncOffset(lyrics.syncOffset - 0.25); });
    if (forward) forward.addEventListener('click', function () { setLyricsSyncOffset(lyrics.syncOffset + 0.25); });
    if (syncReset) syncReset.addEventListener('click', function () { setLyricsSyncOffset(0); });
    if (fontDecrease) fontDecrease.addEventListener('click', function () { setLyricsFontScale(lyrics.fontScale - 0.1); });
    if (fontIncrease) fontIncrease.addEventListener('click', function () { setLyricsFontScale(lyrics.fontScale + 0.1); });
    if (fontReset) fontReset.addEventListener('click', function () { setLyricsFontScale(1); });

    updateLyricsSyncUi();
    updateLyricsFontUi();
  }

  function updateLyricsSyncUi() {
    var valueEl = $('mm-sync-value');
    if (!valueEl) return;
    var sign = lyrics.syncOffset >= 0 ? '+' : '';
    valueEl.textContent = sign + lyrics.syncOffset.toFixed(2) + 's';
    var resetEl = $('mm-sync-reset');
    if (resetEl) resetEl.classList.toggle('is-muted', lyrics.syncOffset === 0);
  }

  function setLyricsSyncOffset(value) {
    lyrics.syncOffset = Math.max(-5, Math.min(5, Math.round(value * 4) / 4));
    updateLyricsSyncUi();
    lyrics.active = -1;
    lastLyricHighlightTime = -1;
    highlightLyrics(now.time);
  }

  function applyLyricsFontScale() {
    lyricsEl.style.setProperty('--mm-lyric-scale', String(lyrics.fontScale));
    updateLyricsFontUi();
  }

  function updateLyricsFontUi() {
    var valueEl = $('mm-font-value');
    if (!valueEl) return;
    valueEl.textContent = Math.round(lyrics.fontScale * 100) + '%';
    var resetEl = $('mm-font-reset');
    if (resetEl) resetEl.classList.toggle('is-muted', Math.abs(lyrics.fontScale - 1) < 0.001);
  }

  function setLyricsFontScale(value) {
    lyrics.fontScale = Math.max(0.5, Math.min(2, Math.round(value * 20) / 20));
    lyricsEl.style.setProperty('--mm-lyric-scale', String(lyrics.fontScale));
    updateLyricsFontUi();
    saveLyricsSettings();
  }

  var _saveLyricsTimer = null;
  function saveLyricsSettings() {
    clearTimeout(_saveLyricsTimer);
    _saveLyricsTimer = setTimeout(function () {
      send('saveLyricsSettings', { fontScale: lyrics.fontScale, hidden: lyrics.hidden });
    }, 250);
  }

  // ── Lyrics ───────────────────────────────────────────────
  function onLyrics(data) {
    lyricData = data || null;
    lyrics.synced = (data && data.syncedLyrics) || [];
    lyrics.plain = (data && data.plainLyrics) || [];
    lyrics.active = -1;
    setLyricsSource(data && data.provider ? data.provider : '');
    now.karaokeReady = !!(data && data.karaoke && data.karaoke.lines && data.karaoke.lines.length);
    now.karaokeMode = !!(data && data.karaokeMode === true);
    refreshOptionsMeta();

    if (window.SongRequestKaraoke) {
      // The karaokechange listener must not force a second render while we are
      // already processing the payload that carries the setting.
      karaokeSettingFromPayload = true;
      window.SongRequestKaraoke.setEnabled(data && data.karaokeMode === true);
      karaokeSettingFromPayload = false;
    }

    lyricsDirty = true;
    // Lyrics are expensive to build (one span per syllable). Skip the DOM work
    // completely while the lyrics view is closed; opening it renders once.
    if (lyricsOpen) renderLyricsNow();
  }

  /**
   * Builds the lyrics DOM from the last payload. Called on song change only
   * while the lyrics view is open, when the view is opened, or when karaoke
   * mode is toggled.
   */
  function renderLyricsNow() {
    lyricsDirty = false;
    lyricLineEls = [];
    lyricTimeline = [];

    if (!lyricData) {
      lyricsEl.innerHTML = now.title
        ? '<div class="mm-lyrics-empty"><i class="fas fa-circle-notch fa-spin"></i><span>Loading lyrics…</span></div>'
        : '<div class="mm-lyrics-empty"><i class="fas fa-music"></i><span>No lyrics available</span></div>';
      return;
    }

    var synced = lyrics.synced;
    var plain = lyrics.plain;
    var data = lyricData;

    if (!synced.length && !plain.length) {
      lyricsEl.innerHTML = '<div class="mm-lyrics-empty"><i class="fas fa-music"></i><span>No lyrics available</span></div>';
      return;
    }

    var karaokeOn = !!(window.SongRequestKaraoke && window.SongRequestKaraoke.isEnabled());
    var fragment = document.createDocumentFragment();

    if (synced.length) {
      var karaokeLines = data.karaoke && data.karaoke.lines ? data.karaoke.lines : null;
      lyricTimeline = window.SongRequestKaraoke
        ? window.SongRequestKaraoke.buildTimeline(synced, karaokeLines)
        : [];
      for (var i = 0; i < synced.length; i++) {
        var item = synced[i] || {};
        var timed = lyricTimeline[i] || {
          time: Number(item.time) || 0,
          end: null,
          karaoke: null,
          text: item.text || ''
        };
        var line = document.createElement('div');
        line.className = 'mm-line';
        line.dataset.index = i;
        line.dataset.time = timed.time;

        if (karaokeOn && timed.karaoke) {
          window.SongRequestKaraoke.renderLine(line, timed.karaoke);
        } else {
          line.textContent = item.text || '';
        }

        lyricLineEls.push(line);
        fragment.appendChild(line);
      }
    } else {
      for (var j = 0; j < plain.length; j++) {
        var text = plain[j];
        if (!text) {
          var gap = document.createElement('div');
          gap.className = 'mm-gap';
          fragment.appendChild(gap);
          continue;
        }
        var plainLine = document.createElement('div');
        plainLine.className = 'mm-line';
        plainLine.textContent = text;
        lyricLineEls.push(plainLine);
        fragment.appendChild(plainLine);
      }
    }

    lyricsEl.innerHTML = '';
    lyricsEl.appendChild(fragment);

    if (window.SongRequestKaraoke) {
      window.SongRequestKaraoke.invalidate(lyricsEl);
      if (karaokeOn && data.karaoke) {
        window.SongRequestKaraoke.attachPauses(lyricsEl, data.karaoke.pauses);
      }
      if (karaokeOn) {
        window.SongRequestKaraoke.update(lyricsEl, now.time || 0, now.playing);
      }
    }

    applyLyricsFontScale();
    if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.decorateLyrics();
    if (lyricsOpen) highlightLyrics(now.time, true);
  }

  function highlightLyrics(time, force) {
    if (!lyrics.synced.length || !lyricsOpen) return;
    if (lyricsDirty) renderLyricsNow();

    var adjustedTime = time + lyrics.syncOffset;
    if (lastLyricHighlightTime >= 0) {
      if (adjustedTime < lastLyricHighlightTime - 0.35) {
        // A real backward seek.
        lastLyricHighlightTime = adjustedTime;
      } else if (adjustedTime < lastLyricHighlightTime) {
        // Do not let a stale host tick rewind the active line for one frame.
        adjustedTime = lastLyricHighlightTime;
      } else {
        lastLyricHighlightTime = adjustedTime;
      }
    } else {
      lastLyricHighlightTime = adjustedTime;
    }
    if (window.SongRequestKaraoke) {
      window.SongRequestKaraoke.update(lyricsEl, adjustedTime, now.playing);
    }

    var index = window.SongRequestKaraoke
      ? window.SongRequestKaraoke.lineIndexAt(lyricTimeline, adjustedTime)
      : -1;
    if (!force && index === lyrics.active) return;
    lyrics.active = index;

    var active = window.SongRequestKaraoke
      ? window.SongRequestKaraoke.setLineState(lyricLineEls, index, {
        activeClass: 'is-active',
        prevClass: null
      })
      : null;
    if (active && window.SongRequestKaraoke) {
      window.SongRequestKaraoke.scrollToElement(lyricsEl, active, !!force);
    }
  }

  // ── Queue ────────────────────────────────────────────────
  function onQueue(data) {
    queue = (data && data.queue) || [];
    playlistQueue = (data && data.playlistQueue) || [];
    autoplayQueue = (data && data.autoplayQueue) || [];
    autoplayEnabled = !!(data && data.autoplayEnabled);
    queueHistory = (data && data.history) || [];
    var currentPath = (data && data.currentSongPath) || null;
    if (currentPath !== queueCurrentPath) {
      queueCurrentPath = currentPath;
      queueScrollPending = true;
      queueRenderLimit = 150;
    }
    if (data && data.isPlaying != null) {
      now.playing = !!data.isPlaying;
      setPlayingUi(now.playing);
    }
    if (data && data.repeatEnabled != null) setRepeatState(data.repeatEnabled);
    var signature = queueSignatureOf(queue) + '\u0003' + queueSignatureOf(playlistQueue) +
      '\u0003' + queueSignatureOf(autoplayQueue) + '\u0003' + (autoplayEnabled ? '1' : '0') +
      '\u0003' + queueSignatureOf(queueHistory);
    // Queue indexes shift when the host changes the queue; keeping stale
    // selected indexes would remove the wrong song.
    if (queueSelecting && signature !== queueSignature) queueSelection = {};
    queueDirty = signature !== queueSignature;
    // Do not build a queue DOM that nobody can see. Opening the sheet renders
    // the latest state in one pass; while open, identical updates are a no-op.
    if (!queueEl.hidden) renderQueue();
  }

  function queueSignatureOf(items) {
    var parts = [];
    for (var i = 0; i < items.length; i++) {
      var item = items[i];
      parts.push((item.songPath || '') + '\u0001' + (item.title || '') + '\u0001' +
        (item.artist || '') + '\u0001' + (item.estimatedStart || '') + '\u0001' +
        (item.thumbnail ? '1' : '0'));
    }
    return parts.join('\u0002');
  }

  function renderQueue(force) {
    var signature = queueSignatureOf(queue) + '\u0003' + queueSignatureOf(playlistQueue) +
      '\u0003' + queueSignatureOf(autoplayQueue) + '\u0003' + (autoplayEnabled ? '1' : '0') +
      '\u0003' + queueSignatureOf(queueHistory);
    if (!force && signature === queueSignature && !queueDirty) return;
    queueSignature = signature;
    queueDirty = false;

    var html = '';

    if (queueHistory.length && queue.length) {
      html += '<div class="mm-row mm-queue-history-head" style="margin:2px 0 4px"><h3>Previous</h3></div>';
      html += queueHistory.map(function (item) {
        return queueRow(item, -1, false, 'history', true);
      }).join('');
      html += '<div class="mm-queue-history-separator"></div>';
    }

    if (queue.length) {
      var queueEnd = Math.min(queue.length, queueRenderLimit);
      html += queue.slice(0, queueEnd).map(function (item, index) {
        return queueRow(item, index, index === 0, 'queue');
      }).join('');
      if (queue.length > queueEnd) {
        html += '<button class="mm-queue-more" data-queue-more="queue">Show ' + (queue.length - queueEnd) + ' more queued songs</button>';
      }
    }

    if (playlistQueue.length) {
      html += '<div class="mm-row" style="margin:12px 0 2px"><h3>Playlist</h3></div>';
      var playlistEnd = Math.min(playlistQueue.length, queueRenderLimit);
      html += playlistQueue.slice(0, playlistEnd).map(function (item, index) {
        return queueRow(item, index, false, 'playlist');
      }).join('');
      if (playlistQueue.length > playlistEnd) {
        html += '<button class="mm-queue-more" data-queue-more="playlist">Show ' + (playlistQueue.length - playlistEnd) + ' more playlist songs</button>';
      }
    }

    if (autoplayEnabled) {
      html += '<div class="mm-row mm-autoplay-head" style="margin:12px 0 2px"><h3><i class="fas fa-wand-magic-sparkles"></i> Autoplay</h3></div>';
      if (autoplayQueue.length) {
        html += autoplayQueue.map(function (item, index) {
          return queueRow(item, index, false, 'autoplay');
        }).join('');
      } else {
        html += '<div class="mm-queue-autoplay-empty">Recommendations are prepared when the queue runs low.</div>';
      }
    }

    if (!html) {
      queueListEl.innerHTML = '<div class="mm-empty"><i class="fas fa-list"></i><span>Queue is empty</span></div>';
      return;
    }

    queueListEl.innerHTML = html;

    if (queueScrollPending) {
      queueScrollPending = false;
      scrollQueueToCurrent();
    }

    // Stagger only the first screenful; animating hundreds of rows would undo
    // the point of deferring the render.
    var rows = queueListEl.querySelectorAll('.mm-queue-row');
    for (var r = 0; r < rows.length && r < 14; r++) {
      rows[r].classList.add('is-enter');
      rows[r].style.animationDelay = (r * 16) + 'ms';
    }
    queueListEl.classList.toggle('is-selecting', queueSelecting);
    applyQueueSelection();
  }

  function scrollQueueToCurrent() {
    var scroll = $('mm-queue-scroll');
    var current = queueListEl.querySelector('.mm-queue-row.is-current');
    if (scroll && current) {
      var delta = current.getBoundingClientRect().top - scroll.getBoundingClientRect().top;
      scroll.scrollTop += delta;
    }
  }

  function queueRow(item, index, current, moveSource, isHistory) {
    // Compact row: no per-row move/remove buttons. Actions live behind a
    // long-press sheet, and multi-select exposes batch removal, so more of the
    // queue fits on screen without losing any action.
    return '<div class="mm-queue-row' + (current ? ' is-current' : '') + (isHistory ? ' is-history' : '') +
      '" data-song-path="' + esc(item.songPath || '') + '"' +
      (isHistory ? '' : ' data-queue-source="' + moveSource + '" data-queue-index="' + index + '"') + '>' +
      '<span class="mm-select-check" aria-hidden="true"><i class="fas fa-check"></i></span>' +
      (current ? '<div class="mm-now-bar"></div>' : '') +
      '<div class="mm-thumb">' + (item.thumbnail ? '<img src="' + esc(item.thumbnail) + '" alt="" loading="lazy" decoding="async">' : '<i class="fas fa-music"></i>') + '</div>' +
      '<div class="mm-queue-text">' +
        '<div class="mm-queue-title">' + esc(item.title || 'Unknown') + '</div>' +
        '<div class="mm-queue-sub">' + esc(moveSource === 'autoplay' && item.reason ? item.reason : (item.artist || item.estimatedStart || '—')) + '</div>' +
      '</div>' +
      '</div>';
  }

  // ── Queue multi-select ───────────────────────────────────
  function queueSelectionKey(source, index) { return source + ':' + index; }

  function setQueueSelecting(on) {
    queueSelecting = !!on;
    queueSelection = {};

    var button = $('mm-queue-select');
    if (button) {
      button.classList.toggle('is-active', queueSelecting);
      button.setAttribute('aria-pressed', queueSelecting ? 'true' : 'false');
      button.setAttribute('aria-label', queueSelecting ? 'Finish selecting queue items' : 'Select queue items');
    }

    var bar = $('mm-queue-multi');
    if (bar) {
      bar.hidden = !queueSelecting;
      if (queueSelecting) {
        bar.classList.remove('is-enter');
        void bar.offsetWidth;
        bar.classList.add('is-enter');
      }
    }
    queueListEl.classList.toggle('is-selecting', queueSelecting);
    applyQueueSelection();
  }

  function applyQueueSelection() {
    var count = 0;
    var rows = queueListEl.querySelectorAll('.mm-queue-row[data-queue-index]');
    for (var i = 0; i < rows.length; i++) {
      var source = rows[i].dataset.queueSource;
      var index = parseInt(rows[i].dataset.queueIndex, 10);
      var selected = queueSelecting && !!queueSelection[queueSelectionKey(source, index)];
      rows[i].classList.toggle('is-selected', selected);
      if (selected) count++;
    }

    var countEl = $('mm-queue-multi-count');
    if (countEl) countEl.textContent = count + ' selected';
    var remove = document.querySelector('#mm-queue-multi [data-queue-multi="remove"]');
    if (remove) remove.disabled = count === 0;
  }

  function toggleQueueSelection(source, index) {
    var key = queueSelectionKey(source, index);
    if (queueSelection[key]) delete queueSelection[key];
    else queueSelection[key] = true;
    applyQueueSelection();
  }

  function clearQueueSelection() {
    queueSelection = {};
    applyQueueSelection();
  }

  function removeSelectedQueueItems() {
    var queueIndexes = [];
    var playlistIndexes = [];
    var autoplayIndexes = [];
    Object.keys(queueSelection).forEach(function (key) {
      var split = key.split(':');
      var index = parseInt(split[1], 10);
      if (!isFinite(index)) return;
      if (split[0] === 'playlist') playlistIndexes.push(index);
      else if (split[0] === 'autoplay') autoplayIndexes.push(index);
      else queueIndexes.push(index);
    });

    queueIndexes.sort(function (a, b) { return b - a; });
    playlistIndexes.sort(function (a, b) { return b - a; });
    autoplayIndexes.sort(function (a, b) { return b - a; });
    var total = queueIndexes.length + playlistIndexes.length + autoplayIndexes.length;
    if (!total) return;

    queueIndexes.forEach(function (index) { send('removeQueueItem', { index: index }); });
    playlistIndexes.forEach(function (index) { send('removePlaylistQueueItem', { index: index }); });
    autoplayIndexes.forEach(function (index) { send('removeAutoplayItem', { index: index }); });

    toast('Removed ' + total + (total === 1 ? ' item' : ' items') + ' from the queue', 'success');
    setQueueSelecting(false);
  }

  function openQueueItemActions(source, index) {
    var list = source === 'playlist' ? playlistQueue : source === 'autoplay' ? autoplayQueue : queue;
    var item = list[index];
    if (!item) return;
    var canUp = source === 'playlist' || source === 'autoplay' ? index > 0 : index > 1;
    var canDown = source === 'autoplay' || source === 'playlist'
      ? index < list.length - 1
      : index > 0 && index < list.length - 1;

    if (source === 'autoplay') {
      openSheet(
        '<h3>' + esc(item.title || 'Recommendation') + '</h3>' +
        (item.reason ? '<div class="mm-sheet-note">' + esc(item.reason) + '</div>' : '') +
        '<button class="mm-sheet-action" data-queue-action="play"><i class="fas fa-play"></i> Play now</button>' +
        '<button class="mm-sheet-action" data-queue-action="queue"><i class="fas fa-list"></i> Add to queue</button>' +
        '<button class="mm-sheet-action" data-queue-action="up"' + (canUp ? '' : ' disabled') + '><i class="fas fa-chevron-up"></i> Move up</button>' +
        '<button class="mm-sheet-action" data-queue-action="down"' + (canDown ? '' : ' disabled') + '><i class="fas fa-chevron-down"></i> Move down</button>' +
        '<button class="mm-sheet-action is-danger" data-queue-action="remove"><i class="fas fa-trash-alt"></i> Remove from autoplay</button>'
      );
    } else {
      openSheet(
        '<h3>' + esc(item.title || 'Queue item') + '</h3>' +
        '<button class="mm-sheet-action" data-queue-action="up"' + (canUp ? '' : ' disabled') + '><i class="fas fa-chevron-up"></i> Move up</button>' +
        '<button class="mm-sheet-action" data-queue-action="down"' + (canDown ? '' : ' disabled') + '><i class="fas fa-chevron-down"></i> Move down</button>' +
        '<button class="mm-sheet-action is-danger" data-queue-action="remove"><i class="fas fa-trash-alt"></i> Remove from queue</button>'
      );
    }
    sheetBody.dataset.queueSource = source;
    sheetBody.dataset.queueIndex = String(index);
  }

  function onQueueItemAction(button) {
    var source = sheetBody.dataset.queueSource || 'queue';
    var index = parseInt(sheetBody.dataset.queueIndex, 10);
    if (!isFinite(index)) return;
    var action = button.dataset.queueAction;
    var list = source === 'playlist' ? playlistQueue : source === 'autoplay' ? autoplayQueue : queue;

    if (action === 'remove') {
      send(source === 'playlist' ? 'removePlaylistQueueItem'
        : source === 'autoplay' ? 'removeAutoplayItem' : 'removeQueueItem', { index: index });
      closeSheet();
      return;
    }

    if (source === 'autoplay' && action === 'play') {
      send('playAutoplayItem', { index: index });
      closeSheet();
      return;
    }

    if (source === 'autoplay' && action === 'queue') {
      send('queueAutoplayItem', { index: index });
      closeSheet();
      return;
    }

    var target = action === 'up' ? index - 1 : index + 1;
    var minIndex = source === 'playlist' || source === 'autoplay' ? 0 : 1;
    if (target < minIndex || target >= list.length) { closeSheet(); return; }

    send(source === 'playlist' ? 'movePlaylistQueueItem'
      : source === 'autoplay' ? 'moveAutoplayItem' : 'moveQueueItem',
      { fromIndex: index, toIndex: target });
    closeSheet();
  }

  // Artwork arrives after the queue when the background cache was cold; patch the
  // existing rows instead of re-rendering a potentially huge queue.
  function applyQueueThumbnails(items) {
    if (!items || !items.length) return;

    var byPath = {};
    for (var i = 0; i < items.length; i++) {
      var item = items[i];
      if (item && item.songPath && item.thumbnail) byPath[item.songPath] = item.thumbnail;
    }
    if (!Object.keys(byPath).length) return;

    [queue, playlistQueue, queueHistory].forEach(function (list) {
      list.forEach(function (entry) {
        var thumb = byPath[entry.songPath];
        if (thumb) entry.thumbnail = thumb;
      });
    });

    var rows = queueListEl.querySelectorAll('.mm-queue-row[data-song-path]');
    for (var r = 0; r < rows.length; r++) {
      var thumb = byPath[rows[r].getAttribute('data-song-path')];
      if (!thumb) continue;
      var host = rows[r].querySelector('.mm-thumb');
      if (host) host.innerHTML = '<img src="' + esc(thumb) + '" alt="">';
    }
  }

  // ── Colours from the artwork ─────────────────────────────
  // Album neighbours often share the same cover; cache the extracted palette so
  // switching tracks inside an album does not decode/draw the image again.
  var colorCache = {};
  var colorCacheOrder = [];

  function extractColors(src) {
    if (!src) return Promise.resolve(null);
    if (Object.prototype.hasOwnProperty.call(colorCache, src)) {
      return Promise.resolve(colorCache[src]);
    }
    return new Promise(function (resolve) {
      var settled = false;
      function finish(colors) {
        if (settled) return;
        settled = true;
        colorCache[src] = colors;
        colorCacheOrder.push(src);
        if (colorCacheOrder.length > 32) {
          var old = colorCacheOrder.shift();
          if (old && old !== src) delete colorCache[old];
        }
        resolve(colors);
      }
      var image = new Image();
      image.onload = function () {
        try {
          var size = 40;
          var canvas = document.createElement('canvas');
          canvas.width = size;
          canvas.height = size;
          var context = canvas.getContext('2d');
          context.drawImage(image, 0, 0, size, size);
          var data = context.getImageData(0, 0, size, size).data;

          var buckets = {};
          for (var i = 0; i < data.length; i += 4) {
            var r = data[i], g = data[i + 1], b = data[i + 2], a = data[i + 3];
            if (a < 128) continue;

            var lum = 0.299 * r + 0.587 * g + 0.114 * b;
            if (lum < 20 || lum > 240) continue;

            var saturation = Math.max(r, g, b) - Math.min(r, g, b);
            if (saturation < 20) continue;

            var key = Math.round(r / 48) + ',' + Math.round(g / 48) + ',' + Math.round(b / 48);
            if (!buckets[key]) buckets[key] = { r: 0, g: 0, b: 0, n: 0 };
            buckets[key].r += r;
            buckets[key].g += g;
            buckets[key].b += b;
            buckets[key].n++;
          }

          var sorted = Object.keys(buckets).map(function (key) { return buckets[key]; })
            .filter(function (bucket) { return bucket.n >= 3; })
            .sort(function (a, b) { return b.n - a.n; });

          if (!sorted.length) { finish(null); return; }

          var first = sorted[0];
          var c1 = {
            r: Math.round(first.r / first.n),
            g: Math.round(first.g / first.n),
            b: Math.round(first.b / first.n)
          };

          var c2 = null;
          for (var j = 1; j < sorted.length; j++) {
            var other = sorted[j];
            var r2 = Math.round(other.r / other.n);
            var g2 = Math.round(other.g / other.n);
            var b2 = Math.round(other.b / other.n);
            if (Math.abs(r2 - c1.r) + Math.abs(g2 - c1.g) + Math.abs(b2 - c1.b) > 60) {
              c2 = { r: r2, g: g2, b: b2 };
              break;
            }
          }

          if (!c2) c2 = { r: Math.max(0, c1.r - 40), g: Math.max(0, c1.g - 40), b: Math.max(0, c1.b - 40) };
          finish({ primary: c1, secondary: c2 });
        } catch (error) {
          finish(null);
        }
      };
      image.onerror = function () { finish(null); };
      image.src = src;
    });
  }

  function darken(color, factor) {
    return 'rgb(' + Math.round(color.r * factor) + ',' +
      Math.round(color.g * factor) + ',' + Math.round(color.b * factor) + ')';
  }

  function hex(color) {
    function channel(value) {
      var text = Math.max(0, Math.min(255, Math.round(value))).toString(16);
      return text.length === 1 ? '0' + text : text;
    }
    return '#' + channel(color.r) + channel(color.g) + channel(color.b);
  }

  function parseColorHex(value) {
    if (window.SongRequestTheme && window.SongRequestTheme.parse) return window.SongRequestTheme.parse(value);
    var m = /^#?([0-9a-f]{6})$/i.exec(String(value || '').trim());
    if (!m) return null;
    var n = parseInt(m[1], 16);
    return { r: (n >> 16) & 255, g: (n >> 8) & 255, b: n & 255 };
  }

  function mixHexColors(baseHex, accentHex, amount) {
    var base = parseColorHex(baseHex);
    var accent = parseColorHex(accentHex);
    if (!base || !accent) return baseHex;
    return hex({
      r: base.r + (accent.r - base.r) * amount,
      g: base.g + (accent.g - base.g) * amount,
      b: base.b + (accent.b - base.b) * amount
    });
  }

  // Mirrors MainPage.SetNavColors so the web mini player and the native
  // navigation bar use exactly the same animated song-derived surface.
  function applyPanelColors(primaryHex, secondaryHex, panelHex, separatorHex) {
    var primary = parseColorHex(primaryHex);
    if (!primary) {
      document.documentElement.style.removeProperty('--mm-panel-bg');
      document.documentElement.style.removeProperty('--mm-panel-separator');
      return;
    }
    var secondary = parseColorHex(secondaryHex) || primary;
    var panel = parseColorHex(panelHex) ? panelHex : mixHexColors('#211F26', hex(secondary), 0.22);
    var separator = parseColorHex(separatorHex) ? separatorHex : mixHexColors(panel, '#E6E1E5', 0.18);
    document.documentElement.style.setProperty('--mm-panel-bg', panel);
    document.documentElement.style.setProperty('--mm-panel-separator', separator);
  }

  function applyMusicColors(colors) {
    if (!colors) {
      lastColors = '';
      playerView.style.setProperty('--mm-a1', '#1e1e1e');
      playerView.style.setProperty('--mm-a2', '#1e1e1e');
      playerView.style.setProperty('--mm-a3', '#1a1a1a');
      applyPanelColors(null, null);
      if (window.SongRequestTheme) {
        document.documentElement.style.removeProperty('--mm-primary');
        document.documentElement.style.removeProperty('--mm-primary-soft');
        document.documentElement.style.removeProperty('--mm-accent-soft');
        document.documentElement.style.removeProperty('--mm-surface');
        document.documentElement.style.removeProperty('--mm-surface-2');
      }
      send('setNavColors', {});
      return;
    }

    var palettePrimary = hex(colors.primary);
    var paletteSecondary = hex(colors.secondary);
    var signature = palettePrimary + paletteSecondary;
    if (signature === lastColors) return;
    lastColors = signature;

    if (window.SongRequestTheme) {
      window.SongRequestTheme.apply({ primary: palettePrimary, secondary: paletteSecondary }, 'mm', '#1d1b20', '#26232c');
    }
    applyPanelColors(palettePrimary, paletteSecondary);

    playerView.style.setProperty('--mm-a1', darken(colors.primary, 0.40));
    playerView.style.setProperty('--mm-a2', darken(colors.secondary, 0.36));
    playerView.style.setProperty('--mm-a3', darken({
      r: (colors.primary.r + colors.secondary.r) / 2,
      g: (colors.primary.g + colors.secondary.g) / 2,
      b: (colors.primary.b + colors.secondary.b) / 2
    }, 0.24));

    // The native Material navigation bar and mini player animate to these
    // two colours together.
    send('setNavColors', {
      primary: palettePrimary,
      secondary: paletteSecondary
    });
  }

  // ── Host events ──────────────────────────────────────────
  function onEvent(name, data) {
    switch (name) {
      case 'mobileTab':
        showBoot();
        setTab(data && data.tab);
        break;

      case 'mobileFocusSearch':
        focusHomeSearch();
        break;

      case 'refresh':
        // Page became visible again after Android paused its JavaScript.
        // Coalesce with visibilitychange so a tab switch triggers one resync.
        scheduleStateResync();
        break;

      case 'nowPlayingUpdate':
        onNowPlaying(data);
        break;

      case 'playbackStateChanged':
        if (data && data.isPlaying != null) {
          now.playing = !!data.isPlaying;
          setPlayingUi(now.playing);
        }
        break;

      case 'queueUpdate':
        onQueue(data);
        break;

      case 'queueThumbnails':
        applyQueueThumbnails(data && data.items);
        break;

      case 'aiModelProgress':
        onMobileAiModelProgress(data);
        if (mobilePlayerSettings) mobilePlayerSettings.onAiProgress(data);
        break;

      case 'aiModelStatus':
        applyMobileAiModelStatus(data);
        if (mobilePlayerSettings) mobilePlayerSettings.refreshAi();
        break;

      case 'aiVocalModeChanged':
        applyMobileAiBadge(data && data.active === true, data && data.modelName);
        break;

      case 'lyricsUpdate':
        onLyrics(data);
        break;

      case 'songAnalysisUpdate':
        now.analysis = data || null;
        refreshOptionsMeta();
        break;

      case 'songAnalysisUnavailable':
        now.analysis = null;
        refreshOptionsMeta();
        break;

      case 'albumMetadataUpdate':
        if (currentAlbum && data && data.id === currentAlbum.id && currentTab === 'album') {
          var albumScroll = views.album.querySelector('.mm-scroll');
          var top = albumScroll ? albumScroll.scrollTop : 0;
          currentAlbum = data;
          renderAlbum();
          if (albumScroll) albumScroll.scrollTop = top;
        }
        break;

      case 'artistMetadataUpdate':
        if (currentArtist && data && data.id === currentArtist.id && currentTab === 'artist') {
          var artistScroll = views.artist.querySelector('.mm-scroll');
          var artistTop = artistScroll ? artistScroll.scrollTop : 0;
          currentArtist = data;
          renderArtist();
          if (artistScroll) artistScroll.scrollTop = artistTop;
        }
        break;

      case 'karaokechange':
        now.karaokeMode = data && data.enabled === true;
        refreshOptionsMeta();
        break;

      case 'musicShareStatus':
        onShareStatus(data);
        break;

      case 'libraryChanged':
        feed = null;
        feedAt = 0;
        recentAt = 0;
        lib.page = 0;
        if (currentTab === 'home') loadHomeFeed(true);
        if (currentTab === 'library') loadLibrary(true);
        if (currentTab === 'playlist') reloadPlaylist();
        break;

      case 'libraryScanProgress':
        updateImportProgress(data);
        break;

      case 'libraryScanCompleted':
        finishImport(data);
        break;

      case 'libraryAnalysisProgress':
        updateLibraryAnalysisUi(data);
        break;

      case 'mobileThemeColors':
        if (window.SongRequestTheme) window.SongRequestTheme.apply(data, 'mm', '#1d1b20', '#26232c');
        applyPanelColors(data && data.primary, data && data.secondary,
          data && data.panel, data && data.separator);
        break;

      case 'carMode':
        document.documentElement.setAttribute('data-car', data && data.enabled ? '1' : '0');
        break;
    }
  }

  function onNowPlaying(data) {
    var newSong = false;

    if (data.title != null) {
      if (data.title !== now.title || (data.artist || '') !== now.artist) newSong = true;
      now.title = data.title;
      now.artist = data.artist || '';
      titleEl.textContent = now.title || 'Nothing playing';
      artistEl.textContent = now.artist || '—';
    }

    if (newSong) {
      // Reset the previous song *before* applying the new artwork. The host sends
      // the title and thumbnail in the same event; resetting afterwards wiped the
      // freshly loaded image, which only reappeared after a later state catch-up
      // (tab switch / opening the player tab).
      now.art = '';
      artEl.removeAttribute('src');
      artEl.hidden = true;
      $('mm-art-placeholder').hidden = false;
      miniArt.removeAttribute('src');
      miniArt.hidden = true;
      lastColors = '';
      if (!data.thumbnail) applyMusicColors(null);

      now.quality = null;
      now.lyricsSource = '';
      now.analysis = null;
      now.karaokeReady = false;
      refreshOptionsMeta();

      lyrics.synced = [];
      lyrics.plain = [];
      lyrics.active = -1;
      lyrics.syncOffset = 0;
      lastLyricHighlightTime = -1;
      lyricData = null;
      lyricLineEls = [];
      lyricTimeline = [];
      lyricsDirty = true;
      updateLyricsSyncUi();
      if (lyricsOpen) {
        lyricsEl.innerHTML = '<div class="mm-lyrics-empty"><i class="fas fa-circle-notch fa-spin"></i><span>Loading lyrics…</span></div>';
      }

      // A fast, non-layout entrance for the new artwork/meta rather than a
      // hard swap that makes the whole player flash.
      playerView.classList.remove('is-song-change');
      void playerView.offsetWidth;
      playerView.classList.add('is-song-change');
    }

    if (data.fileType || data.bitrateKbps || data.songPath || data.currentSongPath) {
      setQuality(data.fileType, data.bitrateKbps, data.currentSongPath || data.songPath);
    }

    if (data.thumbnail) setArt(data.thumbnail);
    updateMini();

    if (data.totalTime != null) {
      now.total = data.totalTime;
    } else if (data.duration) {
      now.total = parseDuration(data.duration);
    }

    if (data.currentTime != null) {
      now.time = data.currentTime;
      if (!seekDragging) updateSeekUi();
      highlightLyrics(now.time);
    }

    if (data.isPlaying != null) {
      now.playing = !!data.isPlaying;
      setPlayingUi(now.playing);
    }

    if (newSong) updatePlayer();
  }

  // ── Wiring ───────────────────────────────────────────────
  function bindTapList(container, handler, selectable) {
    container.addEventListener('click', function (event) {
      var button = event.target.closest('button[data-song-id]');
      if (button) {
        if (playlistSelecting && button.closest('#mm-playlist-list')) {
          var entryRow = button.closest('.mm-playlist-song');
          if (entryRow) togglePlaylistSelection(entryRow.dataset.entryId);
          event.stopImmediatePropagation();
        } else if (selectable && libSelecting) {
          toggleSongSelection(button.dataset.songId);
        } else {
          handler('song', button.dataset.songId);
        }
        return;
      }

      var playlist = event.target.closest('button[data-playlist-id]');
      if (playlist) handler('playlist', playlist.dataset.playlistId);

      var album = event.target.closest('button[data-album-id]');
      if (album) handler('album', album.dataset.albumId);

      var artist = event.target.closest('button[data-artist-id]');
      if (artist) handler('artist', artist.dataset.artistId);
    });

    // Long-press (Android fires contextmenu) opens the song actions. While
    // selecting, it is a faster way to toggle a row instead.
    container.addEventListener('contextmenu', function (event) {
      var button = event.target.closest('button[data-song-id]');
      if (!button) return;
      event.preventDefault();
      if (playlistSelecting && button.closest('#mm-playlist-list')) {
        var entryRow = button.closest('.mm-playlist-song');
        if (entryRow) togglePlaylistSelection(entryRow.dataset.entryId);
        return;
      }
      if (selectable && libSelecting) {
        toggleSongSelection(button.dataset.songId);
        return;
      }
      var row = button.querySelector('.mm-song-title, .mm-card-title');
      openSongActions(button.dataset.songId, row ? row.textContent : '');
    });
  }

  function playSong(id) { if (id) send('playLibrarySong', { songId: id }); }
  function playPlaylist(id) { if (id) send('playPlaylist', { playlistId: id }); }

  bindTapList($('mm-home-scroll'), function (kind, id) {
    if (kind === 'song') playSong(id);
    else if (kind === 'album') openAlbum(id);
    else if (kind === 'artist') openArtist(id);
    else openPlaylist(id);
  });
  // Search results live inside #mm-home-scroll, so the delegate above already
  // handles them. Binding the same rows again fired playLibrarySong twice per
  // tap, which started two decoders and crashed the mobile app.
  bindTapList($('mm-lib-songs'), function (kind, id) { if (kind === 'song') playSong(id); }, true);
  bindTapList($('mm-lib-recent'), function (kind, id) { if (kind === 'song') playSong(id); }, true);
  bindTapList($('mm-lib-overview'), function (kind, id) {
    if (kind === 'song') playSong(id);
    else if (kind === 'playlist') openPlaylist(id);
    else if (kind === 'album') openAlbum(id);
    else if (kind === 'artist') openArtist(id);
  });
  bindTapList($('mm-lib-playlists'), function (kind, id) { if (kind === 'playlist') openPlaylist(id); });
  bindTapList($('mm-playlist-list'), function (kind, id) { if (kind === 'song') playSong(id); });
  bindTapList($('mm-album-list'), function (kind, id) { if (kind === 'song') playSong(id); });

  // Search: Home shows library matches instead of the feed.
  var homeSearch = $('mm-home-search');
  var homeClear = $('mm-home-clear');
  var homeResults = $('mm-home-results');
  var homeYoutube = $('mm-home-youtube');
  var searchTimer = null;
  var youtubeSearchMode = false;

  function runHomeSearch() {
    var query = homeSearch.value.trim();
    homeClear.hidden = !query;

    if (!query) {
      homeResults.hidden = true;
      homeResults.innerHTML = '';
      $('mm-home-feed').hidden = false;
      return;
    }

    $('mm-home-feed').hidden = true;
    homeResults.hidden = false;

    clearTimeout(searchTimer);
    searchTimer = setTimeout(function () {
      if (homeSearch.value.trim() !== query) return;
      lastQuery = query;

      if (youtubeSearchMode) {
        searchYoutubeFor(query);
        return;
      }

      request('searchLibrary', { query: query, maxResults: 80 }).then(function (data) {
        if (homeSearch.value.trim() !== query) return;
        var results = (data && data.results) || [];
        var artists = (data && data.artists) || [];
        var albums = (data && data.albums) || [];
        var lists = (data && data.playlists) || [];
        var html = '';

        if (results.length) {
          html += searchSectionHeader('fa-music', 'Tracks', results.length) +
            results.map(songRow).join('');
        }
        if (lists.length) {
          html += searchSectionHeader('fa-list', 'Playlists', lists.length) +
            lists.map(playlistSearchRow).join('');
        }
        if (albums.length) {
          html += searchSectionHeader('fa-compact-disc', 'Albums', albums.length) +
            albums.map(albumSearchRow).join('');
        }
        if (artists.length) {
          html += searchSectionHeader('fa-user-music', 'Artists', artists.length) +
            artists.map(artistSearchRow).join('');
        }
        if (!html) html = '<div class="mm-empty"><i class="fas fa-search"></i><span>Nothing found in your library</span></div>';

        homeResults.innerHTML = html +
          '<div class="mm-more"><button class="mm-btn" id="mm-search-youtube">' +
          '<i class="fab fa-youtube"></i> Search YouTube for “' + esc(query) + '”</button></div>';
      }).catch(function () { });
    }, 250);
  }

  homeSearch.addEventListener('input', runHomeSearch);
  homeYoutube.addEventListener('click', function () {
    youtubeSearchMode = !youtubeSearchMode;
    homeYoutube.classList.toggle('is-active', youtubeSearchMode);
    homeYoutube.setAttribute('aria-pressed', youtubeSearchMode ? 'true' : 'false');
    homeSearch.placeholder = youtubeSearchMode ? 'Search YouTube' : 'Search your library';
    runHomeSearch();
    if (youtubeSearchMode) homeSearch.focus();
  });
  homeClear.addEventListener('click', function () {
    homeSearch.value = '';
    runHomeSearch();
    homeSearch.focus();
  });

  // Library
  document.querySelectorAll('.mm-chip').forEach(function (chip) {
    chip.addEventListener('click', function () { setLibraryMode(chip.dataset.lib); });
  });

  var libSearch = $('mm-lib-search');
  var libClear = $('mm-lib-clear');
  var libTimer = null;
  libSearch.addEventListener('input', function () {
    // Cars show the search field on every library destination; start typing and
    // the list switches to song results without losing the text.
    ensureSongsMode();
    if (libClear) libClear.hidden = !libSearch.value;
    clearTimeout(libTimer);
    libTimer = setTimeout(function () {
      lib.query = libSearch.value.trim();
      lib.page = 0;
      loadLibrary(true);
    }, 250);
  });
  if (libClear) libClear.addEventListener('click', function () {
    libSearch.value = '';
    libClear.hidden = true;
    lib.query = '';
    lib.page = 0;
    loadLibrary(true);
    libSearch.focus();
  });

  $('mm-library-sort').addEventListener('click', cycleLibrarySort);
  $('mm-library-select').addEventListener('click', function () {
    setLibrarySelecting(!libSelecting);
  });
  $('mm-lib-multi-cancel').addEventListener('click', function () { setLibrarySelecting(false); });
  document.querySelectorAll('#mm-lib-multi [data-lib-multi]').forEach(function (button) {
    button.addEventListener('click', function () { runLibraryMultiAction(button.dataset.libMulti); });
  });

  $('mm-home-refresh').addEventListener('click', function () {
    feedAt = 0;
    loadHomeFeed(true);
    toast('Home refreshed', 'info');
  });

  $('mm-lib-more').addEventListener('click', function () { loadLibrary(false, true); });

  // Player controls
  lyricsToggle.addEventListener('click', function () { toggleLyrics(); });
  if (lyricsSettingsToggle) {
    lyricsSettingsToggle.addEventListener('click', function () { toggleLyricsSettings(); });
  }
  updateLyricsSyncUi();
  updateLyricsFontUi();

  // Karaoke mode can be toggled from the settings sheet or the desktop. The
  // lyrics payload already carries syllable timings, so rebuild the line spans
  // locally instead of waiting for another host round-trip.
  document.addEventListener('visibilitychange', function () {
    if (document.hidden) return;
    showBoot();
    // Android pauses the hidden page's JavaScript, so events (including the end
    // of a track) can have been missed. Re-sync the full player/queue state.
    scheduleStateResync();
  });

  document.addEventListener('karaokechange', function (event) {
    now.karaokeMode = !!(event && event.detail && event.detail.enabled);
    refreshOptionsMeta();
    if (karaokeSettingFromPayload || !lyricData) return;
    lyricsDirty = true;
    if (lyricsOpen) renderLyricsNow();
  });

  if (queueToggle) {
    queueToggle.addEventListener('click', function () {
      if (queueEl.hidden) openQueue(); else closeQueue(true);
    });
  }
  // Toggle immediately so the button answers the tap even while the engine is
  // preparing the next track; the 4 Hz state tick reconciles any failure.
  function togglePlay() {
    now.playing = !now.playing;
    setPlayingUi(now.playing);
    send('playPause');
  }

  playBtn.addEventListener('click', togglePlay);
  $('mm-next').addEventListener('click', function () { send('skipNext'); });
  $('mm-prev').addEventListener('click', function () { send('skipPrevious'); });

  seekEl.addEventListener('input', function () {
    seekDragging = true;
    if (now.total > 0) curEl.textContent = formatTime(seekEl.value / 1000 * now.total);
  });

  seekEl.addEventListener('change', function () {
    var total = now.total || 0;
    // The host expects a normalized position (0..1). Sending absolute seconds
    // clamped every seek to the end of the track, which looked like the player
    // was skipping the song as soon as the thumb was released.
    var position = Math.max(0, Math.min(1, seekEl.value / 1000));
    seekDragging = false;
    now.time = position * total;
    lastLyricHighlightTime = -1;
    send('seek', { position: position });
    updateSeekUi();
  });

  // Mini player
  miniEl.addEventListener('click', function (event) {
    if (event.target.closest('button')) return;
    openPlayerFromMini();
  });
  // Stop propagation explicitly: updating the play/pause icon replaces the
  // clicked child before the event bubbles, so the parent's closest('button')
  // check can miss and accidentally expand the full player.
  miniPlay.addEventListener('click', function (event) {
    event.stopPropagation();
    togglePlay();
  });
  $('mm-mini-next').addEventListener('click', function (event) {
    event.stopPropagation();
    send('skipNext');
  });

  // Swipe down on the full player returns to the tab the mini player came from.
  // In lyrics mode the gesture belongs to the lyrics scroller, so it is ignored.
  (function wirePlayerSwipe() {
    var startX = 0, startY = 0, deltaY = 0, dragging = false, startedAt = 0;

    function reset(animate) {
      playerView.classList.remove('is-dragging');
      playerView.style.transition = animate ? 'transform 220ms cubic-bezier(0.2,0.8,0.2,1), opacity 220ms ease' : 'none';
      playerView.style.transform = '';
      playerView.style.opacity = '';
      if (animate) {
        setTimeout(function () { playerView.style.transition = ''; }, 240);
      }
    }

    playerView.addEventListener('touchstart', function (event) {
      if (lyricsOpen || event.touches.length !== 1) return;
      var touched = event.target.closest('input, button, .mm-lyrics, #mm-queue');
      if (touched) return;
      startX = event.touches[0].clientX;
      startY = event.touches[0].clientY;
      deltaY = 0;
      startedAt = Date.now();
      dragging = true;
    }, { passive: true });

    playerView.addEventListener('touchmove', function (event) {
      if (!dragging || event.touches.length !== 1) return;
      var dx = event.touches[0].clientX - startX;
      var dy = event.touches[0].clientY - startY;
      if (dy <= 0 || Math.abs(dx) > Math.abs(dy)) return;
      deltaY = dy;
      if (dy > 6) {
        playerView.classList.add('is-dragging');
        playerView.style.transition = 'none';
        playerView.style.transform = 'translate3d(0,' + Math.min(dy, window.innerHeight * 0.6) + 'px,0)';
        playerView.style.opacity = String(Math.max(0.55, 1 - dy / (window.innerHeight * 1.4)));
        event.preventDefault();
      }
    }, { passive: false });

    function end() {
      if (!dragging) return;
      dragging = false;
      var elapsed = Math.max(1, Date.now() - startedAt);
      var velocity = deltaY / elapsed;
      if (deltaY > 96 || (deltaY > 40 && velocity > 0.55)) {
        playerView.style.transition = 'transform 200ms ease, opacity 200ms ease';
        playerView.style.transform = 'translate3d(0,' + Math.max(window.innerHeight, deltaY + 80) + 'px,0)';
        playerView.style.opacity = '0';
        setTimeout(function () {
          closePlayerView();
          reset(false);
        }, 190);
        deltaY = 0;
        return;
      }
      reset(true);
      deltaY = 0;
    }

    playerView.addEventListener('touchend', end);
    playerView.addEventListener('touchcancel', end);
  })();

  // Swipe down the player settings sheet to dismiss it, like a bottom sheet.
  (function wireSettingsSheetSwipe() {
    var view = views.settings;
    if (!view) return;
    var startX = 0, startY = 0, deltaY = 0, dragging = false, startedAt = 0;

    function canStart(target) {
      if (target.closest('input, select, textarea, button, a')) return false;
      var scroll = target.closest('.mm-scroll');
      if (scroll && scroll.scrollTop > 0) return false;
      return true;
    }

    function reset(animate) {
      view.classList.remove('is-dragging');
      view.style.transition = animate ? 'transform 220ms cubic-bezier(0.2,0.8,0.2,1), opacity 220ms ease' : 'none';
      view.style.transform = '';
      view.style.opacity = '';
      if (animate) {
        setTimeout(function () { if (!dragging) view.style.transition = ''; }, 240);
      }
    }

    view.addEventListener('touchstart', function (event) {
      if (event.touches.length !== 1 || !canStart(event.target)) return;
      startX = event.touches[0].clientX;
      startY = event.touches[0].clientY;
      deltaY = 0;
      startedAt = Date.now();
      dragging = true;
    }, { passive: true });

    view.addEventListener('touchmove', function (event) {
      if (!dragging || event.touches.length !== 1) return;
      var dx = event.touches[0].clientX - startX;
      var dy = event.touches[0].clientY - startY;
      if (dy <= 0 || Math.abs(dx) > Math.abs(dy)) return;
      deltaY = dy;
      if (dy > 6) {
        view.classList.add('is-dragging');
        view.style.transition = 'none';
        view.style.transform = 'translate3d(0,' + Math.min(dy, window.innerHeight * 0.6) + 'px,0)';
        view.style.opacity = String(Math.max(0.55, 1 - dy / (window.innerHeight * 1.4)));
        event.preventDefault();
      }
    }, { passive: false });

    function end() {
      if (!dragging) return;
      dragging = false;
      var elapsed = Math.max(1, Date.now() - startedAt);
      var velocity = deltaY / elapsed;
      if (deltaY > 90 || (deltaY > 36 && velocity > 0.55)) {
        view.style.transition = 'transform 200ms ease, opacity 200ms ease';
        view.style.transform = 'translate3d(0,' + Math.max(window.innerHeight, deltaY + 80) + 'px,0)';
        view.style.opacity = '0';
        setTimeout(function () {
          setTab(settingsReturnTab || 'home');
          reset(false);
        }, 190);
        deltaY = 0;
        return;
      }
      reset(true);
      deltaY = 0;
    }

    view.addEventListener('touchend', end);
    view.addEventListener('touchcancel', end);
  })();

  // Queue sidebar
  $('mm-queue-close').addEventListener('click', function () { closeQueue(true); });
  queueScrim.addEventListener('click', function () { closeQueue(true); });
  $('mm-queue-clear').addEventListener('click', function () { send('clearQueue'); });

  // Empty library: import music.
  $('mm-home-import').addEventListener('click', function () { send('importLibrary', { mode: 'files' }); });
  document.addEventListener('click', function (event) {
    if (event.target.closest('#mm-overview-import')) send('importLibrary', { mode: 'files' });
  });

  // ── Bottom sheet / player options ────────────────────────
  var sheet = $('mm-sheet');
  var sheetScrim = $('mm-sheet-scrim');
  var sheetBody = $('mm-sheet-body');
  var pendingConfirm = null;

  function openSheet(html, kind) {
    // Opening any other sheet leaves lyrics mode's settings menu.
    if (kind !== 'lyrics') {
      lyricsSheetOpen = false;
      setLyricsSettingsChipActive(false);
    }
    sheet.dataset.kind = kind || '';
    sheetBody.dataset.sheet = kind || '';
    delete sheetBody.dataset.songId;
    delete sheetBody.dataset.songIds;
    delete sheetBody.dataset.queueSource;
    delete sheetBody.dataset.queueIndex;
    sheetBody.innerHTML = html;
    sheetScrim.hidden = false;
    sheet.hidden = false;
    requestAnimationFrame(function () {
      sheet.classList.add('is-open');
      sheetScrim.classList.add('is-open');
    });
  }

  // window.confirm() is unreliable inside Android's HybridWebView; destructive
  // actions use an in-app confirmation sheet instead.
  function openConfirmSheet(title, message, confirmLabel, callback) {
    pendingConfirm = callback;
    openSheet(
      '<h3>' + esc(title) + '</h3>' +
      '<div class="mm-confirm-text">' + esc(message) + '</div>' +
      '<div class="mm-confirm-actions">' +
        '<button id="mm-confirm-cancel" class="mm-btn">Cancel</button>' +
        '<button id="mm-confirm-ok" class="mm-btn mm-danger">' + esc(confirmLabel) + '</button>' +
      '</div>'
    );
  }

  function closeSheet() {
    if (lyricsSheetOpen || sheetBody.dataset.sheet === 'lyrics') {
      lyricsSheetOpen = false;
      setLyricsSettingsChipActive(false);
    }
    sheetBody.dataset.sheet = '';
    sheet.classList.remove('is-open');
    sheetScrim.classList.remove('is-open');
    setTimeout(function () {
      if (!sheet.classList.contains('is-open')) {
        sheet.hidden = true;
        sheetScrim.hidden = true;
        sheet.dataset.kind = '';
      }
    }, 250);
  }

  sheetScrim.addEventListener('click', closeSheet);

  function openPlayerMenu() {
    request('getMusicAudioDevices').then(function (data) {
      var devices = (data && data.devices) || [];
      var selected = data && data.selected != null ? data.selected : -1;

      var deviceOptions = devices.map(function (device) {
        return '<option value="' + device.number + '"' + (device.number === selected ? ' selected' : '') + '>' +
          esc(device.name) + '</option>';
      }).join('');

      request('getSettings').then(function (cfg) {
        openSheet(
          '<h3>Track</h3>' +
          '<div id="mm-options-meta" class="mm-track-meta">' + optionsMetaHtml() + '</div>' +
          '<h3>Playback</h3>' +
          '<div class="mm-sheet-row"><div class="mm-sheet-label">Volume</div>' +
            '<input id="mm-menu-volume" type="range" min="0" max="100" value="' + Math.round(playback.volume * 100) + '"></div>' +
          '<div class="mm-sheet-row"><div class="mm-sheet-label">Crossfade</div>' +
            '<input id="mm-menu-crossfade" type="range" min="0" max="12" step="0.5" value="' + playback.crossfade + '"></div>' +
          '<div class="mm-sheet-row"><div class="mm-sheet-label">Normalize volume</div>' +
            '<input id="mm-menu-normalize" type="checkbox"' + (cfg && cfg.normalizeVolume ? ' checked' : '') + '></div>' +
          '<div class="mm-sheet-row"><div class="mm-sheet-label">Auto-analyze songs<div class="mm-sheet-sub">BPM, chapters &amp; drops on the progress bar</div></div>' +
            '<input id="mm-menu-auto-analyze" type="checkbox"' + ((!cfg || cfg.autoAnalyzeSongs !== false) ? ' checked' : '') + '></div>' +
          '<div class="mm-sheet-row"><div class="mm-sheet-label">Karaoke mode<div class="mm-sheet-sub">Syllable-by-syllable lyrics and pause bars</div></div>' +
            '<input id="mm-menu-karaoke" type="checkbox"' + (cfg && cfg.karaokeMode ? ' checked' : '') + '></div>' +
          '<div class="mm-sheet-row"><div class="mm-sheet-label">Play karaoke versions<div class="mm-sheet-sub">Generate and play instrumental tracks</div></div>' +
            '<input id="mm-menu-play-karaoke" type="checkbox"' + (cfg && cfg.playKaraokeVersions ? ' checked' : '') + '></div>' +
          '<h3>Audio output</h3>' +
          '<div class="mm-sheet-row"><select id="mm-menu-device">' + deviceOptions + '</select></div>' +
          '<h3>Sound</h3>' +
          '<button class="mm-sheet-action" data-menu="equalizer"><i class="fas fa-sliders"></i> Equalizer</button>' +
          '<button class="mm-sheet-action" data-menu="sleep"><i class="fas fa-moon"></i> Sleep timer</button>' +
          '<button class="mm-sheet-action" data-menu="analysis"><i class="fas fa-chart-line"></i> Analyse current track</button>' +
          '<h3>Tools</h3>' +
          '<button class="mm-sheet-action" data-menu="presentation"><i class="fas fa-tv"></i> Presentation</button>' +
          '<button class="mm-sheet-action" data-menu="visualization"><i class="fas fa-wave-square"></i> Visualization</button>' +
          '<button class="mm-sheet-action" data-menu="share"><i class="fas fa-tower-broadcast"></i> Music Share</button>' +
          '<button class="mm-sheet-action" data-menu="announcements"><i class="fas fa-microphone"></i> Announcements</button>'
        );
        wirePlayerMenu();
      }).catch(function () { });
    }).catch(function () { });
  }

  function wirePlayerMenu() {
    var volume = $('mm-menu-volume');
    if (volume) volume.addEventListener('input', function () {
      playback.volume = parseFloat(this.value) / 100;
      send('setVolume', { value: playback.volume });
    });

    var crossfade = $('mm-menu-crossfade');
    if (crossfade) crossfade.addEventListener('input', function () {
      playback.crossfade = parseFloat(this.value);
      send('setCrossfade', { value: playback.crossfade });
    });

    var normalize = $('mm-menu-normalize');
    if (normalize) normalize.addEventListener('change', function () {
      send('saveSettings', { settings: { normalizeVolume: this.checked } });
    });

    var autoAnalyze = $('mm-menu-auto-analyze');
    if (autoAnalyze) autoAnalyze.addEventListener('change', function () {
      send('saveSettings', { settings: { autoAnalyzeSongs: this.checked } });
      if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.refresh();
    });

    var karaoke = $('mm-menu-karaoke');
    if (karaoke) karaoke.addEventListener('change', function () {
      send('saveSettings', { settings: { karaokeMode: this.checked } });
      if (window.SongRequestKaraoke) window.SongRequestKaraoke.setEnabled(this.checked);
    });

    var playKaraoke = $('mm-menu-play-karaoke');
    if (playKaraoke) playKaraoke.addEventListener('change', function () {
      send('saveSettings', { settings: { playKaraokeVersions: this.checked } });
      toast(this.checked ? 'Karaoke playback enabled' : 'Original songs enabled', 'success');
    });

    var device = $('mm-menu-device');
    if (device) device.addEventListener('change', function () {
      // Device 0 is a real output; `|| -1` used to turn it into the default.
      var number = parseInt(this.value, 10);
      send('setMusicOutputDevice', { deviceNumber: isNaN(number) ? -1 : number });
    });
  }

  function onSheetAction(button) {
    switch (button.dataset.menu) {
      case 'presentation':
        send('showPresentation');
        closeSheet();
        break;
      case 'visualization':
        send('showVisualization');
        closeSheet();
        break;
      case 'share':
        closeSheet();
        setTab('share');
        break;
      case 'announcements':
        send('announcementOpen');
        closeSheet();
        break;
      case 'equalizer':
        closeSheet();
        if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.openEqualizer();
        break;
      case 'sleep':
        closeSheet();
        if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.openSleepTimer();
        break;
      case 'analysis':
        closeSheet();
        if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.openAnalysis({});
        break;
    }
  }

  // ── Mobile settings ─────────────────────────────────────
  var MODES = [
    ['SongRequests', 'Song Requests'],
    ['MusicPlayer', 'Music Player'],
    ['MusicShare', 'Music Share'],
    ['Soundboard', 'Soundboard']
  ];

  function option(value, label, selected) {
    return '<option value="' + value + '"' + (value === selected ? ' selected' : '') + '>' + label + '</option>';
  }

  var mobileAiStatus = null;
  var mobileAiDisclaimerAccepted = false;

  function registerMobileSettingsHelp() {
    if (!window.SongRequestHelp) return;
    var help = window.SongRequestHelp;
    help.register('settings.overview', {
      title: 'Settings help',
      icon: 'fa-gear',
      summary: 'Configure how SongRequest runs on this device. Changes are saved together when you press Save changes.',
      sections: [
        { title: 'Operating mode', text: 'Switch between Song Requests, Music Player, Music Share and Soundboard. The mobile navigation updates immediately.' },
        { title: 'Player, server and library', text: 'Open player settings for playback, lyrics, audio output and metadata options. Server, YouTube and Library cover the companion connection, sign-in cookies and imports.' },
        { title: 'API & MCP', text: 'Optional local servers for automation and AI assistants. They are off by default and bind to loopback unless you change the address.' }
      ]
    });
    help.register('settings.mode', {
      title: 'Operating mode',
      icon: 'fa-sliders',
      summary: 'Choose what SongRequest should be used for.',
      sections: [
        { title: 'Modes', text: 'Song Requests is for moderation and requests, Music Player for library playback, Music Share for sharing audio and Soundboard for sound effects.' },
        { title: 'Live switch', text: 'Changing the mode updates the mobile navigation right away. If you change it in another settings page, both stay in sync.' }
      ]
    });
    help.register('settings.player', {
      title: 'Player settings',
      icon: 'fa-sliders',
      summary: 'Playback, lyrics, audio output, karaoke/AI, library analysis and online metadata sources live in the player settings tab.',
      sections: [
        { title: 'Open player settings', text: 'Opens the dedicated mobile sheet with playback, lyrics, equalizer, sleep timer, analysis, karaoke and metadata provider options.' }
      ]
    });
    help.register('settings.launch', {
      title: 'Launch experience',
      icon: 'fa-rocket',
      summary: 'Controls how the app starts.',
      sections: [
        { title: 'New animated launch experience', text: 'Starts in your previous mode, skips the mode picker and tries YouTube sign-in quietly in the background while the wordmark assembles.' }
      ]
    });
    help.register('settings.server', {
      title: 'Server connection',
      icon: 'fa-server',
      summary: 'Connection details for the companion SongRequest web server.',
      sections: [
        { title: 'Server address', text: 'Base URL used to fetch the send-in list, blacklist and presentation information, for example http://127.0.0.1:5000.' },
        { title: 'Bearer token', text: 'Administrator token sent to the companion server. Keep it private; clearing it removes authentication for requests that require it.' }
      ]
    });
    help.register('settings.youtube', {
      title: 'YouTube sign-in',
      icon: 'fa-cookie-bite',
      summary: 'How YouTube cookies are applied for restricted videos.',
      sections: [
        { title: 'Automatic sign-in', text: 'When enabled, SongRequest finishes YouTube sign-in automatically once the account page has loaded. On mobile this uses the in-app sign-in page.' }
      ]
    });
    help.register('settings.library', {
      title: 'Library',
      icon: 'fa-compact-disc',
      summary: 'Controls downloads and local music imports.',
      sections: [
        { title: 'Add downloads automatically', text: 'Downloaded request songs are added to your library automatically.' },
        { title: 'Import and scan', text: 'Import files or a folder into the library storage, or rescan the configured scan folders for local music. Progress is shown in this sheet.' }
      ]
    });
    help.register('settings.api', {
      title: 'API & MCP',
      icon: 'fa-plug',
      summary: 'Optional local HTTP/WebSocket API and MCP server for automation and AI assistants.',
      sections: [
        { title: 'Off by default', text: 'Both servers are disabled until enabled here and bind to loopback unless you change the bind address.' },
        { title: 'Ports and tokens', text: 'The API uses port 8730 and the MCP server uses 8731 by default. Set a token before exposing either server beyond localhost.' },
        { title: 'Documentation', text: 'See docs/API-AND-MCP.md for supported commands, WebSocket events and MCP tools.' }
      ]
    });
  }

  function mobileSettingsHelpButton(topic, label) {
    return window.SongRequestHelp ? window.SongRequestHelp.button(topic, 'About ' + label) : '';
  }

  function mobileSettingsSection(title, topic, body) {
    return '<section class="mm-settings-section">' +
      '<div class="mm-settings-section-head">' +
        '<h3 class="mm-settings-section-title">' + esc(title) +
          mobileSettingsHelpButton(topic, title) + '</h3>' +
      '</div>' + body + '</section>';
  }

  function openSettingsSheet() {
    registerMobileSettingsHelp();
    request('getSettings').then(function (cfg) {
      cfg = cfg || {};
      mobileAiDisclaimerAccepted = cfg.aiDisclaimerAccepted === true;

      var modeOptions = MODES.map(function (mode) {
        return option(mode[0], mode[1], cfg.operatingMode || 'SongRequests');
      }).join('');

      var modeBody =
        '<div class="mm-settings-field"><label for="mm-set-mode">Mode</label>' +
        '<select id="mm-set-mode" class="mm-settings-select">' + modeOptions + '</select></div>';

      var playerBody =
        '<button id="mm-open-player-settings" class="mm-btn mm-share-primary"><i class="fas fa-sliders"></i> Open player settings</button>';

      var launchBody =
        '<label class="mm-check mm-settings-check"><input type="checkbox" id="mm-set-new-launch"' +
        (cfg.newLaunchExperience === true ? ' checked' : '') +
        '><span>New animated launch experience</span></label>';

      var serverBody =
        '<div class="mm-settings-field"><label for="mm-set-address">Server address</label>' +
        '<input id="mm-set-address" class="mm-sheet-input" placeholder="http://127.0.0.1:5000" value="' + esc(cfg.address || '') + '"></div>' +
        '<div class="mm-settings-field"><label for="mm-set-token">Bearer token</label>' +
        '<input id="mm-set-token" class="mm-sheet-input" type="password" placeholder="Bearer token" value="' + esc(cfg.bearerToken || '') + '"></div>';

      var youtubeBody =
        '<label class="mm-check mm-settings-check"><input type="checkbox" id="mm-set-auto-yt"' +
        (cfg.autoGrabCookies ? ' checked' : '') +
        '><span>Automatically finish YouTube sign-in when the account page has loaded</span></label>';

      var libraryBody =
        '<label class="mm-check mm-settings-check"><input type="checkbox" id="mm-set-auto-add"' +
        (cfg.libraryAutoAddDownloads ? ' checked' : '') +
        '><span>Add downloads to the library automatically</span></label>' +
        '<div class="mm-settings-actions">' +
          '<button class="mm-btn" data-settings-action="import-files"><i class="fas fa-file-import"></i> Import files</button>' +
          '<button class="mm-btn" data-settings-action="import-folder"><i class="fas fa-folder-open"></i> Import folder</button>' +
          '<button class="mm-btn" data-settings-action="scan"><i class="fas fa-rotate"></i> Scan</button>' +
        '</div>' +
        '<div id="mm-import-progress" class="mm-import-progress" hidden>' +
          '<div class="mm-import-head"><span id="mm-import-label">Preparing…</span><span id="mm-import-pct">0%</span></div>' +
          '<div class="mm-import-track"><div id="mm-import-fill"></div></div>' +
        '</div>' +
        '<div id="mm-import-result" class="mm-import-result" hidden></div>';

      var apiBody =
        '<label class="mm-check mm-settings-check"><input type="checkbox" id="mm-set-api-enabled"' +
        (cfg.apiEnabled ? ' checked' : '') +
        '><span>Enable local HTTP/WebSocket API</span></label>' +
        '<div class="mm-settings-field"><label for="mm-set-api-bind">API bind address</label>' +
        '<input id="mm-set-api-bind" class="mm-sheet-input" placeholder="127.0.0.1" value="' + esc(cfg.apiBindAddress || '127.0.0.1') + '"></div>' +
        '<div class="mm-settings-field"><label for="mm-set-api-port">API port</label>' +
        '<input id="mm-set-api-port" class="mm-sheet-input" type="number" min="1" max="65535" placeholder="8730" value="' + esc(cfg.apiPort || 8730) + '"></div>' +
        '<div class="mm-settings-field"><label for="mm-set-api-token">API token (optional)</label>' +
        '<input id="mm-set-api-token" class="mm-sheet-input" type="password" placeholder="Leave empty for no token" value="' + esc(cfg.apiToken || '') + '"></div>' +
        '<label class="mm-check mm-settings-check"><input type="checkbox" id="mm-set-mcp-enabled"' +
        (cfg.mcpEnabled ? ' checked' : '') +
        '><span>Enable local MCP server</span></label>' +
        '<div class="mm-settings-field"><label for="mm-set-mcp-bind">MCP bind address</label>' +
        '<input id="mm-set-mcp-bind" class="mm-sheet-input" placeholder="127.0.0.1" value="' + esc(cfg.mcpBindAddress || '127.0.0.1') + '"></div>' +
        '<div class="mm-settings-field"><label for="mm-set-mcp-port">MCP port</label>' +
        '<input id="mm-set-mcp-port" class="mm-sheet-input" type="number" min="1" max="65535" placeholder="8731" value="' + esc(cfg.mcpPort || 8731) + '"></div>' +
        '<div class="mm-settings-field"><label for="mm-set-mcp-token">MCP token (optional)</label>' +
        '<input id="mm-set-mcp-token" class="mm-sheet-input" type="password" placeholder="Leave empty for no token" value="' + esc(cfg.mcpToken || '') + '"></div>';

      openSheet(
        '<div class="mm-settings-head">' +
          '<h2>Settings</h2>' +
          '<div class="mm-settings-head-actions">' +
            mobileSettingsHelpButton('settings.overview', 'settings') +
            '<button id="mm-settings-close" class="mm-icon-btn" aria-label="Close settings"><i class="fas fa-times"></i></button>' +
          '</div>' +
        '</div>' +
        '<div class="mm-settings-scroll">' +
          mobileSettingsSection('Operating mode', 'settings.mode', modeBody) +
          mobileSettingsSection('Player', 'settings.player', playerBody) +
          mobileSettingsSection('Launch', 'settings.launch', launchBody) +
          mobileSettingsSection('Server', 'settings.server', serverBody) +
          mobileSettingsSection('YouTube', 'settings.youtube', youtubeBody) +
          mobileSettingsSection('Library', 'settings.library', libraryBody) +
          mobileSettingsSection('API & MCP', 'settings.api', apiBody) +
        '</div>' +
        '<div class="mm-settings-footer">' +
          '<button id="mm-settings-save" class="mm-btn mm-share-primary">Save changes</button>' +
        '</div>',
        'settings'
      );
      wireSettingsSheet();
    }).catch(function (error) { toast(error.message, 'error'); });
  }

  function updateLibraryAnalysisUi(data) {
    if (!data) return;
    var wrap = $('mm-library-analysis-progress');
    var fill = $('mm-library-analysis-fill');
    var status = $('mm-library-analysis-status');
    var pct = $('mm-library-analysis-pct');
    var current = $('mm-library-analysis-current');
    var start = $('mm-library-analysis-start');
    var stop = $('mm-library-analysis-stop');
    if (!wrap || !fill) return;

    var running = !!data.isRunning;
    var total = data.total || 0;
    var completed = data.completed || 0;
    var percent = total > 0 ? Math.round(completed / total * 100) : Math.round((data.progress || 0) * 100);
    if (running && data.currentSongProgress > 0 && total > 0) {
      percent = Math.min(99, Math.round((completed + data.currentSongProgress) / total * 100));
    }

    wrap.hidden = !(running || data.status === 'completed' || data.status === 'stopped');
    fill.style.width = Math.max(0, Math.min(100, percent)) + '%';
    if (pct) pct.textContent = percent + '%';
    if (status) {
      status.textContent = running
        ? (data.pausedForPlayback ? 'Paused while music plays' : 'Analyzing library…')
        : data.status === 'completed' ? 'Analysis complete'
        : data.status === 'stopped' ? 'Analysis stopped'
        : 'Idle';
    }
    if (current) {
      current.textContent = running && data.currentSong
        ? data.currentSong + ' · ' + completed + '/' + total
        : completed + '/' + total + ' · ' + (data.analyzed || 0) + ' analyzed, ' +
          (data.failed || 0) + ' failed, ' + (data.skipped || 0) + ' skipped';
    }
    if (start) start.hidden = running;
    if (stop) stop.hidden = !running;
  }

  function refreshMobileAiModels() {
    request('getAiVocalModels').then(function (status) {
      applyMobileAiModelStatus(status);
    }).catch(function () {
      var engine = $('mm-ai-engine');
      if (engine) engine.textContent = 'Could not read AI model status.';
    });
  }

  function updateMobileAiActive() {
    var section = $('mm-ai-settings');
    var toggle = $('mm-set-ai-vocal');
    if (section && toggle) section.classList.toggle('is-active', toggle.checked);
  }

  function applyMobileAiModelStatus(status) {
    if (!status || !status.models) return;
    mobileAiStatus = status;

    var toggle = $('mm-set-ai-vocal');
    var engine = $('mm-ai-engine');
    var select = $('mm-set-ai-model');
    var info = $('mm-ai-model-info');
    var download = $('mm-ai-download');
    var remove = $('mm-ai-delete');
    if (!select || !info) return;

    var supported = status.supported !== false;
    if (engine) {
      engine.textContent = supported
        ? 'Engine ready · ' + (status.backend || 'local AI') +
          (status.installedBytes ? ' · ' + (status.installedBytes / (1024 * 1024)).toFixed(1) + ' MB installed' : ' · no models installed')
        : 'Local AI vocal separation is not available on this platform. The built-in separator is used.';
      engine.style.color = supported ? '' : '#e08080';
    }
    if (toggle) toggle.disabled = !supported;
    if (download) download.disabled = !supported;

    select.innerHTML = status.models.map(function (m) {
      return '<option value="' + esc(m.id) + '">' + esc(m.name) + ' · ' + esc(m.sizeLabel) + '</option>';
    }).join('');
    var wanted = status.selectedModelId || (status.models[0] && status.models[0].id) || '';
    var chosen = status.models.find(function (m) { return m.id === wanted; }) || status.models[0];
    if (chosen) select.value = chosen.id;

    function updateInfo() {
      var model = status.models.find(function (m) { return m.id === select.value; }) || chosen;
      if (!model) { info.textContent = ''; return; }
      info.textContent = model.description + ' · ' + model.ratingLabel +
        ' · License: ' + model.license +
        (model.installed ? ' · Installed' : ' · Not installed');
      if (remove) remove.disabled = !supported || !model.installed;
    }
    select.onchange = updateInfo;
    updateInfo();

    if (download && !download.dataset.bound) {
      download.dataset.bound = '1';
      download.onclick = function () {
        var id = select.value;
        if (!id) return;
        var progress = $('mm-ai-progress');
        if (progress) progress.textContent = 'Starting download…';
        request('downloadAiVocalModel', { modelId: id }).then(function (r) {
          if (r && r.error && progress) progress.textContent = 'Error: ' + r.error;
        }).catch(function (e) {
          if (progress) progress.textContent = 'Error: ' + e.message;
        });
      };
    }

    if (remove && !remove.dataset.bound) {
      remove.dataset.bound = '1';
      remove.onclick = function () {
        var id = select.value;
        var current = mobileAiStatus || status;
        var model = current.models.find(function (m) { return m.id === id; });
        if (!id || !model || !model.installed) return;
        request('deleteAiVocalModel', { modelId: id }).then(function (r) {
          if (r && r.error) toast('Delete failed: ' + r.error, 'error');
          else toast('AI model deleted', 'success');
          refreshMobileAiModels();
        }).catch(function (e) { toast('Delete failed: ' + e.message, 'error'); });
      };
    }
    updateMobileAiActive();
  }

  function onMobileAiModelProgress(data) {
    if (!data) return;
    var progress = $('mm-ai-progress');
    if (progress) {
      var pct = data.percent ? ' ' + Math.round(data.percent) + '%' : '';
      progress.textContent = (data.message || data.stage || '') + pct;
    }
    if (data.stage === 'done' || data.stage === 'error') refreshMobileAiModels();
  }

  function wireSettingsSheet() {
    var close = $('mm-settings-close');
    if (close) close.addEventListener('click', closeSheet);

    var mode = $('mm-set-mode');
    if (mode) mode.addEventListener('change', function () {
      send('setOperatingMode', { mode: this.value });
      closeSheet();
      toast('Operating mode: ' + this.options[this.selectedIndex].text, 'success');
    });

    var analysisStart = $('mm-library-analysis-start');
    if (analysisStart) analysisStart.addEventListener('click', function () {
      request('startLibraryAnalysis', { force: false }).then(function (result) {
        if (result && result.error) toast(result.error, 'error');
        else { updateLibraryAnalysisUi(result); toast('Library analysis started', 'success'); }
      }).catch(function (error) { toast(error.message, 'error'); });
    });

    var analysisStop = $('mm-library-analysis-stop');
    if (analysisStop) analysisStop.addEventListener('click', function () {
      request('stopLibraryAnalysis').then(function (result) {
        if (result && result.error) toast(result.error, 'error');
        else { updateLibraryAnalysisUi(result); toast('Stopping analysis…', 'info'); }
      }).catch(function (error) { toast(error.message, 'error'); });
    });

    request('getLibraryAnalysisStatus').then(function (status) {
      if (status && !status.error) updateLibraryAnalysisUi(status);
    }).catch(function () { });

    var aiToggle = $('mm-set-ai-vocal');
    var aiDisclaimer = $('mm-ai-disclaimer');
    var aiAccept = $('mm-ai-disclaimer-accept');
    var aiOpen = $('mm-ai-disclaimer-open');
    if (aiAccept) aiAccept.checked = mobileAiDisclaimerAccepted;
    if (aiToggle && aiToggle.checked && !mobileAiDisclaimerAccepted) {
      aiToggle.checked = false;
      if (aiDisclaimer) aiDisclaimer.hidden = false;
      toast('Accept the AI disclaimer to keep AI vocal removal enabled', 'info');
    }
    if (aiOpen) aiOpen.addEventListener('click', function () {
      if (aiDisclaimer) aiDisclaimer.hidden = false;
    });
    if (aiToggle) aiToggle.addEventListener('change', function () {
      if (this.checked && !mobileAiDisclaimerAccepted) {
        this.checked = false;
        if (aiDisclaimer) aiDisclaimer.hidden = false;
        toast('Read and accept the AI disclaimer first', 'info');
      }
      updateMobileAiActive();
    });
    if (aiAccept) aiAccept.addEventListener('change', function () {
      mobileAiDisclaimerAccepted = this.checked;
      if (this.checked) toast('AI disclaimer accepted', 'success');
    });
    updateMobileAiActive();

    var openPlayer = $('mm-open-player-settings');
    if (openPlayer) openPlayer.addEventListener('click', function () {
      closeSheet();
      openPlayerSettingsTab();
    });

    var save = $('mm-settings-save');
    if (save) save.addEventListener('click', function () {
      var settings = {
        newLaunchExperience: !!($('mm-set-new-launch') && $('mm-set-new-launch').checked),
        address: $('mm-set-address').value.trim(),
        bearerToken: $('mm-set-token').value,
        autoGrabCookies: $('mm-set-auto-yt').checked,
        libraryAutoAddDownloads: $('mm-set-auto-add').checked,
        apiEnabled: $('mm-set-api-enabled').checked,
        apiBindAddress: $('mm-set-api-bind').value.trim() || '127.0.0.1',
        apiPort: parseInt($('mm-set-api-port').value, 10) || 8730,
        apiToken: $('mm-set-api-token').value || '',
        mcpEnabled: $('mm-set-mcp-enabled').checked,
        mcpBindAddress: $('mm-set-mcp-bind').value.trim() || '127.0.0.1',
        mcpPort: parseInt($('mm-set-mcp-port').value, 10) || 8731,
        mcpToken: $('mm-set-mcp-token').value || ''
      };

      request('saveSettings', { settings: settings }).then(function (result) {
        if (result && result.error) { toast(result.error, 'error'); return; }
        toast('Settings saved', 'success');
        closeSheet();
      }).catch(function (error) { toast(error.message, 'error'); });
    });
  }

  function onSettingsAction(button) {
    switch (button.dataset.settingsAction) {
      case 'import-files':
        startImport('files');
        break;
      case 'import-folder':
        startImport('folder');
        break;
      case 'scan':
        startImport('scan');
        break;
    }
  }

  function showImportProgress(message) {
    var wrap = $('mm-import-progress');
    if (!wrap) return;
    wrap.hidden = false;
    $('mm-import-result').hidden = true;
    $('mm-import-label').textContent = message || 'Preparing…';
    $('mm-import-pct').textContent = '0%';
    $('mm-import-fill').style.width = '0%';
  }

  function updateImportProgress(data) {
    var wrap = $('mm-import-progress');
    if (!wrap) return;
    var pct = Math.round((data && data.progress || 0) * 100);
    wrap.hidden = false;
    $('mm-import-fill').style.width = pct + '%';
    $('mm-import-pct').textContent = pct + '%';
    $('mm-import-label').textContent = (data && data.message) || 'Scanning…';
  }

  function finishImport(data) {
    var wrap = $('mm-import-progress');
    if (!wrap) return;
    $('mm-import-fill').style.width = '100%';
    $('mm-import-pct').textContent = '100%';
    $('mm-import-label').textContent = 'Import complete';

    var result = $('mm-import-result');
    if (result && data) {
      var text = 'Found ' + (data.filesFound || 0) + ' files · +' + (data.songsAdded || 0) +
        ' added · ' + (data.songsUpdated || 0) + ' updated' +
        (data.errorCount ? ' · ' + data.errorCount + ' error(s)' : '');
      result.textContent = text;
      result.hidden = false;
    }

    setTimeout(function () {
      if (wrap) wrap.hidden = true;
      if (result) result.hidden = true;
    }, 6000);
  }

  function startImport(mode) {
    showImportProgress(mode === 'scan' ? 'Scanning library…' : 'Choose music…');
    var status = $('mm-import-status');
    if (status) { status.hidden = false; status.textContent = mode === 'scan' ? 'Scanning…' : 'Choose music to import…'; }

    var method = mode === 'scan' ? 'scanLibrary' : 'importLibrary';
    var params = mode === 'scan' ? null : { mode: mode };

    request(method, params, 900000).then(function (result) {
      if (mode === 'scan' || (result && result.success)) {
        finishImport(result || {});
      } else if (result && result.cancelled) {
        if (status) status.textContent = 'Import cancelled.';
        var wrap = $('mm-import-progress');
        if (wrap) wrap.hidden = true;
      } else if (result && result.error) {
        if (status) status.textContent = 'Import failed: ' + result.error;
        toast(result.error, 'error');
      }
    }).catch(function (error) {
      if (status) status.textContent = 'Import failed: ' + error.message;
      toast(error.message, 'error');
    });
  }

  // ── Song actions ─────────────────────────────────────────
  function openSongActions(songId, title) {
    openSheet(
      '<h3>' + esc(title || 'Song') + '</h3>' +
      '<button class="mm-sheet-action" data-song-action="play"><i class="fas fa-play"></i> Play now</button>' +
      '<button class="mm-sheet-action" data-song-action="next"><i class="fas fa-forward-step"></i> Play next</button>' +
      '<button class="mm-sheet-action" data-song-action="queue"><i class="fas fa-list"></i> Add to queue</button>' +
      '<button class="mm-sheet-action" data-song-action="goToArtist"><i class="fas fa-user-music"></i> Go to artist</button>' +
      '<button class="mm-sheet-action" data-song-action="goToAlbum"><i class="fas fa-compact-disc"></i> Go to album</button>' +
      '<button class="mm-sheet-action" data-song-action="editMetadata"><i class="fas fa-pen-to-square"></i> Edit metadata</button>' +
      '<button class="mm-sheet-action" data-song-action="analyze"><i class="fas fa-chart-line"></i> Analyse track</button>' +
      '<button class="mm-sheet-action" data-song-action="karaoke"><i class="fas fa-microphone-slash"></i> Create karaoke version</button>' +
      '<button class="mm-sheet-action" data-song-action="playlist"><i class="fas fa-plus"></i> Add to playlist</button>' +
      '<button class="mm-sheet-action is-danger" data-song-action="delete"><i class="fas fa-trash-alt"></i> Remove from library</button>'
    );
    sheetBody.dataset.songId = songId;
  }

  function onSongAction(button) {
    var songId = sheetBody.dataset.songId;
    if (!songId) return;

    switch (button.dataset.songAction) {
      case 'play':
        playSong(songId);
        closeSheet();
        break;
      case 'next':
        send('playLibrarySongNext', { songId: songId });
        closeSheet();
        break;
      case 'queue':
        send('queueLibrarySong', { songId: songId });
        closeSheet();
        break;
      case 'goToArtist':
        closeSheet();
        openArtistForSong(songId);
        break;
      case 'goToAlbum':
        closeSheet();
        openAlbumForSong(songId);
        break;
      case 'editMetadata':
        closeSheet();
        request('openMetadataEditor', { songId: songId }).catch(function (error) { toast(error.message, 'error'); });
        break;
      case 'analyze':
        closeSheet();
        if (window.SongRequestAdvancedAudio) window.SongRequestAdvancedAudio.openAnalysis({ songId: songId });
        break;
      case 'karaoke':
        closeSheet();
        request('generateKaraokeVersion', { songId: songId }, 30 * 60 * 1000)
          .then(function (result) {
            if (result && result.success) toast('Karaoke version ready', 'success');
            else toast((result && result.error) || 'Karaoke generation failed', 'error');
          })
          .catch(function (error) { toast(error.message, 'error'); });
        break;
      case 'playlist':
        openPlaylistPicker(songId);
        break;
      case 'delete':
        openConfirmSheet(
          'Remove from library',
          'Remove this song from the library?',
          'Remove',
          function () {
            request('deleteLibrarySong', { songId: songId }).then(function (result) {
              if (result && result.error) toast(result.error, 'error');
              else { toast('Removed from library', 'success'); refreshLibraryViews(); }
            }).catch(function (error) { toast(error.message, 'error'); });
          }
        );
        break;
    }
  }

  function commitPlaylistAdd(playlistId, ids) {
    if (!ids.length) return;
    if (ids.length === 1) send('addSongToPlaylist', { playlistId: playlistId, songId: ids[0] });
    else send('addSongsToPlaylist', { playlistId: playlistId, songIds: ids });
    toast('Added ' + ids.length + (ids.length === 1 ? ' song' : ' songs') + ' to playlist', 'success');
    closeSheet();
    if (libSelecting) setLibrarySelecting(false);
    if (playlistSelecting) setPlaylistSelecting(false);
  }

  function confirmAddToPlaylist(playlistId, playlistName, ids) {
    if (!playlistId || !ids.length) return;
    request('getPlaylist', { playlistId: playlistId }).then(function (data) {
      if (!data || data.error) { toast((data && data.error) || 'Playlist not found', 'error'); return; }
      var existing = {};
      (data.songs || []).forEach(function (song) {
        if (song && song.songId) existing[song.songId] = true;
      });
      var duplicates = ids.filter(function (id) { return existing[id]; });
      var name = data.name || playlistName || 'this playlist';
      if (duplicates.length) {
        var message = duplicates.length === 1
          ? 'This song is already in “' + name + '”. Add it again?'
          : duplicates.length + ' selected songs are already in “' + name + '”. Add them again?';
        openConfirmSheet('Already in playlist', message, 'Add again', function () {
          commitPlaylistAdd(playlistId, ids);
        });
      } else {
        commitPlaylistAdd(playlistId, ids);
      }
    }).catch(function (error) { toast(error.message, 'error'); });
  }

  function openPlaylistPicker(songId, songIds) {
    var ids = songIds && songIds.length ? songIds : (songId ? [songId] : []);
    request('getPlaylists').then(function (data) {
      // Auto/dynamic playlists are generated and cannot receive songs.
      var lists = ((data && data.playlists) || []).filter(function (list) { return !list.isDynamic; });
      var html = '<h3>Add to playlist</h3>' +
        (ids.length > 1 ? '<div class="mm-sheet-empty">' + ids.length + ' songs selected</div>' : '');

      if (!lists.length) html += '<div class="mm-sheet-empty">No playlists yet — create one below.</div>';

      lists.forEach(function (list) {
        html += '<button class="mm-sheet-action" data-add-playlist="' + esc(list.id) + '" data-playlist-name="' + esc(list.name || '') + '">' +
          plIconHtml(list.icon) + ' ' + esc(list.name) +
          ' <span style="font-weight:400;color:var(--mm-muted)">(' + (list.songCount || 0) + ')</span></button>';
      });

      html += '<div style="display:flex;gap:8px;margin-top:12px">' +
        '<input id="mm-new-playlist-name" class="mm-sheet-input" placeholder="New playlist">' +
        '<button id="mm-create-playlist-inline" class="mm-btn">Create</button></div>' +
        '<div class="mm-icon-heading">Icon</div>' +
        '<div id="mm-playlist-icon-picker" class="mm-icon-picker"></div>';

      playlistIconSelection = 'fa-list';
      openSheet(html);
      renderPlaylistIconPicker();
      sheetBody.dataset.songId = ids.length === 1 ? ids[0] : '';
      sheetBody.dataset.songIds = JSON.stringify(ids);
    }).catch(function () { });
  }

  function sheetSongIds() {
    try {
      var ids = JSON.parse(sheetBody.dataset.songIds || '[]');
      if (Array.isArray(ids) && ids.length) return ids;
    } catch (_) { }
    var single = sheetBody.dataset.songId;
    return single ? [single] : [];
  }

  function createPlaylist(name, songIds) {
    if (!name) return;
    var ids = Array.isArray(songIds) ? songIds : (songIds ? [songIds] : []);
    request('createPlaylist', { name: name, icon: playlistIconSelection || 'fa-list' }).then(function (result) {
      if (result && result.error) { toast(result.error, 'error'); return; }
      if (ids.length && result && result.id) {
        if (ids.length === 1) send('addSongToPlaylist', { playlistId: result.id, songId: ids[0] });
        else send('addSongsToPlaylist', { playlistId: result.id, songIds: ids });
      }
      toast('Playlist created', 'success');
      closeSheet();
      if (libSelecting) setLibrarySelecting(false);
      if (playlistSelecting) setPlaylistSelecting(false);
      refreshPlaylists();
    }).catch(function (error) { toast(error.message, 'error'); });
  }

  // ── Library multi-select ─────────────────────────────────
  function setLibrarySelecting(on) {
    libSelecting = !!on;
    selectedSongIds = {};

    var button = $('mm-library-select');
    if (button) {
      button.classList.toggle('is-active', libSelecting);
      button.setAttribute('aria-pressed', libSelecting ? 'true' : 'false');
      button.setAttribute('aria-label', libSelecting ? 'Finish selecting songs' : 'Select songs');
    }

    var songs = $('mm-lib-songs');
    var recent = $('mm-lib-recent');
    if (songs) songs.classList.toggle('is-selecting', libSelecting);
    if (recent) recent.classList.toggle('is-selecting', libSelecting);

    var bar = $('mm-lib-multi');
    if (bar) {
      bar.hidden = !libSelecting;
      if (libSelecting) {
        bar.classList.remove('is-enter');
        void bar.offsetWidth;
        bar.classList.add('is-enter');
      }
    }

    if (!libSelecting) {
      // Leaving selection mode also leaves the extra bottom padding behind.
      var view = views.library;
      if (view) view.classList.remove('is-selecting');
      applyLibrarySelection();
      return;
    }

    if (views.library) views.library.classList.add('is-selecting');
    applyLibrarySelection();
  }

  function applyLibrarySelection() {
    var count = 0;
    var seen = {};
    if (views.library) {
      var rows = views.library.querySelectorAll('.mm-song[data-song-id]');
      for (var i = 0; i < rows.length; i++) {
        var id = rows[i].dataset.songId;
        var selected = !!(libSelecting && selectedSongIds[id]);
        rows[i].classList.toggle('is-selected', selected);
        // The same song can exist in both the songs and recent lists; count it
        // once even though both DOM rows show the selected state.
        if (selected && !seen[id]) { seen[id] = true; count++; }
      }
    }

    var countEl = $('mm-lib-multi-count');
    if (countEl) countEl.textContent = count + ' selected';
    var actions = document.querySelectorAll('#mm-lib-multi .mm-multi-btn');
    for (var a = 0; a < actions.length; a++) actions[a].disabled = count === 0;
  }

  function toggleSongSelection(id) {
    if (!id) return;
    if (selectedSongIds[id]) delete selectedSongIds[id];
    else selectedSongIds[id] = true;
    applyLibrarySelection();
  }

  function selectedSongIdList() {
    return Object.keys(selectedSongIds);
  }

  function runLibraryMultiAction(action) {
    var ids = selectedSongIdList();
    if (!ids.length) return;

    if (action === 'queue') {
      send('queueLibrarySongs', { songIds: ids });
      toast(ids.length + (ids.length === 1 ? ' song queued' : ' songs queued'), 'success');
      setLibrarySelecting(false);
      return;
    }

    if (action === 'playlist') {
      openPlaylistPicker(null, ids);
      return;
    }

    if (action === 'remove') {
      openConfirmSheet(
        'Remove from library',
        'Remove ' + ids.length + (ids.length === 1 ? ' song' : ' songs') + ' from the library?',
        'Remove',
        function () {
          request('deleteLibrarySongs', { songIds: ids }).then(function (result) {
            if (result && result.error) { toast(result.error, 'error'); return; }
            toast('Removed ' + (result.count || ids.length) + ' from the library', 'success');
            setLibrarySelecting(false);
            refreshLibraryViews();
          }).catch(function (error) { toast(error.message, 'error'); });
        }
      );
    }
  }

  function cycleLibrarySort() {
    var index = 0;
    for (var i = 0; i < LIB_SORTS.length; i++) {
      if (LIB_SORTS[i].id === lib.sortBy) { index = i; break; }
    }
    var next = LIB_SORTS[(index + 1) % LIB_SORTS.length];
    lib.sortBy = next.id;
    lib.descending = next.descending;
    libAt = 0;
    try {
      localStorage.setItem('sr-mobile-library-sort', JSON.stringify({ id: lib.sortBy, descending: lib.descending }));
    } catch (_) { }
    toast('Sorted by ' + next.label, 'info');
    if (lib.mode === 'songs' && !lib.query) loadLibrary(true);
  }

  function refreshPlaylists() {
    if (lib.mode === 'playlists') loadLibrary(true);
  }

  function refreshLibraryViews() {
    feed = null;
    feedAt = 0;
    recentAt = 0;
    lib.page = 0;
    if (currentTab === 'home') loadHomeFeed(true);
    if (currentTab === 'library') loadLibrary(true);
  }

  function searchSectionHeader(icon, label, count) {
    return '<div class="mm-search-section"><i class="fas ' + icon + '"></i> ' + esc(label) +
      ' <span>' + count + '</span></div>';
  }

  function artistSearchRow(artist) {
    var art = artist.artwork || '';
    var sub = artist.genre || 'Artist';
    var count = (artist.localTrackCount || 0) + ' track' + (artist.localTrackCount === 1 ? '' : 's');
    if (artist.albumCount) count += ' · ' + artist.albumCount + ' album' + (artist.albumCount === 1 ? '' : 's');
    return '<button class="mm-song" data-artist-id="' + esc(artist.id || '') + '">' +
      '<div class="mm-thumb mm-artist-thumb">' + (art
        ? '<img src="' + esc(art) + '" alt="" loading="lazy" decoding="async">'
        : '<i class="fas fa-user-music"></i>') + '</div>' +
      '<div class="mm-song-text">' +
        '<div class="mm-song-title">' + esc(artist.name || 'Artist') + '</div>' +
        '<div class="mm-song-sub">' + esc(sub) + ' · ' + esc(count) + '</div>' +
      '</div>' +
      '<span class="mm-song-dur"><i class="fas fa-chevron-right"></i></span>' +
      '</button>';
  }

  function albumSearchRow(album) {
    var isLocal = album.isLocal !== false;
    var art = album.artwork || '';
    var sub = album.hideArtist ? '' : (album.artist || album.albumArtist || 'Unknown artist');
    var count = isLocal
      ? (album.localTrackCount || 0) + ' track' + (album.localTrackCount === 1 ? '' : 's')
      : 'Not in your library';
    if (isLocal && album.missingTrackCount > 0) count += ' · ' + album.missingTrackCount + ' missing';
    if (album.year) sub += (sub ? ' · ' : '') + album.year;
    if (!sub) sub = isLocal ? 'Album' : 'Not in your library';
    var line = isLocal
      ? sub + ' · ' + count
      : 'Not in your library' + (album.year ? ' · ' + album.year : '');
    var attrs = isLocal ? ' data-album-id="' + esc(album.id || '') + '"' : ' data-missing-album="1"';
    return '<button class="mm-song' + (isLocal ? '' : ' is-missing') + '"' + attrs + '>' +
      '<div class="mm-thumb">' + (art
        ? '<img src="' + esc(art) + '" alt="" loading="lazy" decoding="async">'
        : '<i class="fas fa-compact-disc"></i>') + '</div>' +
      '<div class="mm-song-text">' +
        '<div class="mm-song-title">' + esc(album.title || 'Album') + '</div>' +
        '<div class="mm-song-sub">' + esc(line) + '</div>' +
      '</div>' +
      '<span class="mm-song-dur">' + (isLocal ? '<i class="fas fa-chevron-right"></i>' : '') + '</span>' +
      '</button>';
  }

  function playlistSearchRow(list) {
    return '<button class="mm-song' + (list.isDynamic ? ' is-dynamic' : '') + '" data-playlist-id="' + esc(list.id || '') + '">' +
      '<div class="mm-thumb mm-playlist-icon">' + plIconHtml(list.icon) + '</div>' +
      '<div class="mm-song-text">' +
        '<div class="mm-song-title">' + esc(list.name || 'Playlist') + '</div>' +
        '<div class="mm-song-sub">' + (list.songCount || 0) + ' songs' + (list.isDynamic ? ' · Auto' : '') + '</div>' +
      '</div>' +
      '<span class="mm-song-dur"><i class="fas fa-chevron-right"></i></span>' +
      '</button>';
  }

  // ── YouTube search ───────────────────────────────────────
  function searchYoutubeFor(query) {
    lastQuery = query;
    homeResults.hidden = false;
    $('mm-home-feed').hidden = true;
    homeResults.innerHTML = '<div class="mm-empty"><i class="fab fa-youtube"></i><span>Searching YouTube…</span></div>';

    request('searchYoutube', { query: query, maxResults: 10 }).then(function (data) {
      var results = (data && data.results) || [];
      homeResults.hidden = false;
      $('mm-home-feed').hidden = true;

      var html = '<div class="mm-sheet-empty" style="padding:6px 16px">YouTube results for “' + esc(query) + '”</div>';
      if (!results.length) html += '<div class="mm-empty"><i class="fab fa-youtube"></i><span>Nothing found</span></div>';

      results.forEach(function (item) {
        html += '<button class="mm-song" data-ytid="' + esc(item.videoId) + '" data-title="' + esc(item.title) +
          '" data-author="' + esc(item.author) + '">' +
          '<div class="mm-thumb"><i class="fab fa-youtube"></i></div>' +
          '<div class="mm-song-text"><div class="mm-song-title">' + esc(item.title) + '</div>' +
          '<div class="mm-song-sub">' + esc(item.author || 'YouTube') + '</div></div>' +
          '<span class="mm-song-dur"><i class="fas fa-download"></i></span></button>';
      });

      homeResults.innerHTML = html;
    }).catch(function (error) {
      homeResults.innerHTML = '<div class="mm-empty"><i class="fas fa-triangle-exclamation"></i><span>' +
        esc(error.message || 'YouTube search failed') + '</span></div>';
    });
  }

  // ── Music Share ──────────────────────────────────────────
  function loadShareStatus() {
    request('musicShareGetStatus').then(onShareStatus).catch(function () { });
  }

  function onShareStatus(data) {
    if (!data) return;

    share.sharing = !!data.sharing;
    share.receiving = !!data.receiving;
    share.status = data.status || 'idle';
    share.sessionId = data.sessionId || null;
    if (data.receiveVolume != null) share.volume = data.receiveVolume;

    renderShare();
  }

  function renderShare() {
    var label = share.sharing ? 'Sharing' : share.receiving ? 'Receiving' : 'Idle';
    if (share.status && share.status !== 'idle') label += ' · ' + share.status;
    $('mm-share-status').textContent = label;

    var codeEl = $('mm-share-code');
    codeEl.hidden = !share.sessionId;
    if (share.sessionId) codeEl.textContent = share.sessionId;

    var start = $('mm-share-start');
    start.disabled = share.receiving;
    start.innerHTML = share.sharing
      ? '<i class="fas fa-stop"></i> Stop sharing'
      : '<i class="fas fa-tower-broadcast"></i> Start sharing';

    var join = $('mm-share-join');
    join.disabled = share.sharing;
    join.innerHTML = share.receiving
      ? '<i class="fas fa-right-from-bracket"></i> Disconnect'
      : '<i class="fas fa-right-to-bracket"></i> Connect';

    $('mm-share-join-code').disabled = share.receiving || share.sharing;
    $('mm-share-volume').value = String(Math.round(share.volume * 100));
    markBootReady();
  }

  function toggleSharing() {
    if (share.sharing) {
      send('musicShareStop');
      return;
    }

    var metadataOnly = $('mm-share-metadata-only').checked;
    request('musicShareStart', { metadataOnly: metadataOnly }).then(function (result) {
      if (result && result.error) toast(result.error, 'error');
      else toast('Sharing started', 'success');
      loadShareStatus();
    }).catch(function (error) { toast(error.message, 'error'); });
  }

  function toggleJoining() {
    if (share.receiving) {
      send('musicShareDisconnect');
      return;
    }

    var code = $('mm-share-join-code').value.trim();
    if (code.length !== 6) { toast('Enter the 6-digit session code', 'error'); return; }

    var receiveAudio = $('mm-share-receive-audio').checked;
    request('musicShareConnect', { sessionId: code, receiveAudio: receiveAudio }).then(function (result) {
      if (result && result.error) toast(result.error, 'error');
      else toast('Connected', 'success');
      loadShareStatus();
    }).catch(function (error) { toast(error.message, 'error'); });
  }

  // ── Wire the new controls ────────────────────────────────
  $('mm-more').addEventListener('click', function () { openPlayerSettingsTab(); });
  $('mm-settings-back').addEventListener('click', function () { setTab(settingsReturnTab || 'home'); });
  $('mm-home-settings').addEventListener('click', openSettingsSheet);
  $('mm-library-settings').addEventListener('click', openSettingsSheet);

  sheetBody.addEventListener('click', function (event) {
    var confirmOk = event.target.closest('#mm-confirm-ok');
    if (confirmOk) {
      var callback = pendingConfirm;
      pendingConfirm = null;
      closeSheet();
      if (callback) callback();
      return;
    }
    if (event.target.closest('#mm-confirm-cancel')) {
      pendingConfirm = null;
      closeSheet();
      return;
    }

    var playlistAction = event.target.closest('button[data-playlist-action]');
    if (playlistAction) { onPlaylistAction(playlistAction.dataset.playlistAction); return; }

    var renameSave = event.target.closest('#mm-playlist-rename-save');
    if (renameSave) {
      var input = $('mm-playlist-rename');
      var name = input ? input.value.trim() : '';
      if (!name || !currentPlaylist) { toast('Enter a playlist name', 'error'); return; }
      request('updatePlaylist', {
        playlistId: currentPlaylist.id,
        name: name,
        icon: playlistIconSelection || 'fa-list'
      }).then(function (result) {
        if (result && result.error) { toast(result.error, 'error'); return; }
        currentPlaylist.name = name;
        currentPlaylist.icon = playlistIconSelection || 'fa-list';
        renderPlaylist();
        toast('Playlist updated', 'success');
        closeSheet();
        feed = null;
        feedAt = 0;
        if (lib.mode === 'playlists') loadLibrary(true);
      }).catch(function (error) { toast(error.message, 'error'); });
      return;
    }

    var iconSave = event.target.closest('#mm-playlist-icon-save');
    if (iconSave) {
      if (!currentPlaylist) return;
      request('updatePlaylist', {
        playlistId: currentPlaylist.id,
        icon: playlistIconSelection || 'fa-list'
      }).then(function (result) {
        if (result && result.error) { toast(result.error, 'error'); return; }
        currentPlaylist.icon = playlistIconSelection || 'fa-list';
        renderPlaylist();
        toast('Playlist icon updated', 'success');
        closeSheet();
        feed = null;
        feedAt = 0;
        if (lib.mode === 'playlists') loadLibrary(true);
      }).catch(function (error) { toast(error.message, 'error'); });
      return;
    }

    var menu = event.target.closest('button[data-menu]');
    if (menu) { onSheetAction(menu); return; }

    var action = event.target.closest('button[data-song-action]');
    if (action) { onSongAction(action); return; }

    var queueAction = event.target.closest('button[data-queue-action]');
    if (queueAction) { onQueueItemAction(queueAction); return; }

    var add = event.target.closest('button[data-add-playlist]');
    if (add) {
      var ids = sheetSongIds();
      confirmAddToPlaylist(add.dataset.addPlaylist, add.dataset.playlistName || '', ids);
      return;
    }

    var settingsAction = event.target.closest('button[data-settings-action]');
    if (settingsAction) { onSettingsAction(settingsAction); return; }

    var inlineCreate = event.target.closest('#mm-create-playlist-inline');
    if (inlineCreate) {
      var input = $('mm-new-playlist-name');
      createPlaylist(input ? input.value.trim() : '', sheetSongIds());
    }
  });

  $('mm-shuffle').addEventListener('click', function () {
    send('shuffleQueue');
  });

  $('mm-repeat').addEventListener('click', function () {
    setRepeatState(!repeatEnabled);
    send('toggleRepeat');
  });

  $('mm-playlist-new').addEventListener('click', function () {
    playlistIconSelection = 'fa-list';
    openSheet(
      '<h3>New playlist</h3>' +
      '<input id="mm-new-playlist-name" class="mm-sheet-input" placeholder="Playlist name">' +
      '<div class="mm-icon-heading">Icon</div>' +
      '<div id="mm-playlist-icon-picker" class="mm-icon-picker"></div>' +
      '<button id="mm-create-playlist-inline" class="mm-btn" style="margin-top:12px;width:100%">Create playlist</button>'
    );
    renderPlaylistIconPicker();
  });

  // Playlist detail: browse songs, reorder them, remove entries, play/shuffle.
  $('mm-playlist-back').addEventListener('click', closePlaylist);
  $('mm-playlist-menu').addEventListener('click', openPlaylistMenu);
  $('mm-playlist-select').addEventListener('click', function () {
    if (currentPlaylist && !currentPlaylist.isDynamic) setPlaylistSelecting(!playlistSelecting);
  });
  $('mm-playlist-multi-cancel').addEventListener('click', function () { setPlaylistSelecting(false); });
  document.querySelectorAll('#mm-playlist-multi [data-playlist-multi]').forEach(function (button) {
    button.addEventListener('click', function () { runPlaylistMultiAction(button.dataset.playlistMulti); });
  });
  $('mm-playlist-play').addEventListener('click', function () {
    if (currentPlaylist) send('playPlaylist', { playlistId: currentPlaylist.id });
  });
  $('mm-playlist-shuffle').addEventListener('click', function () {
    if (currentPlaylist) send('shufflePlaylist', { playlistId: currentPlaylist.id });
  });
  $('mm-playlist-queue').addEventListener('click', function () {
    if (!currentPlaylist) return;
    send('queuePlaylist', { playlistId: currentPlaylist.id });
    toast('Playlist added to the queue', 'success');
  });

  // Album detail: play the local tracks, refresh provider metadata.
  $('mm-album-back').addEventListener('click', closeAlbum);
  $('mm-album-play').addEventListener('click', function () {
    if (currentAlbum) send('playAlbum', { albumId: currentAlbum.id });
  });
  $('mm-album-shuffle').addEventListener('click', function () {
    if (currentAlbum) send('shuffleAlbum', { albumId: currentAlbum.id });
  });
  $('mm-album-queue').addEventListener('click', function () {
    if (!currentAlbum) return;
    runDetailAction('queueAlbum', { albumId: currentAlbum.id }, 'Album added to the queue');
  });
  $('mm-album-refresh').addEventListener('click', function () {
    if (currentAlbum) openAlbum(currentAlbum.id, true);
  });
  $('mm-album-list').addEventListener('click', function (event) {
    if (event.target.closest('.mm-song.is-missing')) {
      toast('This track is not in your library', 'info');
    }
  });

  // Artist detail: the album rows open albums; track rows play songs.
  bindTapList($('mm-artist-albums'), function (kind, id) { if (kind === 'album') openAlbum(id); });
  bindTapList($('mm-artist-tracks'), function (kind, id) { if (kind === 'song') playSong(id); });
  $('mm-artist-albums').addEventListener('click', function (event) {
    if (event.target.closest('[data-missing-album]')) toast('This album is not in your library', 'info');
  });
  function runDetailAction(method, params, successMessage) {
    request(method, params, 30000).then(function (result) {
      if (result && result.error) toast(result.error, 'error');
      else if (successMessage) toast(successMessage, 'success');
    }).catch(function (error) {
      toast(error && error.message ? error.message : 'Action failed', 'error');
    });
  }

  $('mm-artist-back').addEventListener('click', closeArtist);
  $('mm-artist-play').addEventListener('click', function () {
    if (currentArtist) runDetailAction('playArtist', { artistId: currentArtist.id }, 'Playing artist');
  });
  $('mm-artist-shuffle').addEventListener('click', function () {
    if (currentArtist) runDetailAction('shuffleArtist', { artistId: currentArtist.id }, 'Shuffling artist');
  });
  $('mm-artist-queue').addEventListener('click', function () {
    if (!currentArtist) return;
    runDetailAction('queueArtist', { artistId: currentArtist.id }, 'Artist added to the queue');
  });
  $('mm-artist-refresh').addEventListener('click', function () {
    if (currentArtist) openArtist(currentArtist.id, true);
  });

  $('mm-playlist-list').addEventListener('click', function (event) {
    var add = event.target.closest('button[data-playlist-action]');
    if (add) { onPlaylistAction(add.dataset.playlistAction); return; }

    var row = event.target.closest('.mm-playlist-song');
    if (!row || !currentPlaylist) return;

    if (playlistSelecting) {
      togglePlaylistSelection(row.dataset.entryId);
      return;
    }

    var index = (currentPlaylist.songs || []).findIndex(function (entry) { return entry.entryId === row.dataset.entryId; });
    if (index < 0) return;
    var entry = currentPlaylist.songs[index];

    var move = event.target.closest('button[data-entry-move]');
    if (move) {
      var target = move.dataset.entryMove === 'up' ? index - 1 : index + 1;
      if (target < 0 || target >= currentPlaylist.songs.length) return;
      request('reorderPlaylistEntry', {
        playlistId: currentPlaylist.id,
        entryId: entry.entryId,
        newSortOrder: target
      }).then(reloadPlaylist).catch(function (error) { toast(error.message, 'error'); });
      return;
    }

    var remove = event.target.closest('button[data-entry-remove]');
    if (remove) {
      request('removePlaylistEntry', {
        playlistId: currentPlaylist.id,
        entryId: entry.entryId
      }).then(function (result) {
        if (result && result.error) { toast(result.error, 'error'); return; }
        toast('Removed from playlist', 'success');
        reloadPlaylist();
      }).catch(function (error) { toast(error.message, 'error'); });
    }
  });

  $('mm-queue-shuffle').addEventListener('click', function () { send('shuffleQueue'); });

  // Home search results: YouTube results and the "search YouTube" button.
  homeResults.addEventListener('click', function (event) {
    var youtube = event.target.closest('button[data-ytid]');
    if (youtube) {
      send('downloadAndPlayYouTube', {
        videoId: youtube.dataset.ytid,
        action: 'play',
        title: youtube.dataset.title,
        author: youtube.dataset.author
      });
      toast('Downloading…', 'info');
      return;
    }

    var searchButton = event.target.closest('#mm-search-youtube');
    if (searchButton) searchYoutubeFor(lastQuery);
  });

  // Queue rows: tap while selecting toggles; long-press opens the compact item
  // actions (move/remove). No per-row buttons, so the list stays dense.
  function queueRowAt(event) {
    var row = event.target.closest('.mm-queue-row[data-queue-index]');
    if (!row) return null;
    var index = parseInt(row.dataset.queueIndex, 10);
    if (!isFinite(index)) return null;
    return { row: row, source: row.dataset.queueSource || 'queue', index: index };
  }

  queueListEl.addEventListener('click', function (event) {
    var more = event.target.closest('[data-queue-more]');
    if (more) {
      queueRenderLimit += 150;
      renderQueue(true);
      return;
    }
    var target = queueRowAt(event);
    if (!target || !queueSelecting) return;
    toggleQueueSelection(target.source, target.index);
  });

  queueListEl.addEventListener('contextmenu', function (event) {
    var target = queueRowAt(event);
    if (!target) return;
    event.preventDefault();
    if (queueSelecting) toggleQueueSelection(target.source, target.index);
    else openQueueItemActions(target.source, target.index);
  });

  $('mm-queue-select').addEventListener('click', function () {
    setQueueSelecting(!queueSelecting);
  });
  $('mm-queue-multi-cancel').addEventListener('click', function () { setQueueSelecting(false); });
  var queueMultiRemove = document.querySelector('#mm-queue-multi [data-queue-multi="remove"]');
  if (queueMultiRemove) queueMultiRemove.addEventListener('click', removeSelectedQueueItems);

  // Share wiring.
  $('mm-share-start').addEventListener('click', toggleSharing);
  $('mm-share-join').addEventListener('click', toggleJoining);
  $('mm-share-volume').addEventListener('change', function () {
    share.volume = parseFloat(this.value) / 100;
    send('musicShareSetVolume', { value: share.volume });
  });

  // ── Start ────────────────────────────────────────────────
  lyricsEl.innerHTML = '<div class="mm-lyrics-empty"><i class="fas fa-music"></i><span>No lyrics available</span></div>';

  request('mobileReady').then(function (ready) {
    if (ready && ready.car) document.documentElement.setAttribute('data-car', '1');
    setTab((ready && ready.tab) || 'home');
  }).catch(function () {
    setTab('home');
  });

  // State catch-up (now playing, queue, lyrics) through the interop.
  request('musicPlayerReady').then(function (state) {
    if (!state) return;
    if (state.volume != null) playback.volume = state.volume;
    if (state.crossfade != null) playback.crossfade = state.crossfade;
    if (state.repeatEnabled != null) setRepeatState(state.repeatEnabled);
    if (state.lyricsFontScale != null) {
      lyrics.fontScale = Math.max(0.5, Math.min(2, state.lyricsFontScale));
      applyLyricsFontScale();
    }
    if (state.lyricsHidden != null) lyrics.hidden = !!state.lyricsHidden;
    applyMobileAiBadge(state.aiVocalActive === true, state.aiVocalModelName || '');
  }).catch(function () { });

  loadHomeFeed(true);
})();
