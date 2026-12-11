// ListenTogether (beta) panel: machine identity, friends, lobby lifecycle,
// member roles and granular permissions.
//
// This module owns only the desktop panel and host-bridge calls. Queue and audio
// UI live in their own modules in later milestones; the feature is inert until
// the Player Settings beta flag is enabled.
(function () {
  'use strict';

  var modal = document.getElementById('listen-together-modal');
  var openBtn = document.getElementById('btn-listen-together');
  if (!modal || !openBtn || !window.SongRequestHost) return;

  var els = {
    close: document.getElementById('lt-close'),
    disabled: document.getElementById('lt-disabled'),
    content: document.getElementById('lt-content'),
    enable: document.getElementById('lt-enable'),
    avatar: document.getElementById('lt-avatar'),
    name: document.getElementById('lt-name'),
    code: document.getElementById('lt-code'),
    copy: document.getElementById('lt-copy-code'),
    edit: document.getElementById('lt-edit-profile'),
    editor: document.getElementById('lt-profile-editor'),
    nameInput: document.getElementById('lt-name-input'),
    avatarInput: document.getElementById('lt-avatar-input'),
    save: document.getElementById('lt-profile-save'),
    cancel: document.getElementById('lt-profile-cancel'),
    status: document.getElementById('lt-status'),
    tabLobby: document.getElementById('lt-tab-lobby'),
    tabQueue: document.getElementById('lt-tab-queue'),
    tabFriends: document.getElementById('lt-tab-friends'),
    lobbyView: document.getElementById('lt-lobby-view'),
    queueView: document.getElementById('lt-queue-view'),
    friendsView: document.getElementById('lt-friends-view'),
    lobbyNone: document.getElementById('lt-lobby-none'),
    lobbyActive: document.getElementById('lt-lobby-active'),
    lobbyName: document.getElementById('lt-lobby-name'),
    lobbyQuality: document.getElementById('lt-lobby-quality'),
    lobbyMax: document.getElementById('lt-lobby-max'),
    lobbyCreate: document.getElementById('lt-lobby-create'),
    lobbyCode: document.getElementById('lt-lobby-code'),
    lobbyJoin: document.getElementById('lt-lobby-join'),
    lobbyNameLabel: document.getElementById('lt-lobby-name-label'),
    lobbyCodeLabel: document.getElementById('lt-lobby-code-label'),
    lobbyCopy: document.getElementById('lt-lobby-copy'),
    lobbySettingsToggle: document.getElementById('lt-lobby-settings-toggle'),
    lobbyLeave: document.getElementById('lt-lobby-leave'),
    lobbyEnd: document.getElementById('lt-lobby-end'),
    lobbySettings: document.getElementById('lt-lobby-settings'),
    lobbyNameInput: document.getElementById('lt-lobby-name-input'),
    lobbyQualityInput: document.getElementById('lt-lobby-quality-input'),
    lobbyMaxInput: document.getElementById('lt-lobby-max-input'),
    lobbySettingsSave: document.getElementById('lt-lobby-settings-save'),
    lobbySettingsCancel: document.getElementById('lt-lobby-settings-cancel'),
    relayStart: document.getElementById('lt-relay-start'),
    relayStop: document.getElementById('lt-relay-stop'),
    listenStart: document.getElementById('lt-listen-start'),
    listenStop: document.getElementById('lt-listen-stop'),
    listenerVolume: document.getElementById('lt-listener-volume'),
    relayStatus: document.getElementById('lt-relay-status'),
    memberCount: document.getElementById('lt-member-count'),
    members: document.getElementById('lt-members-list'),
    inviteWrap: document.getElementById('lt-invite-wrap'),
    inviteFriend: document.getElementById('lt-invite-friend'),
    inviteSend: document.getElementById('lt-invite-send'),
    permissionPanel: document.getElementById('lt-permission-panel'),
    permissionTitle: document.getElementById('lt-permission-title'),
    permissionList: document.getElementById('lt-permission-list'),
    permissionClose: document.getElementById('lt-permission-close'),
    searchInput: document.getElementById('lt-search-input'),
    search: document.getElementById('lt-search'),
    searchResults: document.getElementById('lt-search-results'),
    queueCount: document.getElementById('lt-queue-count'),
    queueList: document.getElementById('lt-queue-list'),
    queueClear: document.getElementById('lt-queue-clear'),
    activityList: document.getElementById('lt-activity-list'),
    activityCount: document.getElementById('lt-activity-count'),
    invitesWrap: document.getElementById('lt-invites-wrap'),
    inviteCount: document.getElementById('lt-invite-count'),
    invites: document.getElementById('lt-invites-list'),
    friendCount: document.getElementById('lt-friend-count'),
    friends: document.getElementById('lt-friends-list'),
    requestsWrap: document.getElementById('lt-requests-wrap'),
    requestCount: document.getElementById('lt-request-count'),
    requests: document.getElementById('lt-requests-list'),
    friendCode: document.getElementById('lt-friend-code-input'),
    addFriend: document.getElementById('lt-add-friend'),
  };

  var CAPABILITIES = [
    ['lobby.settings', 'Lobby settings'],
    ['lobby.invite', 'Invite friends'],
    ['lobby.kick', 'Remove members'],
    ['lobby.ban', 'Ban members'],
    ['lobby.end', 'End lobby'],
    ['member.role', 'Change roles'],
    ['queue.add', 'Add to queue'],
    ['queue.removeOwn', 'Remove own songs'],
    ['queue.removeAny', 'Remove any song'],
    ['queue.reorder', 'Reorder queue'],
    ['queue.clear', 'Clear queue'],
    ['playback.playPause', 'Play / pause'],
    ['playback.skip', 'Skip track'],
    ['playback.seek', 'Seek'],
    ['playback.repeat', 'Repeat'],
    ['playback.volume', 'Volume'],
    ['library.browse', 'Browse libraries'],
    ['library.queue', 'Queue from library'],
  ];

  var ROLE_LABELS = {
    owner: 'Host',
    cohost: 'Co-host',
    moderator: 'Moderator',
    member: 'Member',
    guest: 'Guest',
    listener: 'Listener',
  };

  var QUALITY_OPTIONS = [192, 256, 320, 510];

  var pending = {};
  var requestId = 0;
  var state = null;
  var avatarDataUrl = null;
  var permissionTarget = null;
  var inviteTimer = null;
  var searchResults = [];
  var publishedLobbyId = null;
  var lastActivityId = null;
  var lastRenderKey = '';

  function esc(value) {
    return String(value == null ? '' : value)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
  }

  function request(method, params, timeoutMs) {
    return new Promise(function (resolve, reject) {
      var id = 'lt-' + (++requestId);
      var timer = setTimeout(function () {
        delete pending[id];
        reject(new Error('Request timeout: ' + method));
      }, timeoutMs || 20000);
      pending[id] = { resolve: resolve, reject: reject, timer: timer };
      var message = { type: 'request', id: id, method: method };
      if (params) for (var key in params) message[key] = params[key];
      if (!SongRequestHost.sendToHost(JSON.stringify(message))) {
        clearTimeout(timer);
        delete pending[id];
        reject(new Error('No host channel'));
      }
    });
  }

  function setStatus(text, isError) {
    if (!els.status) return;
    els.status.textContent = text || '';
    els.status.style.color = isError ? '#e77' : '#7f7f7f';
  }

  function avatarHtml(url) {
    return url ? '<img src="' + esc(url) + '" alt="">' : '<i class="fas fa-desktop"></i>';
  }

  function has(capability) {
    return !!state && (state.capabilities || []).indexOf(capability) >= 0;
  }

  function roleLabel(role) {
    return ROLE_LABELS[String(role || '').toLowerCase()] || 'Member';
  }

  function applyResult(result) {
    if (!result) return;
    if (result.state) render(result.state);
    else if (result.enabled !== undefined || result.lobby !== undefined) render(result);
  }

  function fillSelect(select, values, selected) {
    if (!select) return;
    select.innerHTML = values.map(function (value) {
      return '<option value="' + esc(value) + '"' +
        (String(value) === String(selected) ? ' selected' : '') + '>' +
        esc(value) + '</option>';
    }).join('');
  }

  function initSelects() {
    fillSelect(els.lobbyQuality, QUALITY_OPTIONS, 320);
    fillSelect(els.lobbyQualityInput, QUALITY_OPTIONS, 320);
    var members = [2, 3, 4, 5, 6, 7, 8];
    fillSelect(els.lobbyMax, members, 8);
    fillSelect(els.lobbyMaxInput, members, 8);
  }

  function setTab(name) {
    var lobby = name === 'lobby';
    var queue = name === 'queue';
    var friends = name === 'friends';
    els.lobbyView.hidden = !lobby;
    els.queueView.hidden = !queue;
    els.friendsView.hidden = !friends;
    els.tabLobby.classList.toggle('is-active', lobby);
    els.tabQueue.classList.toggle('is-active', queue);
    els.tabFriends.classList.toggle('is-active', friends);
  }

  function render(next) {
    if (next && next.error) {
      setStatus(next.error, true);
      return;
    }
    if (next && next.state) next = next.state;
    // Command errors are objects such as {error: "..."}; never replace the
    // full client state with one, or a transient registration failure makes the
    // panel look disabled even though the local beta flag is on.
    if (next && next.enabled === undefined && next.lobby === undefined) return;
    if (next) state = next;
    if (!state) return;
    var renderKey = JSON.stringify({
      enabled: state.enabled,
      connection: state.connection,
      lobby: state.lobby && {
        id: state.lobby.id, version: state.lobby.version, name: state.lobby.name,
        code: state.lobby.code, isPlaying: state.lobby.isPlaying,
        current: state.lobby.current && state.lobby.current.id,
        queue: (state.lobby.queue || []).map(function (item) { return item.id + ':' + item.title; }),
        members: (state.lobby.members || []).map(function (member) {
          return member.machineId + ':' + member.role + ':' + member.online;
        }),
      },
      friends: (state.friends || []).map(function (friend) { return friend.id + ':' + friend.online; }),
      requests: (state.requests || []).map(function (request) { return request.id; }),
      invites: (state.invites || []).map(function (invite) { return invite.id; }),
      activity: (state.activity || []).slice(0, 1).map(function (item) { return item.id; }),
      relay: state.isRelayLive,
      listening: state.isListening,
    });
    if (renderKey === lastRenderKey && modal.style.display === 'flex') return;
    lastRenderKey = renderKey;
    var enabled = !!state.enabled;
    // Keep the entry point discoverable even while the beta is off; opening it
    // shows the explicit enable button and makes no backend calls until the user
    // opts in. The admin toggle is server-side only.
    openBtn.style.display = '';
    els.disabled.hidden = enabled;
    els.content.hidden = !enabled;
    if (!enabled) return;

    renderIdentity();
    renderFriends();
    renderInvites();
    renderLobby();
    renderQueue();
    renderActivity();
    if (state.error) setStatus(state.error, true);
    else if (String(state.connection || '').toLowerCase() === 'error')
      setStatus('Reconnecting…', true);
  }

  function renderIdentity() {
    var self = state.self || {};
    els.name.textContent = self.machineName || 'This machine';
    els.code.textContent = self.friendCode || '--------';
    els.avatar.innerHTML = avatarHtml(self.avatarUrl);
    els.nameInput.value = self.machineName || '';
  }

  function renderFriends() {
    var friends = state.friends || [];
    els.friendCount.textContent = friends.length + (friends.length === 1 ? ' friend' : ' friends');
    els.friends.innerHTML = friends.length ? friends.map(function (friend) {
      return '<div class="lt-row">' +
        '<div class="lt-row-avatar">' + avatarHtml(friend.avatarUrl) + '</div>' +
        '<div class="lt-row-info"><div class="lt-row-name">' + esc(friend.machineName) + '</div>' +
        '<div class="lt-row-sub">' + (friend.online ? 'Online' : 'Offline') + '</div></div>' +
        '<div class="lt-row-actions">' +
        '<button data-friend-remove="' + esc(friend.id) + '" title="Remove friend"><i class="fas fa-user-minus"></i></button>' +
        '<button data-friend-block="' + esc(friend.id) + '" title="Block"><i class="fas fa-ban"></i></button>' +
        '</div></div>';
    }).join('') : '<div class="lt-muted">No friends yet. Share your friend code or add someone below.</div>';

    var requests = state.requests || [];
    els.requestsWrap.hidden = requests.length === 0;
    els.requestCount.textContent = requests.length ? String(requests.length) : '';
    els.requests.innerHTML = requests.map(function (req) {
      return '<div class="lt-row">' +
        '<div class="lt-row-avatar"><i class="fas fa-envelope"></i></div>' +
        '<div class="lt-row-info"><div class="lt-row-name">' + esc(req.fromName || 'Machine') + '</div>' +
        '<div class="lt-row-sub">' + esc(req.message || 'wants to be friends') + '</div></div>' +
        '<div class="lt-row-actions"><button data-request-accept="' + esc(req.id) + '" title="Accept"><i class="fas fa-check"></i></button></div>' +
        '</div>';
    }).join('');
  }

  function renderInvites() {
    var invites = state.invites || [];
    els.invitesWrap.hidden = invites.length === 0;
    els.inviteCount.textContent = invites.length ? String(invites.length) : '';
    els.invites.innerHTML = invites.map(function (invite) {
      return '<div class="lt-row">' +
        '<div class="lt-row-avatar"><i class="fas fa-envelope-open-text"></i></div>' +
        '<div class="lt-row-info"><div class="lt-row-name">' + esc(invite.lobbyName || 'Lobby') + '</div>' +
        '<div class="lt-row-sub">From ' + esc(invite.fromName || 'a friend') + ' · code ' + esc(invite.lobbyCode) + '</div></div>' +
        '<div class="lt-row-actions">' +
        '<button data-invite-join="' + esc(invite.lobbyCode) + '" title="Join"><i class="fas fa-right-to-bracket"></i></button>' +
        '<button data-invite-dismiss="' + esc(invite.id) + '" title="Dismiss"><i class="fas fa-xmark"></i></button>' +
        '</div></div>';
    }).join('');
  }

  function renderLobby() {
    var lobby = state.lobby;
    els.lobbyNone.hidden = !!lobby;
    els.lobbyActive.hidden = !lobby;
    if (!lobby) {
      els.permissionPanel.hidden = true;
      permissionTarget = null;
      return;
    }

    els.lobbyNameLabel.textContent = lobby.name || 'Lobby';
    els.lobbyCodeLabel.textContent = lobby.code || '------';
    els.lobbyNameInput.value = lobby.name || '';
    els.lobbyQualityInput.value = String(lobby.qualityKbps || 320);
    els.lobbyMaxInput.value = String(lobby.maxMembers || 8);

    var canSettings = has('lobby.settings');
    var isHost = lobby.hostMachineId === (state.self && state.self.machineId);
    els.lobbySettingsToggle.hidden = !canSettings;
    els.lobbyEnd.hidden = String(state.myRole || '').toLowerCase() !== 'owner';
    els.lobbyLeave.textContent = els.lobbyEnd.hidden ? 'Leave' : 'Leave / end';

    els.relayStart.hidden = !isHost || !!state.isRelayLive;
    els.relayStop.hidden = !isHost || !state.isRelayLive;
    els.listenStart.hidden = isHost || !!state.isListening;
    els.listenStop.hidden = isHost || !state.isListening;
    els.listenerVolume.hidden = isHost;
    els.listenerVolume.value = String(Math.round((state.listenerVolume == null ? 1 : state.listenerVolume) * 100));
    els.relayStatus.textContent = state.relayError
      ? state.relayError
      : state.isRelayLive
        ? 'Streaming live'
        : state.isListening ? 'Listening to host' : '';

    var members = lobby.members || [];
    els.memberCount.textContent = members.length + ' / ' + (lobby.maxMembers || 8);
    var canRoles = has('member.role');
    var canKick = has('lobby.kick');
    var canPermissions = canSettings;
    els.members.innerHTML = members.map(function (member) {
      var role = String(member.role || 'member').toLowerCase();
      var roleControl = roleLabel(role);
      if (canRoles && !member.isHost) {
        roleControl = '<select class="lt-member-select" data-member-role="' + esc(member.machineId) + '">' +
          ['cohost', 'moderator', 'member', 'guest', 'listener'].map(function (value) {
            return '<option value="' + value + '"' + (value === role ? ' selected' : '') + '>' +
              roleLabel(value) + '</option>';
          }).join('') + '</select>';
      } else {
        roleControl = '<span class="lt-role' + (member.isHost ? ' is-host' : '') + '">' +
          esc(roleLabel(role)) + '</span>';
      }
      var actions = '';
      if (canPermissions && !member.isHost) {
        actions += '<button data-member-permissions="' + esc(member.machineId) + '" title="Permissions"><i class="fas fa-shield-halved"></i></button>';
      }
      if (canKick && !member.isHost) {
        actions += '<button data-member-kick="' + esc(member.machineId) + '" title="Remove from lobby"><i class="fas fa-user-minus"></i></button>';
      }
      return '<div class="lt-row">' +
        '<div class="lt-row-avatar">' + avatarHtml(member.avatarUrl) + '</div>' +
        '<div class="lt-row-info"><div class="lt-row-name">' + esc(member.machineName) +
        (member.isHost ? ' <i class="fas fa-crown" style="color:#8ab4f8;font-size:10px"></i>' : '') +
        '</div><div class="lt-row-sub"><span class="lt-presence' +
        (member.online ? ' is-online' : '') + '"></span>' +
        (member.online ? 'Online' : 'Offline') + '</div></div>' +
        '<div class="lt-row-actions">' + roleControl + actions + '</div></div>';
    }).join('');

    var memberIds = members.map(function (member) { return member.machineId; });
    var candidates = (state.friends || []).filter(function (friend) {
      return memberIds.indexOf(friend.id) < 0;
    });
    els.inviteWrap.hidden = !has('lobby.invite') || candidates.length === 0;
    els.inviteFriend.innerHTML = candidates.map(function (friend) {
      return '<option value="' + esc(friend.id) + '">' + esc(friend.machineName) + '</option>';
    }).join('');

    if (permissionTarget) {
      var target = members.filter(function (member) {
        return member.machineId === permissionTarget;
      })[0];
      if (target) renderPermissions(target);
      else {
        permissionTarget = null;
        els.permissionPanel.hidden = true;
      }
    }
  }

  function renderQueue() {
    var lobby = state.lobby;
    var items = (lobby && lobby.queue) || [];
    els.queueCount.textContent = items.length ? String(items.length) : '';
    els.queueClear.hidden = !lobby || !has('queue.clear') || items.length === 0;

    if (!lobby) {
      els.searchResults.innerHTML = '<div class="lt-muted lt-search-empty">Join a lobby to search member libraries.</div>';
      els.queueList.innerHTML = '<div class="lt-muted">No shared queue yet.</div>';
      return;
    }

    els.searchResults.innerHTML = searchResults.length ? searchResults.map(function (result) {
      var song = result.song || {};
      var sources = (result.sources || []).join(', ');
      return '<div class="lt-row">' +
        '<div class="lt-row-avatar"><i class="fas fa-music"></i></div>' +
        '<div class="lt-row-info"><div class="lt-row-name">' + esc(song.title || 'Song') + '</div>' +
        '<div class="lt-row-sub">' + esc(song.artist || 'Unknown') +
        (sources ? ' · <span class="lt-row-source">' + esc(sources) + '</span>' : '') + '</div></div>' +
        '<div class="lt-row-actions">' +
        (has('queue.add') ? '<button class="lt-add-result" data-add-result="' + esc(song.sourceMachineId) + '|' + esc(song.songId) + '">Add</button>' : '') +
        '</div></div>';
    }).join('') : '<div class="lt-muted lt-search-empty">Search titles, artists or albums across the lobby.</div>';

    var myId = state.self && state.self.machineId;
    var canReorder = has('queue.reorder');
    els.queueList.innerHTML = items.length ? items.map(function (item, index) {
      var canRemove = has('queue.removeAny') ||
        (has('queue.removeOwn') && item.addedByMachineId === myId);
      var actions = '';
      if (canReorder && index > 0) {
        actions += '<button data-queue-move="' + esc(item.id) + '|' + (index) + '" title="Move up"><i class="fas fa-arrow-up"></i></button>';
      }
      if (canReorder && index < items.length - 1) {
        actions += '<button data-queue-move="' + esc(item.id) + '|' + (index + 2) + '" title="Move down"><i class="fas fa-arrow-down"></i></button>';
      }
      if (canRemove) {
        actions += '<button data-queue-remove="' + esc(item.id) + '" title="Remove"><i class="fas fa-xmark"></i></button>';
      }
      return '<div class="lt-row">' +
        '<div class="lt-row-avatar"><i class="fas fa-music"></i></div>' +
        '<div class="lt-row-info"><div class="lt-row-name">' + (index + 1) + '. ' + esc(item.title || 'Song') + '</div>' +
        '<div class="lt-row-sub">' + esc(item.artist || 'Unknown') +
        ' · Queued by ' + esc(item.addedByName || 'someone') +
        ' · from ' + esc(item.sourceMachineName || 'a library') + '</div></div>' +
        '<div class="lt-row-actions">' + actions + '</div></div>';
    }).join('') : '<div class="lt-muted">The shared queue is empty. Search above to add a song.</div>';
  }

  function activityText(activity) {
    var actor = activity.actorName || 'A member';
    var target = activity.targetName ? ' · ' + activity.targetName : '';
    switch (activity.action) {
      case 'lobby.create': return actor + ' created the lobby';
      case 'member.join': return actor + ' joined';
      case 'member.leave': return actor + ' left';
      case 'member.timeout': return actor + ' timed out';
      case 'member.role': return actor + ' changed a role' + target;
      case 'member.permission': return actor + ' changed permissions' + target;
      case 'member.kick': return actor + ' removed a member' + target;
      case 'queue.add': return actor + ' queued a song' + target;
      case 'queue.remove': return actor + ' removed a song' + target;
      case 'queue.move': return actor + ' reordered the queue';
      case 'queue.clear': return actor + ' cleared the queue';
      case 'lobby.end': return actor + ' ended the lobby';
      default: return actor + ' ' + (activity.action || 'updated the lobby');
    }
  }

  function renderActivity() {
    var activity = (state && state.activity) || [];
    els.activityCount.textContent = activity.length ? String(activity.length) : '';
    els.activityList.innerHTML = activity.length ? activity.slice(0, 12).map(function (item) {
      var time = item.createdAt ? new Date(item.createdAt).toLocaleTimeString([], {
        hour: '2-digit', minute: '2-digit',
      }) : '';
      return '<div class="lt-activity-row"><i class="fas fa-circle" style="font-size:4px;color:#5b8def"></i>' +
        '<span>' + esc(activityText(item)) + '</span>' +
        (time ? '<span class="lt-activity-time">' + esc(time) + '</span>' : '') + '</div>';
    }).join('') : '<div class="lt-muted">No activity yet.</div>';

    var newest = activity.length ? activity[0] : null;
    if (newest && lastActivityId && newest.id !== lastActivityId &&
        newest.action !== 'lobby.create' && modal.style.display === 'flex') {
      setStatus(activityText(newest));
    }
    lastActivityId = newest ? newest.id : lastActivityId;
  }

  async function ensurePublished() {
    if (!state || !state.enabled || !state.lobby) return;
    if (publishedLobbyId === state.lobby.id) return;
    publishedLobbyId = state.lobby.id;
    try {
      await request('listenTogetherPublishLibrary', { lobbyId: state.lobby.id }, 60000);
    } catch (error) {
      publishedLobbyId = null;
      setStatus(error.message || 'Could not publish the local library.', true);
    }
  }

  function renderPermissions(member) {
    var effective = member.capabilities || [];
    els.permissionTitle.textContent = 'Permissions · ' + (member.machineName || 'member');
    els.permissionList.innerHTML = CAPABILITIES.map(function (entry) {
      return '<label class="lt-permission-row"><span>' + esc(entry[1]) + '</span>' +
        '<input type="checkbox" data-permission="' + esc(entry[0]) + '"' +
        (effective.indexOf(entry[0]) >= 0 ? ' checked' : '') + '></label>';
    }).join('');
    els.permissionPanel.hidden = false;
  }

  async function refresh() {
    try {
      var result = await request('listenTogetherGetState');
      render(result);
      if (!result || !result.enabled) return;
      var registered = await request('listenTogetherEnsureRegistered', {
        machineName: result.self && result.self.machineName,
      }, 30000);
      if (registered && registered.error) {
        setStatus(registered.error, true);
        return;
      }
      var friends = await request('listenTogetherGetFriends');
      if (friends && friends.error) {
        setStatus(friends.error, true);
        return;
      }
      render(friends);
      var invites = await request('listenTogetherGetInvites');
      if (!invites || !invites.error) render(invites);
      if (state && state.lobby && state.lobby.id) {
        try {
          var lobby = await request('listenTogetherGetLobby', { lobbyId: state.lobby.id });
          if (lobby && lobby.error) setStatus(lobby.error, true);
          else {
            render(lobby);
            await ensurePublished();
          }
        } catch (error) {
          // The polling state machine clears the lobby and publishes the reason.
          setStatus(error.message || 'This lobby has ended.', true);
        }
      }
    } catch (error) {
      setStatus(error.message || 'ListenTogether is unavailable.', true);
    }
  }

  function open() {
    modal.style.display = 'flex';
    setTab('lobby');
    setStatus('Loading…');
    refresh();
    clearInterval(inviteTimer);
    inviteTimer = setInterval(async function () {
      if (modal.style.display !== 'flex' || !state || !state.enabled) return;
      try { applyResult(await request('listenTogetherGetInvites')); } catch { }
    }, 15000);
  }

  function close() {
    modal.style.display = 'none';
    avatarDataUrl = null;
    clearInterval(inviteTimer);
    inviteTimer = null;
  }

  openBtn.addEventListener('click', open);
  els.close.addEventListener('click', close);
  modal.addEventListener('click', function (event) { if (event.target === modal) close(); });
  els.tabLobby.addEventListener('click', function () { setTab('lobby'); });
  els.tabQueue.addEventListener('click', function () { setTab('queue'); });
  els.tabFriends.addEventListener('click', function () { setTab('friends'); });

  els.enable.addEventListener('click', async function () {
    try {
      applyResult(await request('listenTogetherSetEnabled', { enabled: true }));
      await refresh();
    } catch (error) {
      setStatus(error.message || 'Could not enable ListenTogether.', true);
    }
  });

  els.copy.addEventListener('click', async function () {
    var code = els.code.textContent || '';
    if (!code || code === '--------') return;
    try { await navigator.clipboard.writeText(code); setStatus('Friend code copied.'); }
    catch { setStatus('Friend code: ' + code); }
  });

  els.lobbyCopy.addEventListener('click', async function () {
    var code = els.lobbyCodeLabel.textContent || '';
    if (!code || code === '------') return;
    try { await navigator.clipboard.writeText(code); setStatus('Lobby code copied.'); }
    catch { setStatus('Lobby code: ' + code); }
  });

  els.edit.addEventListener('click', function () {
    els.editor.hidden = !els.editor.hidden;
  });
  els.cancel.addEventListener('click', function () {
    els.editor.hidden = true;
    avatarDataUrl = null;
  });
  els.avatarInput.addEventListener('change', function () {
    var file = this.files && this.files[0];
    if (!file) return;
    if (file.size > 128 * 1024) {
      setStatus('Avatar must be 128 KiB or smaller.', true);
      this.value = '';
      return;
    }
    var reader = new FileReader();
    reader.onload = function () { avatarDataUrl = String(reader.result || ''); };
    reader.readAsDataURL(file);
  });
  els.save.addEventListener('click', async function () {
    try {
      var result = await request('listenTogetherUpdateProfile', {
        machineName: els.nameInput.value.trim(),
        avatar: avatarDataUrl,
      }, 30000);
      avatarDataUrl = null;
      els.editor.hidden = true;
      applyResult(result);
      setStatus('Profile saved.');
    } catch (error) {
      setStatus(error.message || 'Could not save the profile.', true);
    }
  });

  els.lobbyCreate.addEventListener('click', async function () {
    var name = (els.lobbyName.value || '').trim();
    try {
      publishedLobbyId = null;
      searchResults = [];
      applyResult(await request('listenTogetherCreateLobby', {
        name: name || ((state.self && state.self.machineName) || 'My') + "'s lobby",
        qualityKbps: parseInt(els.lobbyQuality.value, 10) || 320,
        maxMembers: parseInt(els.lobbyMax.value, 10) || 8,
      }, 30000));
      els.lobbyName.value = '';
      setStatus('Lobby created. Share the code.');
    } catch (error) {
      setStatus(error.message || 'Could not create the lobby.', true);
    }
  });

  els.lobbyJoin.addEventListener('click', joinLobby);
  els.lobbyCode.addEventListener('keydown', function (event) {
    if (event.key === 'Enter') joinLobby();
  });

  async function joinLobby() {
    var code = (els.lobbyCode.value || '').trim().toUpperCase();
    if (!code) return;
    try {
      publishedLobbyId = null;
      searchResults = [];
      applyResult(await request('listenTogetherJoinLobby', { code: code }, 30000));
      els.lobbyCode.value = '';
      setStatus('Joined the lobby.');
      await ensurePublished();
    } catch (error) {
      setStatus(error.message || 'Could not join the lobby.', true);
    }
  }

  els.lobbyLeave.addEventListener('click', async function () {
    var isHost = state && state.lobby && state.lobby.hostMachineId === (state.self && state.self.machineId);
    if (isHost && !window.confirm('Leaving ends the lobby for everyone. Continue?')) return;
    try {
      applyResult(await request('listenTogetherLeaveLobby', {
        lobbyId: state && state.lobby ? state.lobby.id : undefined,
      }, 30000));
      setStatus(isHost ? 'Lobby ended.' : 'You left the lobby.');
    } catch (error) {
      setStatus(error.message || 'Could not leave the lobby.', true);
    }
  });

  els.lobbyEnd.addEventListener('click', async function () {
    if (!window.confirm('End the lobby for everyone?')) return;
    try {
      applyResult(await request('listenTogetherEndLobby', {
        lobbyId: state && state.lobby ? state.lobby.id : undefined,
      }, 30000));
      setStatus('Lobby ended.');
    } catch (error) {
      setStatus(error.message || 'Could not end the lobby.', true);
    }
  });

  els.lobbySettingsToggle.addEventListener('click', function () {
    els.lobbySettings.hidden = !els.lobbySettings.hidden;
  });
  els.lobbySettingsCancel.addEventListener('click', function () {
    els.lobbySettings.hidden = true;
  });
  els.lobbySettingsSave.addEventListener('click', async function () {
    try {
      applyResult(await request('listenTogetherUpdateLobby', {
        lobbyId: state && state.lobby ? state.lobby.id : undefined,
        name: els.lobbyNameInput.value.trim(),
        qualityKbps: parseInt(els.lobbyQualityInput.value, 10) || 320,
        maxMembers: parseInt(els.lobbyMaxInput.value, 10) || 8,
      }, 30000));
      els.lobbySettings.hidden = true;
      setStatus('Lobby settings saved.');
    } catch (error) {
      setStatus(error.message || 'Could not save the lobby settings.', true);
    }
  });

  els.relayStart.addEventListener('click', async function () {
    try {
      applyResult(await request('listenTogetherStartRelay', {
        lobbyId: state.lobby.id,
      }, 30000));
    } catch (error) {
      setStatus(error.message || 'Could not start the stream.', true);
    }
  });

  els.relayStop.addEventListener('click', async function () {
    try {
      applyResult(await request('listenTogetherStopRelay'));
    } catch (error) {
      setStatus(error.message || 'Could not stop the stream.', true);
    }
  });

  els.listenStart.addEventListener('click', async function () {
    try {
      var result = await request('listenTogetherStartListening', {
        lobbyId: state.lobby.id,
      }, 30000);
      applyResult(result);
      if (!result.success) setStatus('The relay is not ready yet.', true);
    } catch (error) {
      setStatus(error.message || 'Could not start listening.', true);
    }
  });

  els.listenStop.addEventListener('click', async function () {
    try {
      applyResult(await request('listenTogetherStopListening'));
    } catch (error) {
      setStatus(error.message || 'Could not stop listening.', true);
    }
  });

  els.listenerVolume.addEventListener('change', async function () {
    try {
      applyResult(await request('listenTogetherSetListenerVolume', {
        volume: parseInt(els.listenerVolume.value, 10) / 100,
      }));
    } catch (error) {
      setStatus(error.message || 'Could not change the volume.', true);
    }
  });

  async function runSearch() {
    if (!state || !state.lobby) {
      setStatus('Join a lobby to search member libraries.', true);
      return;
    }
    var query = (els.searchInput.value || '').trim();
    if (!query) return;
    try {
      var result = await request('listenTogetherSearchLibrary', {
        lobbyId: state.lobby.id, query: query, limit: 50,
      }, 30000);
      searchResults = result.results || [];
      renderQueue();
      setStatus(searchResults.length ? searchResults.length + ' result(s).' : 'No matching songs.');
    } catch (error) {
      setStatus(error.message || 'Search failed.', true);
    }
  }

  els.search.addEventListener('click', runSearch);
  els.searchInput.addEventListener('keydown', function (event) {
    if (event.key === 'Enter') runSearch();
  });

  els.searchResults.addEventListener('click', async function (event) {
    var add = event.target.closest('[data-add-result]');
    if (!add) return;
    var parts = add.dataset.addResult.split('|');
    try {
      add.disabled = true;
      applyResult(await request('listenTogetherAddToQueue', {
        lobbyId: state.lobby.id,
        sourceMachineId: parts[0],
        songId: parts[1],
        expectedVersion: state.lobby.version,
      }, 30000));
      setStatus('Added to the shared queue.');
      renderQueue();
    } catch (error) {
      add.disabled = false;
      setStatus(error.message || 'Could not add the song.', true);
    }
  });

  els.queueList.addEventListener('click', async function (event) {
    var remove = event.target.closest('[data-queue-remove]');
    var move = event.target.closest('[data-queue-move]');
    try {
      if (remove) {
        applyResult(await request('listenTogetherRemoveFromQueue', {
          lobbyId: state.lobby.id,
          itemId: remove.dataset.queueRemove,
          expectedVersion: state.lobby.version,
        }, 30000));
      } else if (move) {
        var parts = move.dataset.queueMove.split('|');
        applyResult(await request('listenTogetherMoveQueueItem', {
          lobbyId: state.lobby.id,
          itemId: parts[0],
          position: parseInt(parts[1], 10),
          expectedVersion: state.lobby.version,
        }, 30000));
      }
      renderQueue();
    } catch (error) {
      setStatus(error.message || 'Queue action failed.', true);
    }
  });

  els.queueClear.addEventListener('click', async function () {
    if (!window.confirm('Clear the shared queue?')) return;
    try {
      applyResult(await request('listenTogetherClearQueue', {
        lobbyId: state.lobby.id,
        expectedVersion: state.lobby.version,
      }, 30000));
      setStatus('Shared queue cleared.');
      renderQueue();
    } catch (error) {
      setStatus(error.message || 'Could not clear the queue.', true);
    }
  });

  els.inviteSend.addEventListener('click', async function () {
    var machineId = els.inviteFriend.value;
    if (!machineId) return;
    try {
      applyResult(await request('listenTogetherInviteFriend', {
        lobbyId: state && state.lobby ? state.lobby.id : undefined,
        machineId: machineId,
      }, 30000));
      setStatus('Invitation sent.');
    } catch (error) {
      setStatus(error.message || 'Could not send the invitation.', true);
    }
  });

  els.members.addEventListener('click', async function (event) {
    var kick = event.target.closest('[data-member-kick]');
    var permissions = event.target.closest('[data-member-permissions]');
    try {
      if (kick) {
        if (!window.confirm('Remove this member from the lobby?')) return;
        applyResult(await request('listenTogetherKickMember', {
          lobbyId: state && state.lobby ? state.lobby.id : undefined,
          machineId: kick.dataset.memberKick,
        }, 30000));
      } else if (permissions) {
        permissionTarget = permissions.dataset.memberPermissions;
        renderLobby();
      }
    } catch (error) {
      setStatus(error.message || 'Action failed.', true);
    }
  });

  els.members.addEventListener('change', async function (event) {
    var select = event.target.closest('[data-member-role]');
    if (!select) return;
    try {
      applyResult(await request('listenTogetherSetMemberRole', {
        lobbyId: state && state.lobby ? state.lobby.id : undefined,
        machineId: select.dataset.memberRole,
        role: select.value,
      }, 30000));
      setStatus('Role updated.');
    } catch (error) {
      setStatus(error.message || 'Could not change the role.', true);
    }
  });

  els.permissionList.addEventListener('change', async function (event) {
    var input = event.target.closest('[data-permission]');
    if (!input || !permissionTarget) return;
    try {
      applyResult(await request('listenTogetherSetMemberPermission', {
        lobbyId: state && state.lobby ? state.lobby.id : undefined,
        machineId: permissionTarget,
        capability: input.dataset.permission,
        allowed: !!input.checked,
      }, 30000));
    } catch (error) {
      setStatus(error.message || 'Could not change the permission.', true);
      input.checked = !input.checked;
    }
  });
  els.permissionClose.addEventListener('click', function () {
    permissionTarget = null;
    els.permissionPanel.hidden = true;
  });

  els.invites.addEventListener('click', async function (event) {
    var join = event.target.closest('[data-invite-join]');
    var dismiss = event.target.closest('[data-invite-dismiss]');
    try {
      if (join) {
        applyResult(await request('listenTogetherJoinLobby', {
          code: join.dataset.inviteJoin,
        }, 30000));
        setStatus('Joined the lobby.');
      } else if (dismiss) {
        applyResult(await request('listenTogetherDismissInvite', {
          inviteId: dismiss.dataset.inviteDismiss,
        }));
      }
    } catch (error) {
      setStatus(error.message || 'Could not open the invitation.', true);
    }
  });

  els.addFriend.addEventListener('click', async function () {
    var code = (els.friendCode.value || '').trim().toUpperCase();
    if (!code) return;
    try {
      var result = await request('listenTogetherAddFriend', { friendCode: code }, 30000);
      els.friendCode.value = '';
      applyResult(result);
      setStatus('Friend request sent.');
    } catch (error) {
      setStatus(error.message || 'Could not send the request.', true);
    }
  });
  els.friendCode.addEventListener('keydown', function (event) {
    if (event.key === 'Enter') els.addFriend.click();
  });

  els.friends.addEventListener('click', async function (event) {
    var remove = event.target.closest('[data-friend-remove]');
    var block = event.target.closest('[data-friend-block]');
    try {
      if (remove) applyResult(await request('listenTogetherRemoveFriend', {
        friendId: remove.dataset.friendRemove,
      }));
      else if (block) applyResult(await request('listenTogetherBlockFriend', {
        machineId: block.dataset.friendBlock,
      }));
    } catch (error) {
      setStatus(error.message || 'Action failed.', true);
    }
  });

  els.requests.addEventListener('click', async function (event) {
    var accept = event.target.closest('[data-request-accept]');
    if (!accept) return;
    try {
      applyResult(await request('listenTogetherAcceptFriend', {
        requestId: accept.dataset.requestAccept,
      }));
    } catch (error) {
      setStatus(error.message || 'Could not accept the request.', true);
    }
  });

  SongRequestHost.registerHostMessageHandler(function (raw) {
    var message;
    try { message = JSON.parse(raw); } catch { return; }
    if (message.type === 'response') {
      var entry = pending[message.id];
      if (entry) {
        clearTimeout(entry.timer);
        delete pending[message.id];
        entry.resolve(message.result);
      }
      return;
    }
    if (message.type === 'event' && message.eventName === 'listenTogetherState') {
      render(message.data || {});
      ensurePublished();
    }
  });

  initSelects();
  setTab('lobby');

  // The entry point is hidden while the beta is disabled; the Player Settings
  // toggle is the only way to turn it on.
  request('listenTogetherGetState').then(render).catch(function () { });
})();
