// Guards for the mobile music polish pass: search shortcut in the native bar,
// duplicate playlist prompts, playlist multi-select and the fused mini-player /
// navigation-bar dock.
const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const path = require('node:path');

const root = path.join(__dirname, '..', '..');
const read = (name) => fs.readFileSync(path.join(root, 'SongRequestDesktopV2Rewrite', 'newui', name), 'utf8');
const mobileFile = (name) => fs.readFileSync(path.join(root, 'SongRequest.Mobile', name), 'utf8');

test('music mode navbar has a search shortcut that focuses the home search', () => {
  const page = mobileFile('MainPage.cs');
  const js = read('mobilemusic.js');
  const musicStart = page.indexOf('private IReadOnlyList<TabDef> BuildMusicPlayerTabs()');
  const musicEnd = page.indexOf('private void RebuildTabBar', musicStart);
  assert.ok(musicStart >= 0 && musicEnd > musicStart);
  assert.match(page.slice(musicStart, musicEnd), /new TabDef\("search", "Search", MobileMusicFile, "\\uf002"\)/);
  assert.match(page, /Select\("home"\);\s*FocusHomeSearch\(\);/);
  assert.match(page, /eventName\\":\\"mobileFocusSearch/);
  assert.match(js, /case 'mobileFocusSearch':/);
  assert.match(js, /function focusHomeSearch\(\)/);
  assert.match(js, /\$\('mm-home-search'\)/);
  assert.match(js, /input\.focus\(\)/);
});

test('adding a song already in a playlist prompts on desktop and mobile', () => {
  const desktop = read('musicplayer.js');
  const mobile = read('mobilemusic.js');
  assert.match(desktop, /hostRequest\('getPlaylist', \{ playlistId: plId \}\)/);
  assert.match(desktop, /already in/);
  assert.match(desktop, /window\.confirm\(/);
  assert.match(desktop, /Add it again\?/);
  assert.match(mobile, /function confirmAddToPlaylist\(/);
  assert.match(mobile, /function commitPlaylistAdd\(/);
  assert.match(mobile, /Already in playlist/);
  assert.match(mobile, /'Add again'/);
  assert.match(mobile, /confirmAddToPlaylist\(add\.dataset\.addPlaylist/);
});

test('mobile playlist detail has a select mode like library and queue', () => {
  const html = read('mobilemusic.html');
  const js = read('mobilemusic.js');
  const css = read('mobilemusic.css');
  assert.match(html, /id="mm-playlist-select"/);
  assert.match(html, /id="mm-playlist-multi"/);
  assert.match(html, /data-playlist-multi="queue"/);
  assert.match(html, /data-playlist-multi="playlist"/);
  assert.match(html, /data-playlist-multi="remove"/);
  assert.match(js, /function setPlaylistSelecting\(/);
  assert.match(js, /function togglePlaylistSelection\(/);
  assert.match(js, /function applyPlaylistSelection\(/);
  assert.match(js, /function runPlaylistMultiAction\(/);
  assert.match(js, /playlistSelection/);
  assert.match(css, /\.mm-playlist-song\.is-selected/);
  assert.match(css, /\.mm-list\.is-selecting \.mm-entry-controls/);
});

test('mobile mini player and native navbar fuse with matching corners and theme', () => {
  const page = mobileFile('MainPage.cs');
  const appHost = mobileFile('AppHost.cs');
  const html = read('mobilemusic.html');
  const js = read('mobilemusic.js');
  const css = read('mobilemusic.css');

  // Mini player: rounded top / sharp bottom; navbar: bottom rounded and all
  // rounded when no mini player is visible.
  assert.match(page, /CornerRadius = new CornerRadius\(PanelCornerRadius, PanelCornerRadius, 0, 0\)/);
  assert.match(page, /UpdatePanelFusion/);
  assert.match(page, /_navHasMini/);
  assert.match(page, /new CornerRadius\(top, top, toBottom, toBottom\)/);
  assert.match(page, /_webMiniVisible/);
  assert.match(page, /_navSeparator/);
  // Both panels share the animated song-derived colour animation.
  assert.match(page, /_miniPlayer\.BackgroundColor = _barColor/);
  assert.match(page, /_navBar\.BackgroundColor = _barColor/);
  assert.match(appHost, /case "mobileMiniVisible":/);
  assert.match(appHost, /case "mobilePlayerExpanded":/);
  assert.match(js, /syncNativeMiniVisibility/);
  assert.match(js, /mobileMiniVisible/);
  assert.match(js, /setNativePlayerExpanded/);
  assert.match(js, /mobilePlayerExpanded/);
  assert.match(js, /applyPanelColors/);
  // The panel colour must actually mix the song accent (not double-prefix #).
  assert.match(js, /mixHexColors\('#211F26', hex\(secondary\), 0\.22\)/);
  // Mini play/next controls must not bubble into the expand-player tap handler.
  assert.match(js, /miniPlay\.addEventListener\('click', function \(event\) \{\s*event\.stopPropagation\(\);/);
  assert.match(js, /event\.stopPropagation\(\);\s*send\('skipNext'\)/);
  // Dynamic playlist gradient belongs only on the thumbnail, not the row/card.
  assert.doesNotMatch(css, /\.mm-card\.is-dynamic,\s*\.mm-song\.is-dynamic \{/);
  assert.match(css, /\.mm-card\.is-dynamic \.mm-card-art,\s*\.mm-song\.is-dynamic \.mm-thumb \{[\s\S]*?linear-gradient/);
  // Horizontal scrollers keep their inset when snapping.
  assert.match(css, /scroll-padding-left: 16px;/);
  // Native and web mini players stay in sync for preparing playback and panel colours.
  assert.match(appHost, /_miniCurrentSong = song;/);
  assert.match(appHost, /PlayStateChanged \+= _ => UpdateNativeMini\(_miniCurrentSong \?\? Host\.Music\.CurrentSong, Host\.Music\.IsPlayingOrPreparing\)/);
  assert.match(page, /eventName = "mobileThemeColors",\s*data = new \{ primary, secondary, panel, separator \}/);
  assert.match(js, /applyPanelColors\(data && data\.primary, data && data\.secondary,\s*data && data\.panel, data && data\.separator\);/);
  // Tab resume coalesces refresh + visibilitychange into one lightweight resync,
  // and the current-track thumbnail is resolved off the UI thread.
  assert.match(js, /function scheduleStateResync\(\)/);
  assert.match(js, /case 'refresh':[\s\S]*?scheduleStateResync\(\);/);
  assert.match(js, /document\.addEventListener\('visibilitychange', function \(\) \{[\s\S]*?scheduleStateResync\(\);/);
  const interop = fs.readFileSync(path.join(root, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  assert.match(interop, /GetReadyThumbnailForSongPath\(current\.songPath, libSong\)/);
  assert.match(interop, /var resolved = GetThumbnailForSongPath\(songPath, libForThumb, convertInline: true\);/);
  // Margin changes must not be animated per frame (causes WebView relayout lag).
  assert.doesNotMatch(page, /fromTopMargin/);
  assert.match(css, /#mm-mini \{[\s\S]*?border-radius: 20px 20px 0 0;/);
  assert.match(css, /#mm-mini \{[\s\S]*?margin: 8px 8px 0;/);
  assert.match(css, /var\(--mm-panel-bg/);
  assert.match(css, /\.mm-view\.mm-player \{[\s\S]*?margin: 0;[\s\S]*?border-radius: 0;/);
  assert.match(html, /id="mm-mini"/);
});

test('native mini player uses compact icons and a white circular play button', () => {
  const page = mobileFile('MainPage.cs');
  const css = read('mobilemusic.css');
  assert.match(page, /_miniPlay = new Button/);
  assert.match(page, /TextColor = Color\.FromArgb\("#141218"\)/);
  assert.match(page, /BackgroundColor = Color\.FromArgb\("#F3EDF7"\)/);
  assert.match(page, /CornerRadius = 18/);
  assert.match(page, /FontSize = 14/);
  assert.match(page, /FontSize = 16/);
  assert.match(page, /FontAutoScalingEnabled = false/);
  assert.match(css, /#mm-mini-play \{[\s\S]*?background: #f3edf7;[\s\S]*?color: #141218;/);
});

test('mobile search results and home rows use the requested ordering', () => {
  const js = read('mobilemusic.js');
  const html = read('mobilemusic.html');

  const searchStart = js.indexOf('request(\'searchLibrary\', { query: query, maxResults: 80 })');
  const searchEnd = js.indexOf("if (!html) html =", searchStart);
  assert.ok(searchStart >= 0 && searchEnd > searchStart);
  const searchBlock = js.slice(searchStart, searchEnd);
  const order = ['results.length', 'lists.length', 'albums.length', 'artists.length'];
  const positions = order.map((needle) => searchBlock.indexOf(needle));
  assert.ok(positions.every((position) => position >= 0), 'all search result groups rendered');
  for (let i = 1; i < positions.length; i++) {
    assert.ok(positions[i - 1] < positions[i], 'search order must be tracks, playlists, albums, artists');
  }
  assert.match(searchBlock, /searchSectionHeader\('fa-music', 'Tracks'/);

  const feedStart = html.indexOf('<div id="mm-home-feed">');
  const feedEnd = html.indexOf('<!-- ─────────────── LIBRARY', feedStart);
  const feed = html.slice(feedStart, feedEnd);
  const homeOrder = ['mm-row-recommended', 'mm-row-playlists', 'mm-row-recent', 'mm-row-new',
    'mm-row-album-recommended', 'mm-row-albums', 'mm-row-artist-recommended', 'mm-row-artists'];
  let previous = -1;
  for (const id of homeOrder) {
    const position = feed.indexOf(`id="${id}"`);
    assert.ok(position > previous, `home row ${id} should be in the requested order`);
    previous = position;
  }
});

test('autopilot adds the requests tab before stage in music mode', () => {
  const page = mobileFile('MainPage.cs');
  const start = page.indexOf('private IReadOnlyList<TabDef> BuildMusicPlayerTabs()');
  const end = page.indexOf('private void RebuildTabBar', start);
  const block = page.slice(start, end);
  assert.match(block, /ConfigService\.Instance\.Current\?\.AutoEnqueue == true/);
  assert.match(block, /new TabDef\("requests", "Requests", MobileRequestsFile/);
  const requestsPos = block.indexOf('new TabDef("requests"');
  const stagePos = block.indexOf('new TabDef("stage"');
  assert.ok(requestsPos >= 0 && stagePos > requestsPos, 'requests tab must precede stage');
  assert.match(page, /nameof\(Config\.AutoEnqueue\)/);
  assert.match(page, /SyncAutopilotTab\(\)/);
});

test('stage header has no second explanation subtitle', () => {
  const html = read('mobilestage.html');
  assert.match(html, /<h1>Stage<\/h1>/);
  assert.doesNotMatch(html, /TV, HDMI and projector/);
  assert.doesNotMatch(html, /class="ms-sub"/);
});

test('mobile visualization has close button, compact mode switcher and synced stage tab', () => {
  const html = read('visualization.html');
  const css = read('visualization.css');
  const js = read('visualization.js');
  const page = mobileFile('MainPage.cs');
  const shell = mobileFile('MobileShell.cs');

  assert.match(html, /<span id="viz-title">Visualization<\/span>/);
  assert.doesNotMatch(html, /id="viz-title"><i/);
  assert.match(html, /id="viz-close"/);
  for (const mode of ['RTA', 'Waveform', 'Circular', 'VU Meter', 'Particles']) {
    assert.match(html, new RegExp(`<span>${mode}</span>`));
  }
  assert.match(js, /postToHost\('closeVisualization'/);
  assert.match(css, /:root\[data-shell="mobile"\] #viz-fullscreen \{ display: none !important; \}/);
  assert.match(css, /:root\[data-shell="mobile"\] #viz-close \{[\s\S]*?height: 32px;/);
  assert.match(css, /:root\[data-shell="mobile"\] #viz-modes \{[\s\S]*?flex-wrap: nowrap;/);
  assert.match(css, /:root\[data-shell="mobile"\] \.viz-mode \{[\s\S]*?width: 38px;/);
  assert.match(css, /:root\[data-shell="mobile"\] \.viz-mode\.active \{[\s\S]*?flex: 1 1 38px;/);
  assert.match(css, /:root\[data-shell="mobile"\] \.viz-mode\.active span \{[\s\S]*?opacity: 1;/);

  assert.match(page, /private void UpdateStageTabPresentation\(\)/);
  assert.match(page, /visualization \? "Visualization" : "Stage"/);
  assert.match(page, /visualization \? "\\uf83e" : "\\uf26c"/);
  assert.match(page, /UpdateStageTabPresentation\(\);/);
  assert.match(shell, /_page\.ShowFileInTab\(MainPage\.MobileStageFile, "stage"\)/);
});
