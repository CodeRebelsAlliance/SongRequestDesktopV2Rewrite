// Mobile Requests page helpers.
//
// app.js still owns the data flow and every feature; this file turns the desktop
// markup into a touch/Material experience: cards open a bottom action sheet, and
// modal overlays become full-screen app-bar pages with a back button.
(function () {
  'use strict';

  function ready(fn) {
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', fn, { once: true });
    else fn();
  }

  function esc(value) {
    return String(value == null ? '' : value)
      .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
      .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
  }

  ready(function () {
    setupTabs();
    setupModalPages();
    setupActionSheet();
    setupContextSearch();
    setupSortSheet();
    setupSettingsTabsScroller();
    setupSettingsHelp();
    notifyBottomBar();
    enhanceCards();

    // app.js replaces list children on every refresh: enhance the new cards.
    document.querySelectorAll('.song-list').forEach(function (list) {
      new MutationObserver(enhanceCards).observe(list, { childList: true });
    });
  });

  // ── Chip tabs ────────────────────────────────────────────
  function setupTabs() {
    var tabbar = document.getElementById('tabbar');
    if (!tabbar) return;

    tabbar.setAttribute('role', 'tablist');
    var tabs = tabbar.querySelectorAll('.tab-btn');
    tabs.forEach(function (tab) {
      tab.setAttribute('role', 'tab');
      tab.setAttribute('aria-selected', tab.classList.contains('active') ? 'true' : 'false');
      tab.addEventListener('click', function () {
        tabs.forEach(function (other) {
          other.setAttribute('aria-selected', other === tab ? 'true' : 'false');
        });
      });
    });

    var main = document.getElementById('main');
    if (main) {
      main.querySelectorAll('.panel').forEach(function (panel) {
        panel.setAttribute('role', 'tabpanel');
      });
    }
  }

  // ── Modal overlays → full-screen pages ───────────────────
  function setupModalPages() {
    document.querySelectorAll('.modal-overlay').forEach(function (overlay) {
      if (overlay.id === 'settings-modal') return;
      var modal = overlay.querySelector('.modal');
      var header = overlay.querySelector('.modal-header');
      if (!modal || !header) return;

      var close = header.querySelector('.modal-close');
      if (!close) return;

      overlay.classList.add('mr-page-overlay');
      overlay.setAttribute('role', 'dialog');
      overlay.setAttribute('aria-modal', 'true');

      var back = document.createElement('button');
      back.className = 'mr-page-back';
      back.type = 'button';
      back.setAttribute('aria-label', 'Back');
      back.innerHTML = '<i class="fas fa-arrow-left"></i>';
      back.addEventListener('click', function () { close.click(); });
      header.insertBefore(back, header.firstChild);
    });
  }

  // ── Shell integration ────────────────────────────────────
  function sendShell(method, params) {
    try {
      var message = Object.assign({ type: 'request', id: 0, method: method }, params || {});
      SongRequestHost.sendToHost(JSON.stringify(message));
    } catch (_) { }
  }

  function notifyBottomBar() {
    // The native shell fuses its mini player / navbar with this page's bottom
    // bar (rounded top on the bar, sharp top on the element below it).
    sendShell('mobileBottomBarVisible', { visible: true });
  }

  // ── Contextual search bar ────────────────────────────────
  var SEARCH_LISTS = ['all-songs', 'pending', 'blacklist'];

  function setupContextSearch() {
    var wrap = document.getElementById('mr-context-search');
    var input = document.getElementById('mr-search-input');
    var clear = document.getElementById('mr-search-clear');
    if (!wrap || !input || !clear) return;

    function hiddenInputFor(tab) {
      return document.querySelector('.search-input[data-list="' + tab + '"]');
    }

    function syncContextSearch() {
      var tab = activeListName();
      var isList = SEARCH_LISTS.indexOf(tab) >= 0;
      wrap.hidden = !isList;
      if (!isList) return;
      var hidden = hiddenInputFor(tab);
      if (!hidden) return;
      if (input.value !== hidden.value) input.value = hidden.value;
      var placeholder = hidden.getAttribute('placeholder') || 'Search...';
      input.placeholder = placeholder;
      clear.hidden = !input.value;
    }

    function applyContextSearch() {
      var tab = activeListName();
      if (SEARCH_LISTS.indexOf(tab) < 0) return;
      var hidden = hiddenInputFor(tab);
      if (!hidden) return;
      if (hidden.value !== input.value) {
        hidden.value = input.value;
        hidden.dispatchEvent(new Event('input', { bubbles: true }));
      }
      clear.hidden = !input.value;
    }

    input.addEventListener('input', applyContextSearch);
    clear.addEventListener('click', function () {
      input.value = '';
      applyContextSearch();
      input.focus();
    });
    document.querySelectorAll('#tabbar .tab-btn').forEach(function (button) {
      button.addEventListener('click', function () {
        setTimeout(syncContextSearch, 0);
      });
    });
    syncContextSearch();
  }

  // ── Settings tab scroller affordance ─────────────────────
  function setupSettingsTabsScroller() {
    var tabs = document.getElementById('settings-tabs');
    var modal = document.getElementById('settings-modal');
    if (!tabs || !modal) return;

    var wrap = document.createElement('div');
    wrap.className = 'mr-settings-tabs-wrap';
    tabs.parentNode.insertBefore(wrap, tabs);
    var prev = document.createElement('button');
    prev.type = 'button';
    prev.className = 'mr-tabs-arrow prev';
    prev.setAttribute('aria-label', 'Previous settings tabs');
    prev.innerHTML = '<i class="fas fa-chevron-left"></i>';
    var next = document.createElement('button');
    next.type = 'button';
    next.className = 'mr-tabs-arrow next';
    next.setAttribute('aria-label', 'More settings tabs');
    next.innerHTML = '<i class="fas fa-chevron-right"></i>';
    wrap.appendChild(prev);
    wrap.appendChild(tabs);
    wrap.appendChild(next);

    function update() {
      var max = Math.max(0, tabs.scrollWidth - tabs.clientWidth);
      var left = tabs.scrollLeft;
      wrap.classList.toggle('has-prev', left > 4);
      wrap.classList.toggle('has-next', max - left > 4);
    }
    prev.addEventListener('click', function () {
      tabs.scrollBy({ left: -Math.max(120, tabs.clientWidth * 0.65), behavior: 'smooth' });
    });
    next.addEventListener('click', function () {
      tabs.scrollBy({ left: Math.max(120, tabs.clientWidth * 0.65), behavior: 'smooth' });
    });
    tabs.addEventListener('scroll', update, { passive: true });
    window.addEventListener('resize', update);
    document.querySelectorAll('#settings-tabs .settings-tab').forEach(function (tab) {
      tab.addEventListener('click', function () { setTimeout(update, 420); });
    });
    if (window.MutationObserver) {
      new MutationObserver(function () {
        if (modal.style.display !== 'none') requestAnimationFrame(update);
      }).observe(modal, { attributes: true, attributeFilter: ['style'] });
    }
    update();
    setTimeout(update, 80);
  }

  // ── Sort sheet ───────────────────────────────────────────
  var sortScrim, sortSheet, sortOptions, sortTitle;
  var SORT_ICONS = {
    date: 'fas fa-clock',
    title: 'fas fa-font',
    creator: 'fas fa-user'
  };

  function activeListName() {
    var tab = document.querySelector('#tabbar .tab-btn.active');
    return tab ? tab.dataset.tab : 'all-songs';
  }

  function sortButtonVisible() {
    var button = document.getElementById('btn-sort');
    if (!button) return;
    var list = activeListName();
    button.hidden = list !== 'all-songs' && list !== 'pending' && list !== 'blacklist';
  }

  function setupSortSheet() {
    sortScrim = document.getElementById('mr-sort-scrim');
    sortSheet = document.getElementById('mr-sort-sheet');
    sortOptions = document.getElementById('mr-sort-options');
    sortTitle = document.getElementById('mr-sort-title');
    var sortButton = document.getElementById('btn-sort');
    if (!sortScrim || !sortSheet || !sortOptions || !sortButton) return;

    sortButton.addEventListener('click', openSortSheet);
    sortScrim.addEventListener('click', closeSortSheet);
    document.querySelectorAll('#tabbar .tab-btn').forEach(function (button) {
      button.addEventListener('click', function () {
        setTimeout(sortButtonVisible, 0);
      });
    });
    sortButtonVisible();
  }

  function openSortSheet() {
    var list = activeListName();
    var select = document.querySelector('.sort-select[data-list="' + list + '"]');
    if (!select) return;
    var tab = document.querySelector('#tabbar .tab-btn[data-tab="' + list + '"]');
    var tabLabel = tab ? (tab.querySelector('span') ? tab.querySelector('span').textContent : list) : list;
    sortTitle.textContent = 'Sort · ' + tabLabel;
    sortOptions.innerHTML = '';
    Array.from(select.options).forEach(function (option) {
      var button = document.createElement('button');
      button.type = 'button';
      button.className = 'mr-sort-option' + (option.value === select.value ? ' is-active' : '');
      button.dataset.value = option.value;
      var iconKey = option.value.split('-')[0];
      var icon = SORT_ICONS[iconKey] || 'fas fa-sort';
      button.innerHTML = '<i class="' + icon + '"></i><span>' + esc(option.textContent) + '</span>' +
        '<i class="fas fa-check mr-sort-check"></i>';
      button.addEventListener('click', function () {
        if (select.value !== option.value) {
          select.value = option.value;
          select.dispatchEvent(new Event('change', { bubbles: true }));
        }
        closeSortSheet();
      });
      sortOptions.appendChild(button);
    });
    sortScrim.hidden = false;
    sortSheet.hidden = false;
    requestAnimationFrame(function () {
      sortScrim.classList.add('is-open');
      sortSheet.classList.add('is-open');
    });
  }

  function closeSortSheet() {
    if (!sortSheet || sortSheet.hidden) return;
    sortScrim.classList.remove('is-open');
    sortSheet.classList.remove('is-open');
    setTimeout(function () {
      if (!sortSheet.classList.contains('is-open')) {
        sortScrim.hidden = true;
        sortSheet.hidden = true;
      }
    }, 280);
  }

  // ── Settings sheet explanations ──────────────────────────
  function setupSettingsHelp() {
    var modal = document.getElementById('settings-modal');
    if (!modal || !window.SongRequestHelp) return;
    modal.querySelectorAll('#settings-tabs .settings-tab').forEach(function (tab) {
      tab.addEventListener('click', function () {
        setTimeout(function () {
          try { tab.scrollIntoView({ behavior: 'smooth', inline: 'center', block: 'nearest' }); } catch (_) { }
        }, 0);
      });
    });
    var cards = modal.querySelectorAll('.settings-card');
    var index = 0;
    cards.forEach(function (card) {
      var titleEl = card.querySelector('.settings-card-title');
      if (!titleEl) return;
      var title = (titleEl.textContent || '').replace(/\s+/g, ' ').trim() || 'Setting';
      var hints = Array.from(card.querySelectorAll('.settings-hint')).filter(function (hint) {
        if (hint.id) return false;
        if (hint.closest('.settings-card') !== card) return false;
        return (hint.textContent || '').trim().length > 0;
      });
      if (!hints.length) return;

      var sections = [];
      var summary = '';
      hints.forEach(function (hint) {
        var text = (hint.textContent || '').replace(/\s+/g, ' ').trim();
        if (!text) return;
        var field = hint.closest('.settings-field');
        var heading = '';
        if (field) {
          var label = Array.prototype.find.call(field.children, function (child) {
            return child.tagName === 'LABEL';
          });
          if (label) heading = (label.textContent || '').replace(/\s+/g, ' ').trim();
        }
        if (!heading && !summary) summary = text;
        else sections.push({ title: heading, text: text });
        hint.remove();
      });

      var key = 'requests.settings.' + index++;
      window.SongRequestHelp.register(key, {
        title: title,
        icon: 'fa-cog',
        summary: summary,
        sections: sections
      });
      titleEl.classList.add('has-help');
      titleEl.insertAdjacentHTML('beforeend', window.SongRequestHelp.button(key, 'About ' + title));
    });
  }

  // ── Card action sheet ────────────────────────────────────
  var sheet, sheetScrim, sheetBody;
  var ICONS = {
    queueSong: 'fas fa-list',
    playNext: 'fas fa-forward-step',
    playNow: 'fas fa-play',
    approve: 'fas fa-check-circle',
    unapprove: 'fas fa-times-circle',
    delete: 'fas fa-trash-alt',
    blacklist: 'fas fa-ban',
    unblacklist: 'fas fa-rotate-left'
  };

  function setupActionSheet() {
    sheetScrim = document.createElement('div');
    sheetScrim.id = 'mr-sheet-scrim';
    sheetScrim.hidden = true;
    document.body.appendChild(sheetScrim);

    sheet = document.createElement('div');
    sheet.id = 'mr-sheet';
    sheet.hidden = true;
    sheet.innerHTML = '<div class="mr-sheet-handle"></div><div id="mr-sheet-body"></div>';
    document.body.appendChild(sheet);
    sheetBody = document.getElementById('mr-sheet-body');

    sheetScrim.addEventListener('click', closeSheet);
    sheetBody.addEventListener('click', function (event) {
      var action = event.target.closest('button[data-action]');
      if (!action) return;

      var ytid = sheetBody.dataset.ytid;
      var target = ytid
        ? document.querySelector('.song-card[data-ytid="' + cssEscape(ytid) + '"] button[data-action="' + action.dataset.action + '"]')
        : null;

      closeSheet();
      if (target) target.click();
    });

    // Tap a card (anywhere except its hidden action row) to open the sheet.
    document.addEventListener('click', function (event) {
      if (event.target.closest('#mr-sheet')) return;
      var card = event.target.closest('.song-card');
      if (!card) return;
      if (event.target.closest('button')) return;
      openCardSheet(card);
    });
  }

  function cssEscape(value) {
    if (window.CSS && typeof window.CSS.escape === 'function') return window.CSS.escape(value);
    return String(value).replace(/["\\]/g, '\\$&');
  }

  function openCardSheet(card) {
    var ytid = card.dataset.ytid || '';
    var title = card.querySelector('.stitle');
    var creator = card.querySelector('.screator');
    var status = card.querySelector('.sstatus');
    var actions = card.querySelectorAll('.sactions button');
    if (!actions.length) return;

    var html = '<div class="mr-sheet-title">' + esc(title ? title.textContent : 'Song') + '</div>' +
      (creator ? '<div class="mr-sheet-sub">' + esc(creator.textContent) + '</div>' : '');

    actions.forEach(function (button) {
      var action = button.dataset.action || '';
      var label = (button.textContent || '').replace(/\s+/g, ' ').trim();
      var icon = ICONS[action] || 'fas fa-circle';
      var danger = action === 'delete' || action === 'blacklist';
      html += '<button class="mr-sheet-action' + (danger ? ' is-danger' : '') + '" data-action="' + esc(action) + '">' +
        '<i class="' + icon + '"></i> ' + esc(label) + '</button>';
    });

    sheetBody.innerHTML = html;
    sheetBody.dataset.ytid = ytid;

    sheetScrim.hidden = false;
    sheet.hidden = false;
    requestAnimationFrame(function () {
      sheetScrim.classList.add('is-open');
      sheet.classList.add('is-open');
    });
  }

  function closeSheet() {
    if (!sheet || sheet.hidden) return;
    sheet.classList.remove('is-open');
    sheetScrim.classList.remove('is-open');
    setTimeout(function () {
      if (!sheet.classList.contains('is-open')) {
        sheet.hidden = true;
        sheetScrim.hidden = true;
      }
    }, 280);
  }

  // ── Card affordances ─────────────────────────────────────
  function enhanceCards() {
    document.querySelectorAll('.song-card').forEach(function (card) {
      if (card.dataset.mrEnhanced === '1') return;
      card.dataset.mrEnhanced = '1';
      card.setAttribute('role', 'button');
      card.setAttribute('tabindex', '0');

      var chevron = document.createElement('span');
      chevron.className = 'mr-card-chevron';
      chevron.innerHTML = '<i class="fas fa-chevron-right"></i>';
      card.appendChild(chevron);

      card.addEventListener('keydown', function (event) {
        if (event.key === 'Enter' || event.key === ' ') {
          event.preventDefault();
          openCardSheet(card);
        }
      });
    });
  }
})();
