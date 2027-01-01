// Shared mobile help / explanation modal system.
//
// Pages register structured help topics and render small question-mark buttons
// with `data-help="topic"` (or SongRequestHelp.button(topic)). Clicking one opens
// a full-screen modal with a close button in the top-right corner. The modal is
// a fixed overlay, so opening it never resizes or reflows the page behind it.
(function (global) {
  'use strict';

  var topics = {};
  var overlay = null;
  var titleEl = null;
  var iconEl = null;
  var bodyEl = null;

  function escapeHtml(value) {
    return String(value == null ? '' : value)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
  }

  function ensureOverlay() {
    if (overlay) return overlay;

    overlay = document.createElement('div');
    overlay.id = 'sr-help-overlay';
    overlay.className = 'sr-help-overlay';
    overlay.setAttribute('role', 'dialog');
    overlay.setAttribute('aria-modal', 'true');
    overlay.hidden = true;
    overlay.innerHTML =
      '<div class="sr-help-panel">' +
        '<header class="sr-help-header">' +
          '<span class="sr-help-title-wrap">' +
            '<i id="sr-help-icon" class="fas fa-circle-question sr-help-title-icon" aria-hidden="true"></i>' +
            '<h2 id="sr-help-title">Help</h2>' +
          '</span>' +
          '<button type="button" class="sr-help-close" id="sr-help-close" aria-label="Close help">' +
            '<i class="fas fa-times"></i>' +
          '</button>' +
        '</header>' +
        '<div class="sr-help-body" id="sr-help-body"></div>' +
      '</div>';

    document.body.appendChild(overlay);
    titleEl = overlay.querySelector('#sr-help-title');
    iconEl = overlay.querySelector('#sr-help-icon');
    bodyEl = overlay.querySelector('#sr-help-body');

    overlay.querySelector('#sr-help-close').addEventListener('click', close);
    overlay.addEventListener('click', function (event) {
      if (event.target === overlay) close();
    });
    document.addEventListener('keydown', function (event) {
      if (event.key === 'Escape' && overlay && !overlay.hidden) close();
    });
    return overlay;
  }

  function renderTopic(def) {
    var html = '';
    if (def.summary) {
      html += '<p class="sr-help-summary">' + escapeHtml(def.summary) + '</p>';
    }
    var sections = def.sections || [];
    sections.forEach(function (section) {
      if (!section) return;
      var text = section.text || '';
      var items = section.items || [];
      if (!section.title && !text && !items.length) return;
      html += '<section class="sr-help-card">';
      if (section.title) html += '<h3>' + escapeHtml(section.title) + '</h3>';
      if (text) html += '<p>' + escapeHtml(text) + '</p>';
      if (items.length) {
        html += '<ul>' + items.map(function (item) {
          return '<li>' + escapeHtml(item) + '</li>';
        }).join('') + '</ul>';
      }
      html += '</section>';
    });
    if (!html && def.body) {
      html = '<section class="sr-help-card"><p>' + escapeHtml(def.body) + '</p></section>';
    }
    return html;
  }

  function open(key) {
    var def = topics[key];
    if (!def) return false;
    ensureOverlay();
    titleEl.textContent = def.title || 'Help';
    iconEl.className = 'fas ' + (def.icon || 'fa-circle-question') + ' sr-help-title-icon';
    bodyEl.innerHTML = renderTopic(def);
    bodyEl.scrollTop = 0;
    overlay.hidden = false;
    document.documentElement.classList.add('sr-help-open');
    // Next frame so the entrance transition runs.
    requestAnimationFrame(function () { overlay.classList.add('is-open'); });
    try { overlay.querySelector('#sr-help-close').focus({ preventScroll: true }); } catch (_) { }
    return true;
  }

  function close() {
    if (!overlay || overlay.hidden) return;
    overlay.classList.remove('is-open');
    document.documentElement.classList.remove('sr-help-open');
    setTimeout(function () {
      if (overlay && !overlay.classList.contains('is-open')) overlay.hidden = true;
    }, 180);
  }

  function register(key, def) {
    if (!key || !def) return api;
    topics[key] = def;
    return api;
  }

  function has(key) { return Object.prototype.hasOwnProperty.call(topics, key); }

  function button(key, label, extraClass) {
    var text = label ? ' aria-label="' + escapeHtml(label) + '" title="' + escapeHtml(label) + '"' : '';
    return '<button type="button" class="sr-help-btn' + (extraClass ? ' ' + extraClass : '') +
      '" data-help="' + escapeHtml(key) + '"' + text + '><i class="fas fa-question"></i></button>';
  }

  // Capture phase so a help button inside a <label> or clickable row never
  // toggles the control underneath it.
  document.addEventListener('click', function (event) {
    var trigger = event.target && event.target.closest ? event.target.closest('[data-help]') : null;
    if (!trigger) return;
    event.preventDefault();
    event.stopPropagation();
    open(trigger.getAttribute('data-help'));
  }, true);

  var api = {
    register: register,
    has: has,
    button: button,
    open: open,
    close: close,
    escapeHtml: escapeHtml
  };
  global.SongRequestHelp = api;
})(typeof window !== 'undefined' ? window : globalThis);
