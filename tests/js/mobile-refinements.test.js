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
