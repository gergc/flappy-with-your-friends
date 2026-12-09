import { playerName } from './player-name.js';
import { drawBirdSprite } from './birds.js';
import { renderRankGuide } from './rank-badges.js';
const $ = id => document.getElementById(id);
const modeName = mode => mode === 'endurance' ? 'Endurance Co-op' : 'Race';
const number = new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 });

function paintModeCards() {
  function bird(card, skin, x, y, scale, facing = 1) {
    const ctx = $(card).querySelector('canvas').getContext('2d');
    ctx.save();
    ctx.translate(x, y);
    ctx.scale(scale * facing, scale);
    drawBirdSprite(ctx, skin);
    ctx.restore();
  }
  bird('btn-quick-play', 'default', 180, 102, 4);
  bird('btn-ranked', 'cardinal', 104, 110, 3);
  bird('btn-ranked', 'pigeon', 252, 86, 3, -1);
  bird('btn-private-lobbies', 'pigeon', 76, 111, 2.2);
  bird('btn-private-lobbies', 'default', 181, 76, 2.5);
  bird('btn-private-lobbies', 'goose', 272, 120, 2.4);
}

function initRankHelp() {
  const help = $('mp-rank-help');
  const guide = $('mp-rank-guide');
  const list = $('mp-rank-list');
  const status = $('mp-rank-status');
  let pending = false;
  let closeTimer;

  function position() {
    if (!guide.matches(':popover-open')) return;
    const anchor = help.getBoundingClientRect();
    const gap = 6, margin = 8;
    const above = Math.max(0, anchor.top - gap - margin);
    const below = Math.max(0, innerHeight - anchor.bottom - gap - margin);
    guide.style.maxHeight = Math.max(above, below) + 'px';
    const left = Math.min(anchor.right - guide.offsetWidth, innerWidth - guide.offsetWidth - margin);
    guide.style.left = Math.max(margin, left) + 'px';
    guide.style.top = (below >= guide.offsetHeight || below >= above
      ? anchor.bottom + gap : anchor.top - guide.offsetHeight - gap) + 'px';
  }
  async function load() {
    if (list.childElementCount || pending) return;
    pending = true;
    status.textContent = 'Loading ranks…';
    try {
      const res = await fetch('/api/ranks');
      if (!res.ok) throw new Error();
      renderRankGuide(list, (await res.json()).ranks);
      status.hidden = true;
    } catch {
      status.textContent = 'Could not load ranks. Reopen to retry.';
    } finally {
      pending = false;
      position();
    }
  }
  guide.addEventListener('toggle', () => {
    if (guide.matches(':popover-open')) {
      position();
      load();
      window.addEventListener('resize', position);
      document.addEventListener('scroll', position, true);
    } else {
      window.removeEventListener('resize', position);
      document.removeEventListener('scroll', position, true);
    }
  });
  for (const element of [help, guide]) {
    element.addEventListener('pointerenter', event => {
      clearTimeout(closeTimer);
      if (event.pointerType === 'mouse') guide.showPopover();
    });
    element.addEventListener('pointerleave', event => {
      if (event.pointerType === 'mouse') closeTimer = setTimeout(() => guide.hidePopover(), 180);
    });
  }
}

export function initMultiplayer({ enter, back, play }) {
  const panel = $('multiplayer');
  const modes = $('mp-modes');
  const directory = $('mp-directory');
  const quickCount = $('mp-quick-count');
  const list = $('mp-lobbies');
  const create = $('create-lobby');
  const password = $('create-lobby-password');
  const unlock = $('join-private');
  let selectedLobby;
  let listing = '';
  let requestPending = false;
  let cardsPainted = false;
  initRankHelp();

  function showStatus(text) {
    $('mp-message').textContent = text;
    $('mp-message').hidden = !text;
  }

  function showDirectory(open) {
    modes.hidden = open;
    directory.hidden = !open;
    $(open ? 'mp-directory-title' : 'btn-private-lobbies').focus({ preventScroll: true });
    refresh();
  }

  function askPassword(id, error = '') {
    selectedLobby = id;
    $('join-private-form').reset();
    $('join-private-error').textContent = error;
    $('join-private-error').hidden = !error;
    unlock.showModal();
    $('join-private-password').focus();
  }

  function renderLobby(lobby, fields) {
    const item = document.createElement('li');
    item.className = 'mp-lobby';
    const heading = document.createElement('h4');
    if (lobby.host) heading.append(playerName(lobby.host, lobby.hostAdmin), '’s lobby');
    else heading.textContent = 'Unranked lobby';
    const state = document.createElement('p');
    state.className = 'mp-lobby-state';
    const isFull = lobby.players >= lobby.capacity;
    state.textContent = [modeName(lobby.mode), `${lobby.players} / ${lobby.capacity} players`,
      isFull ? 'Full' : lobby.inProgress ? 'In progress' : 'Waiting'].join(' · ');
    const preview = document.createElement('p');
    const settings = lobby.settings;
    preview.className = 'mp-lobby-preview';
    preview.textContent = `Speed ${number.format(settings.startSpeed)} · Gap ${number.format(settings.startGap)} · Spacing ${number.format(settings.startSpacing)}`;

    const details = document.createElement('details');
    details.dataset.lobby = lobby.id;
    const summary = document.createElement('summary');
    summary.textContent = 'Game settings';
    const values = document.createElement('dl');
    for (const field of fields) {
      if (field.ramp && lobby.mode === 'endurance') continue;
      const dt = document.createElement('dt');
      const dd = document.createElement('dd');
      dt.textContent = field.label;
      dd.textContent = number.format(settings[field.key]);
      values.append(dt, dd);
    }
    details.append(summary, values);
    const join = document.createElement('button');
    join.type = 'button';
    join.className = 'glossy alt menu-button';
    join.disabled = isFull;
    join.dataset.lobby = lobby.id;
    join.textContent = isFull ? 'Full' : 'Enter Password';
    join.setAttribute('aria-label', `${join.textContent} · ${heading.textContent}`);
    join.addEventListener('click', () => askPassword(lobby.id));
    item.append(heading, state, preview, details, join);
    return item;
  }

  async function refresh() {
    if (panel.hidden || requestPending) return;
    requestPending = true;
    try {
      const response = await fetch('/api/lobbies', { cache: 'no-store' });
      if (!response.ok) throw new Error();
      const { lobbies, fields, quickPlayPlayers } = await response.json();
      if (panel.hidden) return;
      quickCount.textContent = `${quickPlayPlayers} ${quickPlayPlayers === 1 ? 'player' : 'players'} in Quick Play`;
      $('mp-list-status').textContent = lobbies.length
        ? `${lobbies.length} active ${lobbies.length === 1 ? 'lobby' : 'lobbies'}`
        : 'No private lobbies yet.';
      const updated = JSON.stringify(lobbies);
      if (listing === updated) return;
      listing = updated;
      const expanded = new Set([...list.querySelectorAll('details[open]')].map(item => item.dataset.lobby));
      const focus = document.activeElement;
      const focused = list.contains(focus) ? focus.closest('[data-lobby]')?.dataset.lobby : null;
      list.replaceChildren(...lobbies.map(lobby => renderLobby(lobby, fields)));
      for (const details of list.querySelectorAll('details')) details.open = expanded.has(details.dataset.lobby);
      if (focused && !document.querySelector('dialog[open]')) {
        const tag = focus.tagName === 'SUMMARY' ? 'details' : 'button';
        const next = [...list.querySelectorAll(tag + '[data-lobby]')].find(el => el.dataset.lobby === focused);
        (tag === 'details' ? next?.querySelector('summary') : next)?.focus({ preventScroll: true });
      }
    } catch {
      quickCount.textContent = 'Player count unavailable';
      $('mp-list-status').textContent = 'Could not refresh the lobby list. Retrying…';
    } finally {
      requestPending = false;
    }
  }

  $('btn-quick-play').addEventListener('click', () => play(false));
  $('btn-ranked').addEventListener('click', () => play(true));
  $('btn-private-lobbies').addEventListener('click', () => { showStatus(''); showDirectory(true); });
  $('btn-mp-back').addEventListener('click', () => {
    if (directory.hidden) {
      back();
      return;
    }
    showStatus('');
    showDirectory(false);
  });
  $('btn-create-lobby').addEventListener('click', () => {
    $('create-lobby-form').reset();
    create.showModal();
  });
  $('create-lobby-form').addEventListener('submit', event => {
    event.preventDefault();
    const lobby = { mode: $('create-lobby-mode').value, private: true, password: password.value };
    password.value = '';
    create.close();
    play(false, lobby);
  });
  $('join-private-form').addEventListener('submit', event => {
    event.preventDefault();
    const input = $('join-private-password');
    const lobby = { id: selectedLobby, password: input.value };
    input.value = '';
    unlock.close();
    play(false, lobby);
  });
  for (const dialog of [create, unlock]) {
    dialog.querySelector('[data-lobby-cancel]').addEventListener('click', () => dialog.close());
    dialog.addEventListener('close', () => {
      if (!dialog.open) dialog.querySelector('input[type=password]').value = '';
    });
  }
  setInterval(refresh, 3000);

  return (message = '', retryLobby = null) => {
    enter();
    if (!cardsPainted) {
      paintModeCards();
      cardsPainted = true;
    }
    showStatus(retryLobby ? '' : message);
    const browse = !!retryLobby || (!!message && !directory.hidden);
    showDirectory(browse);
    if (retryLobby) askPassword(retryLobby, message);
    else if (!browse) $('btn-quick-play').focus({ preventScroll: true });
  };
}
