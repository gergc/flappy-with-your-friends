const $ = id => document.getElementById(id);
const modeName = mode => mode === 'endurance' ? 'Endurance Co-op' : 'Race';
const number = new Intl.NumberFormat(undefined, { maximumFractionDigits: 2 });

export function initMultiplayer({ enter, play, back }) {
  const panel = $('multiplayer');
  const list = $('mp-lobbies');
  const create = $('create-lobby');
  const privacy = $('create-lobby-private');
  const password = $('create-lobby-password');
  const unlock = $('join-private');
  let selectedLobby;
  let listing = '';
  let requestPending = false;

  function showStatus(text) {
    $('mp-message').textContent = text;
    $('mp-message').hidden = !text;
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
    heading.textContent = lobby.host ? `${lobby.host}’s lobby` : 'Unranked lobby';
    const state = document.createElement('p');
    state.className = 'mp-lobby-state';
    const isFull = lobby.players >= lobby.capacity;
    state.textContent = [modeName(lobby.mode), `${lobby.players} / ${lobby.capacity} players`,
      lobby.private ? 'Private' : 'Public', isFull ? 'Full' : lobby.inProgress ? 'In progress' : 'Waiting'].join(' · ');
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
    join.className = 'glossy alt mp-button';
    join.disabled = isFull;
    join.dataset.lobby = lobby.id;
    join.textContent = isFull ? 'Full' : lobby.private ? 'Enter Password' : lobby.inProgress ? 'Join as Spectator' : 'Join Lobby';
    join.setAttribute('aria-label', `${join.textContent} · ${heading.textContent}`);
    join.addEventListener('click', () => lobby.private ? askPassword(lobby.id) : play(false, { id: lobby.id }));
    item.append(heading, state, preview, details, join);
    return item;
  }

  async function refresh() {
    if (panel.hidden || requestPending) return;
    requestPending = true;
    try {
      const response = await fetch('/api/lobbies', { cache: 'no-store' });
      if (!response.ok) throw new Error();
      const { lobbies, fields } = await response.json();
      if (panel.hidden) return;
      $('mp-list-status').textContent = lobbies.length
        ? `${lobbies.length} active ${lobbies.length === 1 ? 'lobby' : 'lobbies'}`
        : 'No lobbies yet. Start a Quick Play game or create a lobby.';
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
      $('mp-list-status').textContent = 'Could not refresh the lobby list. Retrying…';
    } finally {
      requestPending = false;
    }
  }

  $('btn-mp-back').addEventListener('click', back);
  panel.addEventListener('keydown', event => {
    if (event.key !== 'Escape') return;
    event.preventDefault();
    back();
  });
  $('btn-quick-play').addEventListener('click', () => play(false));
  $('btn-ranked').addEventListener('click', () => play(true));
  $('btn-create-lobby').addEventListener('click', () => {
    $('create-lobby-form').reset();
    privacy.dispatchEvent(new Event('change'));
    create.showModal();
  });
  privacy.addEventListener('change', () => {
    $('create-lobby-password-wrap').hidden = !privacy.checked;
    password.required = privacy.checked;
    if (!privacy.checked) password.value = '';
  });
  $('create-lobby-form').addEventListener('submit', event => {
    event.preventDefault();
    const lobby = { mode: $('create-lobby-mode').value, private: privacy.checked };
    if (lobby.private) lobby.password = password.value;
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
    if (!message) panel.scrollTop = 0;
    showStatus(retryLobby ? '' : message);
    refresh();
    if (retryLobby) askPassword(retryLobby, message);
    else $('btn-quick-play').focus({ preventScroll: true });
  };
}
