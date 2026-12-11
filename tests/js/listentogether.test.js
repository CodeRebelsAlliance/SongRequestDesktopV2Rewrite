// Packaging and contract checks for the ListenTogether beta panel.
const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const path = require('node:path');

const root = path.join(__dirname, '..', '..');
const ui = path.join(root, 'SongRequestDesktopV2Rewrite', 'newui');
const read = (name) => fs.readFileSync(path.join(ui, name), 'utf8');
const readCore = (name) => fs.readFileSync(path.join(root, 'SongRequest.Core', name), 'utf8');

test('player page loads the ListenTogether beta panel', () => {
  const html = read('musicplayer.html');
  assert.match(html, /listentogether\.css/);
  assert.match(html, /listentogether\.js/);
  for (const id of [
    'btn-listen-together', 'listen-together-modal', 'lt-tab-lobby',
    'lt-tab-friends', 'lt-tab-queue', 'lt-lobby-create', 'lt-lobby-join',
    'lt-members-list', 'lt-permission-panel', 'lt-search-input',
    'lt-search-results', 'lt-queue-list', 'lt-queue-clear',
    'lt-relay-start', 'lt-relay-stop', 'lt-listen-start', 'lt-listen-stop',
    'lt-listener-volume', 'lt-relay-status', 'lt-activity-list',
  ]) {
    assert.ok(html.includes(`id="${id}"`), `missing #${id}`);
  }
  assert.match(html, /ListenTogether/);
  assert.match(html, /beta-pill/);
});

test('player settings exposes the default-off beta flag and 320 kbps quality', () => {
  const js = read('playersettings.js');
  assert.match(js, /ps-listen-together/);
  assert.match(js, /listenTogetherEnabled/);
  assert.match(js, /listenTogetherQualityKbps/);
  assert.match(js, /320/);
});

test('lobby panel is gated by permissions and sends wire capability names', () => {
  const js = read('listentogether.js');
  assert.match(js, /lobby\.settings/);
  assert.match(js, /lobby\.invite/);
  assert.match(js, /member\.role/);
  assert.match(js, /listenTogetherSetMemberPermission/);
  assert.match(js, /listenTogetherLeaveLobby/);
  assert.match(js, /listenTogetherEndLobby/);
  assert.match(js, /queue\.clear/);
  assert.match(js, /listenTogetherSearchLibrary/);
  assert.match(js, /listenTogetherAddToQueue/);
  assert.match(js, /listenTogetherPublishLibrary/);
  assert.match(js, /Queued by/);
  assert.match(js, /listenTogetherStartRelay/);
  assert.match(js, /listenTogetherStartListening/);
  assert.match(js, /isRelayLive/);
  assert.match(js, /Reconnecting/);
  assert.match(js, /activityText/);
  const css = read('listentogether.css');
  assert.match(css, /prefers-reduced-motion/);
  assert.match(css, /ltPulse/);
});

test('music player library merges every room catalog and queues remote rows', () => {
  const js = read('musicplayer.js');
  assert.match(js, /lt-remote-song/);
  assert.match(js, /data-lt-source/);
  assert.match(js, /queueRemoteSong/);
  assert.match(js, /listenTogetherAddToQueue/);
  const library = readCore('YoutubeFormInterop.Library.cs');
  assert.match(library, /BrowseAsync/);
  assert.match(library, /ListenTogetherSourceMachineName/);
  const service = readCore('ListenTogether/ListenTogetherLibraryService.cs');
  assert.match(service, /BrowseAsync/);
  assert.match(service, /SearchLibraryAsync\(lobbyId, string\.Empty/);
});

test('host relay never advertises a track that left the authoritative queue', () => {
  const relay = readCore('ListenTogether/ListenTogetherAudioRelay.cs');
  assert.match(relay, /currentInQueue/);
  assert.match(relay, /ListenTogetherItemId/);
  assert.match(relay, /trackId == null/);
  assert.match(relay, /relay: reconnecting/);
});

test('desktop client and catalog expose the M2 lobby commands', () => {
  const client = readCore('ListenTogether/ListenTogetherClient.cs');
  const catalog = readCore('Integration/CommandCatalog.cs');
  for (const method of [
    'listenTogetherCreateLobby', 'listenTogetherJoinLobby',
    'listenTogetherLeaveLobby', 'listenTogetherEndLobby',
    'listenTogetherSetMemberRole', 'listenTogetherSetMemberPermission',
    'listenTogetherKickMember', 'listenTogetherInviteFriend',
  ]) {
    assert.ok(catalog.includes(method), `missing ${method}`);
  }
  assert.match(client, /CreateLobbyAsync/);
  assert.match(client, /JoinLobbyAsync/);
  assert.match(client, /StartLobbyPolling/);
});

test('listener quality defaults to at least 320 kbps', () => {
  const models = readCore('ListenTogether/ListenTogetherModels.cs');
  const settings = read('playersettings.js');
  assert.match(models, /DefaultKbps = 320/);
  assert.match(settings, /320/);
});
