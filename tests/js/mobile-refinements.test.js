const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const path = require('node:path');

const root = path.join(__dirname, '..', '..');
const read = (name) => fs.readFileSync(path.join(root, 'SongRequestDesktopV2Rewrite', 'newui', name), 'utf8');
const mobileFile = (name) => fs.readFileSync(path.join(root, 'SongRequest.Mobile', name), 'utf8');

test('visualization mode row fills width and active mode expands', () => {
  const css = read('visualization.css');
  const start = css.indexOf(':root[data-shell="mobile"] #viz-modes');
  const mobile = css.slice(start);
  assert.match(mobile, /#viz-modes \{[\s\S]*?width: 100%;[\s\S]*?flex-wrap: nowrap;/);
  assert.match(mobile, /\.viz-mode \{[\s\S]*?flex: 0 0 38px;[\s\S]*?width: 38px;/);
  assert.match(mobile, /\.viz-mode\.active \{[\s\S]*?flex: 1 1 38px;[\s\S]*?width: auto;/);
});

test('visualization waveform is inset and VU meter labels/dots are aligned', () => {
  const js = read('visualization.js');
  const waveStart = js.indexOf('function renderWaveform');
  const waveEnd = js.indexOf('function renderCircular', waveStart);
  const wave = js.slice(waveStart, waveEnd);
  assert.match(wave, /const padX = /);
  assert.match(wave, /const plotW = /);
  assert.match(wave, /const clamp = /);
  assert.doesNotMatch(wave, /ctx\.moveTo\(0, centerY\)/);

  const vuStart = js.indexOf('function renderVU');
  const vuEnd = js.indexOf('function drawMeter', vuStart);
  const vu = js.slice(vuStart, vuEnd);
  assert.match(vu, /const dotR = /);
  assert.match(vu, /drawPeak\(meterX \+ meterW \+ dotGap \+ dotR, meterY1 \+ meterH \/ 2, left, dotR\)/);
  assert.match(js, /ctx\.textBaseline = 'middle';/);
  assert.match(js, /function drawPeak\(x, y, level, radius\)/);
});

test('shared mobile help system renders a full-screen modal with close button', () => {
  const js = read('mobilehelp.js');
  const css = read('mobilehelp.css');
  assert.match(js, /SongRequestHelp/);
  assert.match(js, /register: register/);
  assert.match(js, /function open\(key\)/);
  assert.match(js, /function close\(\)/);
  assert.match(js, /sr-help-overlay/);
  assert.match(js, /sr-help-close/);
  assert.match(js, /closest\('\[data-help\]'\)/);
  assert.match(css, /\.sr-help-overlay \{[\s\S]*?position: fixed;[\s\S]*?inset: 0;/);
  assert.match(css, /\.sr-help-close \{/);
  assert.match(css, /\.sr-help-btn \{/);

  for (const file of ['mobilestage.html', 'mobilemusic.html', 'mobilerequests.html']) {
    const html = read(file);
    assert.match(html, /mobilehelp\.css/, `${file} loads mobilehelp.css`);
    assert.match(html, /mobilehelp\.js/, `${file} loads mobilehelp.js`);
  }
});

test('stage panels use help buttons instead of inline hints', () => {
  const html = read('mobilestage.html');
  const js = read('mobilestage.js');
  assert.doesNotMatch(html, /class="ms-hint"/);
  for (const topic of ['stage.link', 'stage.zoom', 'stage.mode', 'stage.source']) {
    assert.match(html, new RegExp(`data-help="${topic}"`));
    assert.match(js, new RegExp(`register\\('${topic.replace('.', '\\.')}'`));
  }
  assert.match(html, /<i class="fas fa-question"><\/i>/);
});

test('player settings moves explanations into help modals and tools higher', () => {
  const js = read('playersettings.js');
  const css = read('playersettings.css');
  assert.match(js, /mobileHelpEnabled/);
  assert.match(js, /function helpButton/);
  assert.match(js, /function labelBody/);
  const renderStart = js.indexOf('container.innerHTML =');
  const renderEnd = js.indexOf('wire();', renderStart);
  const renderBlock = js.slice(renderStart, renderEnd);
  const toolsPos = renderBlock.indexOf('fa-toolbox');
  const lyricsPos = renderBlock.indexOf('fa-align-left');
  assert.ok(toolsPos >= 0 && lyricsPos > toolsPos, 'Tools card must appear above Lyrics and the rest');
  assert.match(renderBlock, /data-ps-action="equalizer"/);
  assert.match(renderBlock, /data-ps-action="visualization"/);
  assert.match(js, /helpButton\('metadata'/);
  assert.match(css, /\.ps-check-row/);
});

test('mobile requests uses a tabbed settings sheet, sort sheet, and themed sheets', () => {
  const html = read('mobilerequests.html');
  const css = read('mobilerequests.css');
  const js = read('mobilerequests.js');
  const app = read('app.js');

  // Settings sheet visuals.
  assert.match(html, /id="settings-modal"[\s\S]*?mr-settings-handle/);
  assert.match(css, /#settings-modal \{[\s\S]*?align-items: flex-end;/);
  assert.match(css, /#settings-modal \.modal \{[\s\S]*?border-radius: 24px 24px 0 0;[\s\S]*?background: var\(--mr-panel-bg/);
  assert.match(css, /#settings-tabs \{[\s\S]*?display: flex !important;[\s\S]*?overflow-x: auto;/);
  assert.match(js, /if \(overlay\.id === 'settings-modal'\) return;/);

  // Explanations are migrated into help modals.
  assert.match(js, /function setupSettingsHelp\(\)/);
  assert.match(js, /SongRequestHelp\.register\(key/);
  assert.match(js, /SongRequestHelp\.button\(key/);

  // Sorting moves into a sheet accessible from the title bar.
  assert.match(html, /id="btn-sort"/);
  assert.match(html, /id="mr-sort-sheet"/);
  assert.match(html, /id="mr-sort-options"/);
  assert.match(js, /function setupSortSheet\(\)/);
  assert.match(js, /select\.dispatchEvent\(new Event\('change'/);
  assert.match(css, /\.list-toolbar \.sort-select \{ display: none !important; \}/);
  assert.match(css, /\.mr-sort-sheet \{/);

  // Sheets use the same song-derived panel surface and transitions.
  assert.match(app, /applyRequestPanelColors/);
  assert.match(app, /--mr-panel-bg/);
  assert.match(css, /#mr-sheet \{ background: var\(--mr-panel-bg/);
  assert.match(css, /\.mr-sort-sheet \{[\s\S]*?background: var\(--mr-panel-bg/);
});

test('mobile requests top area, selectors, top actions and bottom dock refinement', () => {
  const html = read('mobilerequests.html');
  const css = read('mobilerequests.css');
  const page = mobileFile('MainPage.cs');
  const appHost = mobileFile('AppHost.cs');

  // Refresh before settings, like the home tab.
  const actions = html.slice(html.indexOf('id="top-actions"'));
  assert.ok(actions.indexOf('id="btn-refresh"') < actions.indexOf('id="btn-settings"'));
  assert.match(html, /id="btn-sort"/);

  // Top area is transparent and selectors are icon-only until active, in one row.
  assert.match(css, /#topbar \{[\s\S]*?background: transparent;/);
  assert.match(css, /#tabbar \{[\s\S]*?flex-wrap: nowrap;[\s\S]*?background: transparent;/);
  assert.match(css, /#tabbar \.tab-btn \{[\s\S]*?flex: 0 0 40px;[\s\S]*?width: 40px;/);
  assert.match(css, /#tabbar \.tab-btn\.active \{[\s\S]*?flex: 1 1 40px;/);
  assert.match(css, /#tabbar \.tab-btn\.active span \{[\s\S]*?opacity: 1;/);

  // Bottom bar fuses with the native dock, hides status text and centers badges.
  assert.match(css, /#bottombar \{[\s\S]*?margin: 8px 8px 0;[\s\S]*?border-radius: 20px 20px 0 0;[\s\S]*?background: var\(--mr-panel-bg/);
  assert.match(css, /#status-text,\s*#clock \{ display: none !important; \}/);
  assert.match(css, /#bottom-right \{[\s\S]*?justify-content: center;/);
  assert.match(html, /id="status-text"/);

  assert.match(page, /SetWebBottomBarVisible/);
  assert.match(page, /_webBottomBarVisible/);
  assert.match(page, /UpdateNativeMiniFusion/);
  assert.match(page, /new CornerRadius\(topRadius, topRadius, 0, 0\)/);
  assert.match(appHost, /case "mobileBottomBarVisible":/);
});

test('mobile player settings is a swipeable sheet without a second title/subtitle', () => {
  const html = read('mobilemusic.html');
  const css = read('mobilemusic.css');
  const js = read('mobilemusic.js');

  const start = html.indexOf('id="mm-view-settings"');
  const end = html.indexOf('<!-- ─────────────── SHARE', start);
  const settings = html.slice(start, end);
  assert.match(settings, /mm-sheet-handle mm-settings-handle/);
  assert.match(settings, /<h1>Player settings<\/h1>/);
  assert.doesNotMatch(settings, /mm-sub/);
  assert.doesNotMatch(settings, /Playback, lyrics, audio/);

  assert.match(css, /#mm-view-settings \{[\s\S]*?top: max\(18px, env\(safe-area-inset-top\)\);[\s\S]*?border-radius: 22px 22px 0 0;/);
  assert.match(css, /@keyframes mmSettingsSheetIn/);
  assert.match(css, /#mm-view-settings\.is-entering/);

  assert.match(js, /function wireSettingsSheetSwipe\(\)/);
  const swipeStart = js.indexOf('function wireSettingsSheetSwipe()');
  const swipe = js.slice(swipeStart, js.indexOf('// Queue sidebar', swipeStart));
  assert.match(swipe, /touchstart/);
  assert.match(swipe, /touchmove/);
  assert.match(swipe, /touchend/);
  assert.match(swipe, /scroll\.scrollTop > 0/);
  assert.match(swipe, /setTab\(settingsReturnTab \|\| 'home'\)/);
});

test('mobile home title matches the requests title typography', () => {
  const homeCss = read('mobilemusic.css');
  const requestsCss = read('mobilerequests.css');

  assert.match(homeCss, /\.mm-brand \{[\s\S]*?font-size: 22px;[\s\S]*?font-weight: 700;/);
  assert.match(homeCss, /\.mm-brand span \{[\s\S]*?color: var\(--mm-text\);[\s\S]*?font-weight: 700;/);
  assert.match(homeCss, /\.mm-brand img \{ height: 26px;/);

  const requestsMobile = requestsCss.slice(requestsCss.indexOf('Refined mobile requests structure'));
  assert.match(requestsMobile, /\.mr-brand-title \{[\s\S]*?font-size: 22px;[\s\S]*?font-weight: 700;/);
  assert.match(requestsMobile, /#top-left #logo \{ width: 26px; height: 26px; \}/);
});

test('requests has one contextual search bar above the list selectors', () => {
  const html = read('mobilerequests.html');
  const css = read('mobilerequests.css');
  const js = read('mobilerequests.js');

  const topbar = html.indexOf('id="topbar"');
  const search = html.indexOf('id="mr-context-search"');
  const tabbar = html.indexOf('id="tabbar"');
  const main = html.indexOf('id="main"');
  assert.ok(topbar >= 0 && search > topbar && tabbar > search && main > tabbar,
    'contextual search must sit between the top bar and the tab selectors');
  assert.match(html, /id="mr-search-input"/);
  assert.match(html, /id="mr-search-clear"/);
  for (const list of ['all-songs', 'pending', 'blacklist']) {
    assert.match(html, new RegExp(`class="search-input" data-list="${list}"`), `${list} keeps its hidden search input for app.js`);
  }

  assert.match(css, /\.mr-context-search \{[\s\S]*?height: 44px;[\s\S]*?margin: 6px 16px 8px;[\s\S]*?padding: 0 6px 0 14px;[\s\S]*?border-radius: 22px;[\s\S]*?background: var\(--mr-surface-2\);/);
  assert.match(css, /#main \.list-toolbar \{ display: none !important; \}/);

  assert.match(js, /function setupContextSearch\(\)/);
  assert.match(js, /var SEARCH_LISTS = \['all-songs', 'pending', 'blacklist'\];/);
  assert.match(js, /\.search-input\[data-list="' \+ tab \+ '"\]/);
  assert.match(js, /hidden\.dispatchEvent\(new Event\('input', \{ bubbles: true \}\)\)/);
  assert.match(js, /setTimeout\(syncContextSearch, 0\)/);
  assert.match(js, /clear\.hidden = !input\.value/);
});

test('requests settings sheet indicates more horizontally scrollable tabs', () => {
  const css = read('mobilerequests.css');
  const js = read('mobilerequests.js');

  assert.match(css, /\.mr-settings-tabs-wrap \{[\s\S]*?position: sticky;[\s\S]*?display: flex;/);
  assert.match(css, /\.mr-settings-tabs-wrap #settings-tabs \{[\s\S]*?overflow-x: auto;/);
  assert.match(css, /\.mr-tabs-arrow \{/);
  assert.match(css, /\.mr-settings-tabs-wrap:not\(\.has-prev\) \.mr-tabs-arrow\.prev \{ opacity: 0\.22; \}/);
  assert.match(css, /\.mr-settings-tabs-wrap:not\(\.has-next\) \.mr-tabs-arrow\.next \{ opacity: 0\.22; \}/);

  assert.match(js, /function setupSettingsTabsScroller\(\)/);
  assert.match(js, /wrap\.className = 'mr-settings-tabs-wrap'/);
  assert.match(js, /className = 'mr-tabs-arrow prev'/);
  assert.match(js, /className = 'mr-tabs-arrow next'/);
  assert.match(js, /tabs\.scrollBy\(\{ left:/);
  assert.match(js, /classList\.toggle\('has-prev'/);
  assert.match(js, /classList\.toggle\('has-next'/);
});

test('lyrics settings move sync and size explanations into help topics', () => {
  const js = read('mobilemusic.js');
  const css = read('mobilemusic.css');

  const start = js.indexOf('function registerLyricsHelpTopics()');
  const end = js.indexOf('function wireLyricsSettingsSheet()', start);
  const block = js.slice(start, end);
  assert.ok(start >= 0 && end > start);
  assert.match(block, /SongRequestHelp\.register\('lyrics\.sync'/);
  assert.match(block, /SongRequestHelp\.register\('lyrics\.size'/);
  assert.match(block, /function lyricsHelpButton/);
  assert.match(block, /lyricsHelpButton\('lyrics\.sync'/);
  assert.match(block, /lyricsHelpButton\('lyrics\.size'/);
  assert.doesNotMatch(block, /mm-sheet-sub/);
  assert.doesNotMatch(block, /class="mm-sheet-sub"/);

  assert.match(css, /\.mm-sheet-label-line \{/);
  assert.match(css, /\.mm-sheet-label \.sr-help-btn \{/);
});

test('autopilot request queueing is persisted and deduplicated across restarts', () => {
  const rootDir = path.join(root);
  const host = fs.readFileSync(path.join(rootDir, 'SongRequest.Core', 'HeadlessHost.cs'), 'utf8');
  const interop = fs.readFileSync(path.join(rootDir, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  const cache = fs.readFileSync(path.join(rootDir, 'SongRequest.Core', 'VideoCache.cs'), 'utf8');

  assert.match(host, /fetched-ytids\.json/);
  assert.match(host, /LoadFetchedYtids\(\)/);
  assert.match(host, /PersistFetchedYtids\(\)/);
  assert.match(host, /TryAutoQueueDownloadedSong\(videoId, addNext: false\)/);
  assert.match(host, /IsSongAlreadyQueued\(song\.songPath\)/);
  assert.match(host, /TryMarkRequestQueued\(videoId\)/);

  assert.match(cache, /public bool RequestQueued/);
  assert.match(cache, /public bool TryMarkRequestQueued/);
  assert.match(cache, /public bool ResetRequestQueuedExcept/);

  const downloadStart = interop.indexOf('DownloadAndProcessSongAsync');
  const download = interop.slice(downloadStart, interop.indexOf('SearchYoutubeAsync', downloadStart));
  assert.match(download, /TryMarkRequestQueued\(videoId\)/);
  assert.doesNotMatch(download, /else if \(_ytForm\.InitialLoadComplete && ConfigService\.Instance\.Current\?\.AutoEnqueue == true\)/);
  assert.match(interop, /Cache\.ResetRequestQueuedExcept\(knownYtids\)/);
});


test('player settings opened from the expanded player keeps the native navbar hidden', () => {
  const js = read('mobilemusic.js');

  const tabStart = js.indexOf('function setTab(tab)');
  const tabEnd = js.indexOf('function openPlayerSettingsTab', tabStart);
  const tabBlock = js.slice(tabStart, tabEnd);
  assert.ok(tabStart >= 0 && tabEnd > tabStart);
  assert.match(tabBlock, /var keepPlayerExpanded = tab === 'settings' && currentTab === 'player' && nativePlayerExpanded;/);
  assert.match(tabBlock, /if \(tab !== 'player' && !keepPlayerExpanded && nativePlayerExpanded\) setNativePlayerExpanded\(false\);/);

  const settingsStart = js.indexOf('function openPlayerSettingsTab(returnToPrevious)');
  const settingsEnd = js.indexOf('function openQueue()', settingsStart);
  const settingsBlock = js.slice(settingsStart, settingsEnd);
  assert.match(settingsBlock, /settingsReturnTab = currentTab;/);
  assert.match(settingsBlock, /setTab\('settings'\)/);

  // Back button and swipe-down both return to the stored player/settings origin.
  assert.match(js, /\$\('mm-settings-back'\)\.addEventListener\('click', function \(\) \{ setTab\(settingsReturnTab \|\| 'home'\); \}\);/);
});


test('mobile music settings sheet uses the shared sheet layout and help topics', () => {
  const js = read('mobilemusic.js');
  const css = read('mobilemusic.css');

  assert.match(js, /function registerMobileSettingsHelp\(\)/);
  assert.match(js, /function mobileSettingsHelpButton\(/);
  assert.match(js, /function mobileSettingsSection\(/);
  for (const topic of ['settings.overview', 'settings.mode', 'settings.player', 'settings.launch',
    'settings.server', 'settings.youtube', 'settings.library', 'settings.api']) {
    assert.match(js, new RegExp("register\\('" + topic.replace('.', '\\.') + "'"), `help topic ${topic} registered`);
  }
  assert.match(js, /mobileSettingsHelpButton\('settings\.overview'/);

  const start = js.indexOf('function openSettingsSheet()');
  const end = js.indexOf('function updateLibraryAnalysisUi', start);
  const openSettings = js.slice(start, end);
  assert.ok(start >= 0 && end > start);
  assert.match(openSettings, /openSheet\([\s\S]*?,\s*'settings'\s*\)/);
  for (const cls of ['mm-settings-head', 'mm-settings-scroll', 'mm-settings-footer', 'mm-settings-close']) {
    assert.match(openSettings, new RegExp(cls));
  }
  assert.doesNotMatch(openSettings, /mm-sheet-note/, 'explanations moved into help modals');
  assert.match(openSettings, /id="mm-settings-save"/);
  assert.match(openSettings, /id="mm-set-new-launch"/);

  assert.match(js, /sheet\.dataset\.kind = kind \|\| ''/);
  assert.match(js, /sheet\.dataset\.kind = ''/);
  assert.match(css, /#mm-sheet \{[\s\S]*?overflow: hidden;/);
  assert.match(css, /#mm-sheet\[data-kind="settings"\] \{[\s\S]*?max-height: 88%;[\s\S]*?height: 88%;/);
  assert.match(css, /#mm-sheet\[data-kind="settings"\] \.mm-sheet-body \{[\s\S]*?display: flex;\n  flex-direction: column;/);
  assert.match(css, /\.mm-settings-scroll \{[\s\S]*?overflow-y: auto;/);
  assert.match(css, /\.mm-settings-footer \{[\s\S]*?env\(safe-area-inset-bottom\)/);
});

test('library overview lists user-created playlists first and newest first when dated', () => {
  const js = read('mobilemusic.js');
  assert.match(js, /manualFirst: true,[\s\S]*?sort: 'newest'/);
  assert.match(js, /function orderOverviewPlaylists\(lists\)/);

  const start = js.indexOf('function playlistNewestTimestamp(list)');
  const end = js.indexOf('function renderLibraryOverview()', start);
  assert.ok(start >= 0 && end > start);
  const source = js.slice(start, end);
  const { orderOverviewPlaylists } = new Function(source + '; return { orderOverviewPlaylists };')();
  const ordered = orderOverviewPlaylists([
    { id: 'old', name: 'Old', createdUtc: '2026-01-01T00:00:00Z' },
    { id: 'auto', name: 'Auto', isDynamic: true, createdUtc: '2099-01-01T00:00:00Z' },
    { id: 'new', name: 'New', createdUtc: '2026-05-01T00:00:00Z' },
    { id: 'undated', name: 'Undated' }
  ]);
  assert.deepEqual(ordered.map(p => p.id), ['new', 'old', 'undated', 'auto']);
});
