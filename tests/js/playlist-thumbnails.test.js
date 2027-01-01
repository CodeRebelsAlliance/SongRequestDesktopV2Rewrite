const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const path = require('node:path');

const root = path.join(__dirname, '..', '..');
const read = (name) => fs.readFileSync(path.join(root, 'SongRequestDesktopV2Rewrite', 'newui', name), 'utf8');

function loadMosaicHelpers() {
  const js = read('mobilemusic.js');
  const start = js.indexOf('function playlistMoreFontSize');
  const end = js.indexOf('function playlistCard', start);
  assert.ok(start >= 0 && end > start, 'mosaic helpers are present');
  const source = js.slice(start, end);
  const esc = (value) => String(value == null ? '' : value)
    .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
    .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
  const plIconHtml = (name) => '<i class="fas ' + (name || 'fa-list') + '"></i>';
  return new Function('esc', 'plIconHtml', source + '; return { playlistArtHtml, playlistMoreFontSize, playlistTileHtml };')(esc, plIconHtml);
}

test('big playlist artwork builds the requested mosaic for each track count', () => {
  const { playlistArtHtml, playlistMoreFontSize } = loadMosaicHelpers();
  const tiles = (count) => Array.from({ length: count }, (_, i) => ({
    songId: 's' + (i + 1),
    thumbnail: 'data:image/jpeg;base64,' + (i + 1)
  }));
  const countTiles = (html) => (html.match(/class="mm-playlist-tile(?! mm-playlist-more)/g) || []).length;

  const one = playlistArtHtml({ id: 'one', icon: 'fa-star', songCount: 1, thumbnails: tiles(1) });
  assert.match(one, /mm-playlist-mosaic is-single/);
  assert.equal(countTiles(one), 1);
  assert.doesNotMatch(one, /mm-playlist-more/);
  assert.match(one, /mm-playlist-mosaic-icon/);
  assert.match(one, /fa-star/);

  for (const count of [2, 3, 4]) {
    const html = playlistArtHtml({ id: 'p' + count, icon: 'fa-list', songCount: count, thumbnails: tiles(count) });
    assert.equal(countTiles(html), count, 'one tile per track for ' + count);
    assert.doesNotMatch(html, /mm-playlist-more/, 'no +N tile when there are ' + count + ' or fewer tracks');
    assert.doesNotMatch(html, /is-single/);
  }

  const five = playlistArtHtml({ id: 'p5', icon: 'fa-list', songCount: 5, thumbnails: tiles(4) });
  assert.equal(countTiles(five), 3, 'three track thumbnails plus the more cell');
  assert.match(five, /mm-playlist-more/);
  assert.match(five, /\+2/, 'five tracks: three shown, two more');
  assert.match(five, /aria-label="2 more songs"/);

  const twelve = playlistArtHtml({ id: 'p12', icon: 'fa-list', songCount: 12, thumbnails: tiles(4) });
  assert.match(twelve, /\+9/);
  assert.ok(playlistMoreFontSize('+9') >= playlistMoreFontSize('+100'));
  assert.ok(playlistMoreFontSize('+999') >= 11, 'large counts still keep a readable minimum size');
  assert.ok(playlistMoreFontSize('+99999') >= 11);
});

test('dynamic playlists stay icon-only and pending tiles can be patched lazily', () => {
  const { playlistArtHtml } = loadMosaicHelpers();

  const dynamic = playlistArtHtml({ id: 'dynamic:random-mix', icon: 'fa-shuffle', songCount: 20, isDynamic: true, thumbnails: [] });
  assert.match(dynamic, /^<div class="mm-card-art"><i class="fas fa-shuffle"><\/i><\/div>$/);
  assert.doesNotMatch(dynamic, /mosaic|mm-playlist-tile/);

  const empty = playlistArtHtml({ id: 'empty', icon: 'fa-list', songCount: 0, thumbnails: [] });
  assert.match(empty, /mm-playlist-art is-empty/);
  assert.doesNotMatch(empty, /class="mm-playlist-mosaic(?: |")/);

  const pending = playlistArtHtml({
    id: 'pending', icon: 'fa-list', songCount: 2,
    thumbnails: [{ songId: 's1', thumbnail: null }, { songId: 's2', thumbnail: 'data:image/jpeg;base64,abc' }]
  });
  assert.match(pending, /class="mm-playlist-tile thumb-pending" data-songid="s1"/);
  assert.match(pending, /data-songid="s2"><img src="data:image\/jpeg;base64,abc"/);
});

test('small playlist rows and search results use the icon only', () => {
  const js = read('mobilemusic.js');

  const listenStart = js.indexOf('function renderPlaylists()');
  const listenEnd = js.indexOf('function renderLibraryOverview()', listenStart);
  const listBlock = js.slice(listenStart, listenEnd);
  assert.match(listBlock, /mm-thumb mm-playlist-icon">' \+ plIconHtml\(list\.icon\)/);
  assert.doesNotMatch(listBlock, /list\.thumbnail/);

  const searchStart = js.indexOf('function playlistSearchRow(list)');
  const searchEnd = js.indexOf('// ── YouTube search', searchStart);
  const searchBlock = js.slice(searchStart, searchEnd);
  assert.match(searchBlock, /mm-thumb mm-playlist-icon">' \+ plIconHtml\(list\.icon\)/);
  assert.doesNotMatch(searchBlock, /list\.thumbnail/);

  // Home feed and the Library overview big cards use the reusable mosaic renderer.
  assert.match(js, /request\('getPlaylists', \{[\s\S]*?includeThumbnails: true,[\s\S]*?limit: 6,[\s\S]*?manualFirst: true,[\s\S]*?sort: 'newest'/);
  const cardStart = js.indexOf('function playlistCard(list)');
  const cardBlock = js.slice(cardStart, js.indexOf('function albumCard', cardStart));
  assert.match(cardBlock, /playlistArtHtml\(list\)/);
});

test('mosaic styles keep the icon centred with a drop shadow', () => {
  const css = read('mobilemusic.css');
  assert.match(css, /\.mm-playlist-mosaic \{[\s\S]*?grid-template-columns: 1fr 1fr;[\s\S]*?grid-template-rows: 1fr 1fr;/);
  assert.match(css, /\.mm-playlist-mosaic\.is-single/);
  assert.match(css, /\.mm-playlist-tile img \{ width: 100%; height: 100%; object-fit: cover;/);
  assert.match(css, /\.mm-playlist-mosaic-icon \{[\s\S]*?position: absolute;[\s\S]*?z-index: 2;[\s\S]*?filter: drop-shadow/);
  assert.match(css, /text-shadow:/);
});
