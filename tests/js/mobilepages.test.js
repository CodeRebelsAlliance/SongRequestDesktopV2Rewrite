// Packaging checks for the purpose-built mobile pages. They are plain files in
// newui/ and are linked into the APK by the mobile csproj, so a missing stylesheet
// or script is easy to miss until a device run.
const test = require('node:test');
const assert = require('node:assert');
const fs = require('node:fs');
const path = require('node:path');

const ui = path.join(__dirname, '..', '..', 'SongRequestDesktopV2Rewrite', 'newui');
const read = (name) => fs.readFileSync(path.join(ui, name), 'utf8');

test('mobile requests page loads its own layout and keeps the full desktop feature DOM', () => {
  const html = read('mobilerequests.html');
  assert.match(html, /mobilerequests\.css/);
  assert.match(html, /app\.js/);
  assert.match(html, /mobilerequests\.js/);

  // Settings, submit, word filter and dashboard are part of "all features", so
  // the mobile variant must still contain their ids.
  for (const id of ['settings-modal', 'modal-overlay', 'panel-wordfilter', 'panel-dashboard', 'startup-overlay']) {
    assert.ok(html.includes(`id="${id}"`), `missing #${id}`);
  }
});

test('mobile soundboard page is a page-based Material UI', () => {
  const html = read('mobilesoundboard.html');
  assert.match(html, /mobilesoundboard\.css/);
  assert.match(html, /mobilesoundboard\.js/);

  for (const id of ['msb-grid', 'msb-view-edit', 'msb-view-pages', 'msb-view-grid', 'msb-view-midi', 'msb-view-keys', 'msb-view-assign']) {
    assert.ok(html.includes(`id="${id}"`), `missing #${id}`);
  }
  // Editing is a page, not a modal dialog.
  assert.ok(!html.includes('sb-edit-modal'), 'old soundboard modal markup must be gone');
});

test('mobile player applies the new artwork after resetting the previous song', () => {
  const js = read('mobilemusic.js');
  const start = js.indexOf('function onNowPlaying');
  assert.notEqual(start, -1);
  const body = js.slice(start, js.indexOf('function bindTapList', start));
  const reset = body.indexOf('if (newSong) {');
  const artwork = body.indexOf('setArt(data.thumbnail)');
  assert.ok(reset >= 0 && artwork >= 0, 'expected reset + setArt in onNowPlaying');
  assert.ok(reset < artwork, 'newSong reset must run before the new thumbnail is assigned');
});

test('soundboard uses a dedicated single audio file picker', () => {
  const root = path.join(__dirname, '..', '..');
  const interop = fs.readFileSync(path.join(root, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  const pickers = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'Platforms', 'Android', 'AndroidFilePickers.cs'), 'utf8');

  assert.match(interop, /PickSoundFile/);
  assert.match(interop, /BrowseSoundboardFileAsync/);
  assert.match(pickers, /PickSoundFileAsync/);
  assert.match(pickers, /audio\/\*/);
});

test('Android CI fails closed when the release signing key is missing', () => {
  const root = path.join(__dirname, '..', '..');
  const workflow = fs.readFileSync(path.join(root, '.github', 'workflows', 'release.yml'), 'utf8');

  assert.doesNotMatch(workflow, /\.android-signing/,
    'signing keys must not depend on an expiring Actions cache');
  assert.doesNotMatch(workflow, /android-fallback-keystore-v2/);
  assert.match(workflow, /ANDROID_KEYSTORE_BASE64/);
  assert.match(workflow, /Missing Android release signing key/,
    'publish builds must fail instead of generating a new certificate');
  assert.match(workflow, /github\.event_name/,
    'only pull-request builds may use a disposable debug key');
  assert.match(workflow, /apksigner/);
  assert.match(workflow, /ANDROID_EXPECTED_CERT_SHA256/);
  assert.equal(fs.existsSync(path.join(root, 'packaging', 'android', 'fallback-debug.keystore')), false,
    'a signing keystore must never be committed to a public repository');
});

test('Linux releases build AppImage and Flatpak packages', () => {
  const root = path.join(__dirname, '..', '..');
  const workflow = fs.readFileSync(path.join(root, '.github', 'workflows', 'release.yml'), 'utf8');
  const installer = fs.readFileSync(path.join(root, 'SongRequest.Core', 'UpdateInstaller.cs'), 'utf8');

  assert.match(workflow, /SongRequest-linux-x64\.AppImage/);
  assert.match(workflow, /SongRequest-linux-x64\.flatpak/);
  assert.match(workflow, /flatpak-builder/);
  assert.match(workflow, /org\.gnome\.Platform\/\/51/);
  const manifest = fs.readFileSync(path.join(root, 'packaging', 'linux', 'net.bycra.SongRequest.yml'), 'utf8');
  assert.match(manifest, /dest: publish/);

  // AppImage is the only Linux package that replaces itself; the script writes
  // next to the target and renames atomically so a failed copy can roll back.
  assert.match(installer, /BuildAppImageUpdaterScript/);
  assert.match(installer, /mv -f \\"\$APPIMAGE\.new\\"/);
  assert.match(installer, /Restoring backup|restoring backup/);
});

test('startup update checks are capped and flatpak updates stay managed', () => {
  const app = read('app.js');
  const interop = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');

  // Both launch flows race the GitHub check against a short deadline instead of
  // awaiting the full network timeout while the intro is on screen.
  assert.match(app, /Promise\.race\(\[updateCheck, delay\(1000\)\.then\(\(\) => updateTimeout\)\]\)/);
  assert.match(app, /Promise\.race\(\[updateCheck, delay\(1300\)\.then\(\(\) => updateTimeout\)\]\)/);
  assert.match(app, /installKind === 'flatpak'/);
  assert.match(app, /flatpak update /);
  assert.match(interop, /timeout = startup \? TimeSpan\.FromSeconds\(3\)/);
});

test('metadata editor is a shared desktop window and a hidden mobile page', () => {
  const root = path.join(__dirname, '..', '..');
  const editor = read('metadataeditor.html');
  const js = read('metadataeditor.js');
  const desktopWindow = fs.readFileSync(path.join(root, 'SongRequestDesktopV2Rewrite', 'NewUiWindow.cs'), 'utf8');
  const mobilePage = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'MainPage.cs'), 'utf8');
  const music = read('musicplayer.html');
  const musicJs = read('musicplayer.js');
  const mobile = read('mobilemusic.js');

  for (const id of ['me-title', 'me-artist', 'me-album', 'me-year', 'me-genre', 'me-lyrics-timeline',
    'me-lyrics-lines', 'me-artwork-pick', 'me-prov-mb', 'me-prov-itunes', 'me-prov-deezer', 'me-prov-caa',
    'me-prov-acoustid', 'me-prov-discogs', 'me-provider-priority', 'me-identify', 'me-save']) {
    assert.ok(editor.includes(`id="${id}"`), `missing metadata editor #${id}`);
  }
  assert.match(js, /parseLrc/);
  assert.match(js, /saveSongMetadata/);
  assert.match(js, /identifySongMetadata/);
  assert.match(js, /pickSongArtwork/);
  assert.match(js, /pointermove/);

  assert.match(desktopWindow, /metadataeditor\.html/);
  assert.match(desktopWindow, /ShowMetadataEditorWindow/);
  assert.match(mobilePage, /MetadataEditorFile = "metadataeditor\.html"/);
  assert.match(mobilePage, /ShowMetadataEditorPage/);
  assert.match(mobilePage, /SetImmersive\(true\)/);

  // Right-click on desktop and the long-press song menu on mobile.
  assert.match(music, /data-action="editMetadata"/);
  assert.match(musicJs, /openMetadataEditor/);
  assert.match(mobile, /data-song-action="editMetadata"/);
  assert.match(mobile, /openMetadataEditor/);
});

test('player state and previous-track history survive restarts', () => {
  const root = path.join(__dirname, '..', '..');
  const session = fs.readFileSync(path.join(root, 'SongRequest.Core', 'PlayerSessionService.cs'), 'utf8');
  const engine = fs.readFileSync(path.join(root, 'SongRequest.Core', 'MusicEngine.cs'), 'utf8');
  const interop = fs.readFileSync(path.join(root, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  const desktop = read('musicplayer.js');
  const mobile = read('mobilemusic.js');

  assert.match(session, /PlayerSessionState/);
  assert.match(session, /player-session\.json/);
  assert.match(session, /File\.Move\(temp, FilePath, overwrite: true\)/);
  assert.match(session, /RestoreCurrentSongAsync/);
  assert.match(session, /autoPlay: false/);
  assert.match(session, /GetPlaybackHistory/);
  assert.match(engine, /MaxPlaybackHistory = 3/);
  assert.match(engine, /GetPlaybackHistory/);
  assert.match(engine, /RestorePlaybackHistory/);
  assert.match(engine, /public void Previous\(\)/);
  assert.match(interop, /history = historyData/);

  // Greyed previous rows above now playing, and the queue starts at the current
  // track so history is only seen by scrolling up.
  assert.match(desktop, /queue-history-header/);
  assert.match(desktop, /queue-item-history/);
  assert.match(desktop, /queueScrollPending/);
  assert.match(mobile, /queueHistory/);
  assert.match(mobile, /is-history/);
  assert.match(mobile, /queueScrollPending/);
});

test('player settings are consolidated into a shared tab on both platforms', () => {
  const root = path.join(__dirname, '..', '..');
  const settings = read('playersettings.js');
  const desktop = read('musicplayer.html');
  const mobile = read('mobilemusic.html');
  const mobileJs = read('mobilemusic.js');
  const index = read('index.html');
  const interop = fs.readFileSync(path.join(root, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');

  for (const id of ['ps-volume', 'ps-crossfade', 'ps-normalize', 'ps-karaoke', 'ps-ai-toggle',
    'ps-lib-start', 'ps-prov-mb', 'ps-prov-deezer', 'ps-prov-discogs', 'ps-provider-priority']) {
    assert.ok(settings.includes(`'${id}'`) || settings.includes(`"${id}"`), `missing player setting ${id}`);
  }
  assert.match(desktop, /data-view="settings"/);
  assert.match(desktop, /id="player-settings-desktop"/);
  assert.match(mobile, /id="mm-view-settings"/);
  assert.match(mobile, /id="mm-player-settings"/);
  assert.match(mobileJs, /openPlayerSettingsTab/);
  assert.match(mobileJs, /SongRequestPlayerSettings\.mount/);

  // The old main settings cards are kept for backward-compatible DOM ids but
  // are hidden; the visible entry point opens the player settings tab instead.
  assert.match(index, /id="s-card-playback" style="display:none"/);
  assert.match(index, /id="s-card-ai-vocal" style="display:none"/);
  assert.match(index, /s-open-player-settings/);
  assert.match(interop, /case "showPlayerSettings"/);
  assert.match(settings, /getMetadataProviderStatus/);
  assert.match(settings, /refreshProviderStatus/);
  const editorJs = read('metadataeditor.js');
  assert.match(editorJs, /getMetadataProviderStatus/);
  const governor = fs.readFileSync(path.join(root, 'SongRequest.Core', 'MetadataProviderGovernor.cs'), 'utf8');
  assert.match(governor, /AcquireAsync/);
  assert.match(governor, /CooldownUntilUtc/);
  assert.match(governor, /MusicBrainz/);
  assert.match(governor, /DiscogsAuth/);
});

test('startup is not replayed when a page is recreated', () => {
  const root = path.join(__dirname, '..', '..');
  const app = fs.readFileSync(path.join(ui, 'app.js'), 'utf8');
  const page = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'MainPage.cs'), 'utf8');
  const shell = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'MobileShell.cs'), 'utf8');

  assert.match(app, /data\.setupComplete/);
  assert.match(page, /SetNavigationVisible\(false\)/);
  assert.match(shell, /SetNavigationVisible\(true\)/);
});

test('mobile player offers a YouTube search mode next to library search', () => {
  const html = read('mobilemusic.html');
  const js = read('mobilemusic.js');
  assert.match(html, /id="mm-home-youtube"/);
  assert.match(js, /youtubeSearchMode/);
  assert.match(js, /searchYoutubeFor\(query\)/);
});

test('music settings sheet shows library import progress and current item', () => {
  const js = read('mobilemusic.js');
  assert.match(js, /mm-import-progress/);
  assert.match(js, /mm-import-label/);
  assert.match(js, /libraryScanProgress/);
});

test('blacklist rows are enriched with metadata, not just artwork', () => {
  const root = path.join(__dirname, '..', '..');
  const interop = fs.readFileSync(path.join(root, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  const cache = fs.readFileSync(path.join(root, 'SongRequest.Core', 'VideoCache.cs'), 'utf8');

  assert.match(interop, /EnrichBlacklistMetadataAsync/);
  assert.match(interop, /GetVideoMetadataAsync/);
  assert.match(cache, /MetadataFetched/);
});

test('automatic cookie import is available on desktop and mobile', () => {
  const root = path.join(__dirname, '..', '..');
  const config = fs.readFileSync(path.join(root, 'SongRequest.Core', 'ConfigService.cs'), 'utf8');
  const signIn = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'Platforms', 'Android', 'AndroidSignInPage.cs'), 'utf8');
  const desktop = read('index.html');
  const mobile = read('mobilerequests.html');

  assert.match(config, /AutoGrabCookies/);
  assert.match(signIn, /HasYouTubeSession/);
  assert.match(desktop, /id="s-yt-auto"/);
  assert.match(mobile, /id="s-yt-auto"/);
});

test('mobile startup and request navigation use the Material layout', () => {
  const css = read('mobilerequests.css');
  const html = read('mobilerequests.html');
  assert.match(css, /#startup-overlay/);
  assert.match(css, /#startup-launch-grid/);
  assert.match(css, /#tabbar \{/);
  assert.match(html, /data-tab="all-songs"[^>]*><i /);
});

test('requests offer Play Now and playlists start immediately', () => {
  const app = read('app.js');
  const interop = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  assert.match(app, /data-action="playNow"/);
  assert.match(app, /action === 'playNow'/);
  assert.match(interop, /actionToTake == "play"/);
  assert.match(interop, /AdvanceFromPlaylistQueue\(\)/);
});

test('mobile deletes use confirmation sheets and recent rows show timestamps', () => {
  const music = read('mobilemusic.js');
  const board = read('mobilesoundboard.js');
  assert.match(music, /openConfirmSheet/);
  assert.match(board, /openConfirmSheet/);
  assert.match(music, /Played ' \+ esc\(played\)/);
});

test('visualization has a mobile Material layout', () => {
  const css = read('visualization.css');
  assert.match(css, /:root\[data-shell="mobile"\] #viz-toolbar/);
  assert.match(css, /:root\[data-shell="mobile"\] #viz-modes/);
});

test('mobile queue is a player chip, not a navigation tab', () => {
  const html = read('mobilemusic.html');
  const page = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Mobile', 'MainPage.cs'), 'utf8');
  assert.match(html, /id="mm-queue-toggle"/);
  assert.match(html, /id="mm-more"[\s\S]*?<span>Settings<\/span>/);

  // The phone layout keeps the queue as a player chip. Car screens add a
  // dedicated queue tab because there is no other way to reach it while driving.
  const tabsStart = page.indexOf('private IReadOnlyList<TabDef> TabsFor(');
  const carStart = page.indexOf('if (_carMode)', tabsStart);
  const carEnd = page.indexOf('return TabsForMode', carStart);
  assert.ok(tabsStart >= 0 && carStart > tabsStart && carEnd > carStart, 'expected a car-mode tab branch');
  const outsideCar = page.slice(0, carStart) + page.slice(carEnd);
  assert.doesNotMatch(outsideCar, /new TabDef\("queue"/);
  assert.match(page.slice(carStart, carEnd), /new TabDef\("queue"/);
  // The player is opened from the mini player, not from the bottom navigation.
  assert.doesNotMatch(page, /new TabDef\("player"/);
  assert.match(page, /_destinationFile\["player"\] = MobileMusicFile/);
});

test('mobile queue reorders both the play queue and the playlist queue', () => {
  const js = read('mobilemusic.js');
  const css = read('mobilemusic.css');

  // Rows carry the list they belong to; actions are behind a long-press sheet
  // so the compact list has no per-row button clutter.
  assert.match(js, /queueRow\(item, index, index === 0, 'queue'\)/);
  assert.match(js, /queueRow\(item, index, false, 'playlist'\)/);
  assert.match(js, /data-queue-source=/);
  assert.match(js, /movePlaylistQueueItem/);
  assert.match(js, /openQueueItemActions/);
  // The now-playing slot stays first.
  assert.match(js, /var minIndex = source === 'playlist' \|\| source === 'autoplay' \? 0 : 1/);
  assert.match(css, /\.mm-queue-row \{[\s\S]*?min-height: 48px/);
});

test('mobile library and queue support hidden multi-select batches', () => {
  const js = read('mobilemusic.js');
  const html = read('mobilemusic.html');
  const css = read('mobilemusic.css');
  const interop = fs.readFileSync(
    path.join(__dirname, '..', '..', 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');

  assert.match(html, /id="mm-library-select"/);
  assert.match(html, /id="mm-library-sort"/);
  assert.match(html, /id="mm-lib-clear"/);
  assert.match(js, /cycleLibrarySort/);
  assert.match(js, /lib\.sortBy/);
  assert.match(html, /id="mm-lib-multi"/);
  assert.match(html, /data-lib-multi="queue"/);
  assert.match(html, /id="mm-queue-select"/);
  assert.match(html, /data-queue-multi="remove"/);
  assert.match(js, /setLibrarySelecting/);
  assert.match(js, /toggleSongSelection/);
  assert.match(js, /queueLibrarySongs/);
  assert.match(js, /deleteLibrarySongs/);
  assert.match(js, /addSongsToPlaylist/);
  assert.match(js, /setQueueSelecting/);
  assert.match(js, /removeSelectedQueueItems/);
  assert.match(css, /\.mm-select-check/);
  assert.match(css, /\.mm-multi-bar/);

  // Batch commands exist on the host so selecting many rows is one round-trip.
  assert.match(interop, /case "queueLibrarySongs"/);
  assert.match(interop, /case "deleteLibrarySongs"/);
  assert.match(interop, /case "addSongsToPlaylist"/);
});

test('queue artwork that arrives after the first update patches rows', () => {
  const desktop = read('musicplayer.js');
  const mobile = read('mobilemusic.js');

  for (const js of [desktop, mobile]) {
    assert.match(js, /case 'queueThumbnails'/);
    assert.match(js, /function applyQueueThumbnails/);
    assert.match(js, /data-song-path/);
  }
});

test('mobile visualization starts and stops the audio streamer', () => {
  const root = path.join(__dirname, '..', '..');
  const shell = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'MobileShell.cs'), 'utf8');

  // Desktop starts the tap from its native WindowCreated hook; mobile has no
  // window, so opening the stage page must start it explicitly.
  assert.match(shell, /StartVisualizationStreaming\(\)/);
  assert.match(shell, /OnVisualizationClosed\(\)/);
});

test('playlists support queueing and dynamic mixes', () => {
  const interop = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  assert.match(interop, /queuePlaylist/);
  assert.match(interop, /DynamicRandomMixId/);
  assert.match(interop, /dynamic:random-mix/);
  assert.match(interop, /DynamicMostPlayedId/);
});

test('automatic sign-in opens the in-app YouTube page', () => {
  const app = read('app.js');
  assert.match(app, /signInSupported && data\.autoGrabCookies/);
  assert.match(app, /Opening YouTube sign-in/);
});

test('startup updater stays open while the package installs', () => {
  const app = read('app.js');
  const interop = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  assert.doesNotMatch(app, /setTimeout\(resolve, 2500\)/);
  assert.match(app, /Continue without updating/);
  assert.match(interop, /await packageInstaller\(downloadUrl, progress\)/);
  assert.match(interop, /case "installUpdate":\s*result = await StartUpdate/);
});

test('visualization mode chips are as compact as the request tabs', () => {
  const css = read('visualization.css');
  const viz = css.slice(css.indexOf(':root[data-shell="mobile"] .viz-mode'));
  assert.match(viz, /min-height: 40px/);
  assert.match(viz, /flex-direction: row/);
});

test('playlist icons use the shared Font Awesome picker on both platforms', () => {
  const shared = read('playlisticons.js');
  const desktop = read('musicplayer.html');
  const mobile = read('mobilemusic.html');
  assert.match(shared, /SongRequestPlaylistIcons/);
  assert.match(desktop, /playlisticons\.js/);
  assert.match(desktop, /create-playlist-icon-picker/);
  assert.match(mobile, /playlisticons\.js/);
  assert.match(read('mobilemusic.js'), /mm-playlist-icon-picker/);
});

test('artwork colours are broadcast to every mobile page', () => {
  const theme = read('mobiletheme.js');
  const music = read('mobilemusic.js');
  const requests = read('app.js');
  const page = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Mobile', 'MainPage.cs'), 'utf8');
  assert.match(theme, /SongRequestTheme/);
  assert.match(music, /mobileThemeColors/);
  assert.match(requests, /mobileThemeColors/);
  assert.match(page, /BroadcastThemeColors/);
  assert.match(page, /mobileThemeColors/);
});

test('mobile player shows colour-coded quality and lyrics source in Options', () => {
  const js = read('mobilemusic.js');
  const css = read('mobilemusic.css');
  assert.match(js, /id="mm-options-meta"/);
  assert.match(js, /function setQuality/);
  assert.match(js, /function setLyricsSource/);
  assert.match(css, /\.mm-quality\.is-lossless/);
  assert.match(css, /\.mm-quality\.is-high/);
});

test('mobile seekbar sends a normalized position instead of absolute seconds', () => {
  const js = read('mobilemusic.js');
  assert.match(js, /seekEl\.value \/ 1000/);
  assert.match(js, /send\('seek', \{ position: position \}\)/);
});

test('mobile lyrics view has synchronization and size controls plus landscape layout', () => {
  const html = read('mobilemusic.html');
  const js = read('mobilemusic.js');
  const css = read('mobilemusic.css');

  assert.match(html, /id="mm-lyrics-settings-toggle"/);
  assert.match(js, /id="mm-sync-value"/);
  assert.match(js, /id="mm-font-value"/);
  assert.match(js, /function setLyricsSyncOffset/);
  assert.match(js, /function setLyricsFontScale/);
  assert.match(js, /function toggleLyricsSettings/);

  // The lyrics menu is a bottom sheet like the Options menu, and lyrics mode
  // keeps the chip labels visible.
  assert.match(js, /openSheet\(lyricsSettingsSheetHtml\(\), 'lyrics'\)/);
  assert.match(js, /class="mm-sheet-row"/);
  assert.doesNotMatch(css, /\.mm-player\.is-lyrics \.mm-player-top \.mm-pill-btn > span/);
  assert.match(css, /@media \(orientation: landscape\) and \(max-height: 640px\)/);
  assert.match(css, /grid-template-areas:\s*"top top"\s*"hero lyrics"\s*"bottom lyrics"/);
});

test('mobile music page exposes repeat state and playlist browsing', () => {
  const html = read('mobilemusic.html');
  assert.match(html, /id="mm-repeat"[^>]*aria-pressed="false"/);
  assert.match(html, /id="mm-view-playlist"/);
  assert.match(html, /id="mm-playlist-list"/);
  assert.match(html, /id="mm-playlist-menu"/);
});

test('mobile stylesheets define the active repeat state and playlist rows', () => {
  const css = read('mobilemusic.css');
  assert.match(css, /\.mm-icon-btn\.is-active/);
  assert.match(css, /\.mm-playlist-song/);
  assert.match(css, /\.mm-entry-controls/);
});

test('add-to-playlist menus exclude generated playlists and keep real icons', () => {
  const desktop = read('musicplayer.js');
  const mobile = read('mobilemusic.js');

  assert.match(desktop, /if \(pl\.isDynamic\) continue;/);
  assert.match(mobile, /filter\(function \(list\) \{ return !list\.isDynamic; \}\)/);
  assert.match(mobile, /plIconHtml\(list\.icon\)/);
});

test('mobile output device selection keeps device index zero', () => {
  const js = read('mobilemusic.js');

  assert.doesNotMatch(js, /parseInt\(this\.value, 10\) \|\| -1/);
  assert.match(js, /isNaN\(number\) \? -1 : number/);
});

test('player time displays keep hours for long tracks', () => {
  const player = read('musicplayer.js');
  const presentation = read('presentation.js');

  assert.match(player, /const h = Math\.floor\(total \/ 3600\)/);
  assert.match(player, /if \(h > 0\) return `\$\{h\}/);
  assert.match(presentation, /var h = Math\.floor\(total \/ 3600\)/);
  assert.match(presentation, /if \(h > 0\) return h \+/);
});

test('presentation zoom controls auto-hide on TV/HDMI and return on activity', () => {
  const js = read('presentation.js');
  const css = read('presentation.css');

  assert.match(js, /function wireZoomAutoHide/);
  assert.match(js, /classList\.add\('is-idle'\)/);
  assert.match(css, /#pres-zoom\.is-idle/);
});

test('mobile stage follows the presentation source and sends plain lyrics as lines', () => {
  const root = path.join(__dirname, '..', '..');
  const server = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'Platforms', 'Android', 'Stage', 'StageServer.cs'), 'utf8');

  assert.match(server, /MusicSharePresentation\.BuildNowPlaying/);
  assert.match(server, /MusicSharePresentation\.BuildLyrics/);
  assert.match(server, /plainLyrics = plain/);
});

test('mobile lyrics keep the screen awake only while visible', () => {
  const root = path.join(__dirname, '..', '..');
  const music = read('mobilemusic.js');
  const appHost = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'AppHost.cs'), 'utf8');
  const activity = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'Platforms', 'Android', 'MainActivity.cs'), 'utf8');
  const screenAwake = fs.readFileSync(path.join(root, 'SongRequest.Mobile', 'ScreenAwake.cs'), 'utf8');

  assert.match(music, /setLyricsScreenAwake/);
  assert.match(music, /lyricsOpen && currentTab === 'player'/);
  assert.match(appHost, /ScreenAwake\.SetLyrics/);
  assert.match(activity, /ScreenAwake\.Resume/);
  assert.match(activity, /ScreenAwake\.Suspend/);
  assert.match(screenAwake, /KeepScreenOn/);
  assert.match(screenAwake, /IdleTimerDisabled/);
});

test('visualization frames wait until the native window exists', () => {
  const root = path.join(__dirname, '..', '..');
  const window = fs.readFileSync(path.join(root, 'SongRequestDesktopV2Rewrite', 'NewUiWindow.cs'), 'utf8');

  assert.match(window, /visualizationReady/);
  assert.match(window, /if \(!visualizationReady\) return;/);
  // Photino's WindowHandle throws PlatformNotSupportedException on Linux, which
  // silently dropped every frame; the ready flag alone must gate the send.
  assert.doesNotMatch(window, /visualizationReady \|\| vw\.WindowHandle/);
  // The 30 fps stream starts from WindowCreated, not before the native window exists.
  assert.match(window, /StartVisualizationStreaming/);
});

test('desktop output device menu stays inside the window and scrolls', () => {
  const js = read('musicplayer.js');
  const css = read('musicplayer.css');

  // The menu is repositioned after the real device list replaces the loading
  // placeholder, and its list is capped to the available height.
  assert.match(js, /function positionDeviceMenu/);
  // The menu must leave #player-bar-right so the expanded player cannot hide it.
  assert.match(js, /document\.body\.appendChild\(deviceMenuEl\)/);
  assert.match(js, /renderDeviceMenu\(\(result && result\.devices\) \|\| \[\], deviceSelected\);[\s\S]*?positionDeviceMenu\(\);/);
  assert.match(js, /deviceMenuListEl\.style\.maxHeight/);
  assert.match(css, /#device-menu-list\s*\{[^}]*overflow-y:\s*auto/s);
  assert.match(css, /#device-menu-list\s*\{[^}]*min-height:\s*0/s);
});

test('mobile player defers heavy lists and avoids per-frame gradient repaints', () => {
  const music = read('mobilemusic.js');
  const css = read('mobilemusic.css');

  // Queue and lyrics DOM are only built while their view is visible.
  assert.match(music, /if \(!queueEl\.hidden\) renderQueue\(\)/);
  assert.match(music, /if \(lyricsOpen\) renderLyricsNow\(\)/);
  assert.match(music, /queueDirty/);
  assert.match(music, /lyricsDirty/);

  // Tab switches reuse already-loaded lists instead of re-running requests
  // and rebuilding the DOM (which reset the scroll position).
  assert.match(music, /libKey/);
  assert.match(music, /Date\.now\(\) - libAt/);
  assert.match(music, /Date\.now\(\) - recentAt/);

  // Pressing play answers immediately; the next state tick reconciles.
  assert.match(music, /function togglePlay\(\)/);
  assert.match(music, /now\.playing = !now\.playing/);

  // The ambient player background animates a composited transform instead of
  // repainting a full-screen gradient every frame.
  assert.match(css, /@keyframes mmDrift/);
  assert.match(css, /translate3d/);
  assert.match(css, /prefers-reduced-motion/);
});

test('presentation gradient drift is composited instead of repainting', () => {
  const css = read('presentation.css');
  const js = read('presentation.js');

  assert.match(css, /#pres-player-panel::before/);
  assert.match(css, /@keyframes gradientDrift[\s\S]*translate3d/);
  // The new karaoke painter is told whether playback is running so it can
  // interpolate between the stage's 500 ms polls.
  assert.match(js, /SongRequestKaraoke\.setPlaying/);
  assert.match(js, /SongRequestKaraoke\.update\(presLyrics, currentTime, currentPlaying\)/);
});

test('new launch experience is opt-in and assembles the large logo', () => {
  const app = read('app.js');
  const css = read('styles.css');
  const music = read('mobilemusic.js');
  const requests = read('mobilerequests.html');
  const config = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Core', 'ConfigService.cs'), 'utf8');
  const interop = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');

  assert.match(config, /NewLaunchExperience/);
  assert.match(interop, /newLaunchExperience/);
  assert.match(interop, /defaultMode/);
  assert.match(interop, /SilentAuthAsync/);
  assert.match(interop, /case "silentAuth"/);

  assert.match(app, /data\.newLaunchExperience/);
  assert.match(app, /createLaunchCinematic/);
  assert.match(app, /LargeSR\.png/);
  assert.match(app, /is-assembled/);
  assert.match(app, /send\('silentAuth'\)/);
  // The updater must still intercept before the app takes over, but only after
  // the cinematic has played through.
  assert.match(app, /const animationComplete = delay\(2000\)/);
  assert.match(app, /await animationComplete;[\s\S]*?promptForUpdate/);
  assert.match(app, /promptForUpdate/);
  assert.match(app, /checkForUpdates/);

  assert.match(css, /#startup-cinematic/);
  assert.match(css, /@keyframes cineAssemble/);
  assert.match(css, /prefers-reduced-motion/);

  // The setting is reachable from both launch-oriented pages and the music
  // player's mobile settings sheet.
  assert.match(requests, /id="s-new-launch"/);
  assert.match(music, /id="mm-set-new-launch"/);
  assert.match(music, /newLaunchExperience: !!/);
});

test('mobile tab switches avoid redundant refreshes and warm tab pages', () => {
  const page = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Mobile', 'MainPage.cs'), 'utf8');
  assert.match(page, /var sameFile = string\.Equals\(file, _currentFile/);
  assert.match(page, /if \(!sameFile\)/);
  assert.match(page, /WarmNextTabView/);
  assert.match(page, /ScheduleWarmTabViews/);
  // Warmed pages must stay hidden until selected.
  assert.match(page, /IsVisible = false,/);
});

test('player and stage keep a visible composited colour drift', () => {
  const music = read('mobilemusic.css');
  const stage = read('presentation.css');

  assert.match(music, /@keyframes mmDrift[\s\S]*?rotate/);
  assert.match(music, /#mm-player-bg::after/);
  assert.match(music, /@keyframes mmGlow/);
  assert.match(stage, /#pres-player-panel::after/);
  assert.match(stage, /@keyframes stageGlow/);
  assert.match(stage, /@keyframes gradientDrift[\s\S]*?rotate/);
});

test('presentation and mobile music hide first-paint emptiness', () => {
  const presHtml = read('presentation.html');
  const presJs = read('presentation.js');
  const presCss = read('presentation.css');
  const musicHtml = read('mobilemusic.html');
  const musicJs = read('mobilemusic.js');
  const musicCss = read('mobilemusic.css');

  // The stage/presentation assembles the big logo before revealing content.
  assert.match(presHtml, /id="pres-splash"/);
  assert.match(presJs, /buildPresentationSplash/);
  assert.match(presJs, /finishPresentationSplash/);
  assert.match(presCss, /body\.pres-ready #presentation-root/);
  assert.match(presCss, /@keyframes presSplashAssemble/);
  // Absolute top bar must keep its positioning inside the gradient panel.
  assert.match(presCss, /#pres-player-panel > \*:not\(#pres-top-bar\)/);

  // The music page continues the launch into Home/Library with a boot veil and
  // library skeletons, instead of showing an empty list.
  assert.match(musicHtml, /id="mm-boot"/);
  assert.match(musicJs, /showBoot/);
  assert.match(musicJs, /markBootReady/);
  // Rendering content must unlock the veil even if the first mobileTab message
  // was lost before the page registered its handler.
  assert.match(musicJs, /function markBootReady\(\)[\s\S]*?bootShown = true/);
  assert.match(musicJs, /4500/);
  assert.match(musicJs, /skeletonRows/);
  assert.match(musicCss, /@keyframes mmBootLogo/);
  assert.match(musicCss, /mm-skeleton/);
});

test('launch splash does not flash the classic logo and lyrics prefetch current track', () => {
  const app = read('app.js');
  const requests = read('mobilerequests.html');
  const interop = fs.readFileSync(
    path.join(__dirname, '..', '..', 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');

  assert.match(requests, /sr-boot/);
  assert.match(app, /classList\.remove\('sr-boot'\)/);
  assert.match(app, /classList\.add\('sr-boot'\)|sr-boot/);

  // Current and next lyrics are warmed, and the karaoke payload is cached so
  // the first frame of a song can show lyrics immediately.
  assert.match(interop, /mp\.Queue\.Take\(2\)/);
  assert.match(interop, /_karaokePayloadCache/);
  assert.match(interop, /BuildKaraokePayload\(song, result\.ParseSyncedLines\(\)\)/);
});

test('presentation keeps its zoom transform and scrolls only the lyrics viewport', () => {
  const css = read('presentation.css');
  const js = read('presentation.js');

  // The splash fade must not replace the zoom transform (that left black bars
  // at zoom levels above 100%).
  assert.match(css, /#presentation-root \{ opacity: 0; transition: opacity/);
  assert.doesNotMatch(css, /body\.pres-ready #presentation-root \{ opacity: 1; transform: none; \}/);

  // Long songs used to call scrollIntoView(), which also scrolled the clipped
  // page/root and visibly lifted the whole left panel. Scrolling now goes
  // through the shared lyrics viewport helper.
  assert.doesNotMatch(js, /newActive\.scrollIntoView/);
  assert.match(js, /SongRequestKaraoke\.scrollToElement\(presLyrics, active, false\)/);
});

test('presentation gradient drift matches the expanded music player', () => {
  const presentation = read('presentation.css');
  const player = read('musicplayer.css');

  function block(source, marker) {
    const start = source.indexOf(marker);
    assert.notEqual(start, -1, `missing ${marker}`);
    const open = source.indexOf('{', start);
    let depth = 0;
    for (let i = open; i < source.length; i++) {
      if (source[i] === '{') depth++;
      else if (source[i] === '}') {
        depth--;
        if (depth === 0) return source.slice(open, i + 1);
      }
    }
    return '';
  }

  assert.match(presentation,
    /#pres-player-panel::before\s*\{[^}]*background-size:\s*400% 400%[^}]*animation:\s*gradientDrift 12s ease infinite/s);
  const presentationDrift = block(presentation, '@keyframes gradientDrift');
  assert.match(presentationDrift, /0%\s*\{\s*background-position:\s*0% 50%/);
  assert.match(presentationDrift, /100%\s*\{\s*background-position:\s*0% 50%/);
  // The old presentation drift moved a static gradient with transform, which
  // looked frozen next to the music player's moving colour field.
  assert.doesNotMatch(presentationDrift, /transform:/);
  assert.match(block(player, '@keyframes gradientDrift'), /background-position:/);
});

test('presentation keeps queue artwork and ticks without the music player window', () => {
  const root = path.join(__dirname, '..', '..');
  const interop = fs.readFileSync(path.join(root, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');

  function body(signature) {
    const start = interop.indexOf(signature);
    assert.notEqual(start, -1, `missing ${signature}`);
    const open = interop.indexOf('{', start);
    let depth = 0;
    for (let i = open; i < interop.length; i++) {
      if (interop[i] === '{') depth++;
      else if (interop[i] === '}') {
        depth--;
        if (depth === 0) return interop.slice(open, i + 1);
      }
    }
    return '';
  }

  // Library artwork was ignored here (GetFastThumbnailForSongPath got null),
  // so the presentation queue showed placeholders while the music player had
  // the same thumbnails.
  const queue = body('private void SendPresentationQueueUpdate()');
  assert.match(queue, /BuildLibraryLookupByPath\(\)/);
  assert.match(queue, /GetFastThumbnailForSongPath\(song\.songPath, lib\)/);
  assert.match(queue, /ScheduleQueueThumbnailRefresh\(\)/);

  // Position ticks used to stop at "music player window is closed", leaving
  // the presentation karaoke clock to advance only on sparse state updates.
  const tick = body('private void OnNowPlayingTick');
  assert.match(tick, /PresentationSendMessage/);
  assert.match(tick, /mpSend == null && presSend == null/);
  assert.match(tick, /if \(mpSend != null\) mpSend\(json\)/);

  const lyrics = body('private async Task FetchAndSendLyricsForSongAsync');
  assert.match(lyrics, /mpSend == null && presSend == null/);
  assert.match(lyrics, /if \(mpSend != null\) SendLyricsResult/);

  const state = body('private void SendPresentationCurrentState()');
  assert.match(state, /\["currentTime"\] = currentTime/);

  const thumbs = body('private void SendQueueThumbnailUpdate()');
  assert.match(thumbs, /mpSend == null && presSend == null/);
  assert.match(thumbs, /SendPresentationQueueUpdate\(\)/);

  const css = read('presentation.css');
  assert.match(css, /will-change: clip-path/);
  assert.doesNotMatch(css, /#presentation-lyrics\s*\{[^}]*scroll-behavior:\s*smooth/s);
});

test('music player control icons stay stable during frequent state updates', () => {
  const js = read('musicplayer.js');

  // Replacing the <i> child while the pointer is down drops the click between
  // mousedown and mouseup. The play/repeat sync must update the existing icon.
  assert.match(js, /function setPlayIcon/);
  assert.match(js, /icon\.className = className/);
  assert.doesNotMatch(js, /btn\.innerHTML = playing \?/);
  assert.match(js, /if \(repeatEnabled === on/);
  assert.doesNotMatch(js, /btn\.innerHTML = on \?/);
});

test('reopening the presentation window resumes the live data channel', () => {
  const window = fs.readFileSync(
    path.join(__dirname, '..', '..', 'SongRequestDesktopV2Rewrite', 'NewUiWindow.cs'), 'utf8');

  // Closing the sub-window sets the guard; the reopen branch must clear it
  // before restoring PresentationSendMessage or every live update is dropped.
  const reopen = window.indexOf('if (_presentationWindow != null)');
  const clear = window.indexOf('_presentationClosing = false;', reopen);
  const restore = window.indexOf('PresentationSendMessage = _presentationSend;', reopen);
  assert.ok(reopen >= 0 && clear > reopen && restore > clear,
    'reopen must clear _presentationClosing before restoring the send channel');
});

test('album search, home rows and detail views are wired on desktop and mobile', () => {
  const root = path.join(__dirname, '..', '..');
  const desktopHtml = read('musicplayer.html');
  const desktopJs = read('musicplayer.js');
  const desktopCss = read('musicplayer.css');
  const mobileHtml = read('mobilemusic.html');
  const mobileJs = read('mobilemusic.js');
  const mobileCss = read('mobilemusic.css');
  const interop = fs.readFileSync(path.join(root, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  const catalog = fs.readFileSync(path.join(root, 'SongRequest.Core', 'Integration', 'CommandCatalog.cs'), 'utf8');

  for (const id of ['home-row-albums', 'home-row-album-recommended', 'view-album-detail',
    'album-detail-title', 'album-detail-tracks', 'album-detail-play']) {
    assert.ok(desktopHtml.includes(`id="${id}"`), `missing desktop album element #${id}`);
  }
  assert.match(desktopHtml, /data-action="goToAlbum"/);
  assert.match(desktopJs, /function albumCardHtml/);
  assert.match(desktopJs, /function openAlbumDetail/);
  assert.match(desktopJs, /search-section-title/);
  assert.match(desktopJs, /feed\.recommendedAlbums/);
  assert.match(desktopJs, /hostSend\('playAlbum'/);
  assert.match(desktopCss, /\.album-track\.is-missing/);

  for (const id of ['mm-row-albums', 'mm-row-album-recommended', 'mm-view-album',
    'mm-album-title', 'mm-album-list', 'mm-album-play']) {
    assert.ok(mobileHtml.includes(`id="${id}"`), `missing mobile album element #${id}`);
  }
  assert.match(mobileJs, /function openAlbum/);
  assert.match(mobileJs, /function albumTrackRow/);
  assert.match(mobileJs, /data-song-action="goToAlbum"/);
  // YouTube search mode keeps the flat provider list; the mixed library
  // sections only render for a library search.
  assert.match(mobileJs, /if \(youtubeSearchMode\) \{\s*searchYoutubeFor\(query\);\s*return;/);
  assert.match(mobileJs, /searchSectionHeader\('fa-compact-disc', 'Albums'/);
  assert.match(mobileCss, /\.mm-song\.is-missing/);

  assert.match(interop, /case "getAlbum":/);
  assert.match(interop, /case "playAlbum":/);
  assert.match(interop, /recommendedAlbums/);
  assert.match(catalog, /Add\("getAlbum"/);
  assert.match(catalog, /Add\("playAlbum"/);
});

test('artist search, home rows and detail views are wired on desktop and mobile', () => {
  const root = path.join(__dirname, '..', '..');
  const desktopHtml = read('musicplayer.html');
  const desktopJs = read('musicplayer.js');
  const desktopCss = read('musicplayer.css');
  const mobileHtml = read('mobilemusic.html');
  const mobileJs = read('mobilemusic.js');
  const mobileCss = read('mobilemusic.css');
  const interop = fs.readFileSync(path.join(root, 'SongRequest.Core', 'YoutubeFormInterop.cs'), 'utf8');
  const catalog = fs.readFileSync(path.join(root, 'SongRequest.Core', 'Integration', 'CommandCatalog.cs'), 'utf8');

  for (const id of ['home-row-artists', 'home-row-artist-recommended', 'view-artist-detail',
    'artist-detail-title', 'artist-detail-albums', 'artist-detail-tracks', 'artist-detail-play']) {
    assert.ok(desktopHtml.includes(`id="${id}"`), `missing desktop artist element #${id}`);
  }
  assert.match(desktopHtml, /data-action="goToArtist"/);
  assert.match(desktopJs, /function artistCardHtml/);
  assert.match(desktopJs, /function openArtistDetail/);
  assert.match(desktopJs, /feed\.recommendedArtists/);
  assert.match(desktopJs, /hostSend\('playArtist'/);
  assert.match(desktopJs, /data-missingalbum/);
  assert.match(desktopCss, /\.artist-detail-art/);
  assert.match(desktopCss, /\.home-album-card\.is-missing/);

  for (const id of ['mm-row-artists', 'mm-row-artist-recommended', 'mm-view-artist',
    'mm-artist-title', 'mm-artist-albums', 'mm-artist-tracks', 'mm-artist-play']) {
    assert.ok(mobileHtml.includes(`id="${id}"`), `missing mobile artist element #${id}`);
  }
  assert.match(mobileJs, /function openArtist/);
  assert.match(mobileJs, /function artistTrackRow/);
  assert.match(mobileJs, /data-song-action="goToArtist"/);
  assert.match(mobileJs, /searchSectionHeader\('fa-user-music', 'Artists'/);
  assert.match(mobileJs, /data-missing-album/);
  assert.match(mobileCss, /\.mm-artist-art/);
  assert.match(mobileCss, /\.mm-album-card\.is-missing/);

  assert.match(interop, /case "getArtist":/);
  assert.match(interop, /case "playArtist":/);
  assert.match(interop, /recommendedArtists/);
  assert.match(catalog, /Add\("getArtist"/);
  assert.match(catalog, /Add\("playArtist"/);
});

test('mobile song-request settings tolerate desktop-only controls', () => {
  const js = read('app.js');
  const mobile = read('mobilerequests.html');

  // The mobile Settings page deliberately leaves out AI voice separation,
  // karaoke and library-analysis cards. The shared loader/saver must not touch
  // those ids blindly or opening Settings throws before anything loads.
  for (const id of ['s-auto-analyze', 's-karaoke-mode', 's-play-karaoke',
    's-ai-vocal-removal', 's-ai-vocal-model', 's-library-auto-analyze-add',
    's-library-auto-analyze-version']) {
    assert.ok(!mobile.includes(`id="${id}"`), `mobile markup unexpectedly has #${id}`);
  }

  assert.match(js, /setSettingsChecked\('s-auto-analyze'/);
  assert.match(js, /setSettingsChecked\('s-library-auto-analyze-add'/);
  assert.match(js, /const autoAnalyzeToggle = settingsElement\('s-auto-analyze'\);\s*if \(autoAnalyzeToggle\)/);
  assert.match(js, /const karaokeToggle = settingsElement\('s-karaoke-mode'\);\s*if \(karaokeToggle\)/);
  assert.match(js, /const aiModelSelect = settingsElement\('s-ai-vocal-model'\);\s*if \(aiModelSelect\)/);
  assert.match(js, /if \(aiToggle\) \{\s*settings\.enhancedVocalRemoval/);
});

test('mobile player is opened from the mini player and dismissed by swiping down', () => {
  const js = read('mobilemusic.js');
  const html = read('mobilemusic.html');
  const host = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Mobile', 'AppHost.cs'), 'utf8');

  assert.match(html, /id="mm-player-grabber"/);
  assert.match(js, /send\('mobileClosePlayer'\)/);
  assert.match(js, /playerView\.addEventListener\('touchstart'/);
  assert.match(js, /lyricsOpen \|\| event\.touches\.length !== 1/);
  assert.match(host, /case "mobileClosePlayer"/);
});

test('mobile player settings shows lyrics, karaoke, analysis and quality badges', () => {
  const js = read('mobilemusic.js');
  const html = read('mobilemusic.html');

  assert.match(html, /id="mm-settings-badges"/);
  assert.match(js, /function settingsBadgesHtml/);
  assert.match(js, /now\.karaokeReady/);
  assert.match(js, /now\.analysis/);
  assert.match(js, /qualityBadgeHtml/);
  assert.match(js, /renderSettingsBadges\(\)/);
});

test('mobile autoplay suggestions have their own queue section and actions', () => {
  const js = read('mobilemusic.js');
  assert.match(js, /var autoplayQueue = \[\]/);
  assert.match(js, /'<div class="mm-row mm-autoplay-head"/);
  assert.match(js, /removeAutoplayItem/);
  assert.match(js, /moveAutoplayItem/);
  assert.match(js, /playAutoplayItem/);
  assert.match(js, /queueAutoplayItem/);
});

test('home search results are not double-wired (playing a search result once)', () => {
  const js = read('mobilemusic.js');
  assert.doesNotMatch(js, /bindTapList\(homeResults/);
  assert.match(js, /bindTapList\(\$\('mm-home-scroll'\)/);
});

test('player artwork uses a stable square frame on desktop and mobile', () => {
  const desktop = read('musicplayer.css');
  const mobile = read('mobilemusic.css');

  assert.match(desktop, /#expanded-artwork \{[\s\S]*?width: 160px;[\s\S]*?height: 160px;[\s\S]*?aspect-ratio: 1 \/ 1/);
  assert.match(desktop, /#expanded-artwork img \{[\s\S]*?object-fit: cover/);
  assert.match(desktop, /#player-bar-thumb \{[\s\S]*?width: 48px; height: 48px/);
  assert.match(mobile, /#mm-art \{ width: 100%; height: 100%; object-fit: cover; \}/);
});

test('mobile library opens with an overview and keeps all three list chips', () => {
  const html = read('mobilemusic.html');
  const js = read('mobilemusic.js');

  assert.match(html, /data-lib="overview"/);
  assert.match(html, /id="mm-lib-overview"/);
  assert.match(html, /data-lib="songs"/);
  assert.match(html, /data-lib="recent"/);
  assert.match(html, /data-lib="playlists"/);
  assert.match(js, /function renderLibraryOverview/);
  assert.match(js, /overviewPlaylists/);
  assert.match(js, /overviewRecent/);
  assert.match(js, /mode: 'overview'/);
});

test('album and artist detail views show a loading state', () => {
  const html = read('mobilemusic.html');
  const js = read('mobilemusic.js');
  const css = read('mobilemusic.css');

  assert.match(html, /id="mm-album-loading"/);
  assert.match(html, /id="mm-artist-loading"/);
  assert.match(js, /function setDetailLoading/);
  assert.match(js, /setDetailLoading\('album', true\)/);
  assert.match(js, /setDetailLoading\('artist', true\)/);
  assert.match(css, /\.mm-detail-loading/);
});

test('lyric highlighting uses karaoke line ends instead of waiting for the next cue', () => {
  const desktop = read('musicplayer.js');
  const mobile = read('mobilemusic.js');
  const presentation = read('presentation.js');
  const karaoke = read('karaoke.js');

  for (const js of [desktop, mobile, presentation]) {
    assert.match(js, /buildTimeline/);
    assert.match(js, /lineIndexAt\(lyricTimeline/);
  }
  assert.match(karaoke, /function lineIndexAt/);
  assert.match(karaoke, /time <= lineEndAt\(lines, found\) \+ tol/);
  assert.match(karaoke, /line\.end != null && isFinite\(line\.end\)/);
  assert.match(karaoke, /time <= lineEndAt\(lines, found\) \+ tol/);
});

test('native mini player matches the music-page mini player and has next control', () => {
  const page = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Mobile', 'MainPage.cs'), 'utf8');
  const host = fs.readFileSync(path.join(__dirname, '..', '..', 'SongRequest.Mobile', 'AppHost.cs'), 'utf8');

  assert.match(page, /_miniNext/);
  assert.match(page, /HeightRequest = 60/);
  assert.match(page, /FontSize = 14/);
  assert.match(page, /MiniNextTapped/);
  assert.match(host, /MiniNextTapped/);
});
