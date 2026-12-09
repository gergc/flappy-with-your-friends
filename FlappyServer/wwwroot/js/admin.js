import { playerName, setPlayerName } from './player-name.js';
import { ACCESSORY_OPTIONS, drawBirdSprite } from './birds.js';

import { createRankedHistory } from './ranked-history.js';

const $ = id => document.getElementById(id);
const jsonHeaders = { 'Content-Type': 'application/json' };

async function adminRequest(path, options) {
  const response = await fetch(path, options);
  const data = response.status === 204 ? null : await response.json().catch(() => null);
  if (response.ok) return data;
  const message = response.status === 401 || response.status === 403 ? 'Sign in as an admin.'
    : data?.error || data?.detail || 'The server could not complete the request.';
  throw new Error(message);
}

function paintBird(canvas, skin, admin, accessories) {
  const ctx = canvas.getContext('2d');
  ctx.resetTransform();
  ctx.clearRect(0, 0, canvas.width, canvas.height);
  ctx.translate(canvas.width * 0.44, canvas.height * 0.52);
  const scale = canvas.height / 53;
  ctx.scale(scale, scale);
  drawBirdSprite(ctx, skin, admin, accessories);
}

export function initAdmin({ showAdmin, back, accountEdited, spectate }) {
  const modePicker = $('admin-game-mode');
  const gameplayForm = $('admin-gameplay-form');
  const gameplayFields = $('admin-gameplay-fields');
  const saveSettings = $('btn-admin-save-gameplay');
  const loadDefaults = $('btn-admin-reset-gameplay');
  const userForm = $('admin-user-form');
  const userList = $('admin-user-list');
  const choices = $('admin-accessory-choices');
  const grantAdmin = $('admin-grant');
  const xpInput = $('admin-user-xp');
  const gamesPanel = $('admin-games');
  const gamesList = $('admin-games-list');
  let profiles, defaults, fields;
  let page = 1, query = '';
  let users = [];
  let selectedUser = null;
  let searchId = 0;
  let loadingGames = false;
  let displayedGames = '';
  let loadingOnlineUsers = false;
  const status = message => { $('admin-err').textContent = message; };

  function openPanel(panel) {
    ++searchId;
    for (const name of ['gameplay', 'users', 'online-users', 'games']) {
      $(`admin-${name}`).hidden = panel !== name;
      $(`btn-admin-${name}`).setAttribute('aria-pressed', String(panel === name));
    }
    status('');
  }

  function renderSettings(values) {
    gameplayFields.replaceChildren();
    const endurance = modePicker.value === 'endurance';
    $('admin-gameplay-hint').textContent = endurance
      ? 'Changes apply to new runs. Endurance uses a fixed difficulty.' : 'Changes apply to new runs.';
    const groups = new Map();
    for (const field of fields) {
      if (endurance && field.ramp) continue;
      let group = groups.get(field.group);
      if (!group) {
        group = document.createElement('fieldset');
        const legend = document.createElement('legend');
        legend.textContent = field.group;
        group.append(legend);
        groups.set(field.group, group);
        gameplayFields.append(group);
      }
      const label = document.createElement('label');
      label.className = 'admin-control';
      label.textContent = field.label;
      const input = document.createElement('input');
      input.type = 'number';
      input.name = field.key;
      input.min = field.min;
      input.max = field.max;
      input.step = field.integer ? '1' : 'any';
      input.required = true;
      input.value = values[field.key];
      label.append(input);
      group.append(label);
    }
  }

  async function loadSettings() {
    saveSettings.disabled = loadDefaults.disabled = true;
    gameplayFields.replaceChildren();
    status('Loading game settings…');
    try {
      ({ modes: profiles, defaults, fields } = await adminRequest('/api/admin/gameplay'));
      renderSettings(profiles[modePicker.value]);
      saveSettings.disabled = loadDefaults.disabled = false;
      status('');
    } catch (error) { status(error.message); }
  }

  modePicker.addEventListener('change', () => {
    if (profiles) renderSettings(profiles[modePicker.value]);
    status('');
  });
  loadDefaults.addEventListener('click', () => {
    renderSettings(defaults[modePicker.value]);
    status('Defaults loaded. Save Settings to apply them.');
  });
  gameplayForm.addEventListener('submit', async event => {
    event.preventDefault();
    const mode = modePicker.value;
    const tuning = { ...profiles[mode] };
    for (const [key, value] of new FormData(gameplayForm)) tuning[key] = Number(value);
    saveSettings.disabled = loadDefaults.disabled = modePicker.disabled = true;
    try {
      profiles[mode] = await adminRequest(`/api/admin/gameplay/${mode}`, {
        method: 'PUT', headers: jsonHeaders, body: JSON.stringify(tuning),
      });
      renderSettings(profiles[mode]);
      status('Settings saved for new runs.');
    } catch (error) { status(error.message); }
    finally { saveSettings.disabled = loadDefaults.disabled = modePicker.disabled = false; }
  });

  function selectedAccessories() {
    let flags = 0;
    for (const input of choices.querySelectorAll('input:checked')) flags |= Number(input.value);
    return flags;
  }

  function updatePreview() {
    if (!selectedUser) return;
    const admin = selectedUser.admin || grantAdmin.checked;
    paintBird($('admin-bird-preview'), selectedUser.skin, admin, selectedAccessories());
    for (const option of choices.querySelectorAll('label')) {
      paintBird(option.querySelector('canvas'), selectedUser.skin, false, Number(option.querySelector('input').value));
    }
  }

  const rankedHistory = createRankedHistory($('admin-ranked-history'), '/api/admin/users/ranked-history');

  function selectUser(user) {
    if (user?.name !== selectedUser?.name) {
      if (user) rankedHistory.open(user.name);
      else rankedHistory.reset();
    }
    selectedUser = user;
    for (const button of userList.querySelectorAll('button')) {
      button.setAttribute('aria-pressed', String(button.dataset.name === user?.name));
    }
    $('admin-select-hint').hidden = !!user;
    userForm.hidden = !user;
    if (!user) return;
    setPlayerName($('admin-edit-name'), user.name, user.admin);
    $('admin-edit-summary').textContent = `Level ${user.level} · ${user.xp.toLocaleString()} XP`;
    xpInput.defaultValue = xpInput.value = String(user.xp);
    grantAdmin.disabled = grantAdmin.checked = user.admin;
    $('admin-grant-label').textContent = user.admin ? 'Admin access granted' : 'Grant admin access';
    for (const input of choices.querySelectorAll('input')) input.checked = Boolean(user.accessories & Number(input.value));
    updatePreview();
  }

  async function loadUsers(targetPage) {
    const id = ++searchId;
    $('btn-admin-prev').disabled = $('btn-admin-next').disabled = true;
    userList.replaceChildren();
    users = [];
    selectUser(null);
    status('Loading users…');
    try {
      const params = new URLSearchParams({ q: query, page: targetPage });
      const data = await adminRequest('/api/admin/users?' + params);
      if (id !== searchId) return;
      page = data.page;
      users = data.users;
      $('admin-page').textContent = `Page ${page} of ${data.pages} · ${data.total} users`;
      $('btn-admin-prev').disabled = page <= 1;
      $('btn-admin-next').disabled = page >= data.pages;
      for (const user of users) {
        const row = document.createElement('li');
        const button = document.createElement('button');
        const name = document.createElement('strong');
        const detail = document.createElement('span');
        button.type = 'button';
        button.dataset.name = user.name;
        button.setAttribute('aria-pressed', 'false');
        setPlayerName(name, user.name, user.admin);
        detail.textContent = `Lv ${user.level}${user.admin ? ' · Admin' : ''}`;
        button.append(name, detail);
        button.addEventListener('click', () => {
          selectUser(users.find(item => item.name === user.name));
          userForm.scrollIntoView({ block: 'nearest' });
        });
        row.append(button);
        userList.append(row);
      }
      status(data.total ? '' : 'No users match your search.');
    } catch (error) {
      if (id === searchId) status(error.message);
    }
  }

  for (const { flag, name } of ACCESSORY_OPTIONS) {
    const label = document.createElement('label');
    const input = document.createElement('input');
    const canvas = document.createElement('canvas');
    input.type = 'checkbox';
    input.value = flag;
    canvas.width = 138;
    canvas.height = 108;
    canvas.setAttribute('aria-hidden', 'true');
    label.append(canvas, input, name);
    choices.append(label);
  }
  choices.addEventListener('change', updatePreview);
  grantAdmin.addEventListener('change', updatePreview);
  userForm.addEventListener('submit', async event => {
    event.preventDefault();
    if (!selectedUser) return;
    const name = selectedUser.name;
    const edit = { name, grantAdmin: grantAdmin.checked, accessories: selectedAccessories() };
    if (xpInput.value !== xpInput.defaultValue) {
      const xp = xpInput.valueAsNumber;
      if (!Number.isSafeInteger(xp) || xp < 0) {
        status('Enter a non-negative whole XP total up to 9,007,199,254,740,991.');
        return;
      }
      edit.xp = xp;
    }
    const save = $('btn-admin-save-user');
    save.disabled = true;
    try {
      const updated = await adminRequest('/api/admin/users', {
        method: 'PUT', headers: jsonHeaders,
        body: JSON.stringify(edit),
      });
      users = users.map(user => user.name === name ? updated : user);
      const button = [...userList.querySelectorAll('button')].find(b => b.dataset.name === name);
      if (button) {
        setPlayerName(button.firstElementChild, updated.name, updated.admin);
        button.lastElementChild.textContent = `Lv ${updated.level}${updated.admin ? ' · Admin' : ''}`;
      }
      if (selectedUser?.name === name) selectUser(updated);
      accountEdited(name);
      status(`Saved changes for ${name}.`);
    } catch (error) { status(error.message); }
    finally { save.disabled = false; }
  });

  $('admin-search').addEventListener('submit', event => {
    event.preventDefault();
    query = $('admin-search-name').value.trim();
    loadUsers(1);
  });
  $('btn-admin-prev').addEventListener('click', () => loadUsers(page - 1));
  $('btn-admin-next').addEventListener('click', () => loadUsers(page + 1));
  $('btn-admin-gameplay').addEventListener('click', () => {
    openPanel('gameplay');
    if (!profiles) loadSettings();
  });
  $('btn-admin-users').addEventListener('click', () => {
    openPanel('users');
    loadUsers(page);
  });
  function renderGames(games) {
    const signature = JSON.stringify(games);
    if (signature === displayedGames) return;
    displayedGames = signature;
    const focused = document.activeElement?.dataset?.gameId;
    gamesList.replaceChildren(...games.map(game => {
      const item = document.createElement('li');
      const toolbar = document.createElement('div');
      toolbar.className = 'admin-toolbar';
      const title = document.createElement('h3');
      const solo = game.mode === 'easy' || game.mode === 'hard';
      title.textContent = solo ? (game.mode === 'hard' ? 'Solo Hard' : 'Solo Easy')
        : game.ranked ? 'Ranked 1v1' : game.mode === 'endurance' ? 'Endurance Co-op' : 'Unranked Race';
      toolbar.append(title);
      if (!solo) {
        const button = document.createElement('button');
        button.className = 'admin-button admin-primary';
        button.type = 'button';
        button.textContent = 'Spectate';
        button.dataset.gameId = game.id;
        button.setAttribute('aria-label', `Spectate ${title.textContent} with ${game.players.map(p => p.name).join(', ')}`);
        button.addEventListener('click', () => spectate(game));
        toolbar.append(button);
      }

      const details = document.createElement('p');
      details.textContent = solo ? 'In progress' :
        [game.inProgress ? 'In progress' : 'Waiting for a round', game.private ? 'Private lobby' : '',
          `${game.players.length} in lobby`].filter(Boolean).join(' · ');
      const names = document.createElement('ul');
      names.className = 'admin-game-players';
      for (const player of game.players) {
        const entry = document.createElement('li');
        entry.append(playerName(player.name, player.admin), player.spectator ? ' · Spectator' : '');
        names.append(entry);
      }
      item.append(toolbar, details, names);
      return item;
    }));
    if (focused) [...gamesList.querySelectorAll('button')]
      .find(button => button.dataset.gameId === focused)?.focus({ preventScroll: true });
  }

  async function loadGames() {
    if ($('admin').hidden || gamesPanel.hidden || loadingGames) return;
    loadingGames = true;
    const note = $('admin-games-status');
    if (!displayedGames) note.textContent = 'Loading games…';
    try {
      const { games } = await adminRequest('/api/admin/games', { cache: 'no-store' });
      if ($('admin').hidden || gamesPanel.hidden) return;
      renderGames(games);
      note.textContent = games.length ? '' : 'No games or lobbies are active.';
    } catch (error) {
      displayedGames = '';
      gamesList.replaceChildren();
      note.textContent = error.message;
    } finally { loadingGames = false; }
  }

  $('btn-admin-games').addEventListener('click', () => {
    openPanel('games');
    loadGames();
  });
  const onlinePanel = $('admin-online-users');
  const onlineList = $('admin-online-users-list');
  const onlineStatus = $('admin-online-users-status');
  const onlineVisible = () => !$('admin').hidden && !onlinePanel.hidden;

  async function loadOnlineUsers() {
    if (!onlineVisible() || loadingOnlineUsers) return;
    loadingOnlineUsers = true;
    try {
      const { users, admins = [] } = await adminRequest('/api/admin/online-users', { cache: 'no-store' });
      if (!onlineVisible()) return;
      onlineList.replaceChildren(...users.map(name => {
        const item = document.createElement('li');
        setPlayerName(item, name, admins.includes(name));
        return item;
      }));
      onlineStatus.textContent = users.length ? '' : 'No signed-in users are online.';
    } catch (error) {
      onlineList.replaceChildren();
      onlineStatus.textContent = error.message;
    } finally { loadingOnlineUsers = false; }
  }

  $('btn-admin-online-users').addEventListener('click', () => {
    openPanel('online-users');
    onlineList.replaceChildren();
    onlineStatus.textContent = 'Loading online users…';
    loadOnlineUsers();
  });
  setInterval(() => {
    loadGames();
    loadOnlineUsers();
  }, 3000);
  $('btn-admin-back').addEventListener('click', back);
  $('btn-admin-clear-chat').addEventListener('click', async () => {
    if (!confirm('Clear the entire chat history?')) return;
    const button = $('btn-admin-clear-chat');
    button.disabled = true;
    try {
      await adminRequest('/api/chat/clear', { method: 'POST' });
      status('Chat history cleared.');
    } catch (error) { status(error.message); }
    finally { button.disabled = false; }
  });

  return (panel = 'gameplay', message = '') => {
    showAdmin();
    openPanel(panel);
    if (panel === 'games') loadGames();
    else loadSettings();
    if (message) status(message);
  };
}
