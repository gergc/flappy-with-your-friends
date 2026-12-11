import { apiFetch, openStream, openSocket, releaseVersion as MY_BUILD } from './client-build.js';
// Flappy Bird web client: screens, game loop, MP over WebSocket, audio state.
import { Sim, PHASE, TICK, W, H } from './sim.js';
import { rankBadge, renderRankGuide } from './rank-badges.js';
import { createRankedHistory } from './ranked-history.js';
import { setPlayerName, playerName } from './player-name.js';
import { initAdmin } from './admin.js';
import { initChangelog } from './changelog.js';
import { initMultiplayer } from './multiplayer.js';
import { createCustomization } from './customization.js';
import { MULTIPLAYER_VERSION, ENDURANCE, ServerClock, RoundPrediction, updateGhosts, ghostPosition, ghostFlapFrame } from './netcode.js';
import { drawOverlay, ScoreFeedback } from './render.js';
import { drawBirdSprite, drawModeCardBird, wingBeat } from './birds.js';
import { WorldRenderer } from './world3d.js';
import { drawTitleFireworks } from './title-fireworks.js';
import { AudioEngine, MUSIC_MAX_LEVEL, TITLE_BPM } from './audio.js';

const $ = id => document.getElementById(id);
const changelog = initChangelog();
const audio = new AudioEngine();

const soloResults = $('solo-results');

// ---------- state ----------
let screen = 'menu';
let mp = false;
let quickPlay = false;
let rankedTrack = false;      // this lobby is the Competitive track
// Competitive matchmaking: true from connect until the matchmaker places me
// in a lobby (the FINDING MATCH overlay is up). Taps/SPACE do nothing while
// searching — there is no lobby to ready up in yet.
let searchingMatch = false;
// Competitive track: true once the ranked round has ended. The lobby is
// finished — the server kicks everyone out — so the results screen offers
// Return to Menu / Requeue instead of the ready-up controls, and taps/SPACE
// can no longer ready anyone up for a rematch in place.
let compRoundOver = false;
let sim = null;
let ws = null;
let myName = '';
let myPlayerId = null;
let accountName = '';         // signed-in account name (empty for guests)
let myAdmin = false;          // signed-in account carries the admin flag (server-verified)
let chatMessages = [];
let roundStarted = false;
let autoStartAt = null;
let displayedSeconds = null;
let runCoins = 0;
let coinGainTimer;
let myReady = false;
// True while I'm in the spectator slot: watching the round live, no ready-up,
// "Join next game" is my play path. Travels with the lobby snapshot.
let mySpectating = false;
let adminObserverId = null;
const ghosts = new Map();
let round = null;
let clock = null;
let pingSeq = 0;
let nextPingAt = 0;
const pendingPings = new Map();

function pingTick(now) {
  if (ws?.readyState !== WebSocket.OPEN || ws.bufferedAmount > 16384) return;
  for (const [id, at] of pendingPings) if (now - at > 5000) pendingPings.delete(id);
  if (now < nextPingAt) return;
  nextPingAt = now + (round ? 2000 : 500);
  const id = ++pingSeq;
  pendingPings.set(id, now);
  send({ type: 'ping', t: id });
}

let lastLobbyPlayers = [];        // latest lobby snapshot, for live score merging
let lobbyMode = null;
let lobbyHost = null;
let lobbyMinPlayers = 2;
let rosterDirty = false;          // new ghost scores landed; repaint next frame
let fps = 0, frames = 0, fpsAt = performance.now();
let camPan = 0;               // spectate camera pan in world px (MP, after death)
let solo = null;

// ---------- username cookie ----------
// Remembers the player's name between visits so they don't have to retype it.
const NAME_COOKIE = 'fwyf-name';
function getCookie(name) {
  const m = document.cookie.match(new RegExp('(?:^|; )' + name + '=([^;]*)'));
  return m ? decodeURIComponent(m[1]) : '';
}
let deviceName = /^Bird[0-9]{5}$/.test(getCookie(NAME_COOKIE)) ? getCookie(NAME_COOKIE)
  : 'Bird' + Math.floor(Math.random() * 90000 + 10000);
function guestName() { return deviceName; }
// ---------- account (username + password, server-side sessions) ----------
// Signed-in players are identified by their account everywhere (multiplayer
// join name, chat, leaderboard); the legacy cookie name is guest-only.
// The account also carries progression: XP/level and the equipped bird skin
// (server-authoritative; /api/auth/me serves the current snapshot).
let account = null;               // {name, level, xp, xpIntoLevel, xpForNextLevel, skin} | null
function mySkin() { return (account && account.skin) || 'default'; }

function syncMultiplayerName() {
  const player = $('mp-player');
  player.hidden = !!accountName;
  if (!accountName) player.textContent = `Playing as ${guestName()} · Guest`;
  const rating = $('mp-ranked-rating');
  if (account?.rank && account.rating != null) {
    const badge = rankBadge(account.rank, true);
    const label = document.createElement('small');
    label.className = 'rank-caption';
    label.textContent = 'Your Rank';
    rating.replaceChildren(label, badge, leaderboardNumber.format(account.rating) + ' Elo');
  } else {
    rating.textContent = accountName ? 'Loading rank…' : 'Sign in to play';
  }
}

function setAdmin(isAdmin) {
  if (myAdmin === isAdmin) return;
  myAdmin = isAdmin;
  $('btn-admin').hidden = !myAdmin;
  // the online-users plate is only clickable for admins
  const plate = $('stat-online-plate');
  plate.disabled = !myAdmin;
  plate.title = myAdmin ? 'Users online right now — open the admin Online Users tab' : 'Users online right now';
  renderChat(chatMessages);
}

function applyAccountUI() {
  const rankSlot = $('account-rank');
  rankSlot.replaceChildren();
  if (account?.rank) rankSlot.append(rankBadge(account.rank, true));
  rankSlot.hidden = !account?.rank;
  const signedIn = !!accountName;
  $('btn-login').hidden = signedIn;
  $('btn-profile').hidden = !signedIn;
  const profile = $('title-profile');
  profile.querySelector('.title-identity').hidden = !signedIn;
  profile.querySelector('.title-progress').hidden = !signedIn;
  profile.querySelector('.guest-invitation').hidden = signedIn;
  $('btn-logout').hidden = !signedIn;
  profile.hidden = false;
  const customize = $('btn-customization');
  if (signedIn && customize.parentElement !== profile) profile.append(customize);
  else if (!signedIn && customize.parentElement === profile) $('btn-mp').after(customize);
  if (!$('multiplayer').hidden) syncMultiplayerName();
  // The global chat is signed-in only: guests can read the transcript, but
  // the composer is locked until they log in (the server rejects guest posts).
  chatInput.disabled = !signedIn;
  chatInput.placeholder = signedIn ? 'Say something…' : 'Log in to chat';
  if (signedIn) {
    setPlayerName($('account-name'), accountName, myAdmin);
    myName = accountName;
    renderLevelPlate();
  } else renderTitleBird();
  customization.render();
}

function renderTitleBird() {
  const bird = $('title-bird');
  bird.dataset.theme = account?.wallet?.theme ?? 'classic';
  const ctx = bird.getContext('2d');
  ctx.clearRect(0, 0, bird.width, bird.height);
  ctx.save();
  ctx.translate(bird.width / 2, bird.height * .54);
  ctx.scale(3.3, 3.3);
  drawBirdSprite(ctx, mySkin(), account?.admin, (account?.accessories ?? 0) | (account?.wallet?.equipped ?? 0));
  ctx.restore();
}

function renderLevelPlate() {
  if (!account) return;
  renderTitleBird();
  $('title-coins').textContent = (account.wallet?.coins ?? 0).toLocaleString() + ' coins';
  $('title-elo').textContent = account.rating == null ? '' : leaderboardNumber.format(account.rating) + ' Elo';
  $('level-badge').textContent = 'LV ' + account.level;
  const need = account.xpForNextLevel;
  const pct = need > 0 ? Math.min(100, Math.round((account.xpIntoLevel / need) * 100)) : 100;
  $('xp-fill').style.width = pct + '%';
  $('xp-text').textContent = need > 0
    ? `${account.xpIntoLevel} / ${need} XP`
    : 'MAX LEVEL';
}

async function syncAccount() {
  const res = await apiFetch('/api/auth/me');
  if (!res.ok && res.status !== 401) throw new Error('Account lookup failed.');
  const d = res.ok ? await res.json() : null;
  accountName = d?.name || '';
  setAdmin(!!accountName && d.admin === true);
  account = accountName ? {
    name: d.name,
    level: d.level || 0,
    xp: d.xp || 0,
    xpIntoLevel: d.xpIntoLevel || 0,
    xpForNextLevel: d.xpForNextLevel || 0,
    skin: d.skin || 'default',
    admin: d.admin === true,
    accessories: d.accessories ?? 0,
    wallet: d.wallet ?? null,
    rating: d.rating ?? null,
    rank: d.rank ?? null,
    ratedGames: d.ratedGames ?? 0,
  } : null;
  if (!accountName) {
    settingsSyncedFor = '';
  } else if (settingsSyncedFor !== accountName) {
    const owner = accountName;
    const response = await apiFetch('/api/settings/me');
    if (!response.ok) throw new Error('Account settings unavailable.');
    const settings = await response.json();
    if (owner === accountName) {
      applyRemoteSettings(settings);
      settingsSyncedFor = owner;
    }
  }
}

async function refreshAccount() {
  try { await syncAccount(); }
  catch { showToast('Could not refresh your account or preferences.'); }
  applyAccountUI();
  changelog.refresh();
}

// Small floating notice (XP earned, level up, skin problems).
let toastTimer = null;
function showToast(text, ms = 3500) {
  const el = $('toast');
  el.textContent = text;
  el.hidden = false;
  clearTimeout(toastTimer);
  toastTimer = setTimeout(() => { el.hidden = true; }, ms);
}

const authDialog = $('auth');
const loginForm = $('auth-login-form');
const signupForm = $('auth-signup-form');
let submittingAuth = false;

function showAuthForm(signup) {
  loginForm.hidden = signup;
  signupForm.hidden = !signup;
  $('auth-title').textContent = signup ? 'Create an account' : 'Sign in';
  $('auth-switch-label').textContent = signup ? 'Already have an account?' : 'New player?';
  $('btn-auth-switch').textContent = signup ? 'Sign in' : 'Sign up';
  $('auth-err').textContent = '';
  (signup ? signupForm : loginForm).elements.username.focus();
}

function openAuth() {
  authDialog.showModal();
  showAuthForm(false);
}
$('btn-login').addEventListener('click', openAuth);
$('btn-auth-back').addEventListener('click', () => authDialog.close());
$('btn-auth-switch').addEventListener('click', () => showAuthForm(signupForm.hidden));
authDialog.addEventListener('cancel', event => { if (submittingAuth) event.preventDefault(); });
authDialog.addEventListener('close', () => { loginForm.reset(); signupForm.reset(); });

for (const form of [loginForm, signupForm]) {
  form.addEventListener('submit', async event => {
    event.preventDefault();
    if (submittingAuth) return;
    const name = form.elements.username.value.trim();
    if (!name) { $('auth-err').textContent = 'Enter a username.'; form.elements.username.focus(); return; }
    submittingAuth = true;
    const buttons = authDialog.querySelectorAll('button');
    for (const button of buttons) button.disabled = true;
    $('auth-err').textContent = '';
    try {
      const res = await apiFetch(form === loginForm ? '/api/auth/login' : '/api/auth/signup', {
        method: 'POST', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ name, password: form.elements.password.value }),
      });
      const data = await res.json().catch(() => ({}));
      if (!res.ok || !data.name) {
        $('auth-err').textContent = data.error || 'Could not complete the request.';
        return;
      }
      accountName = data.name;
      setAdmin(data.admin === true);
      authDialog.close();
      openChatStream();
      refreshAccount();
    } catch {
      $('auth-err').textContent = 'Could not reach the server.';
    } finally {
      submittingAuth = false;
      for (const button of buttons) button.disabled = false;
    }
  });
}
$('btn-logout').addEventListener('click', async () => {
  try {
    const response = await apiFetch('/api/auth/logout', { method: 'POST' });
    if (!response.ok) throw new Error();
  } catch {
    showToast('Sign-out failed. Please try again.');
    return;
  }
  accountName = '';
  account = null;
  setAdmin(false);
  myName = '';
  settingsSyncedFor = '';
  applyAccountUI();
  await restoreGuestSettings();
  changelog.refresh();
});


// ---------- canvas ----------
const cv = $('cv');
const ctx = cv.getContext('2d');
const worldCanvas = $('world-cv');
const menuCanvas = $('menu-world');
const menuBirdCanvas = $('menu-birds');
const world = new WorldRenderer(worldCanvas);
const menuWorld = new WorldRenderer(menuCanvas);
const menuBirds = new WorldRenderer(menuBirdCanvas, { transparent: true });
cv.width = 720; cv.height = 1200;   // backing store, resized by fit() for DPI

// Extra horizontal room shows the course behind the bird.
let viewW = 360;               // visible world width in world px (set by fit)

// Size the canvas to the viewport AND the device pixel ratio, so the game
// stays crisp under OS display scaling, browser zoom, and high-DPI screens.
function fit() {
  const availW = Math.max(1, window.innerWidth - $('sidebar').offsetWidth);
  const availH = Math.max(1, window.innerHeight);
  const scale = Math.min(availW / 360, availH / 600);
  viewW = availW / scale;
  const cssW = availW;
  const cssH = Math.max(1, Math.floor(600 * scale));
  cv.style.width = cssW + 'px';
  cv.style.height = cssH + 'px';
  worldCanvas.style.width = cssW + 'px';
  worldCanvas.style.height = cssH + 'px';
  const dpr = Math.min(window.devicePixelRatio || 1, 3);
  const bw = Math.max(1, Math.round(cssW * dpr));
  const bh = Math.max(1, Math.round(cssH * dpr));
  if (cv.width !== bw || cv.height !== bh) { cv.width = bw; cv.height = bh; }
  if (worldCanvas.width !== bw || worldCanvas.height !== bh) { worldCanvas.width = bw; worldCanvas.height = bh; }
  const menuW = Math.max(1, Math.round(window.innerWidth * Math.min(dpr, 2)));
  const menuH = Math.max(1, Math.round(window.innerHeight * Math.min(dpr, 2)));
  for (const layer of [menuCanvas, menuBirdCanvas]) {
    if (layer.width !== menuW || layer.height !== menuH) { layer.width = menuW; layer.height = menuH; }
  }
}
window.addEventListener('resize', fit);
fit();
// Re-fit when the user changes display scaling / zoom (dpr changes fire this).
if (window.matchMedia) {
  let lastDpr = window.devicePixelRatio;
  const dprWatch = window.matchMedia(`(resolution: ${lastDpr}dppx)`);
  const onDpr = () => { fit(); lastDpr = window.devicePixelRatio; };
  if (dprWatch.addEventListener) dprWatch.addEventListener('change', onDpr);
  else if (dprWatch.addListener) dprWatch.addListener(onDpr);
}

// ---------- screens ----------
const menuContent = $('menu-content');
const menuPanels = [...menuContent.children];
const titleViews = new Set(menuPanels.map(panel => panel.id === 'main-menu-buttons' ? 'menu' : panel.id));
const settingsPanel = $('settings');
const gameSettings = $('game-settings');

function restoreSettingsPanel() {
  if (settingsPanel.parentElement === gameSettings) menuContent.append(settingsPanel);
}

function show(name) {
  if (name !== 'game') {
    if (gameSettings.open) gameSettings.close();
    restoreSettingsPanel();
  }
  if (screen === 'profile' && mp && name !== 'profile' && name !== 'game') closeGame();
  const changed = screen !== name;
  screen = name;
  const inTitleMenu = titleViews.has(name);
  $('menu').hidden = !inTitleMenu;
  const panelId = name === 'menu' ? 'main-menu-buttons' : name;
  for (const panel of menuPanels) panel.hidden = panel.id !== panelId;
  if (changed && inTitleMenu) menuContent.scrollTop = 0;
  if (name === 'multiplayer') syncMultiplayerName();
  if (name === 'menu' && account) renderLevelPlate();
  $('game').hidden = name !== 'game';
  $('btn-changelog').hidden = name !== 'menu';
  $('admin').hidden = name !== 'admin';
  if (inTitleMenu && !(name === 'profile' && mp)) {
    $('results').hidden = true;
    $('sidebar').hidden = true;
    $('readyup').hidden = true;
    $('matchmaking').hidden = true;
    refreshChat();
  }
}

function backToMainMenu() {
  const opener = $('main-menu-buttons').querySelector(`[aria-controls="${screen}"]`);
  show('menu');
  opener?.focus({ preventScroll: true });
}

function restoreTitleView(view) {
  if (view === 'multiplayer') openMultiplayer();
  else if (view === 'leaderboard') showLeaderboard();
  else show(view);
}

// The XP toast and the Customization page share the skin catalog.
let skinCatalog;
function loadSkinCatalog() {
  return skinCatalog ??= apiFetch('/api/skins')
    .then(async response => {
      if (!response.ok) throw new Error('Skin catalog unavailable');
      return (await response.json()).skins;
    })
    .catch(error => { skinCatalog = undefined; throw error; });
}

const customization = createCustomization({
  getAccount: () => account,
  isOpen: () => screen === 'customization',
  loadSkins: loadSkinCatalog,
  onEquip: renderLevelPlate,
});

let adminOrigin = 'menu';
const openAdmin = initAdmin({
  openChangelog: changelog.loadEditor,
  showAdmin: () => {
    if (titleViews.has(screen)) adminOrigin = screen;
    show('admin');
    $('btn-admin-back').focus();
  },
  back: () => {
    restoreTitleView(adminOrigin);
    $('btn-admin').focus({ preventScroll: true });
  },
  accountEdited: name => { if (accountName === name) refreshAccount(); },
  me: () => accountName,
  spectate: game => {
    if (!myAdmin || !accountName) return;
    audio.init().then(() => { audio.resume(); applyVolumes(); });
    myName = accountName;
    if (game.id.startsWith('solo-')) startSoloSpectate(game);
    else startMP(game.ranked, null, game.id);
  },
});
$('btn-admin').addEventListener('click', () => openAdmin());

// clicking the "users online" plate on the main menu opens the admin
// Online Users tab (admins only; the plate is disabled for everyone else)
$('stat-online-plate').addEventListener('click', () => {
  if (myAdmin) openAdmin('online-users');
});

// ---------- leaderboard ----------
const leaderboardButtons = [...$('lb-categories').querySelectorAll('button')];
const leaderboardNumber = new Intl.NumberFormat(undefined, { maximumFractionDigits: 0 });
const defaultLeaderboardCategory = leaderboardButtons[0].dataset.category;
let leaderboardCategory = defaultLeaderboardCategory;
let leaderboardRequest;

function showLeaderboard(category = leaderboardCategory) {
  show('leaderboard');
  loadLeaderboard(category);
  leaderboardButtons.find(button => button.dataset.category === category)?.focus({ preventScroll: true });
}

async function loadLeaderboard(category) {
  leaderboardCategory = category;
  $('lb-content').scrollTop = 0;
  for (const button of leaderboardButtons) {
    button.setAttribute('aria-pressed', String(button.dataset.category === category));
  }
  leaderboardRequest?.abort();
  const request = new AbortController();
  leaderboardRequest = request;
  const ol = $('lb-list');
  const status = $('lb-status');
  const rankGuide = $('lb-ranks');
  rankGuide.hidden = true;
  ol.replaceChildren();
  ol.hidden = true;
  status.hidden = false;
  status.textContent = 'Loading rankings…';
  try {
    const res = await apiFetch('/api/leaderboard?category=' + category, { signal: request.signal });
    if (!res.ok) throw new Error('Leaderboard request failed');
    const { entries, ranks } = await res.json();
    if (request.signal.aborted || screen !== 'leaderboard') return;
    if (category === 'competitive') {
      renderRankGuide($('lb-rank-list'), ranks);
      rankGuide.hidden = false;
    }
    if (!entries.length) {
      status.textContent = category === 'level' ? 'No ranked accounts yet.'
        : category === 'competitive' ? 'No rated players yet — fly a Competitive round.'
        : category === 'endurance' ? 'No crew scores yet.' : 'No scores yet.';
      return;
    }
    const myNames = [myName, accountName, guestName()].filter(Boolean).map(name => name.toUpperCase());
    entries.forEach((entry, index) => {
      const names = entry.members ?? [entry.name];
      const row = document.createElement('li');
      row.classList.toggle('me', names.some(name => myNames.includes(name.toUpperCase())));
      const rank = document.createElement('span');
      rank.className = 'lb-rank';
      rank.textContent = index + 1;
      const name = document.createElement('span');
      name.className = 'lb-name';
      // Each name is its own link (crew entries list several) — clicking
      // opens that player's profile page.
      names.forEach((n, i) => {
        if (i) name.append(' · ');
        const link = document.createElement('a');
        link.href = '#';
        link.className = 'name-link';
        setPlayerName(link, n, entry.memberAdmins?.[i] ?? entry.admin);
        link.addEventListener('click', e => { e.preventDefault(); openProfile(n); });
        name.append(link);
      });
      const value = document.createElement('strong');
      value.className = 'lb-value';
      if (category === 'competitive') {
        // Show the bird rank alongside its Elo.
        value.append(rankBadge(entry.rank, true), ' · ' + leaderboardNumber.format(entry.rating));
      } else {
        value.textContent = category === 'level' ? 'Level ' + entry.level : leaderboardNumber.format(entry.score);
      }
      if (category === 'level') {
        const xp = document.createElement('small');
        xp.textContent = leaderboardNumber.format(entry.xp) + ' XP';
        value.append(xp);
      }
      row.append(rank, name, value);
      ol.append(row);
    });
    status.hidden = true;
    ol.hidden = false;
  } catch {
    if (!request.signal.aborted && screen === 'leaderboard')
      status.textContent = 'Could not load the leaderboard.';
  }
}
for (const button of leaderboardButtons)
  button.addEventListener('click', () => loadLeaderboard(button.dataset.category));

// ---------- player profiles ----------
// Anywhere a player's name appears — leaderboard, chat, lobby cards, the
// account widget — it's clickable and opens this page: the account's
// progression plus the "User Stats" block from GET /api/profile.
const profileStatRows = [
  ['🐦', 'Flaps', 'flaps flown, all time'],
  ['🎮', 'Rounds played', 'multiplayer rounds'],
  ['👑', 'Race wins', 'topped the board'],
  ['🔢', 'Pipes cleared', 'multiplayer, all time'],
  ['🏆', 'Best single player', 'pipes in one run'],
  ['🏁', 'Best race', 'pipes in one run'],
];

const profileHistory = createRankedHistory($('profile-ranked-history'), '/api/profile/ranked-history');
let profileRequest = 0;
let profileOrigin = 'menu';
let profileOpener;
async function openProfile(name) {
  if (screen === 'game' && matchedRankedLobby()) return;
  name = (name || '').trim();
  if (!name) return;
  if (screen !== 'profile') {
    profileOrigin = adminObserverId ? 'admin-games' : screen === 'game' ? 'game' : titleViews.has(screen) ? screen : 'menu';
    profileOpener = document.activeElement;
  }
  if (adminObserverId) closeGame();
  show('profile');
  $('btn-profile-back').focus();
  const request = ++profileRequest;
  profileHistory.reset();
  const status = $('profile-status');
  $('profile-stats').replaceChildren();
  $('profile-card').hidden = $('profile-stats-head').hidden = true;
  $('profile-level').hidden = true;
  setPlayerName($('profile-name'), name, false);
  status.hidden = false;
  status.textContent = 'Loading profile…';
  try {
    const res = await apiFetch('/api/profile?name=' + encodeURIComponent(name));
    if (request !== profileRequest) return;
    if (res.status === 404) { status.textContent = `No player named “${name}” yet.`; return; }
    if (!res.ok) throw new Error();
    const profile = await res.json();
    if (request !== profileRequest) return;
    renderProfile(profile);
    profileHistory.open(profile.name);
  } catch {
    if (request === profileRequest) status.textContent = 'Could not load that profile.';
  }
}

function renderProfile(d) {
  $('profile-card').hidden = $('profile-stats-head').hidden = false;
  $('profile-status').hidden = true;
  setPlayerName($('profile-name'), d.name, d.admin);
  $('profile-coins').hidden = d.coins == null;
  $('profile-coins').textContent = d.coins == null ? '' : d.coins.toLocaleString() + ' coins';
  // The bird wearing the player's equipped skin — the same sprite the game
  // draws, on the same backing-store math as the skin cards.
  const cvs = $('profile-bird');
  const c = cvs.getContext('2d');
  c.setTransform(1, 0, 0, 1, 0, 0);
  c.clearRect(0, 0, cvs.width, cvs.height);
  c.setTransform(3, 0, 0, 3, 62, 72);
  c.rotate(-0.12);
  drawBirdSprite(c, d.skin || 'default', d.admin, d.accessories);

  if (d.level != null) {
    $('profile-level').hidden = false;
    $('profile-badge').textContent = 'LV ' + d.level;
    const need = d.xpForNextLevel;
    const pct = need > 0 ? Math.min(100, Math.round((d.xpIntoLevel / need) * 100)) : 100;
    $('profile-xp-fill').style.width = pct + '%';
    $('profile-xp-text').textContent = need > 0
      ? `${d.xpIntoLevel} / ${need} XP`
      : 'MAX LEVEL';
  }

  const values = [d.flaps, d.rounds, d.wins, d.pipes, d.bestSolo, d.bestRace];
  const wrap = $('profile-stats');
  profileStatRows.forEach(([icon, label, hint], i) => {
    const row = document.createElement('div');
    row.className = 'ustat';
    row.title = hint;
    const lab = document.createElement('span');
    lab.className = 'ustat-label';
    lab.textContent = icon + ' ' + label;
    const val = document.createElement('strong');
    val.className = 'ustat-value';
    val.textContent = leaderboardNumber.format(values[i] || 0);
    row.append(lab, val);
    wrap.append(row);
  });
  const rating = $('profile-rating');
  rating.hidden = !d.rank || (d.level == null && !d.ratedGames);
  if (!rating.hidden) {
    rating.replaceChildren(rankBadge(d.rank, true), leaderboardNumber.format(d.rating) + ' Elo');
    rating.title = d.ratedGames + ' rated matches';
  }
}
$('btn-profile-back').addEventListener('click', () => {
  if (profileOrigin === 'game' && mp) { show('game'); fit(); }
  else if (profileOrigin === 'admin-games') returnToAdminGames();
  else restoreTitleView(profileOrigin === 'game' ? 'menu' : profileOrigin);
  if (profileOpener?.isConnected && !$('menu').hidden) profileOpener.focus({ preventScroll: true });
});

// ---------- global chat (main menu, server-stored) ----------
// History comes from GET /api/chat; new messages POST there too. The menu
// polls while it is visible so everyone sees the same transcript; the server
// keeps the last 200 messages in a JSON file.
const chatLog = $('chat-log');
const chatInput = $('chat-input');

function renderChat(messages) {
  chatMessages = messages;
  chatLog.textContent = '';
  if (!messages.length) {
    const li = document.createElement('li');
    li.className = 'empty';
    li.textContent = 'No messages yet — say hi!';
    chatLog.append(li);
    return;
  }
  const me = accountName || guestName();
  for (const m of messages) {
    const li = document.createElement('li');
    if (m.name === me) li.className = 'me';
    const meta = document.createElement('div');
    meta.className = 'meta';
    const who = document.createElement('span');
    who.className = 'who';
    // "<Name - Level X>" — the level is stamped server-side; guests have none.
    // The name links to that player's profile page.
    const link = document.createElement('a');
    link.href = '#';
    link.className = 'name-link';
    setPlayerName(link, m.name, m.admin);
    link.addEventListener('click', e => { e.preventDefault(); openProfile(m.name); });
    if (m.rank) who.append(rankBadge(m.rank), ' ');
    who.append(link);
    if (m.level != null) who.append(` - Level ${m.level}`);
    const when = document.createElement('span');
    when.className = 'when';
    const t = new Date(m.whenUtc);
    // Full date + time ("1/1/2026, 11:03 AM"): chat history spans days, so a
    // bare time was ambiguous about which day a message landed.
    when.textContent = isNaN(t) ? ''
      : t.toLocaleDateString([], { month: 'numeric', day: 'numeric', year: 'numeric' })
        + ', ' + t.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    meta.append(who, when);
    // Admin moderation: a little red ✕ on every message deletes it for
    // everyone (the server re-checks adminship; the chat stream repaints
    // the transcript). Regular players never see the button.
    if (myAdmin && m.id != null) {
      const del = document.createElement('button');
      del.className = 'chat-del';
      del.textContent = '✕';
      del.title = `Delete ${m.name}'s message (admin)`;
      del.setAttribute('aria-label', `Delete ${m.name}'s message`);
      del.addEventListener('click', () => deleteChatMessage(m.id));
      meta.append(del);
    }
    const txt = document.createElement('div');
    txt.className = 'txt';
    txt.textContent = m.text;   // textContent, never innerHTML — user input
    li.append(meta, txt);
    chatLog.append(li);
  }
  chatLog.scrollTop = chatLog.scrollHeight;   // newest at the bottom
}

async function refreshChat() {
  try {
    const res = await apiFetch('/api/chat');
    if (!res.ok) return;
    const data = await res.json();
    renderChat(data.messages || []);
  } catch { /* server unreachable: keep whatever is on screen */ }
}

async function postChat() {
  const text = chatInput.value.trim().slice(0, 200);
  if (!text) return;
  // Signed-in only — the server rejects guest posts; this keeps the UX honest
  // even if the disabled input is ever bypassed.
  if (!accountName) { showToast('Log in to chat.'); return; }
  chatInput.value = '';
  try {
    const res = await apiFetch('/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name: accountName, text }),
    });
    if (res.ok) await refreshChat();   // pull the transcript back, newest last
    else if (res.status === 401) showToast('Log in to chat.');
  } catch { /* ignore: the next poll repaints the transcript */ }
}

// Delete one chat message (admins only — the server re-checks). A success
// bumps the server's chat version, so the open stream repaints for everyone;
// the explicit refresh just makes it instant for the admin who clicked.
async function deleteChatMessage(id) {
  try {
    const res = await apiFetch('/api/chat/delete', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ id }),
    });
    if (res.ok) await refreshChat();
    else showToast(res.status === 401 || res.status === 403
      ? 'Sign in as an admin to delete messages.'
      : 'Could not delete that message.');
  } catch { showToast('Could not reach the server.'); }
}

$('chat-form').addEventListener('submit', e => { e.preventDefault(); postChat(); });
$('chat-toggle').addEventListener('click', () => $('chat').classList.add('open'));
$('chat-close').addEventListener('click', () => $('chat').classList.remove('open'));

// Chat freshness: new messages arrive by server-sent event (they land the
// moment a friend posts — the old 4 s poll made chat feel broken). The poll
// remains as a fallback for networks that can't hold the stream open, and it
// only runs while the stream has been quiet for a while.
let lastChatPush = 0;
let chatStream;
function openChatStream() {
  chatStream?.close();
  try {
    chatStream = openStream('/api/chat/stream');
    chatStream.onmessage = e => {
      lastChatPush = Date.now();
      try { renderChat(JSON.parse(e.data).messages || []); } catch { }
    };
    // On error the browser reconnects on its own; nothing to do here.
  } catch { /* no EventSource: the fallback poll below covers chat */ }
}
setInterval(() => {
  if (!$('menu').hidden && Date.now() - lastChatPush > 10000) refreshChat();
}, 4000);

// ---------- main-menu plates: users online + all-time flap count ----------
// Near-real time over server-sent events (the same pattern as chat): the
// stream pushes the moment either number changes. A slow poll remains as a
// fallback for networks that can't hold the stream open, and it only runs
// while the menu is up and the stream has been quiet.
function paintStats(d) {
  $('stat-online-count').textContent = Number(d.players || 0).toLocaleString();
  $('stat-flap-count').textContent = Number(d.flaps || 0).toLocaleString();
}
let lastStatsPush = 0;
function openStatsStream() {
  try {
    const es = openStream('/api/stats/stream');
    es.onmessage = e => {
      lastStatsPush = Date.now();
      try { paintStats(JSON.parse(e.data)); } catch { }
    };
    // On error the browser reconnects on its own; nothing to do here.
  } catch { /* no EventSource: the fallback poll below covers the plates */ }
}
async function refreshStats() {
  try {
    const res = await apiFetch('/api/stats', { cache: 'no-store' });
    if (res.ok) paintStats(await res.json());
  } catch { /* server unreachable: keep whatever is on screen */ }
}
setInterval(() => {
  if (!$('menu').hidden && Date.now() - lastStatsPush > 10000) refreshStats();
}, 5000);

function startSP(difficulty = 'easy') {
  closeGame();
  roundStarted = false;
  ghosts.clear();
  sim = new Sim(0, { difficulty });
  $('sidebar').hidden = true;
  $('results').hidden = true;
  $('readyup').hidden = true;
  soloResults.hidden = true;
  $('solo-board').hidden = true;
  $('solo-status').hidden = true;
  // Undo anything a spectated run's result card changed (it hides Retry and
  // renames the exit): a player's own run gets the standard card back.
  $('btn-solo-retry').hidden = false;
  $('btn-solo-menu').textContent = 'Back to Menu';
  refreshModeLabel();
  show('game');
  fit();
  audio.resume();
  audio.setTrack('title');

  const proto = location.protocol === 'https:' ? 'wss://' : 'ws://';
  const socket = ws = openSocket(proto + location.host + '/ws/solo');
  const run = solo = { status: 'connecting', prediction: null, heardAt: performance.now() };
  socket.onopen = () => {
    if (ws !== socket) return;
    send({ type: 'soloJoin', difficulty, build: MY_BUILD, name: accountName || guestName() });
  };
  socket.onmessage = e => {
    if (ws !== socket || run.status === 'finished' || run.status === 'failed') return;
    const message = JSON.parse(e.data);
    const now = performance.now();
    if (message.type === 'soloStart' && run.status === 'connecting') {
      run.prediction = new RoundPrediction(message, 0, null, difficulty);
      run.status = 'ready';
      sim = run.prediction.sim;
      resetCoinHud(true);
      const level = gameplayMusicLevel();
      audio.startRun(sim.hardSolo ? level : 0);
      audio.setGameplay(level);
    } else if (message.type === 'coinProgress' && message.roundId === run.prediction?.id) {
      showCoinProgress(message);
    } else if (message.type === 'error') {
      soloConnectionLost(message.reason);
    } else if (run.status === 'playing' && (message.type === 'soloState' || message.type === 'soloResult')) {
      const final = message.type === 'soloResult';
      if (!run.prediction.reconcile(message.state, now, final)) return;
      run.heardAt = now;
      if (final) {
        run.status = 'finished';
        showSoloResult(message.result);
      }
    }
  };
  socket.onclose = () => {
    if (ws === socket) soloConnectionLost();
  };
}

function soloConnectionLost(reason = null) {
  if (!solo || solo.status === 'finished' || solo.status === 'failed') return;
  resetCoinHud(false);
  if (solo.spectating) {
    // Admin watching: there is no run to retry — head back to the list with
    // whatever the server said (a closed run, a lost connection).
    solo.status = 'failed';
    ws?.close();
    returnToAdminGames(reason ?? 'Connection lost while spectating the run.');
    return;
  }
  solo.status = 'failed';
  ws?.close();
  $('solo-results-title').textContent = 'Solo run interrupted';
  $('solo-coins').hidden = true;
  $('solo-final-score').parentElement.hidden = true;
  $('solo-status').textContent = reason
    ?? 'Connection lost. Retry to start a new run. A result may already have been saved if the run ended.';
  $('solo-status').hidden = false;
  soloResults.hidden = false;
  audio.setTrack('title');
}

// Admin spectating a single-player run: the server replays the authoritative
// run stream (the same soloStart/soloState/soloResult the player receives) to
// the observer socket. Pure playback — no flaps are sent — and the run's end
// is the exit: the result card offers the way back to Active Games.
function startSoloSpectate(game) {
  closeGame();
  roundStarted = false;
  ghosts.clear();
  sim = new Sim(0, { difficulty: game.mode });
  const run = solo = { status: 'connecting', prediction: null, heardAt: performance.now(), spectating: true };
  $('sidebar').hidden = true;
  $('results').hidden = true;
  $('readyup').hidden = true;
  soloResults.hidden = true;
  $('solo-board').hidden = true;
  $('solo-status').hidden = true;
  refreshModeLabel();
  show('game');
  fit();
  audio.resume();
  audio.setTrack('title');

  const proto = location.protocol === 'https:' ? 'wss://' : 'ws://';
  const socket = ws = openSocket(proto + location.host
    + '/ws/admin/spectate?' + new URLSearchParams({ id: game.id }));
  socket.onopen = () => {
    if (ws !== socket) return;
    send({ type: 'join', name: myName, version: MULTIPLAYER_VERSION, build: MY_BUILD });
  };
  socket.onmessage = e => {
    if (ws !== socket || run.status === 'finished' || run.status === 'failed') return;
    const message = JSON.parse(e.data);
    const now = performance.now();
    if (message.type === 'soloStart' && run.status === 'connecting') {
      run.prediction = new RoundPrediction({ ...message, spectating: true }, 0, null, game.mode);
      run.status = 'playing';
      run.heardAt = now;
      sim = run.prediction.sim;
      const level = gameplayMusicLevel();
      audio.startRun(sim.hardSolo ? level : 0);
      audio.setGameplay(level);
    } else if (message.type === 'error') {
      soloConnectionLost(message.reason);
    } else if (run.status === 'playing' && (message.type === 'soloState' || message.type === 'soloResult')) {
      const final = message.type === 'soloResult';
      if (!run.prediction.reconcile(message.state, now, final)) return;
      run.heardAt = now;
      run.appearance = message.state.players?.[0];
      if (final) {
        run.status = 'finished';
        showSoloResult(message.result, true);
      }
    }
  };
  socket.onclose = () => {
    if (ws !== socket) return;
    // Normal end: the server delivered soloResult and closed — the result card
    // owns the exit. Anything else while watching is a lost connection.
    soloConnectionLost(run.status === 'finished' ? null : 'Connection lost while spectating the run.');
  };
}

function startMP(ranked = false, lobby = null, observerId = null) {
  solo = null;
  mp = true;
  rankedTrack = ranked;
  quickPlay = !ranked && lobby === null && observerId === null;
  adminObserverId = observerId;
  round = null;
  myPlayerId = null;
  clock = new ServerClock();
  pendingPings.clear();
  nextPingAt = 0;
  roundStarted = false;
  myReady = false;
  mySpectating = !!adminObserverId;
  ghosts.clear();
  lastLobbyPlayers = [];
  lobbyMode = null;
  lobbyHost = null;
  lobbyMinPlayers = 2;
  rosterDirty = false;
  searchingMatch = rankedTrack && !adminObserverId;
  if (searchingMatch) audio.resume();
  compRoundOver = false;
  $('matchmaking').hidden = !searchingMatch;
  if (searchingMatch) {
    $('matchmaking-hint').textContent = 'Searching for opponents near your rating…';
    $('matchmaking-detail').textContent = '';
  }
  sim = new Sim(0);
  sim.state = PHASE.Ready;
  $('sidebar').hidden = true;
  $('results').hidden = true;
  $('readyup').hidden = true;          // appears once the first lobby lands
  soloResults.hidden = true;
  refreshModeLabel();
  show('game');
  fit();
  connect(lobby);
}

// ---------- multiplayer ----------
function connect(lobby) {
  ws?.close();
  const proto = location.protocol === 'https:' ? 'wss://' : 'ws://';
  const path = adminObserverId ? '/ws/admin/spectate?' + new URLSearchParams({ id: adminObserverId })
    : rankedTrack ? '/ws?track=ranked' : '/ws';
  const socket = ws = openSocket(proto + location.host + path);
  const requestedId = lobby?.id;
  socket.onopen = () => {
    if (ws !== socket) return;
    send({ type: 'join', name: myName, version: MULTIPLAYER_VERSION, build: MY_BUILD, lobby });
    lobby = null;
    pingTick(performance.now());
  };
  socket.onmessage = e => {
    if (ws === socket) handleMessage(JSON.parse(e.data), requestedId);
  };
  socket.onclose = () => {
    if (ws !== socket || !mp) return;
    // Competitive: the server deliberately closes the socket after the round
    // (the lobby is over). The results screen is the exit — don't paint this
    // as a lost connection.
    if (compRoundOver) return;
    returnToMultiplayer(adminObserverId ? 'That lobby closed or could not be reached.'
      : 'Connection lost. Rejoin the lobby to play again.');
  };
}

function send(obj) {
  if (adminObserverId && obj.type !== 'join' && obj.type !== 'ping') return;
  if (ws?.readyState === WebSocket.OPEN) ws.send(JSON.stringify(obj));
}

function handleMessage(m, requestedId) {
  const now = performance.now();
  switch (m.type) {
    case 'joined':
      if (m.version !== MULTIPLAYER_VERSION) {
        returnToMultiplayer('Multiplayer updated. Reload the page to join.');
        break;
      }
      myPlayerId = m.playerId;
      searchingMatch = false;
      $('matchmaking').hidden = true;   // matched: the ready-up screen takes over
      break;
    case 'matchmaking': {
      // Competitive track: the matchmaker is still looking for a lobby of
      // nearby ratings. Stale frames after a match landed are ignored.
      if (!mp || myPlayerId != null) break;
      searchingMatch = true;
      $('readyup').hidden = true;
      $('matchmaking').hidden = false;
      $('matchmaking-hint').textContent = m.widened
        ? 'Widening the search — any rating can match now.'
        : 'Searching for opponents near your rating…';
      const secs = Math.max(1, Math.round((m.waitingMs ?? 0) / 1000));
      $('matchmaking-detail').textContent = m.queued > 1
        ? `${m.queued} players in the queue · waiting ${secs}s`
        : `Waiting ${secs}s for a player to join you`;
      break;
    }
    case 'lobby': {
      if (rankedTrack && !adminObserverId && myPlayerId != null && m.players.length === 2) {
        const opponent = m.players.find(p => p.playerId !== myPlayerId);
        if (!lastLobbyPlayers.some(p => p.playerId === opponent?.playerId)) audio.matchFound();
      }
      lastLobbyPlayers = m.players;
      clock.observe(m.serverTimeMs, now);
      autoStartAt = m.autoStartAtMs ?? null;
      lobbyMode = m.mode;
      lobbyHost = m.hostId;
      lobbyMinPlayers = m.minPlayers ?? 2;
      const mine = m.players.find(p => p.playerId === myPlayerId);
      if (accountName && typeof mine?.admin === 'boolean') setAdmin(mine.admin);
      mySpectating = !!adminObserverId || !!mine?.spectator;
      myReady = !!mine?.ready;
      renderPlayerList($('roster'), mergeLiveScores(m.players.filter(p => !p.spectator)));
      if ($('sidebar').hidden && screen === 'game') {
        $('sidebar').hidden = false;
        fit();
      }
      refreshReadyup();
      stampResultsReady();
      refreshModeControls();
      refreshModeLabel();
      refreshCrew();
      break;
    }
    case 'roundStart':
      if (screen === 'profile' && mp) show('game');
      if (round && m.roundId <= round.id) break;
      clock.observe(m.serverTimeMs, now);
      round = new RoundPrediction(m, myPlayerId, clock);
      sim = round.sim;
      roundStarted = true;
      myReady = false;
      mySpectating = m.spectating;
      autoStartAt = null;
      resetCoinHud(!mySpectating);
      ghosts.clear();
      camPan = 0;
      $('results').hidden = true;
      $('readyup').hidden = true;
      refreshModeLabel();
      refreshCrew();
      audio.resume();
      audio.startRun();
      break;
    case 'roundState': {
      const previousTeam = round?.team;
      const previousScore = sim?.score ?? 0;
      if (round?.reconcile(m, now)) {
        updateGhosts(ghosts, m);
        rosterDirty = true;
        if (round.team) {
          refreshCrew();
          const best = round.team.bestScore ?? 0;
          if (previousTeam && previousTeam.pilotId !== myPlayerId && round.controlsBird && !round.confirmedDead) {
            showToast('You’re piloting', 1400);
            audio.pilotCue();
          } else if (previousTeam && round.team.playerIds.includes(myPlayerId)
            && liveScoreEnabled && previousScore <= best && sim.score > best) {
            showToast('New crew best!', 1600);
          }
        }
      }
      break;
    }
    case 'roundCanceled':
      if (m.roundId !== round?.id) break;
      round = null;
      resetCoinHud(false);
      roundStarted = false;
      ghosts.clear();
      sim = new Sim(0);
      $('results').hidden = true;
      refreshReadyup();
      refreshModeLabel();
      refreshCrew();
      break;
    case 'coinProgress':
      if (round?.id === m.roundId && !round.spectating && !round.finished) showCoinProgress(m);
      break;
    case 'flapSound':
      if (round?.id === m.roundId && !round.finished) audio.quack(true);
      break;
    case 'pong': {
      const sent = pendingPings.get(m.t);
      if (sent != null) {
        pendingPings.delete(m.t);
        clock.sample(sent, now, m.serverTimeMs);
      }
      break;
    }
    case 'roundResult':
      if (m.state) {
        if (!round?.reconcile(m.state, now, true)) break;
        updateGhosts(ghosts, m.state);
      } else if (!rankedTrack || m.forfeitedPlayerId == null) break;
      rosterDirty = true;
      $('readyup').hidden = true;
      if (rankedTrack) compRoundOver = true;   // the lobby is over: server kicks everyone out
      renderResults(m.standings, m.forfeitedPlayerId, m.rankedRecord);
      resetCoinHud(false);
      if (m.saveWarning) showToast(m.saveWarning, 8000);
      renderCoinAward('round-coins', adminObserverId ? 0 : m.coinsGained);
      refreshModeControls();
      refreshCrew();
      if (!adminObserverId) creditRoundXp(m.progress);
      break;
    case 'error':
      returnToMultiplayer(m.reason || 'Server error.',
        m.reason === 'Incorrect lobby password.' ? requestedId : null);
      break;
  }
}

// ---------- player lists (sidebar roster + ready-up score board) ----------
// One renderer feeds both panels: rows are keyed by player name and reused,
// with the row's `top` animated by CSS, so the board visibly reshuffles as
// scores change — survivors climb, dead birds sink as their scores freeze.
const PLIST_ROW = 50;   // 44 px row + 6 px gap (must match style.css)

function sortLivePlayers(players) {
  // Still-flying birds first (they can still outscore everyone), then by
  // score, then alphabetically. Between rounds everyone is "finished", so
  // this is simply best score first.
  return [...players].sort((a, b) => {
    const ad = a.finished ? 1 : 0, bd = b.finished ? 1 : 0;
    if (ad !== bd) return ad - bd;
    return b.score - a.score || a.name.localeCompare(b.name);
  });
}

function raceDisplayName(player) {
  return player.isNpc ? player.name + ' [BOT]' : player.name;
}

function renderPlayerList(ul, players) {
  const sorted = sortLivePlayers(players);
  let rows = ul._rows;
  if (!rows) rows = ul._rows = new Map();
  // Drop rows for players who left.
  for (const [id, li] of rows) {
    if (!sorted.some(p => p.playerId === id)) { li.remove(); rows.delete(id); }
  }
  sorted.forEach((p, i) => {
    let li = rows.get(p.playerId);
    if (!li) {
      li = document.createElement('li');
      li._bird = document.createElement('canvas');
      li._bird.className = 'bird';
      li._name = document.createElement('span');
      li._name.className = 'name';
      if (!p.isNpc) {
        li._name.title = 'View profile';
        li._name.addEventListener('click', () => openProfile(li._pname || ''));
      }
      li._lvl = document.createElement('span');
      li._lvl.className = 'lvl';
      li._score = document.createElement('span');
      li._score.className = 'score';
      li.append(li._bird, li._name, li._lvl, li._score);
      rows.set(p.playerId, li);
      ul.append(li);
    }
    const skin = p.skin || 'default';
    if (li._skin !== skin || li._admin !== p.admin || li._accessories !== p.accessories) {
      li._skin = skin;
      li._admin = p.admin;
      li._accessories = p.accessories;
      li._bird.width = 60; li._bird.height = 60;   // 2x the 30 px CSS box
      const c = li._bird.getContext('2d');
      c.setTransform(1.6, 0, 0, 1.6, 26, 30);      // world units -> backing px, bird centered
      drawBirdSprite(c, skin, p.admin, p.accessories);
    }
    li.classList.toggle('me', p.playerId === myPlayerId);
    li.classList.toggle('dead', !!p.finished);
    li._pname = p.name;
    setPlayerName(li._name, raceDisplayName(p), p.admin);
    li._lvl.textContent = p.level != null ? 'Lv ' + p.level : '';
    li._lvl.hidden = p.level == null;
    li._score.textContent = round?.team?.playerIds.includes(p.playerId)
      ? (p.playerId === round.team.pilotId ? 'Pilot' : 'Crew')
      : roundStarted || p.finished ? String(p.score) : (p.ready ? 'ready' : '…');
    li.style.top = (i * PLIST_ROW) + 'px';
  });
  ul.style.height = Math.max(1, sorted.length * PLIST_ROW - 6) + 'px';
}

// ---------- ready-up screen (waiting room between rounds) ----------
// Refresh the waiting-room cards from the current lobby snapshot.
function renderReadyupPlayers(players, wrap = $('readyup-players')) {
  wrap.textContent = '';
  for (const p of sortLivePlayers(players)) {
    const card = document.createElement('div');
    card.className = 'lobby-player';
    const cvs = document.createElement('canvas');
    cvs.width = 104; cvs.height = 104;            // 2x the 52 px CSS box
    const c = cvs.getContext('2d');
    c.setTransform(2, 0, 0, 2, 44, 52);           // world units -> backing px
    drawBirdSprite(c, p.skin || 'default', p.admin, p.accessories);
    const canOpenProfile = !p.isNpc && (!rankedTrack || !!adminObserverId);
    const name = document.createElement(canOpenProfile ? 'button' : 'span');
    name.className = 'ru-name';
    setPlayerName(name, raceDisplayName(p), p.admin);
    if (canOpenProfile) {
      name.type = 'button';
      name.title = 'View ' + p.name + "'s profile";
      name.addEventListener('click', () => openProfile(p.name));
    }
    const lvl = document.createElement('div');
    lvl.className = 'ru-level';
    lvl.textContent = p.isNpc ? 'Computer' : p.level != null ? 'Level ' + p.level : 'Guest';
    // Competitive track: the player's bird rank + rating under the level.
    const rank = document.createElement('div');
    rank.className = 'ru-level ru-rankbird';
    rank.title = 'Elo';
    rank.hidden = !rankedTrack || p.rating == null;
    if (!rank.hidden) {
      if (p.rank) rank.append(rankBadge(p.rank, true), ' · ');
      rank.append(leaderboardNumber.format(p.rating) + ' Elo');
    }
    // All-time MP win total, mirrored from the server's stats counters.
    const wins = document.createElement('div');
    wins.className = 'ru-level ru-wins';
    wins.title = 'Multiplayer race wins, all time';
    wins.textContent = '👑 ' + (p.wins || 0) + (p.wins === 1 ? ' win' : ' wins');
    const st = document.createElement('div');
    st.className = 'ru-status ' + (p.spectator ? 'spect' : (p.ready ? 'ready' : 'wait'));
    st.textContent = p.spectator ? 'SPECTATING' : (p.ready ? 'READY' : 'NOT READY');
    const identity = document.createElement('div');
    const details = document.createElement('div');
    details.className = 'lobby-details';
    details.append(lvl, wins, rank);
    identity.append(name, details);
    card.append(cvs, identity, st);
    wrap.append(card);
  }
}

// The ready-up screen owns the waiting room — and ONLY the waiting room:
// Hide it during the live course and while showing standings.
function readyupShouldShow() {
  if (!mp || roundStarted) return false;
  if (!$('results').hidden) return false;
  if (!lastLobbyPlayers.length) return false;
  return true;
}

function eligiblePlayers() {
  return lastLobbyPlayers.filter(p => !p.spectator);
}

function waitingForPlayers(count) {
  return count < lobbyMinPlayers ? `Waiting for players… (${count}/${lobbyMinPlayers})` : '';
}

function matchedRankedLobby() {
  return mp && rankedTrack && !roundStarted && !compRoundOver && !adminObserverId && eligiblePlayers().length === 2;
}

function refreshReadyup() {
  const want = readyupShouldShow();
  $('readyup').hidden = !want;
  if (!want) return;
  const merged = mergeLiveScores(lastLobbyPlayers);
  renderReadyupPlayers(merged);
  updateReadyButtons();
  $('readyup-title').textContent = mySpectating ? 'Spectating' : 'Ready Up';
  // Spectators don't ready up: their waiting-room screen swaps the Ready
  // toggle for a same-shaped "Join next game" button in the same slot.
  $('btn-readyup').hidden = mySpectating;
  const matched = matchedRankedLobby();
  $('ranked-forfeit-warning').hidden = !matched || myReady;
  $('btn-settings-ru').hidden = $('btn-readyup-menu').hidden = matched;
  $('btn-spectate').hidden = rankedTrack || mySpectating;
  $('btn-join-next-ru').hidden = !mySpectating || !!adminObserverId;
  // Admins keep the red Force Start button whatever their slot: pressing it
  // pulls them into the round and starts it for everyone.
  $('btn-force-start-ru').hidden = rankedTrack || !myAdmin || !!adminObserverId;
  $('readyup-hint').textContent = adminObserverId ? 'Watching this lobby. The round will appear when it starts.' : mySpectating
    ? 'You’re spectating — hit “Join next game” to fly the next round.'
    : myReady ? waitingForPlayers(eligiblePlayers().length) || 'Waiting for other players to ready up.'
    : matched ? '' : rankedTrack ? 'Waiting for your opponent…'
    : (lobbyMode === ENDURANCE
      ? 'Two or more players. Share one bird and pass control during the run.'
      : 'Ready up to race. A majority starts a 10-second countdown.');
  refreshModeControls();
}

const modePickers = document.querySelectorAll('[data-round-mode]');
for (const picker of modePickers) {
  picker.addEventListener('change', () => send({ type: 'setMode', mode: picker.value }));
}
function refreshModeControls() {
  const hidePicker = quickPlay || rankedTrack || !!adminObserverId;
  for (const picker of modePickers) {
    const label = picker.closest('label');
    if (label) label.hidden = hidePicker;
    picker.value = lobbyMode;
    picker.disabled = hidePicker || lobbyHost !== myPlayerId || !!round && !round.finished;
  }
}

function refreshModeLabel() {
  const label = $('game-mode');
  const watching = !!adminObserverId || !!solo?.spectating;
  const exit = watching ? 'Back to Active Games' : 'Main Menu';
  $('btn-menu').textContent = watching ? exit : 'Menu';
  $('btn-menu').title = watching ? exit : 'Back to menu';
  $('btn-readyup-menu').textContent = exit;
  $('btn-results-menu').textContent = exit;
  if (!mp) {
    const text = sim.hardSolo ? 'Single - Hard' : 'Single - Easy';
    label.textContent = solo?.spectating ? 'Spectating · ' + text : text;
    return;
  }
  const mode = round ? (round.endurance ? ENDURANCE : 'race') : lobbyMode;
  const text = rankedTrack ? 'Competitive - Race'
    : mode === ENDURANCE ? 'Unranked - Endurance Co-op'
    : mode === 'race' ? 'Unranked - Race' : '';
  const display = adminObserverId ? ['Spectating', text].filter(Boolean).join(' · ') : text;
  if (label.textContent !== display) label.textContent = display;
}

function refreshCrew() {
  $('field-wrap').classList.toggle('endurance-field', !!round?.endurance);
  const team = round?.team;
  const running = !!team && !round.finished && !round.confirmedDead;
  $('coop-controls').hidden = !running;
  if (!running) return;
  const pilot = lastLobbyPlayers.find(p => p.playerId === team.pilotId);
  const status = $('coop-status');
  const pilotName = round.controlsBird ? null : pilot?.name;
  const message = round.controlsBird ? 'You’re piloting' : (pilotName || 'Teammate') + ' is piloting';
  const admin = !!pilotName && !!pilot.admin;
  if (status.textContent !== message || !!status.querySelector('.admin-name') !== admin) {
    if (pilotName) status.replaceChildren(playerName(pilotName, admin), ' is piloting');
    else status.textContent = message;
  }
  const best = $('crew-best');
  best.hidden = !liveScoreEnabled;
  const record = 'Crew best ' + Math.max(team.bestScore ?? 0, sim.score);
  if (best.textContent !== record) best.textContent = record;
  const targets = lastLobbyPlayers.filter(p => p.playerId !== myPlayerId && team.playerIds.includes(p.playerId));
  $('coop-pass').hidden = !round.controlsBird || !targets.length;
  if ($('coop-pass').hidden) return;
  const select = $('coop-target');
  const key = JSON.stringify(targets.map(p => [p.playerId, p.name, p.admin]));
  if (select.dataset.options === key) return;
  const selected = select.value;
  select.replaceChildren(...targets.map(p => setPlayerName(new Option(p.name, p.playerId), p.name, p.admin)));
  if (targets.some(p => String(p.playerId) === selected)) select.value = selected;
  select.dataset.options = key;
  colorCrewTarget();
}

function colorCrewTarget() {
  const select = $('coop-target');
  select.classList.toggle('admin-name', select.selectedOptions[0]?.classList.contains('admin-name') === true);
}
$('coop-target').addEventListener('change', colorCrewTarget);

function passControl() {
  const message = round?.passTo(Number($('coop-target').value));
  if (!message || ws?.readyState !== WebSocket.OPEN) return false;
  send(message);
  return true;
}
$('btn-pass-control').addEventListener('click', passControl);

// End-of-round standings use the SAME player cards as the ready-up screen —
// bird sprite, name, level — plus rank and score. The old plain text rows
// read as a colder, unrelated screen.
function renderResults(standings, forfeitedPlayerId, rankedRecord) {
  const record = $('ranked-record');
  const opponent = standings.find(player => player.playerId !== myPlayerId);
  record.hidden = !rankedRecord || !opponent;
  if (record.hidden) record.replaceChildren();
  else record.replaceChildren('vs. ', playerName(opponent.name, opponent.admin),
    ` · ${rankedRecord.wins}W / ${rankedRecord.losses}L`);
  const ol = $('standings');
  ol.textContent = '';
  const teamResult = $('team-result');
  teamResult.hidden = !round?.endurance;
  if (round?.endurance) {
    const best = round.team?.bestScore ?? 0;
    teamResult.textContent = 'Team score ' + sim.score + (sim.score > best ? ' · New crew best!' : ' · Crew best ' + best);
  }
  standings.forEach((s, i) => {
    const li = document.createElement('li');
    li.className = 'ru-card' + (s.playerId === myPlayerId ? ' me' : '') + (!round?.endurance && i === 0 ? ' win' : '');
    const cvs = document.createElement('canvas');
    cvs.width = 104; cvs.height = 104;            // 2x the 52 px CSS box
    const c = cvs.getContext('2d');
    c.setTransform(2, 0, 0, 2, 44, 52);           // world units -> backing px
    drawBirdSprite(c, s.skin || 'default', s.admin, s.accessories);
    const rank = document.createElement('div');
    rank.className = 'ru-rank';
    rank.textContent = '#' + (i + 1);
    const name = document.createElement('div');
    name.className = 'ru-name';
    setPlayerName(name, raceDisplayName(s), s.admin);
    if (!s.isNpc) {
      name.title = 'View ' + s.name + "'s profile";
      name.addEventListener('click', () => openProfile(s.name));
    }
    const lvl = document.createElement('div');
    lvl.className = 'ru-level';
    lvl.textContent = s.isNpc ? 'Computer' : s.level != null ? 'Level ' + s.level : 'Guest';
    const score = document.createElement('div');
    score.className = 'ru-score';
    score.textContent = forfeitedPlayerId == null
      ? s.score + (s.score === 1 ? ' pipe' : ' pipes')
      : s.playerId === forfeitedPlayerId ? 'Forfeited' : 'Won by forfeit';
    // All-time win total, refreshed by the server right before the standings.
    const wins = document.createElement('div');
    wins.className = 'ru-level ru-wins';
    wins.title = 'Multiplayer race wins, all time';
    wins.textContent = '👑 ' + (s.wins || 0) + (s.wins === 1 ? ' win' : ' wins');
    // Competitive track: this round's rating movement and where it landed.
    // Green when the round climbed, red when it fell.
    const ratingRow = document.createElement('div');
    ratingRow.className = 'ru-rating';
    ratingRow.hidden = !rankedTrack || s.ratingDelta == null;
    if (!ratingRow.hidden) {
      const change = Math.sign(s.ratingDelta) * Math.round(Math.abs(s.ratingDelta));
      if (change > 0) ratingRow.classList.add('up');
      else if (change < 0) ratingRow.classList.add('down');
      const sign = change > 0 ? '+' : '';
      ratingRow.textContent = (change ? sign + leaderboardNumber.format(change) + ' → ' : '→ ')
        + leaderboardNumber.format(s.rating);
      if (s.rank) ratingRow.append(' · ', rankBadge(s.rank, true));
    }
    // Ready stamp under the name — the same chip the ready-up screen shows.
    // The standings message carries no ready state, so it is filled in from
    // the latest lobby snapshot by stampResultsReady().
    const st = document.createElement('div');
    st.className = 'ru-status';
    li._playerId = s.playerId;
    if (round?.endurance) li.append(cvs, name, lvl, wins, st);
    else li.append(cvs, rank, name, lvl, wins, score, ratingRow, st);
    // The server marks personal bests in Race standings: the green banner
    // rides ABOVE the name, and the card stamps itself .has-pb so the
    // bird/name rows shift down a line to make room (see style.css).
    if (s.newBest) {
      const pb = document.createElement('div');
      pb.className = 'ru-pb';
      pb.textContent = 'Personal Best!';
      li.prepend(pb);
      li.classList.add('has-pb');
    }
    ol.append(li);
  });
  $('results').hidden = false;
  stampResultsReady();
}

// The results screen's ready stamps: the standings carry names/scores only,
// so each card's ready state comes from the latest lobby snapshot. Every
// ready toggle re-broadcasts the lobby, so the stamps repaint live as the
// board fills up with READY — the round-over screen finally shows who is
// waiting for whom, like the ready-up screen always has.
function stampResultsReady() {
  if ($('results').hidden) return;
  const standingIds = new Set(Array.from($('standings').children, li => li._playerId));
  const otherPlayers = rankedTrack ? [] : lastLobbyPlayers.filter(p => !standingIds.has(p.playerId));
  $('results-lobby').hidden = otherPlayers.length === 0;
  renderReadyupPlayers(otherPlayers, $('results-lobby-players'));
  if (rankedTrack || adminObserverId) {
    // Competitive: the round is over and the lobby is being dissolved (the
    // server closes the sockets). The ready-up/spectate controls make no
    // sense here — the results screen becomes the two exits instead.
    $('btn-ready').hidden = true;
    $('btn-spectate-rs').hidden = true;
    $('btn-join-next-rs').hidden = true;
    $('btn-settings-rs').hidden = !adminObserverId;
    $('btn-force-start-rs').hidden = true;
    $('btn-results-menu').hidden = !adminObserverId;
    $('btn-comp-requeue').hidden = !!adminObserverId;
    $('btn-comp-menu').hidden = !!adminObserverId;
    $('results-hint').textContent = adminObserverId
      ? rankedTrack ? 'This ranked lobby has ended.' : 'Watching this lobby. The next round will appear here.'
      : 'This lobby is over — requeue to search for a new opponent, or head back to the menu.';
    for (const li of $('standings').children) {
      const st = li.querySelector('.ru-status');
      if (st) st.hidden = true;   // no ready state exists in a finished lobby
    }
    return;
  }
  $('btn-settings-rs').hidden = false;
  $('btn-results-menu').hidden = false;
  $('btn-comp-requeue').hidden = true;
  $('btn-comp-menu').hidden = true;
  updateReadyButtons();
  $('btn-ready').hidden = mySpectating;
  $('btn-spectate-rs').hidden = mySpectating;
  $('btn-join-next-rs').hidden = !mySpectating;
  const eligible = eligiblePlayers();
  const ready = eligible.filter(p => p.ready).length;
  $('btn-force-start-rs').hidden = !myAdmin;
  $('results-hint').textContent = mySpectating
    ? 'Select “Join next game” to fly the next round.'
    : (myReady && waitingForPlayers(eligible.length))
      || (ready ? ready + ' of ' + eligible.length + ' ready for the rematch' : 'Ready up to play another round.');
  for (const li of $('standings').children) {
    const st = li.querySelector('.ru-status');
    if (!st) continue;
    const p = lastLobbyPlayers.find(x => x.playerId === li._playerId);
    const spect = !!(p && p.spectator);
    st.className = 'ru-status ' + (spect ? 'spect' : (p?.ready ? 'ready' : 'wait'));
    st.textContent = !p ? 'LEFT LOBBY' : spect ? 'SPECTATING' : p.ready ? 'READY' : 'NOT READY';
  }
}

function updateReadyButtons() {
  for (const id of ['btn-readyup', 'btn-ready']) {
    const button = $(id);
    button.classList.toggle('on', myReady);
    button.setAttribute('aria-pressed', String(myReady));
  }
}

function mergeLiveScores(players) {
  if (round?.endurance) return players;
  return players.map(p => {
    const g = ghosts.get(p.playerId);
    return g ? { ...p, score: g.score, finished: g.dead } : p;
  });
}

// Announce the player's own committed round award, even if another tab changed the wallet.
async function creditRoundXp(progress) {
  if (progress?.xpGained) announceXp(progress);
  const beforeRank = account ? account.rank : null;
  await refreshAccount();
  // Competitive track: a rank change (up OR down) is worth announcing —
  // the standings show the number movement, this names the new bird.
  if (rankedTrack && account && beforeRank && account.rank && account.rank !== beforeRank)
    showToast('🪶 Your competitive rank is now ' + account.rank + '.');
}

const levelUpDialog = $('level-up');
const pendingLevelUps = [];
function showLevelUp() {
  if (levelUpDialog.open || !pendingLevelUps.length) return;
  const p = pendingLevelUps.shift();
  $('level-up-heading').textContent = `Level up! Level ${p.level}`;
  const lines = [`Level ${p.levelBefore} → ${p.level} · +${p.xpGained.toLocaleString()} XP`];
  if (p.levelBonus) lines.push(`+${p.levelBonus.toLocaleString()} level-up coins`);
  for (const skin of p.unlockedSkins) lines.push(`New skin: ${skin}`);
  $('level-up-rewards').replaceChildren(...lines.map(text => {
    const li = document.createElement('li');
    li.textContent = text;
    return li;
  }));
  levelUpDialog.showModal();
}
levelUpDialog.addEventListener('cancel', e => e.preventDefault());
levelUpDialog.addEventListener('close', showLevelUp);

function announceXp(progress) {
  if (progress.level > progress.levelBefore) {
    pendingLevelUps.push(progress);
    showLevelUp();
    return;
  }
  const gained = progress.xpGained;
  showToast(progress.xpForNextLevel > 0
    ? `+${gained} XP (${progress.xpIntoLevel}/${progress.xpForNextLevel} to level ${progress.level + 1})`
    : `+${gained} XP · Max level`);
}

function resetCoinHud(show) {
  runCoins = 0;
  clearTimeout(coinGainTimer);
  $('game-coin-gain').hidden = true;
  $('game-coins').hidden = !show || !account?.wallet;
  $('game-coin-total').textContent = (account?.wallet?.coins ?? 0).toLocaleString();
}

function showCoinProgress({ balance, earned }) {
  if ($('game-coins').hidden) return;
  $('game-coin-total').textContent = balance.toLocaleString();
  const delta = earned - runCoins;
  runCoins = earned;
  if (delta <= 0) return;
  const gain = $('game-coin-gain');
  gain.textContent = '+' + delta.toLocaleString();
  gain.hidden = false;
  for (const animation of gain.getAnimations()) animation.cancel();
  if (!motionPreference?.matches)
    gain.animate([{ transform: 'translateY(3px)', opacity: 0.6 }, { opacity: 1, offset: .25 },
      { transform: 'translateY(-8px)', opacity: 0 }], { duration: 850, easing: 'ease-out' });
  clearTimeout(coinGainTimer);
  coinGainTimer = setTimeout(() => { gain.hidden = true; }, 850);
}

const countdownLabels = document.querySelectorAll('.auto-countdown');
function updateAutoCountdown(now) {
  const seconds = autoStartAt == null ? null : Math.max(0, Math.ceil((autoStartAt - now - clock.offset) / 1000));
  if (seconds === displayedSeconds) return;
  displayedSeconds = seconds;
  for (const label of countdownLabels) {
    label.hidden = seconds == null;
    label.textContent = seconds == null ? '' : seconds ? `Round starts in ${seconds}s` : 'Starting round…';
  }
}

function renderCoinAward(id, coins) {
  const line = $(id);
  line.hidden = !(coins > 0);
  line.textContent = coins > 0 ? `+${coins.toLocaleString()} ${coins === 1 ? 'coin' : 'coins'}` : '';
}

function showSoloResult(result, spectating = false) {
  resetCoinHud(false);
  $('solo-results-title').textContent = 'Game Over';
  $('solo-final-score').textContent = result.score;
  $('solo-final-score').parentElement.hidden = false;
  soloResults.hidden = false;
  const board = $('solo-board');
  const b = result.board;
  const parts = [];
  if (b?.best != null) parts.push('Personal best: ' + b.best);
  if (b?.top != null) parts.push('Leader #1: ' + b.top);
  if (b?.rank != null) parts.push("You're #" + b.rank);
  board.textContent = parts.join('  ·  ');
  // The board lines are the PLAYER's personal stats and the XP gain is the
  // player's — an admin watching someone else's run gets neither, and there
  // is no run to retry: the card's single exit leads back to Active Games.
  board.hidden = spectating || !parts.length;
  renderCoinAward('solo-coins', spectating ? 0 : result.progress?.coinsGained);
  $('btn-solo-retry').hidden = spectating;
  $('btn-solo-menu').textContent = spectating ? 'Back to Active Games' : 'Back to Menu';
  if (!spectating && result.progress) {
    refreshAccount();
    if (result.progress.xpGained) announceXp(result.progress);
  }
}

function closeGame() {
  resetCoinHud(false);
  autoStartAt = null;
  updateAutoCountdown(performance.now());
  if (ws) { ws.onclose = null; ws.close(); ws = null; }
  searchingMatch = false;
  adminObserverId = null;
  mp = false; sim = null; round = null; solo = null;
}

function leaveToMenu() {
  if (adminObserverId || solo?.spectating) {
    returnToAdminGames();
    return;
  }
  closeGame();
  show('menu');
  if (audio.ctx) audio.setTrack('title');
}

function returnToMultiplayer(message = '', retryLobby = null) {
  if (adminObserverId) {
    returnToAdminGames(message);
    return;
  }
  closeGame();
  openMultiplayer(message, retryLobby);
}

function returnToAdminGames(message = '') {
  closeGame();
  openAdmin('games', message);
  $('btn-admin-games').focus({ preventScroll: true });
  if (audio.ctx) audio.setTrack('title');
}

// ---------- input ----------
function flapInput() {
  audio.resume();
  if (screen !== 'game' || !sim) return;

  if (mp) {
    if (mySpectating) return;
    if (searchingMatch) return;   // matchmaker is still placing me: nothing to ready up in
    if (rankedTrack && compRoundOver) return;   // lobby over: the two results-screen buttons are the only way out
    if (!round || round.finished) {
      myReady = !myReady;
      send({ type: 'ready', ready: myReady, spectate: false });
      if (!$('results').hidden || !$('readyup').hidden) updateReadyButtons();
      return;
    }
    // Dead mid-round (watching the others finish): taps and SPACE do nothing.
    // They used to flip the ready stamp, so the first player out — still
    // mashing after a crash — readied up for a rematch without meaning to.
    // Ready-up is deliberate: the buttons on the ready-up/results screens.
    if (round.confirmedDead) return;
    if (ws?.readyState !== WebSocket.OPEN || ws.bufferedAmount > 16384) return;
    const input = round.flap(performance.now());
    if (input) {
      send(input);
      if (sim.state === PHASE.Playing) audio.quack();
    }
    return;
  }

  if (!solo) return;
  // Admin spectating a solo run: taps and SPACE watch only — no flaps, no
  // retry. The exit is the result card's button or the menu button.
  if (solo.spectating) return;
  if (solo.status === 'finished' || solo.status === 'failed') {
    startSP(sim.difficulty);
    return;
  }
  if (!solo.prediction || ws?.readyState !== WebSocket.OPEN || ws.bufferedAmount > 16384) return;
  const now = performance.now();
  const input = solo.prediction.flap(now);
  if (input) {
    if (solo.status === 'ready') solo.heardAt = now;
    solo.status = 'playing';
    send(input);
    if (sim.state === PHASE.Playing) audio.quack();
  }
}

window.addEventListener('keydown', e => {
  // Don't hijack Space/Escape while the user is typing in a field —
  // preventDefault on Space made it impossible to type spaces in chat.
  const t = e.target;
  if (levelUpDialog.open || gameSettings.open || $('changelog-dialog').open || $('coin-store').open) return;
  if (e.code === 'Escape' && $('coin-guide').matches(':popover-open')) return;
  if (e.code === 'Escape' && $('mp-rank-guide').matches(':popover-open')) return;
  if (authDialog.open) return;
  const editing = t instanceof HTMLElement && (t.matches('input, textarea, select') || t.isContentEditable);
  if (e.code === 'KeyP' && !editing && !e.repeat && !e.ctrlKey && !e.metaKey && !e.altKey
    && screen === 'game' && passControl()) {
    e.preventDefault();
    return;
  }
  if (e.code === 'Escape' && screen === 'game' && matchedRankedLobby()) return;
  const typing = t instanceof HTMLElement &&
    (['INPUT', 'TEXTAREA', 'SELECT', 'BUTTON'].includes(t.tagName) || t.isContentEditable);
  if (e.code === 'Space' && !typing) { e.preventDefault(); if (screen === 'game') flapInput(); }
  if (e.code === 'Escape' && !typing && screen === 'game') leaveToMenu();
  if (e.code === 'Escape' && screen !== 'menu' && t instanceof HTMLElement && menuContent.contains(t) && !editing) {
    e.preventDefault();
    if (screen === 'profile') $('btn-profile-back').click();
    else backToMainMenu();
  }
});
// Only the primary (left) mouse button flies — right/middle clicks do
// nothing in the game, and the browser context menu is suppressed on the
// whole game screen (see below), so right-click can't be used at all.
cv.addEventListener('pointerdown', e => {
  if (e.pointerType === 'mouse' && e.button !== 0) return;
  e.preventDefault();
  flapInput();
});
$('game').addEventListener('contextmenu', e => e.preventDefault());
soloResults.addEventListener('click', e => {
  if (!e.target.closest('button')) flapInput();
});
$('btn-solo-retry').addEventListener('click', flapInput);
$('btn-solo-menu').addEventListener('click', leaveToMenu);
// Ready-up is a deliberate act: the Ready button (or SPACE) is the ONLY way
// to toggle ready. Taps on the overlays deliberately do nothing — tap-anywhere
// used to let a stray click flip a ready player back to NOT READY and stall
// the next round without anyone understanding why.
$('btn-ready').addEventListener('click', () => flapInput());
$('btn-results-menu').addEventListener('click', () => leaveToMenu());
$('btn-readyup').addEventListener('click', () => flapInput());
$('btn-readyup-menu').addEventListener('click', () => leaveToMenu());
$('btn-matchmaking-menu').addEventListener('click', () => returnToMultiplayer());
// Competitive round over: the lobby is dissolved (the server already closed
// the socket after the standings). Requeue starts a fresh ranked search;
// Return to Menu exits. Both leave the finished lobby for good.
$('btn-comp-requeue').addEventListener('click', () => { closeGame(); startMP(true); });
$('btn-comp-menu').addEventListener('click', () => leaveToMenu());
// Spectator slot: "Spectate" takes it (no ready-up, watches the round live);
// "Join next game" leaves it and readies up for the round about to start.
// Three copies exist — the centered float over a live round and one inside
// each overlay — and they all run this same handler.
function spectateNextRound() {
  send({ type: 'ready', ready: false, spectate: true });
  mySpectating = true;
  myReady = false;
  refreshReadyup();
  stampResultsReady();
}
$('btn-spectate').addEventListener('click', spectateNextRound);
$('btn-spectate-rs').addEventListener('click', spectateNextRound);
function joinNextGame() {
  send({ type: 'ready', ready: true, spectate: false });
  mySpectating = false;
  myReady = true;   // we just readied: keep the local stamp in sync
  refreshReadyup();
  stampResultsReady();
}
$('btn-join-next').addEventListener('click', joinNextGame);
$('btn-join-next-ru').addEventListener('click', joinNextGame);
$('btn-join-next-rs').addEventListener('click', joinNextGame);

// Admin force start (red button): start the round right now — empty lobby or
// not-yet-ready players included. The server re-checks adminship from the
// session account and ignores this from anyone else, so hiding the button is
// presentation, not the gate.
function forceStart() { send({ type: 'adminStart' }); }
$('btn-force-start-ru').addEventListener('click', forceStart);
$('btn-force-start-rs').addEventListener('click', forceStart);

// ---------- game loop ----------
// Rendering runs on requestAnimationFrame, i.e. vsync: the game draws once
// per monitor refresh (60/120/144 Hz…), never faster. The 240 Hz figure
// below is only the fixed physics tick that keeps every MP client's
// simulation bit-identical; it is not a frame-rate target.
let lastFrameAt = performance.now();
const scoreFeedback = new ScoreFeedback();
let lastImpactEvent = null, impactAt = 0;
let scoreSoundRun = null, lastScore = 0;
const IMPACT_MS = 390;
const STILL_IMPACT_MS = 220;

function loop(now) {
  requestAnimationFrame(loop);
  animateMenu(now);
  if (screen === 'customization') customization.drawPreview(motionPreference?.matches ? 0 : now);
  if (titleViews.has(screen)) {
    drawMenuWorld(now);
    if ($('menu').hidden) $('menu').hidden = false;
  }
  else lastMenuTick = null;
  const dtMs = Math.max(0, now - lastFrameAt);
  lastFrameAt = now;
  if (!sim || screen !== 'game') return;
  updateAutoCountdown(now);
  sim.visibleWidth = viewW;

  if (round) {
    round.advance(now);
    sim.roundFrame = round.timeline(now);
    sim.renderY = sim.birdY + round.yOffset;
    sim.renderAngle = sim.birdAngle + round.angleOffset;
  } else if (solo) {
    if ((solo.status === 'connecting' || solo.status === 'playing') && now - solo.heardAt > 5000)
      soloConnectionLost();
    if (solo.status === 'ready') {
      // The idle hover is cosmetic. The opening flap starts from the server's base height.
      sim.renderY = sim.baseY() + Math.sin(now * 0.0048) * 6;
    } else if (solo.prediction && solo.status !== 'failed') {
      solo.prediction.advance(now);
      sim.renderY = sim.birdY + solo.prediction.yOffset;
      sim.renderAngle = sim.birdAngle + solo.prediction.angleOffset;
    }
  }

  if (mp) pingTick(now);

  const playGameSounds = !mp || (!!round && !round.spectating && !mySpectating);
  if (playGameSounds && scoreSoundRun === sim && sim.score > lastScore) audio.scoreDing();
  scoreSoundRun = sim;
  lastScore = sim.score;
  const prediction = round ?? solo?.prediction;
  const remoteFrame = round?.renderFrame(now);
  const shared = round?.endurance ? ghosts.values().next().value : null;
  const watchingCrew = shared && !round.controlsBird;
  const showConfirmedDeath = prediction?.confirmedDead
    && (!watchingCrew || (shared.deathFrame != null && remoteFrame >= shared.deathFrame));
  const contact = watchingCrew && !showConfirmedDeath ? null : sim.impact;
  const impactEvent = contact && prediction?.fall;
  if (lastImpactEvent !== impactEvent) {
    lastImpactEvent = impactEvent;
    impactAt = now;
    if (playGameSounds && contact?.pipeX != null) audio.pipeBonk();
  }
  const impactAge = now - impactAt;
  const reducedMotion = !!motionPreference?.matches;
  const impactDuration = reducedMotion ? STILL_IMPACT_MS : IMPACT_MS;
  const impact = impactAge < impactDuration ? contact : null;

  let leader = null;
  const watching = !!round && !round.endurance && (round.spectating || round.confirmedDead);
  let wing = !reducedMotion && sim.state === PHASE.Playing ? wingBeat(sim.frame, sim.flapFrame) : 0;
  sim.renderX = null;
  if (watchingCrew) {
    const pose = ghostPosition(shared, remoteFrame, sim.tuning);
    sim.renderX = pose.x;
    sim.renderY = pose.y;
    sim.renderAngle = pose.angle;
    wing = !reducedMotion && !pose.dead ? wingBeat(remoteFrame, ghostFlapFrame(shared, remoteFrame)) : 0;
  }

  if (solo?.status === 'failed' || solo?.status === 'connecting') audio.setTrack('title');
  else if (showConfirmedDeath || round?.finished) audio.setTrack('dead');
  else if (mp && !roundStarted) audio.setTrack('lobby');
  else audio.setGameplay(gameplayMusicLevel());

  if (sim.courseStopFrame != null) {
    // Hold the last contact position for racers, crew and spectators alike.
    camPan = sim.distance + W - viewW;
  } else if (watching) {
    for (const g of ghosts.values()) {
      if (g.id === myPlayerId || g.dead) continue;
      if (!leader || g.score > leader.score) leader = g;
    }
    const leadPos = leader ? ghostPosition(leader, remoteFrame) : null;
    const anchor = leadPos && !impact ? leadPos.x - sim.birdX
      : sim.deathWorldX != null ? sim.deathWorldX - sim.birdX : sim.distance;
    const target = anchor + W - viewW;
    if (impact) camPan = target;
    else camPan += (target - camPan) * Math.min(1, dtMs / 1000 * 3);
  } else if (round?.endurance && sim.deathWorldX != null) {
    camPan = sim.deathWorldX - sim.birdX + W - viewW;
  } else {
    camPan = sim.distance + W - viewW;
  }

  // overlay text
  let overlay = null;
  sim.mpWaiting = (mp && !roundStarted) || solo?.status === 'connecting' || solo?.status === 'failed';   // suppress the canvas ready hint (the ready-up screen owns it)
  if (mp && !roundStarted) {
    // Re-evaluate the ready-up screen every frame: it appears when the
    // waiting room is truly idle and steps aside while a round is live.
    const wantReadyup = readyupShouldShow();
    if (wantReadyup && $('readyup').hidden) { $('readyup').hidden = false; updateReadyButtons(); }
    else $('readyup').hidden = !wantReadyup;
    if (!searchingMatch && !wantReadyup && !lastLobbyPlayers.length) overlay = 'Connecting to lobby…';
  }
  else if (mp && watching && $('results').hidden) {
    overlay = 'Spectating...';
  }
  else if (solo?.status === 'connecting') overlay = 'Connecting to solo run…';
  else if (round?.endurance && showConfirmedDeath) overlay = 'Team run ended';

  $('btn-menu').hidden = searchingMatch || !soloResults.hidden || !$('readyup').hidden || !$('results').hidden;
  // The spectator's live-round control: the centered float. It stands in for
  // the ready-up / results overlays' own copies, so it hides whenever either
  // overlay is up (that copy is the visible one). Players never see it.
  $('btn-join-next').hidden = !mp || !mySpectating || !!adminObserverId || !$('readyup').hidden || !$('results').hidden;
  sim.hideBird = round?.endurance ? !shared : mp && (round?.spectating ?? mySpectating);

  const s = cv.width / viewW;
  ctx.setTransform(s, 0, 0, s, 0, 0);
  const ghostList = [];
  const crashes = [];
  if (round && !round.endurance) {
    for (const g of ghosts.values()) {
      if (g.id === myPlayerId) continue;
      const pos = ghostPosition(g, remoteFrame, sim.tuning);
      if (g.impact && g.deathFrame != null) {
        const age = (remoteFrame - g.deathFrame) * 1000 / TICK;
        if (age >= 0 && age < impactDuration) {
          crashes.push({ impact: g.impact, cameraX: camPan, pipeWidth: sim.tuning.pipeWidth,
            progress: reducedMotion ? 0.25 : age / impactDuration });
        }
      }
      ghostList.push({
        Name: raceDisplayName(g), Y: pos.y, Angle: pos.angle, Dead: pos.dead, ScreenX: pos.x - camPan,
        Skin: g.skin, Admin: g.admin,
        Accessories: g.accessories,
        Wing: !reducedMotion && !pos.dead ? wingBeat(remoteFrame, ghostFlapFrame(g, remoteFrame)) : 0,
      });
    }
  }
  if (mp && rosterDirty) {
    rosterDirty = false;
    const merged = mergeLiveScores(lastLobbyPlayers.filter(p => !p.spectator));
    if (!$('sidebar').hidden) renderPlayerList($('roster'), merged);
  }
  const showScore = liveScoreEnabled && !sim.hideBird;
  const score = scoreFeedback.update(sim, now, showScore && !reducedMotion);
  if (impact) crashes.push({
    impact, cameraX: camPan, pipeWidth: sim.tuning.pipeWidth,
    progress: reducedMotion ? 0.25 : impactAge / impactDuration,
  });
  const appearance = shared ?? ghosts.get(myPlayerId) ?? solo?.appearance;
  world.game(sim, viewW, camPan, appearance?.skin ?? mySkin(), ghostList, {
    admin: appearance?.admin ?? myAdmin,
    accessories: appearance?.accessories ?? ((account?.accessories ?? 0) | (account?.wallet?.equipped ?? 0)),
    animateSun: !reducedMotion, wing, theme: account?.wallet?.theme,
  });
  drawOverlay(ctx, sim, overlay, ghostList, fpsEnabled ? fps : null, viewW, showScore ? score : null, crashes);

  frames++;
  if (now - fpsAt >= 500) { fps = Math.round(frames * 1000 / (now - fpsAt)); frames = 0; fpsAt = now; }
}
let menuSeconds = 3, lastMenuTick = null;
let menuWorldFrame = '', menuForegroundFrame = '';
function drawMenuWorld(now) {
  const stationary = !!motionPreference?.matches;
  if (!stationary && lastMenuTick != null) {
    menuSeconds += Math.min(50, now - lastMenuTick) / 1000;
  }
  lastMenuTick = stationary ? null : now;
  const viewport = menuCanvas.width + '/' + menuCanvas.height;
  const width = H * menuCanvas.width / menuCanvas.height;
  const theme = account?.wallet?.theme ?? 'classic';
  if ($('menu').dataset.theme !== theme) $('menu').dataset.theme = theme;

  // The title scenery is a static 3D backdrop. Avoid repainting it while
  // the clouds, birds and sun follow the display refresh.
  const backdrop = viewport + '/' + menuWorld.revision + '/' + theme;
  if (menuWorldFrame !== backdrop) {
    menuWorldFrame = backdrop;
    menuWorld.drawMenuBackdrop(width, 3, theme);
  }
  const foreground = viewport + '/' + menuBirds.revision + '/' + stationary + '/' + theme;
  if (!stationary || menuForegroundFrame !== foreground) {
    menuForegroundFrame = foreground;
    menuBirds.drawMenuForeground(width, menuSeconds, !stationary, theme);
  }
}
// ---------- menu wiring ----------
$('btn-sp').addEventListener('click', () => {
  for (const canvas of $('solo').querySelectorAll('canvas[data-skin]')) {
    drawModeCardBird(canvas, canvas.dataset.skin, canvas.width / 2, canvas.height / 2, 4);
  }
}, { once: true });
$('btn-sp').addEventListener('click', () => { show('solo'); $('btn-sp-easy').focus({ preventScroll: true }); });
for (const difficulty of ['easy', 'hard']) {
  $('btn-sp-' + difficulty).addEventListener('click', async () => {
    await Promise.all([audio.init(), accountName ? refreshAccount() : null]);
    if (screen !== 'solo') return;
    applyVolumes();
    startSP(difficulty);
  });
}
const openMultiplayer = initMultiplayer({
  enter: () => { show('multiplayer'); if (audio.ctx) audio.setTrack('title'); },
  back: backToMainMenu,
  play: (ranked, lobby) => {
    if (ranked && !accountName) { showToast('Log in to play Ranked 1v1.'); openAuth(); return; }
    audio.init().then(() => { audio.resume(); applyVolumes(); });
    myName = accountName || guestName();
    startMP(ranked, lobby);
  },
});
$('btn-mp').addEventListener('click', () => openMultiplayer());
$('btn-menu').addEventListener('click', leaveToMenu);
$('btn-customization').addEventListener('click', () => {
  show('customization');
  customization.open();
  $('btn-customization-back').focus({ preventScroll: true });
});
$('btn-customization-login').addEventListener('click', () => openAuth());
$('btn-lb').addEventListener('click', () => showLeaderboard(defaultLeaderboardCategory));
for (const id of ['btn-sp-back', 'btn-customization-back', 'btn-lb-back'])
  $(id).addEventListener('click', backToMainMenu);

// ---------- menu: beat pulse and title loop colors ----------
// The title.wav is a four-on-the-floor anthem at TITLE_BPM; while the main
// menu is up, the logo punches on every beat, phase-locked to the audio
// clock when the music is running (free-running the same tempo before the
// first user gesture unlocks audio).
const menuTitle = document.querySelector('#menu .title');
const titleLetters = [];
for (const text of [...menuTitle.childNodes]) {
  if (text.nodeType !== Node.TEXT_NODE) continue;
  const letters = Array.from(text.textContent, character => {
    if (!character.trim()) return character;
    const letter = document.createElement('span');
    letter.textContent = character;
    titleLetters.push(letter);
    return letter;
  });
  text.replaceWith(...letters);
}
const titleFireworks = $('title-fireworks');
const TITLE_DAZZLE_SECONDS = 2;
const TITLE_LOOP_COLORS = ['#8aeaff', '#c8abff', '#96f5d0', '#9dbfff'];
const motionPreference = window.matchMedia?.('(prefers-reduced-motion: reduce)');
let menuTitleTransform = '';
let titleColorStep = -1;
function updateTitleColors(step) {
  if (step === titleColorStep) return;
  titleColorStep = step;
  menuTitle.classList.toggle('loop-colors', step >= 0);
  const colors = TITLE_LOOP_COLORS;
  titleLetters.forEach((letter, i) => {
    letter.style.color = step < 0 ? '' : colors[(i + step) % colors.length];
  });
}

function animateMenu(nowMs) {
  const hidden = $('menu').hidden || motionPreference?.matches;
  if (hidden) {
    if (menuTitleTransform) { menuTitle.style.transform = ''; menuTitleTransform = ''; }
    titleFireworks.toggleAttribute('hidden', true);
    updateTitleColors(-1);
    return;
  }
  const loopAge = audio.titleLoopAge();
  const dazzling = loopAge != null && loopAge < TITLE_DAZZLE_SECONDS;
  updateTitleColors(dazzling ? Math.floor(loopAge * TITLE_LOOP_COLORS.length) : -1);
  titleFireworks.toggleAttribute('hidden', !dazzling);
  if (dazzling) drawTitleFireworks(titleFireworks, menuTitle, loopAge);
  let beats = audio.titleBeats();
  if (beats == null) beats = (nowMs / 1000) * TITLE_BPM / 60;   // pre-gesture free-run
  const punch = Math.pow(1 - (beats % 1), 3);   // sharp hit on the beat, fast decay
  const t = `rotate(-2deg) scale(${(1 + 0.055 * punch).toFixed(4)})`;
  if (t !== menuTitleTransform) { menuTitle.style.transform = t; menuTitleTransform = t; }
}

// ---------- mute button (bottom-left, above the version badge) ----------
const MUTE_KEY = 'fwyf-muted';
let muted = false;
try { muted = localStorage.getItem(MUTE_KEY) === '1'; } catch { }
function applyMute() {
  audio.setMuted(muted);
  const b = $('btn-mute');
  b.textContent = muted ? '🔇' : '🔊';
  const label = muted ? 'Unmute' : 'Mute';
  b.title = label;
  b.setAttribute('aria-label', label);
}
$('btn-mute').addEventListener('click', () => {
  muted = !muted;

  applyMute();
  pushSettings();
  audio.resume();
});
applyMute();

// ---------- settings: music + flap-sound volume, persisted ----------
const VOL_KEY = 'fwyf-volumes';
function loadVolumes() {
  try { return { music: 100, sfx: 100, ...(JSON.parse(localStorage.getItem(VOL_KEY)) || {}) }; }
  catch { return { music: 100, sfx: 100 }; }
}
let vols = loadVolumes();
function applyVolumes() {
  audio.setMusicVolume(vols.music);
  audio.setSfxVolume(vols.sfx);
  $('vol-music').value = vols.music;
  $('vol-sfx').value = vols.sfx;
  $('vol-music-val').textContent = vols.music;
  $('vol-sfx-val').textContent = vols.sfx;
}
$('btn-settings').addEventListener('click', () => {
  applyVolumes();
  loadRankedPrivacy();
  show('settings');
  $('btn-settings-back').focus({ preventScroll: true });
});
function openGameSettings() {
  if (gameSettings.open) return;
  applyVolumes();
  loadRankedPrivacy();
  gameSettings.append(settingsPanel);
  settingsPanel.hidden = false;
  gameSettings.showModal();
}
for (const id of ['btn-settings-ru', 'btn-settings-rs'])
  $(id).addEventListener('click', openGameSettings);
gameSettings.addEventListener('close', () => {
  if (gameSettings.open || settingsPanel.parentElement !== gameSettings) return;
  settingsPanel.hidden = true;
  restoreSettingsPanel();
});
$('btn-settings-back').addEventListener('click', () => {
  if (gameSettings.open) gameSettings.close();
  else backToMainMenu();
});
$('vol-music').addEventListener('input', e => { vols.music = +e.target.value; applyVolumes(); pushSettings(); });
$('vol-sfx').addEventListener('input', e => { vols.sfx = +e.target.value; applyVolumes(); pushSettings(); });
applyVolumes();   // no-op before audio init; buses pick values up on init

// ---------- settings: FPS counter (client-side only, persisted) ----------
const FPS_KEY = 'fwyf-fps';
let fpsEnabled = true;
try { fpsEnabled = localStorage.getItem(FPS_KEY) !== '0'; } catch { }
function applyFpsSetting() {
  $('fps-toggle').textContent = fpsEnabled ? 'On' : 'Off';
  $('fps-toggle').setAttribute('aria-pressed', String(fpsEnabled));
}
$('fps-toggle').addEventListener('click', () => {
  fpsEnabled = !fpsEnabled;

  applyFpsSetting();
  pushSettings();
});
applyFpsSetting();

// ---------- settings: live score (the big number) on/off ----------
// Shows/hides the big score number at the top of the play field — the one
// that updates in single player too. It used to toggle the MP roster sidebar;
// the roster is now always visible in MP and the setting was retargeted to
// what "live scores" always meant. Persisted like the FPS setting.
const LIVE_KEY = 'fwyf-live-scores';
let liveScoreEnabled = true;
try { liveScoreEnabled = localStorage.getItem(LIVE_KEY) !== '0'; } catch { }
function applyLiveSetting() {
  $('live-toggle').textContent = liveScoreEnabled ? 'On' : 'Off';
  $('live-toggle').setAttribute('aria-pressed', String(liveScoreEnabled));
}
$('live-toggle').addEventListener('click', () => {
  liveScoreEnabled = !liveScoreEnabled;

  applyLiveSetting();
  pushSettings();
});
applyLiveSetting();

// ---------- settings: bird flap sounds on/off ----------
// Silences just the flap quack — music and the other sfx keep playing.
// Persisted like the FPS setting; the gate lives in AudioEngine.quack().
const FLAP_KEY = 'fwyf-flap-sounds';
const OTHER_FLAP_KEY = 'fwyf-other-flap-sounds';
let flapSoundsEnabled = true;
try { flapSoundsEnabled = localStorage.getItem(FLAP_KEY) !== '0'; } catch { }
function loadOtherFlapSetting() {
  try {
    const stored = localStorage.getItem(OTHER_FLAP_KEY);
    if (stored !== null) return stored !== '0';
  } catch { }
  return flapSoundsEnabled;   // Older clients used one toggle for both sounds.
}
let otherFlapSoundsEnabled = loadOtherFlapSetting();
function applyFlapSetting() {
  $('flap-toggle').textContent = flapSoundsEnabled ? 'On' : 'Off';
  $('flap-toggle').setAttribute('aria-pressed', String(flapSoundsEnabled));
  $('other-flap-toggle').textContent = otherFlapSoundsEnabled ? 'On' : 'Off';
  $('other-flap-toggle').setAttribute('aria-pressed', String(otherFlapSoundsEnabled));
  audio.setFlapMuted(!flapSoundsEnabled);
  audio.setOtherFlapMuted(!otherFlapSoundsEnabled);
}
$('flap-toggle').addEventListener('click', () => {
  flapSoundsEnabled = !flapSoundsEnabled;
  applyFlapSetting();
  pushSettings();
});
$('other-flap-toggle').addEventListener('click', () => {
  otherFlapSoundsEnabled = !otherFlapSoundsEnabled;
  applyFlapSetting();
  pushSettings();
});
applyFlapSetting();

// ---------- settings: server-synced (follow the account across devices) ----------
// localStorage keeps a copy for guests and for offline play, but for signed-in
// accounts the server is the source of truth: the account's server copy is
// pulled on sign-in and every change is pushed back fire-and-forget, so the
// same settings follow the account to any browser instead of living in one
// localStorage.
const rankedPrivacy = $('hide-ranked-history');
const rankedPrivacyStatus = $('ranked-privacy-status');
// same On/Off toggle presentation as the other settings rows: the label
// text and aria-pressed carry the state (pressed = history hidden)
const setRankedPrivacy = hidden => {
  rankedPrivacy.textContent = hidden ? 'On' : 'Off';
  rankedPrivacy.setAttribute('aria-pressed', String(hidden));
};
let rankedPrivacyRequest = 0;
async function loadRankedPrivacy() {
  const request = ++rankedPrivacyRequest;
  const name = accountName;
  $('ranked-privacy').hidden = !name;
  if (!name) return;
  rankedPrivacy.disabled = true;
  rankedPrivacyStatus.textContent = 'Loading history visibility…';
  try {
    const res = await apiFetch('/api/settings/me', { cache: 'no-store' });
    if (!res.ok) throw new Error();
    const settings = await res.json();
    if (accountName !== name || request !== rankedPrivacyRequest) return;
    setRankedPrivacy(!!settings.hideRankedHistory);
    rankedPrivacy.disabled = false;
    rankedPrivacyStatus.textContent = '';
  } catch {
    if (request === rankedPrivacyRequest) rankedPrivacyStatus.textContent = 'Could not load history visibility.';
  }
}
rankedPrivacy.addEventListener('click', async () => {
  const request = ++rankedPrivacyRequest;
  const hidden = rankedPrivacy.getAttribute('aria-pressed') !== 'true';
  setRankedPrivacy(hidden);
  rankedPrivacy.disabled = true;
  rankedPrivacyStatus.textContent = 'Saving…';
  try {
    const res = await apiFetch('/api/settings/me/ranked-history', {
      method: 'PUT',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify(hidden),
    });
    if (!res.ok) throw new Error();
    if (request === rankedPrivacyRequest) rankedPrivacyStatus.textContent = hidden ? 'History hidden.' : 'History visible.';
  } catch {
    if (request === rankedPrivacyRequest) {
      setRankedPrivacy(!hidden);
      rankedPrivacyStatus.textContent = 'Could not save history visibility.';
    }
  } finally {
    if (request === rankedPrivacyRequest) rankedPrivacy.disabled = false;
  }
});

let settingsSyncedFor = '';    // account name whose server settings we pulled
function currentSettings() {
  return {
    music: vols.music, sfx: vols.sfx,
    fps: fpsEnabled, liveScores: liveScoreEnabled,
    flapSounds: flapSoundsEnabled, otherFlapSounds: otherFlapSoundsEnabled, muted,
  };
}
const legacyKeys = [VOL_KEY, MUTE_KEY, FPS_KEY, LIVE_KEY, FLAP_KEY, OTHER_FLAP_KEY, 'flappy-changelog-read'];
const importedDeviceSettings = currentSettings();
let deviceSettings = importedDeviceSettings;
let deviceReady;
async function enrollDevice() {
  let readId = 0;
  try { readId = Number(localStorage.getItem('flappy-changelog-read')) || 0; } catch { }
  const response = await apiFetch('/api/device', {
    method: 'POST', headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name: deviceName, settings: importedDeviceSettings, readId }),
  });
  if (!response.ok) throw new Error('Guest settings unavailable.');
  const device = await response.json();
  deviceName = device.name;
  deviceSettings = device.settings;
  changelog.setGuestReadId(device.settings.changelogReadId ?? 0);
  try { for (const key of legacyKeys) localStorage.removeItem(key); } catch { }
  document.cookie = NAME_COOKIE + '=;path=/;max-age=0;SameSite=Lax';
  syncMultiplayerName();
}
function ensureDevice() {
  return deviceReady ??= enrollDevice().catch(error => { deviceReady = null; throw error; });
}
let pushTimer = null;
function pushSettings() {
  const owner = accountName;
  const profile = currentSettings();
  if (!owner) deviceSettings = profile;
  clearTimeout(pushTimer);
  pushTimer = setTimeout(async () => {
    try {
      if (!owner) await ensureDevice();
      if (owner !== accountName) return;
      const response = await apiFetch(owner ? '/api/settings/me' : '/api/device/settings', {
        method: owner ? 'POST' : 'PUT', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify(profile),
      });
      if (!response.ok) throw new Error('Settings save failed');
      if (!owner) deviceSettings = profile;
    } catch { showToast('Settings are active here, but could not be saved. Please try again.'); }
  }, 400);
}
// Apply a server-served bundle to the live settings state (volumes clamped to
// the slider range the same way the server does).
function applyRemoteSettings(d) {
  const num = (v, dflt) => Number.isFinite(+v) ? Math.min(100, Math.max(0, Math.round(+v))) : dflt;
  vols = { music: num(d.music, 100), sfx: num(d.sfx, 100) };
  fpsEnabled = d.fps !== false;
  liveScoreEnabled = d.liveScores !== false;
  flapSoundsEnabled = d.flapSounds !== false;
  otherFlapSoundsEnabled = typeof d.otherFlapSounds === 'boolean' ? d.otherFlapSounds : flapSoundsEnabled;
  muted = d.muted === true;
  applyVolumes(); applyFpsSetting(); applyLiveSetting(); applyFlapSetting(); applyMute();
}
async function restoreGuestSettings() {
  try { await ensureDevice(); }
  catch { /* A guest can still play with this device's local defaults. */ }
  if (!accountName) applyRemoteSettings(deviceSettings);
}


// The account widget's name opens your own profile page.
for (const id of ['account-name', 'btn-profile'])
  $(id).addEventListener('click', () => openProfile(accountName));

$('app-version').textContent = /^\d+(\.\d+)*$/.test(MY_BUILD) ? 'v' + MY_BUILD : MY_BUILD;

// Browsers need a gesture before audio: the first tap OR keypress starts the
// theme. Browsers that already allow autoplay for this origin (common after
// earlier plays on the same server) get the menu music right on load.
function kickIn() {
  return audio.init().then(() => {
    audio.resume();
    applyVolumes();
    if (titleViews.has(screen)) audio.setTrack('title');
  });
}
let gestureKicked = false;
function firstGesture() {
  if (gestureKicked) return;
  gestureKicked = true;
  window.removeEventListener('pointerdown', firstGesture);
  window.removeEventListener('keydown', firstGesture);
  kickIn();
}

// ---------- testing hooks ----------
// ?musicLevel=N pins the gameplay music to phase N+1's difficulty target —
// the quickest way to audition every recorded phase without playing that far.
const queryParams = new URLSearchParams(location.search);
function musicLevel() {
  const v = parseInt(queryParams.get('musicLevel'), 10);
  return Number.isFinite(v) ? v : null;
}
function gameplayMusicLevel() {
  return musicLevel() ?? (sim.hardSolo ? MUSIC_MAX_LEVEL : solo ? (solo.prediction?.soloLevel ?? 0) : sim.level());
}
// Console access for debugging: flappyAudio.debugState()
window.flappyAudio = audio;

// The session cookie is HttpOnly. Resolve it on the server and apply the
// owner's settings before the first title frame or any autoplay attempt.
await syncAccount();
if (!accountName) await restoreGuestSettings();
applyAccountUI();
changelog.refresh();
refreshChat();
openChatStream();
refreshStats();
openStatsStream();
requestAnimationFrame(now => {
  loop(now);
  document.body.removeAttribute('data-loading');
  $('startup-status').hidden = true;
});
window.addEventListener('pointerdown', firstGesture);
window.addEventListener('keydown', firstGesture);
audio.init().then(() => {
  if (audio.ctx && audio.ctx.state === 'running' && titleViews.has(screen)) audio.setTrack('title');
}).catch(() => { });

// ?autotest=1 — scripted verification of the audio transition rules
// (normal phase change, multi-level jump during an entry, death + restart).
// Logs to an on-screen panel and the console; trigger it with one tap.
if (queryParams.get('autotest') === '1') {
  const panel = document.createElement('pre');
  panel.style.cssText = 'position:fixed;left:4px;bottom:4px;z-index:99;background:#000c;color:#0f0;' +
    'font:12px/1.4 monospace;padding:6px;max-width:48vw;white-space:pre-wrap;pointer-events:none';
  document.body.append(panel);
  const t0 = { at: 0 };
  const tlog = msg => {
    const t = t0.at ? ((performance.now() - t0.at) / 1000).toFixed(1) : '0.0';
    panel.textContent += `t=${t}s ${msg}\n`;
    console.log(`[autotest] ${msg}`);
  };
  const dbg = () => {
    const s = audio.debugState();
    return `mode=${s.mode} clip=${s.clip ? s.clip.kind + s.clip.phase + ':' + s.clip.name : '-'} pending=${s.pending}`;
  };
  window.addEventListener('pointerdown', async function auto() {
    window.removeEventListener('pointerdown', auto);
    await audio.init();
    t0.at = performance.now();
    audio.startRun();
    audio.setGameplay(0);
    tlog('run started — ' + dbg());

    // 5 phases map onto difficulty levels 0/3/5/8/10 (see audio.js
    // phaseForLevel). Expectations below use those boundaries.

    // 1) Normal phase change: level 0 -> 3 (phase 1 -> 2) during the entry.
    //    At the entry's end: Entry 2 (the phase-1 hold loop is skipped
    //    because phase 2 was already pending).
    setTimeout(() => { audio.setGameplay(3); tlog('difficulty -> level 3 (phase 2): ' + dbg()); }, 3000);
    setTimeout(() => tlog('after phase-1 entry end (expect entry phase 2) — ' + dbg()), 9000);

    // 2) Multi-level jump DURING the phase-2 entry: level 3 -> 8 (phase 2 ->
    //    4). Expect the chain Entry 3 -> Entry 4 (hold loops skipped).
    setTimeout(() => { audio.setGameplay(8); tlog('JUMP difficulty -> level 8 (phase 4) mid-entry: ' + dbg()); }, 10000);
    setTimeout(() => tlog('mid jump-chain (expect entry phase 4) — ' + dbg()), 26000);
    setTimeout(() => tlog('after jump chain (expect loop phase 4) — ' + dbg()), 30000);

    // 3) Death overrides the phrase boundary, then immediate restart.
    setTimeout(() => { audio.setTrack('dead'); tlog('DEATH: ' + dbg()); }, 37000);
    setTimeout(() => {
      tlog('dead track — ' + dbg());
      audio.startRun();
      audio.setGameplay(0);
      tlog('RESTART (expect entry phase 1): ' + dbg());
    }, 39000);
    setTimeout(() => { tlog('after restart — ' + dbg()); tlog('AUTOTEST COMPLETE'); }, 44000);
  }, { once: true });
}

// ?musicdbg=1 — live readout of what the audio engine is playing right now
// (mode / current clip / pending phase), so it is easy to confirm which cue a
// screen uses without opening devtools.
if (queryParams.get('musicdbg') === '1') {
  const panel = document.createElement('pre');
  panel.style.cssText = 'position:fixed;left:4px;bottom:4px;z-index:99;background:#000c;color:#0f0;' +
    'font:12px/1.4 monospace;padding:6px;pointer-events:none';
  document.body.append(panel);
  setInterval(() => {
    const s = audio.debugState();
    panel.textContent = `mode=${s.mode} clip=${s.clip ? s.clip.kind + ':' + s.clip.name : '-'} pending=${s.pending}`;
  }, 500);
}
