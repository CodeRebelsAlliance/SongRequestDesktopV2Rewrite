// ListenTogether (beta) identity/friends panel.
//
// This module owns only the desktop panel and the host bridge calls. Lobby,
// queue and audio UI live in their own modules in later milestones; the feature
// is inert until the Player Settings beta flag is enabled.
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
    friendCount: document.getElementById('lt-friend-count'),
    friends: document.getElementById('lt-friends-list'),
    requestsWrap: document.getElementById('lt-requests-wrap'),
    requestCount: document.getElementById('lt-request-count'),
    requests: document.getElementById('lt-requests-list'),
    friendCode: document.getElementById('lt-friend-code-input'),
    addFriend: document.getElementById('lt-add-friend'),
    status: document.getElementById('lt-status'),
  };

  var pending = {};
  var requestId = 0;
  var state = null;
  var avatarDataUrl = null;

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

  function render(next) {
    state = next || state;
    if (!state) return;
    var enabled = !!state.enabled;
    openBtn.style.display = enabled ? '' : 'none';
    els.disabled.hidden = enabled;
    els.content.hidden = !enabled;
    if (!enabled) {
      if (modal.style.display === 'flex') close();
      return;
    }

    var self = state.self || {};
    els.name.textContent = self.machineName || 'This machine';
    els.code.textContent = self.friendCode || '--------';
    els.avatar.innerHTML = avatarHtml(self.avatarUrl);
    els.nameInput.value = self.machineName || '';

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

    if (state.error) setStatus(state.error, true);
  }

  async function refresh() {
    try {
      var result = await request('listenTogetherGetState');
      render(result);
      if (result && result.enabled) {
        await request('listenTogetherEnsureRegistered', {
          machineName: result.self && result.self.machineName,
        }, 30000);
        render(await request('listenTogetherGetFriends'));
      }
    } catch (error) {
      setStatus(error.message || 'ListenTogether is unavailable.', true);
    }
  }

  function open() {
    modal.style.display = 'flex';
    setStatus('Loading…');
    refresh();
  }

  function close() {
    modal.style.display = 'none';
    avatarDataUrl = null;
  }

  openBtn.addEventListener('click', open);
  els.close.addEventListener('click', close);
  modal.addEventListener('click', function (event) { if (event.target === modal) close(); });

  els.enable.addEventListener('click', async function () {
    try {
      var result = await request('listenTogetherSetEnabled', { enabled: true });
      render(result.state || result);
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
      render(result.state || result);
      setStatus('Profile saved.');
    } catch (error) {
      setStatus(error.message || 'Could not save the profile.', true);
    }
  });

  els.addFriend.addEventListener('click', async function () {
    var code = (els.friendCode.value || '').trim().toUpperCase();
    if (!code) return;
    try {
      var result = await request('listenTogetherAddFriend', { friendCode: code }, 30000);
      els.friendCode.value = '';
      render(result.state || result);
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
      if (remove) render((await request('listenTogetherRemoveFriend', {
        friendId: remove.dataset.friendRemove,
      })).state || state);
      else if (block) render((await request('listenTogetherBlockFriend', {
        machineId: block.dataset.friendBlock,
      })).state || state);
    } catch (error) {
      setStatus(error.message || 'Action failed.', true);
    }
  });

  els.requests.addEventListener('click', async function (event) {
    var accept = event.target.closest('[data-request-accept]');
    if (!accept) return;
    try {
      render((await request('listenTogetherAcceptFriend', {
        requestId: accept.dataset.requestAccept,
      })).state || state);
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
    }
  });

  // The entry point is hidden while the beta is disabled; the Player Settings
  // toggle is the only way to turn it on.
  request('listenTogetherGetState').then(render).catch(function () { });
})();
