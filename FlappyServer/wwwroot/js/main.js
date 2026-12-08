// Flappy Bird web client: screens, game loop, MP over WebSocket, audio state.
import { Sim, PHASE, W, BIRD_X } from './sim.js';
import { draw, drawBirdSprite, birdScreenX, skinColors } from './render.js';
import { AudioEngine, TITLE_BPM } from './audio.js';

const $ = id => document.getElementById(id);
const audio = new AudioEngine();

// ---------- state ----------
let screen = 'menu';          // menu | game
let mp = false;
let sim = null;
let ws = null;
let myName = '';
let accountName = '';         // signed-in account name (empty for guests)
let roundStarted = false;
let myReady = false;
// True while I'm in the spectator slot: watching the round live, no ready-up,
// "Join next game" is my play path. Travels with the lobby snapshot.
let mySpectating = false;
// MP ghosts: server-authoritative snapshots (5 Hz), interpolated client-side.
// name -> {Name, Skin, Dead, Score, buf:[{x,y,t}, ...recent]}
let ghosts = new Map();
const GHOST_INTERP_DELAY = 250;   // render this far behind the newest snapshot
// Snapshots kept per ghost. The buffer must span well beyond GHOST_INTERP_DELAY
// (8 × 200 ms = 1.6 s) so the render time always lands BETWEEN two snapshots,
// whatever the network latency — keeping only two made low-latency clients
// render behind their oldest sample: freeze for 200 ms, then jump ("choppy").
const GHOST_BUF_MAX = 8;

// ---- server-authoritative position sync (our OWN bird) ----
// The local sim is a low-latency PREDICTOR; the server's sim is the truth.
// Each of our own ghost snapshots carries the server sim's frame, so we can
// (a) fast-forward our world when we fall behind on ticks, and (b) glide our
// bird back onto the server's altitude when flaps/drops drift us apart.
// See reconcileOwn() and the per-frame block in loop().
const SYNC_CATCHUP_TICKS = 40;    // measured lag (ticks) that triggers a fast-forward
const SYNC_MAX_CATCHUP = 600;     // hard cap per snapshot: ~2.5 s of world, no teleport
const SYNC_Y_THRESHOLD = 70;      // px of altitude error before we correct (above the
                                  // flap-prediction lead so normal play never fights it)
const SYNC_Y_RELEASE = 35;        // px: below this the correction disengages (hysteresis)
const SYNC_STALENESS_FALLBACK_MS = 110; // assumed snapshot age until the first pong
let syncBaseline = null;          // EMA of (serverFrame - ourFrame) when healthy
let syncCatchUp = 0;              // world ticks queued for fast-forward
let syncY = null;                 // { velY, targetY, atMs } active altitude correction
function resetPositionSync() {
  syncBaseline = null; syncCatchUp = 0; syncY = null;
}

// ---- latency probe ----
// Ghost snapshots are only as fresh as the network path: they're captured at
// send time, so their age on arrival IS the one-way delay. Extrapolating the
// server's altitude to "now" needs that number — a fixed guess under-corrects
// high-latency players, whose bird then gets yanked toward a stale position
// (the "fell out of the sky" swoop). A ping/pong every 2 s measures the round
// trip; half of it estimates the one-way delay.
let pingLagMs = null;             // EMA of one-way latency estimates (ms)
let pingSeq = 0;
let nextPingAt = 0;
const pendingPings = new Map();   // id -> sent-at ms
function pingTick(now) {
  if (!mp || !ws || ws.readyState !== 1) { nextPingAt = 0; return; }
  for (const [id, at] of pendingPings) if (now - at > 5000) pendingPings.delete(id);
  if (now >= nextPingAt) {
    nextPingAt = now + 2000;
    const id = ++pingSeq;
    pendingPings.set(id, now);
    send({ type: 'ping', t: id });
  }
}
let lastLobbyPlayers = [];        // latest lobby snapshot, for live score merging
let rosterDirty = false;          // new ghost scores landed; repaint next frame
let lastRosterScore = 0;          // own score at the last roster repaint
let lastGhostMs = 0;              // when the last ghost snapshot landed (round activity)
let fps = 0, frames = 0, fpsAt = performance.now();
let camPan = 0;               // spectate camera pan in world px (MP, after death)
let spScoreSent = false;

// ---------- username cookie ----------
// Remembers the player's name between visits so they don't have to retype it.
const NAME_COOKIE = 'fwyf-name';
function getCookie(name) {
  const m = document.cookie.match(new RegExp('(?:^|; )' + name + '=([^;]*)'));
  return m ? decodeURIComponent(m[1]) : '';
}
function setCookie(name, value) {
  document.cookie = `${name}=${encodeURIComponent(value)};path=/;max-age=31536000;SameSite=Lax`;
}
function rememberedName() { return getCookie(NAME_COOKIE).slice(0, 16); }

// ---------- account (username + password, server-side sessions) ----------
// Signed-in players are identified by their account everywhere (multiplayer
// join name, chat, leaderboard); the legacy cookie name is guest-only.
// The account also carries progression: XP/level and the equipped bird skin
// (server-authoritative; /api/auth/me serves the current snapshot).
let account = null;               // {name, level, xp, xpIntoLevel, xpForNextLevel, skin} | null
function mySkin() { return (account && account.skin) || 'default'; }

function applyAccountUI() {
  const signedIn = !!accountName;
  $('menu-name').hidden = signedIn;   // legacy name field is guest-only
  $('name').hidden = signedIn;        // …including the join screen's field
  $('btn-login').hidden = signedIn;
  $('account-name').hidden = !signedIn;
  $('btn-logout').hidden = !signedIn;
  $('level-plate').hidden = !signedIn;
  // The global chat is signed-in only: guests can read the transcript, but
  // the composer is locked until they log in (the server rejects guest posts).
  chatInput.disabled = !signedIn;
  chatInput.placeholder = signedIn ? 'Say something…' : 'Log in to chat';
  if (signedIn) {
    $('account-name').textContent = accountName;
    myName = accountName;
    renderLevelPlate();
  }
  syncMenuName();
}

function renderLevelPlate() {
  if (!account) return;
  $('level-badge').textContent = 'LV ' + account.level;
  const need = account.xpForNextLevel;
  const pct = need > 0 ? Math.min(100, Math.round((account.xpIntoLevel / need) * 100)) : 100;
  $('xp-fill').style.width = pct + '%';
  $('xp-text').textContent = need > 0
    ? `${account.xpIntoLevel} / ${need} XP`
    : 'MAX LEVEL';
}

async function refreshAccount() {
  try {
    const res = await fetch('/api/auth/me');
    if (res.ok) {
      const d = await res.json();
      accountName = d.name || '';
      account = accountName ? {
        name: d.name,
        level: d.level || 0,
        xp: d.xp || 0,
        xpIntoLevel: d.xpIntoLevel || 0,
        xpForNextLevel: d.xpForNextLevel || 0,
        skin: d.skin || 'default',
      } : null;
    } else { accountName = ''; account = null; }
  } catch { accountName = ''; account = null; }
  applyAccountUI();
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

async function authSubmit(kind) {
  const user = $('auth-user').value.trim();
  const pass = $('auth-pass').value;
  $('auth-err').textContent = '';
  if (!user || !pass) { $('auth-err').textContent = 'Enter a username and password.'; return; }
  try {
    const res = await fetch('/api/auth/' + kind, {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name: user, password: pass }),
    });
    const data = await res.json().catch(() => ({}));
    if (res.ok && data.name) {
      accountName = data.name;
      $('auth-pass').value = '';
      $('auth').hidden = true;
      refreshAccount();     // pull level/XP/skin for the new session
    } else {
      $('auth-err').textContent = data.error || 'Something went wrong.';
    }
  } catch {
    $('auth-err').textContent = 'Could not reach the server.';
  }
}

$('btn-login').addEventListener('click', () => {
  $('auth-err').textContent = '';
  $('auth').hidden = false;
  $('auth-user').focus();
});
$('btn-auth-back').addEventListener('click', () => { $('auth').hidden = true; });
$('btn-auth-login').addEventListener('click', () => authSubmit('login'));
$('btn-auth-signup').addEventListener('click', () => authSubmit('signup'));
$('btn-logout').addEventListener('click', async () => {
  try { await fetch('/api/auth/logout', { method: 'POST' }); } catch { }
  accountName = '';
  account = null;
  myName = '';
  applyAccountUI();
});
for (const id of ['auth-user', 'auth-pass'])
  $(id).addEventListener('keydown', e => { if (e.key === 'Enter') { e.preventDefault(); authSubmit('login'); } });

// ---------- canvas ----------
const cv = $('cv');
const ctx = cv.getContext('2d');
cv.width = 720; cv.height = 1200;   // backing store, resized by fit() for DPI

// Widescreen: the view can widen past the 360-unit world, up to this many
// world px (2.13:1). Extra width shows more of the path already flown; the
// bird stays pinned so the course AHEAD of it is always the same width —
// wide screens can't peek at incoming pipes.
const MAX_VIEW_W = 1280;
let viewW = 360;               // visible world width in world px (set by fit)

// Size the canvas to the viewport AND the device pixel ratio, so the game
// stays crisp under OS display scaling, browser zoom, and high-DPI screens.
function fit() {
  const narrow = window.innerWidth < 720;
  // The MP roster sidebar is always present in multiplayer (desktop: beside
  // the field; narrow screens: a strip below it). Single player has none.
  const sideW = (narrow || !mp) ? 0 : 280;
  const sideH = (narrow && mp) ? 138 : 0;
  const availW = Math.max(1, window.innerWidth - sideW);
  const availH = Math.max(1, window.innerHeight - sideH);
  const scale = Math.min(availW / 360, availH / 600);
  // Widescreen support: keep the 600-unit height and widen the view to use
  // the extra room (capped), instead of letterboxing the canvas.
  viewW = Math.min(MAX_VIEW_W, Math.max(360, availW / scale));
  const cssW = Math.max(1, Math.floor(viewW * scale));
  const cssH = Math.max(1, Math.floor(600 * scale));
  cv.style.width = cssW + 'px';
  cv.style.height = cssH + 'px';
  const dpr = Math.min(window.devicePixelRatio || 1, 3);
  const bw = Math.max(1, Math.round(cssW * dpr));
  const bh = Math.max(1, Math.round(cssH * dpr));
  if (cv.width !== bw || cv.height !== bh) { cv.width = bw; cv.height = bh; }
}
window.addEventListener('resize', fit);
// Re-fit when the user changes display scaling / zoom (dpr changes fire this).
if (window.matchMedia) {
  let lastDpr = window.devicePixelRatio;
  const dprWatch = window.matchMedia(`(resolution: ${lastDpr}dppx)`);
  const onDpr = () => { fit(); lastDpr = window.devicePixelRatio; };
  if (dprWatch.addEventListener) dprWatch.addEventListener('change', onDpr);
  else if (dprWatch.addListener) dprWatch.addListener(onDpr);
}

// ---------- screens ----------
function show(name) {
  screen = name;
  $('menu').hidden = name !== 'menu';
  $('game').hidden = name !== 'game';
  $('join').hidden = name !== 'join';
  $('leaderboard').hidden = name !== 'leaderboard';
  $('skins').hidden = name !== 'skins';
  if (name === 'menu') { $('results').hidden = true; $('sidebar').hidden = true; $('readyup').hidden = true; syncMenuName(); refreshChat(); }
}

// ---------- bird skins (customization page) ----------
// Catalog comes from the server (GET /api/skins); each card previews the bird
// with the same sprite the game draws. Locked skins show their unlock level;
// equipping is verified server-side against the account's level.
async function showSkins() {
  show('skins');
  const list = $('skin-list');
  list.textContent = '';
  const signedIn = !!account;
  $('skins-hint').textContent = signedIn
    ? `Level ${account.level} — earn XP by flying, longer runs earn more`
    : 'Log in to unlock and equip bird skins';
  let skins = [];
  try {
    const res = await fetch('/api/skins');
    skins = (await res.json()).skins || [];
  } catch { /* fall through: empty list below */ }
  if (!skins.length) {
    const p = document.createElement('p');
    p.className = 'skin-state';
    p.textContent = 'Could not load skins.';
    list.append(p);
    return;
  }
  const level = account ? account.level : 0;
  for (const s of skins) {
    const unlocked = signedIn && level >= (s.unlockLevel || 0);
    const equipped = signedIn && account.skin === s.id;
    const card = document.createElement('div');
    card.className = 'skin-card' + (equipped ? ' equipped' : '') + (unlocked ? '' : ' locked');

    const cvs = document.createElement('canvas');
    cvs.width = 144; cvs.height = 144;           // 2x for crisp sprites
    const cctx = cvs.getContext('2d');
    cctx.setTransform(3, 0, 0, 3, 62, 72);       // world units -> backing px, bird centered
    cctx.rotate(-0.12);
    drawBirdSprite(cctx, s.id);

    const name = document.createElement('div');
    name.className = 'skin-name';
    name.textContent = s.name;

    const state = document.createElement('div');
    state.className = 'skin-state';
    state.textContent = equipped ? 'Equipped'
      : unlocked ? 'Unlocked'
      : !signedIn ? (s.unlockLevel ? `Unlocks at level ${s.unlockLevel}` : 'Log in to equip')
      : `Unlocks at level ${s.unlockLevel}`;

    card.append(cvs, name, state);

    if (unlocked && !equipped) {
      const btn = document.createElement('button');
      btn.className = 'skin-equip';
      btn.textContent = 'Equip';
      btn.addEventListener('click', async () => {
        btn.disabled = true;
        try {
          const res = await fetch('/api/auth/skin', {
            method: 'POST',
            headers: { 'Content-Type': 'application/json' },
            body: JSON.stringify({ skin: s.id }),
          });
          if (res.ok) {
            if (account) account.skin = s.id;
            showToast(`${s.name} equipped!`);
            showSkins();                          // repaint card states
          } else {
            const d = await res.json().catch(() => ({}));
            showToast(d.error || 'Could not equip that skin.');
            btn.disabled = false;
          }
        } catch { showToast('Could not reach the server.'); btn.disabled = false; }
      });
      card.append(btn);
    }
    list.append(card);
  }
}

// ---------- leaderboard ----------
async function showLeaderboard() {
  show('leaderboard');
  const ol = $('lb-list');
  ol.textContent = '';
  try {
    const res = await fetch('/api/leaderboard');
    const data = await res.json();
    const entries = data.entries || [];
    if (!entries.length) {
      const li = document.createElement('li');
      li.textContent = 'No scores yet — go fly!';
      ol.append(li);
      return;
    }
    entries.forEach((e, i) => {
      const li = document.createElement('li');
      if (e.name === myName || e.name === accountName || e.name === rememberedName()) li.className = 'me';
      li.textContent = `${i + 1}. ${e.name} — ${e.score}`;
      ol.append(li);
    });
  } catch {
    const li = document.createElement('li');
    li.textContent = 'Could not load the leaderboard.';
    ol.append(li);
  }
}

// ---------- global chat (main menu, server-stored) ----------
// History comes from GET /api/chat; new messages POST there too. The menu
// polls while it is visible so everyone sees the same transcript; the server
// keeps the last 200 messages in a JSON file.
const chatLog = $('chat-log');
const chatInput = $('chat-input');

function renderChat(messages) {
  chatLog.textContent = '';
  if (!messages.length) {
    const li = document.createElement('li');
    li.className = 'empty';
    li.textContent = 'No messages yet — say hi!';
    chatLog.append(li);
    return;
  }
  const me = accountName || rememberedName();
  for (const m of messages) {
    const li = document.createElement('li');
    if (m.name === me) li.className = 'me';
    const meta = document.createElement('div');
    meta.className = 'meta';
    const who = document.createElement('span');
    who.className = 'who';
    // "<Name - Level X>" — the level is stamped server-side; guests have none.
    who.textContent = m.level != null ? `${m.name} - Level ${m.level}` : m.name;
    const when = document.createElement('span');
    when.className = 'when';
    const t = new Date(m.whenUtc);
    when.textContent = isNaN(t) ? '' : t.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit' });
    meta.append(who, when);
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
    const res = await fetch('/api/chat');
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
    const res = await fetch('/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name: accountName, text }),
    });
    if (res.ok) await refreshChat();   // pull the transcript back, newest last
    else if (res.status === 401) showToast('Log in to chat.');
  } catch { /* ignore: the next poll repaints the transcript */ }
}

$('chat-form').addEventListener('submit', e => { e.preventDefault(); postChat(); });
$('chat-toggle').addEventListener('click', () => $('chat').classList.add('open'));
$('chat-close').addEventListener('click', () => $('chat').classList.remove('open'));

// Chat freshness: new messages arrive by server-sent event (they land the
// moment a friend posts — the old 4 s poll made chat feel broken). The poll
// remains as a fallback for networks that can't hold the stream open, and it
// only runs while the stream has been quiet for a while.
let lastChatPush = 0;
function openChatStream() {
  try {
    const es = new EventSource('/api/chat/stream');
    es.onmessage = e => {
      lastChatPush = Date.now();
      try { renderChat(JSON.parse(e.data).messages || []); } catch { }
    };
    // On error the browser reconnects on its own; nothing to do here.
  } catch { /* no EventSource: the fallback poll below covers chat */ }
}
refreshChat();
refreshAccount();
openChatStream();
randomizeMenuBirds();

// ---------- ambient menu birds ----------
// Each drifting bird on the title screen gets a random skin from the server's
// catalog (GET /api/skins), so new skins show up automatically with an even
// 1-in-N chance per bird — no client changes needed when the catalog grows.
// The palette is applied as CSS custom properties consumed by style.css; on a
// fetch failure the birds keep the classic palette baked into the CSS.
async function randomizeMenuBirds() {
  let skins = [];
  try {
    const res = await fetch('/api/skins');
    skins = (await res.json()).skins || [];
  } catch { return; }
  if (!skins.length) return;
  for (const flight of document.querySelectorAll('#menu .mb-flight')) {
    const c = skinColors(skins[Math.floor(Math.random() * skins.length)].id);
    flight.style.setProperty('--mb-body', c.body);
    flight.style.setProperty('--mb-line', c.line);
    flight.style.setProperty('--mb-wing', c.wing);
    flight.style.setProperty('--mb-beak', c.beak);
  }
}
setInterval(() => {
  if (!$('menu').hidden && Date.now() - lastChatPush > 10000) refreshChat();
}, 4000);

function startSP() {
  mp = false;
  roundStarted = false;
  spScoreSent = false;
  ghosts.clear();
  resetPositionSync();
  sim = new Sim(Sim.randomSeed());
  $('sidebar').hidden = true;
  $('results').hidden = true;
  $('readyup').hidden = true;
  show('game');
  fit();
  audio.resume();
  audio.startRun();                    // fresh run: clear transitions, phase 1 entry
  audio.setGameplay(musicLevel() ?? sim.level());
}

function startMP() {
  mp = true;
  roundStarted = false;
  myReady = false;
  mySpectating = false;
  ghosts.clear();
  resetPositionSync();
  lastLobbyPlayers = [];
  rosterDirty = false;
  lastRosterScore = 0;
  recentFlaps.length = 0;
  sim = new Sim(0);
  sim.state = PHASE.Ready;
  // The MP roster sidebar is always on (the Live scores setting toggles the
  // big on-field score number, not this panel).
  $('sidebar').hidden = false;
  $('results').hidden = true;
  $('readyup').hidden = true;          // appears once the first lobby lands
  show('game');
  fit();
  connect();
}

// ---------- multiplayer ----------
function connect() {
  const proto = location.protocol === 'https:' ? 'wss://' : 'ws://';
  ws = new WebSocket(proto + location.host + '/ws');
  ws.onopen = () => send({ type: 'join', name: myName });
  ws.onmessage = e => handleMessage(JSON.parse(e.data));
  ws.onclose = () => {
    if (screen === 'game' && mp) { flashJoin('Connection lost — back to menu.'); leaveToMenu(); }
  };
}

function send(obj) { if (ws && ws.readyState === 1) ws.send(JSON.stringify(obj)); }

function handleMessage(m) {
  switch (m.type) {
    case 'joined':
      $('join').hidden = true;
      break;
    case 'lobby':
      lastLobbyPlayers = m.players;
      // My own slot: spectators watch, players ready up. The lobby is the
      // only place this travels, and it always precedes a roundStart.
      const mine = m.players.find(p => p.name === myName);
      mySpectating = !!(mine && mine.spectator);
      // The sidebar roster is for players; spectators live on the ready-up
      // screen and the "Join next game" corner button.
      renderPlayerList($('roster'), mergeLiveScores(m.players.filter(p => !p.spectator)));
      refreshReadyup();
      // Ready toggles re-broadcast the lobby: keep the results screen's
      // per-player ready stamps in sync while it is up.
      stampResultsReady();
      break;
    case 'roundStart': {
      sim = new Sim(m.seed);
      // The server picks every bird's start height (anti-cheat: never trust
      // the client) and tells each player their own offset.
      sim.startYOffset = Number.isFinite(m.startYOffset) ? m.startYOffset
        : Math.round(Math.random() * 60 - 30);
      sim.reset();
      sim.state = PHASE.Countdown;
      if (mySpectating) {
        // Spectator: the bird is hidden and never flaps. spectate keeps the
        // world scrolling after the hidden bird eventually dies, so the
        // course keeps moving in sync with the server's round.
        sim.spectate = true;
        sim.hideBird = true;
      }
      // Mid-round joiners (always the spectator slot) catch up to the
      // server's current frame; a fresh round start carries frame 0 and
      // needs no fast-forward.
      const catchUp = Number.isFinite(m.frame) ? m.frame : 0;
      for (let i = sim.frame; i < catchUp; i++) sim.step();
      roundStarted = true;
      myReady = false;
      ghosts.clear();
      resetPositionSync();
      camPan = 0;
      lastRosterScore = 0;
      $('results').hidden = true;
      $('readyup').hidden = true;
      audio.resume();
      audio.startRun();                // new MP round: fresh phase-1 entry
      break;
    }
    case 'ghost': {
      // Server-authoritative position snapshots arrive at 5 Hz; keep the last
      // two and interpolate between them for smooth ghost motion.
      const t = performance.now();
      lastGhostMs = t;
      if (m.name === myName && m.dead && sim && sim.state !== PHASE.Dead) {
        // The server's authoritative sim says OUR bird died, but the local one
        // is still flying (rate-limited/dropped flaps, a lagging tab, clock
        // drift). The server wins: end the run here instead of letting the
        // player keep flying a ghost round past "round over".
        sim.deathWorldX ??= sim.worldX();
        sim.state = PHASE.Dead;
      }
      let g = ghosts.get(m.name);
      if (!g) {
        g = { Name: m.name, Skin: m.skin || 'default', Dead: m.dead, Score: m.score, buf: [] };
        ghosts.set(m.name, g);
      }
      // `lf` = our own sim frame when the snapshot landed: pairs each server
      // frame with a client frame so ownGhostTrack() can map local frames
      // onto the server's recorded path during a catch-up fast-forward.
      g.buf.push({ x: m.x, y: m.y, t, f: m.frame, lf: sim ? sim.frame : 0 });
      if (g.buf.length > GHOST_BUF_MAX) g.buf.shift();
      g.Dead = m.dead;
      g.Score = m.score;
      if (m.skin) g.Skin = m.skin;
      // Our OWN snapshot also drives position sync: fast-forward our world when
      // we've fallen behind the server's ticks, and glide our bird back onto the
      // server's altitude when flaps/drops have drifted us apart. The server is
      // the source of truth; the local sim is only a predictor.
      if (m.name === myName) reconcileOwn(m);
      // Ghost snapshots carry everyone else's live server-side score — the
      // roster repaints from them each frame so it tracks the round in
      // real time instead of only at round end.
      rosterDirty = true;
      break;
    }
    case 'flap':
      audio.quack();   // hear every player's quack
      break;
    case 'pong': {
      // Latency probe answered: half the round trip is the one-way delay —
      // i.e. how stale a ghost snapshot is when it lands. Drives the Y
      // correction's extrapolation (see reconcileOwn).
      const sent = pendingPings.get(m.t);
      if (sent != null) {
        pendingPings.delete(m.t);
        const lag = (performance.now() - sent) / 2;
        pingLagMs = pingLagMs == null ? lag : pingLagMs + 0.2 * (lag - pingLagMs);
      }
      break;
    }
    case 'roundResult': {
      // The server ended the round. If the local sim is somehow still flying
      // (server/client drift), end it now — nobody keeps playing behind the
      // results screen.
      if (mp && sim && sim.state !== PHASE.Dead) {
        sim.deathWorldX ??= sim.worldX();
        sim.state = PHASE.Dead;
      }
      $('readyup').hidden = true;
      renderResults(m.standings);
      creditRoundXp();   // the server just credited this round's XP — show it
      break;
    }
    case 'error':
      flashJoin(m.reason || 'Server error.');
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

function renderPlayerList(ul, players) {
  const sorted = sortLivePlayers(players);
  let rows = ul._rows;
  if (!rows) rows = ul._rows = new Map();
  // Drop rows for players who left.
  for (const [name, li] of rows) {
    if (!sorted.some(p => p.name === name)) { li.remove(); rows.delete(name); }
  }
  sorted.forEach((p, i) => {
    let li = rows.get(p.name);
    if (!li) {
      li = document.createElement('li');
      li._bird = document.createElement('canvas');
      li._bird.className = 'bird';
      li._name = document.createElement('span');
      li._name.className = 'name';
      li._lvl = document.createElement('span');
      li._lvl.className = 'lvl';
      li._score = document.createElement('span');
      li._score.className = 'score';
      li.append(li._bird, li._name, li._lvl, li._score);
      rows.set(p.name, li);
      ul.append(li);
    }
    const skin = p.skin || 'default';
    if (li._skin !== skin) {           // repaint the bird sprite only on change
      li._skin = skin;
      li._bird.width = 60; li._bird.height = 60;   // 2x the 30 px CSS box
      const c = li._bird.getContext('2d');
      c.setTransform(1.6, 0, 0, 1.6, 26, 30);      // world units -> backing px, bird centered
      drawBirdSprite(c, skin);
    }
    li.classList.toggle('me', p.name === myName);
    li.classList.toggle('dead', !!p.finished);
    li._name.textContent = p.name;
    li._lvl.textContent = p.level != null ? 'Lv ' + p.level : '';
    li._lvl.hidden = p.level == null;
    li._score.textContent = roundStarted || p.finished
      ? String(p.score) : (p.ready ? 'ready' : '…');
    li.style.top = (i * PLIST_ROW) + 'px';
  });
  ul.style.height = Math.max(1, sorted.length * PLIST_ROW - 6) + 'px';
}

// ---------- ready-up screen (waiting room between rounds) ----------
// Player cards (bird sprite, name, level, ready stamp) plus the live score
// board on the right. Re-rendered whenever the lobby snapshot or a ghost
// score changes; tapping anywhere on it toggles ready.
function renderReadyupPlayers(players) {
  const wrap = $('readyup-players');
  wrap.textContent = '';
  for (const p of sortLivePlayers(players)) {
    const card = document.createElement('div');
    card.className = 'ru-card' + (p.name === myName ? ' me' : '');
    const cvs = document.createElement('canvas');
    cvs.width = 104; cvs.height = 104;            // 2x the 52 px CSS box
    const c = cvs.getContext('2d');
    c.setTransform(2, 0, 0, 2, 44, 52);           // world units -> backing px
    drawBirdSprite(c, p.skin || 'default');
    const name = document.createElement('div');
    name.className = 'ru-name';
    name.textContent = p.name;
    const lvl = document.createElement('div');
    lvl.className = 'ru-level';
    lvl.textContent = p.level != null ? 'Level ' + p.level : 'Guest';
    const st = document.createElement('div');
    st.className = 'ru-status ' + (p.spectator ? 'spect' : (p.ready ? 'ready' : 'wait'));
    st.textContent = p.spectator ? 'SPECTATING' : (p.ready ? 'READY' : 'NOT READY');
    card.append(cvs, name, lvl, st);
    wrap.append(card);
  }
}

// The ready-up screen owns the waiting room — and ONLY the waiting room:
// not during a round (roundStarted), not behind the results screen, and not
// while a round is in progress that this client joined late for (ghosts are
// flowing — the player watches the live round with a hint instead).
function readyupShouldShow() {
  if (!mp || roundStarted) return false;
  if (!$('results').hidden) return false;
  if (!lastLobbyPlayers.length) return false;
  if (performance.now() - lastGhostMs < 1500) return false;
  return true;
}

function refreshReadyup() {
  const want = readyupShouldShow();
  $('readyup').hidden = !want;
  if (!want) return;
  const merged = mergeLiveScores(lastLobbyPlayers);
  renderReadyupPlayers(merged);
  updateReadyButtons();
  // Spectators don't ready up: their waiting-room screen swaps the Ready
  // toggle for a same-shaped "Join next game" button in the same slot.
  $('btn-readyup').hidden = mySpectating;
  $('btn-spectate').hidden = mySpectating;
  $('btn-join-next-ru').hidden = !mySpectating;
  $('readyup-hint').textContent = mySpectating
    ? 'You’re spectating — hit “Join next game” to fly the next round.'
    : 'Everyone must ready up before the round starts.';
}

// End-of-round standings use the SAME player cards as the ready-up screen —
// bird sprite, name, level — plus rank and score. The old plain text rows
// read as a colder, unrelated screen.
function renderResults(standings) {
  const ol = $('standings');
  ol.textContent = '';
  standings.forEach((s, i) => {
    const li = document.createElement('li');
    li.className = 'ru-card' + (s.name === myName ? ' me' : '') + (i === 0 ? ' win' : '');
    const cvs = document.createElement('canvas');
    cvs.width = 104; cvs.height = 104;            // 2x the 52 px CSS box
    const c = cvs.getContext('2d');
    c.setTransform(2, 0, 0, 2, 44, 52);           // world units -> backing px
    drawBirdSprite(c, s.skin || 'default');
    const rank = document.createElement('div');
    rank.className = 'ru-rank';
    rank.textContent = '#' + (i + 1);
    const name = document.createElement('div');
    name.className = 'ru-name';
    name.textContent = s.name;
    const lvl = document.createElement('div');
    lvl.className = 'ru-level';
    lvl.textContent = s.level != null ? 'Level ' + s.level : 'Guest';
    const score = document.createElement('div');
    score.className = 'ru-score';
    score.textContent = s.score + (s.score === 1 ? ' pipe' : ' pipes');
    // Ready stamp under the name — the same chip the ready-up screen shows.
    // The standings message carries no ready state, so it is filled in from
    // the latest lobby snapshot by stampResultsReady().
    const st = document.createElement('div');
    st.className = 'ru-status';
    li._pname = s.name;
    li.append(cvs, rank, name, lvl, score, st);
    ol.append(li);
  });
  updateReadyButtons();
  // Spectators get the Ready toggle's slot filled by a same-shaped
  // "Join next game" button instead.
  $('btn-ready').hidden = mySpectating;
  $('btn-join-next-rs').hidden = !mySpectating;
  $('results-hint').textContent = mySpectating
    ? 'Hit “Join next game” to fly the next round.'
    : 'Tap the screen, press SPACE, or use the button to ready up for the next round.';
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
  for (const li of $('standings').children) {
    const st = li.querySelector('.ru-status');
    if (!st) continue;
    const p = lastLobbyPlayers.find(x => x.name === li._pname);
    const spect = !!(p && p.spectator);
    st.className = 'ru-status ' + (spect ? 'spect' : (p && p.ready ? 'ready' : 'wait'));
    st.textContent = spect ? 'SPECTATING' : (p && p.ready ? 'READY' : 'NOT READY');
  }
}

// The results screen used to swallow every tap, so touch players could never
// ready up for the next round and the screen hung forever. Tapping it (or
// pressing SPACE) toggles ready — and ready is also a real toggle button now
// (the big green stamp is gone), which mirrors the current state. Both the
// results screen and the ready-up screen carry such a button.
function updateReadyButtons() {
  for (const id of ['btn-ready', 'btn-readyup']) {
    const b = $(id);
    b.textContent = myReady ? '✔ Ready' : 'Not Ready';
    b.classList.toggle('on', myReady);
  }
}

// Live roster scores: ghost snapshots carry everyone else's server-side score
// and our own comes from the local sim (the server doesn't echo ours back).
// Merged onto the latest lobby snapshot and repainted at most once per frame.
function mergeLiveScores(players) {
  return players.map(p => {
    if (p.name === myName)
      return sim ? { ...p, score: sim.score, finished: sim.state === PHASE.Dead } : p;
    const g = ghosts.get(p.name);
    return g ? { ...p, score: g.Score, finished: g.Dead } : p;
  });
}

// Multiplayer runs earn XP too — the server credits it when the round ends,
// so compare the account before/after the refresh and celebrate the gain
// (mirrors the single-player toast in submitSpScore; MP used to credit XP
// silently, which read as "MP doesn't earn XP").
async function creditRoundXp() {
  const beforeXp = account ? account.xp : null;
  const beforeLevel = account ? account.level : 0;
  await refreshAccount();
  if (beforeXp === null || !account || account.xp <= beforeXp) return;
  const gained = account.xp - beforeXp;
  if (account.level > beforeLevel)
    showToast(`⭐ LEVEL UP! You reached level ${account.level} — check the Skins page`);
  else
    showToast(`+${gained} XP  (${account.xpIntoLevel}/${account.xpForNextLevel} to level ${account.level + 1})`);
}

function submitSpScore() {
  // Single-player scores feed the same all-time leaderboard. SP players get a
  // persistent anonymous name (saved in the cookie) on their first run.
  if (!sim) return;
  let name = accountName || rememberedName();
  if (!name) { name = 'Bird' + Math.floor(Math.random() * 900 + 100); setCookie(NAME_COOKIE, name); }
  fetch('/api/score', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name, score: sim.score }),
  })
    .then(r => (r.ok ? r.json() : null))
    .then(d => {
      // Signed-in runs also earn XP; celebrate gains and level-ups.
      if (!d || !d.xpGained) return;
      refreshAccount();
      if (d.levelUp) showToast(`⭐ LEVEL UP! You reached level ${d.level} — check the Skins page`);
      else showToast(`+${d.xpGained} XP  (${d.xpIntoLevel}/${d.xpForNextLevel} to level ${d.level + 1})`);
    })
    .catch(() => { });
}

function leaveToMenu() {
  if (ws) { ws.onclose = null; ws.close(); ws = null; }
  mp = false; sim = null;
  show('menu');
  if (audio.ctx) audio.setTrack('title');
}

function flashJoin(msg) {
  $('join-err').textContent = msg;
  $('join').hidden = false;
  $('results').hidden = true;
}

// ---------- input ----------
// Arrival times (ms) of recent MP flaps, for the client-side 20/s cap below.
const recentFlaps = [];
function flapInput() {
  audio.resume();
  if (screen !== 'game' || !sim) return;
  // Spectators don't flap and don't ready up — the "Join next game" button
  // is their one control.
  if (mp && mySpectating) return;

  if (mp && (!roundStarted || sim.state === PHASE.Dead)) {
    // waiting room / after death / results screen: toggle ready for next round
    myReady = !myReady;
    send({ type: 'ready', ready: myReady, spectate: false });
    if (!$('results').hidden) updateReadyButtons();
    if (!$('readyup').hidden) updateReadyButtons();
    return;
  }
  if (sim.state === PHASE.Dead) { startSP(); return; }   // SP retry

  // A tap during the 3-2-1 countdown is a no-op HERE (sim.flap ignores
  // Countdown) — so it must never reach the server either. The server's sim
  // runs a few ticks AHEAD of ours (round-start skew + latency), so a flap
  // aimed at our last countdown frames lands AFTER its GO: the server's bird
  // gets a flap ours never did, and the round opens diverged — everyone's
  // first pipe already fights the correction. Block at the source.
  if (sim.state === PHASE.Countdown) return;

  if (mp) {
    // Mirror the server's flap cap locally, but STRICTER (18/s vs the
    // server's 20/s): a flap the server would drop must also be dropped
    // here, or the two sims diverge — the server's bird dies while ours
    // lives on ("round over… but I kept playing"). With the predictor
    // strictly stricter, window-edge disagreements between the two machines'
    // clocks can never make the server drop a flap we flew: the local cap is
    // always the binding one. Same drops, no drift.
    const nowMs = performance.now();
    while (recentFlaps.length && nowMs - recentFlaps[0] >= 1000) recentFlaps.shift();
    if (recentFlaps.length >= 18) return;
    recentFlaps.push(nowMs);
  }

  sim.flap();
  audio.quack();
  // The server replays this flap into its own authoritative sim at the
  // matching tick (f = our sim frame). Position is never reported by us.
  if (mp) send({ type: 'flap', f: sim.frame });
}

window.addEventListener('keydown', e => {
  // Don't hijack Space/Escape while the user is typing in a field —
  // preventDefault on Space made it impossible to type spaces in chat.
  const t = e.target;
  const typing = t instanceof HTMLElement &&
    (t.tagName === 'INPUT' || t.tagName === 'TEXTAREA' || t.isContentEditable);
  if (e.code === 'Space' && !typing) { e.preventDefault(); if (screen === 'game') flapInput(); }
  if (e.code === 'Escape' && !typing && screen === 'game') leaveToMenu();
});
cv.addEventListener('pointerdown', e => { e.preventDefault(); flapInput(); });
// Ready-up is a deliberate act: the Ready button (or SPACE) is the ONLY way
// to toggle ready. Taps on the overlays deliberately do nothing — tap-anywhere
// used to let a stray click flip a ready player back to NOT READY and stall
// the next round without anyone understanding why.
$('btn-ready').addEventListener('click', () => flapInput());
$('btn-results-menu').addEventListener('click', () => leaveToMenu());
$('btn-readyup').addEventListener('click', () => flapInput());
$('btn-readyup-menu').addEventListener('click', () => leaveToMenu());
// Spectator slot: "Spectate" takes it (no ready-up, watches the round live);
// "Join next game" leaves it and readies up for the round about to start.
// Three copies exist — the centered float over a live round and one inside
// each overlay — and they all run this same handler.
$('btn-spectate').addEventListener('click', () => {
  send({ type: 'ready', ready: false, spectate: true });
  mySpectating = true;
  myReady = false;
  refreshReadyup();
});
function joinNextGame() {
  send({ type: 'ready', ready: true, spectate: false });
  mySpectating = false;
  myReady = true;   // we just readied: keep the local stamp in sync
  refreshReadyup();
  // If the results overlay is up it keeps showing until the next round starts;
  // swap its spectator buttons back to the player ones so it doesn't sit
  // there stale (the round will start as soon as everyone is ready).
  if (!$('results').hidden) {
    $('btn-ready').hidden = false;
    updateReadyButtons();
    $('results-hint').textContent = 'Tap the screen, press SPACE, or use the button to ready up for the next round.';
  }
}
$('btn-join-next').addEventListener('click', joinNextGame);
$('btn-join-next-ru').addEventListener('click', joinNextGame);
$('btn-join-next-rs').addEventListener('click', joinNextGame);

// ---------- game loop ----------
// Rendering runs on requestAnimationFrame, i.e. vsync: the game draws once
// per monitor refresh (60/120/144 Hz…), never faster. The 240 Hz figure
// below is only the fixed physics tick that keeps every MP client's
// simulation bit-identical; it is not a frame-rate target.
let acc = 0, last = performance.now();

// Smooth a ghost's position across its recent server snapshots, rendering
// GHOST_INTERP_DELAY behind real time. The snapshot buffer spans ~1.6 s, so
// the render time almost always lands between two samples and we lerp across
// them — smooth at ANY latency. If a snapshot is lost or late and the render
// time runs past the newest one, glide on from the last known velocity
// (clamped to one snapshot interval) instead of freezing and jumping.
function ghostRenderPos(g, nowMs) {
  const buf = g && g.buf;
  if (!buf || buf.length === 0) return null;
  const newest = buf[buf.length - 1];
  const tr = nowMs - GHOST_INTERP_DELAY;

  // Newest sample is older than the render time: extrapolate (or, with a lone
  // sample, hold position). Clamped so a stalled stream can't drift forever.
  if (tr >= newest.t || buf.length === 1) {
    if (buf.length < 2 || newest.t <= buf[buf.length - 2].t)
      return { x: newest.x, y: newest.y };
    const older = buf[buf.length - 2];
    const dt = newest.t - older.t;
    const over = Math.min(tr - newest.t, 200);
    return {
      x: newest.x + (newest.x - older.x) / dt * over,
      y: newest.y + (newest.y - older.y) / dt * over,
    };
  }

  // Find the two samples bracketing the render time and lerp between them.
  let i = buf.length - 1;
  while (i > 0 && buf[i - 1].t > tr) i--;
  const b = buf[i], a = buf[i - 1];
  if (!a || b.t <= a.t) return { x: b.x, y: b.y };
  const f = Math.max(0, Math.min(1, (tr - a.t) / (b.t - a.t)));
  return { x: a.x + (b.x - a.x) * f, y: a.y + (b.y - a.y) * f };
}

// ---------- server-authoritative position sync (our OWN bird) ----------
// Called on every one of our own ghost snapshots. Two corrections, both driven
// by the server's authoritative sim (the local sim is only a predictor):
//
//  X / ticks — the snapshot carries the server sim's frame. In healthy sync
//  (serverFrame - ourFrame) hovers around a constant baseline set by the
//  round-start skew and network latency; we learn that baseline as an EMA.
//  Anything ABOVE the baseline is real lag (a stuttering tab, dropped ticks),
//  so we queue that many world ticks to fast-forward. fastForward() advances
//  pipes/distance/score to match the server while the bird rides the
//  server's recorded path (ownGhostTrack) — the queue is SET to the latest
//  measured lag, never accumulated above it, so it can't overshoot. (The
//  client loop also catches its full wall-clock backlog up on its own after a
//  stall — this fast-forward is only the safety net for the remainder.)
//
//  Y / altitude — compare the server's altitude (extrapolated to "now" using
//  its recent vertical speed, over the ping-measured snapshot staleness) with
//  ours. Past a threshold set above the natural flap-prediction lead, glide
//  our bird AND its velocity back onto the server's track. Hysteresis keeps
//  it from chattering on/off. Deaths are NOT ours to decide — the server's
//  dead flag (handled in the ghost case) ends the run.
function reconcileOwn(m) {
  if (!sim || mySpectating) return;
  const playing = sim.state === PHASE.Playing;

  // --- X / tick catch-up ---
  if (playing && Number.isFinite(m.frame)) {
    const delta = m.frame - sim.frame;
    if (syncBaseline === null) {
      syncBaseline = delta;
    } else {
      // Only fold in deltas that look healthy, so a lag spike is never
      // mistaken for the new normal baseline.
      if (delta < syncBaseline + SYNC_CATCHUP_TICKS)
        syncBaseline += 0.1 * (delta - syncBaseline);
      const lag = delta - syncBaseline;
      // SET the queue to the latest measured lag — never accumulate above
      // it. The drain runs faster than the lag shrinks, so an accumulated
      // queue overshoots the server's world (pipes desync by the overshoot)
      // instead of landing on it; and once healthy, drop whatever is queued
      // (it's stale — the world already caught up on its own).
      syncCatchUp = lag > SYNC_CATCHUP_TICKS
        ? Math.min(SYNC_MAX_CATCHUP, Math.round(lag))
        : 0;
    }
  }

  // --- Y / altitude correction ---
  if (!playing) { syncY = null; return; }
  const buf = (ghosts.get(myName) || {}).buf || [];
  const n = buf.length;
  let velY = 0;
  if (n >= 2) {
    const b = buf[n - 1], a = buf[n - 2];
    const dtTicks = (b.f != null && a.f != null) ? (b.f - a.f) : null;
    const dtSec = dtTicks != null && dtTicks > 0 ? dtTicks / 240
      : (b.t - a.t) / 1000;
    if (dtSec > 0) velY = (b.y - a.y) / dtSec;
  }
  // Extrapolate the server's altitude to "now" to cancel snapshot staleness.
  // Staleness = the one-way delay (snapshots are captured at send time),
  // measured by ping/pong; fall back to the old fixed guess until the first
  // pong lands. A fixed guess under-corrects high-latency players — their
  // bird gets dragged toward a stale, lower position.
  const stalenessMs = Math.min(500, pingLagMs ?? SYNC_STALENESS_FALLBACK_MS);
  const targetY = m.y + velY * (stalenessMs / 1000);
  const errY = targetY - sim.birdY;
  if (Math.abs(errY) > SYNC_Y_THRESHOLD) {
    // baseY = the server's altitude predicted at atMs; it keeps drifting with
    // velY as time passes (see applyPositionSync).
    syncY = { velY, baseY: targetY, atMs: performance.now() };
  } else if (syncY && Math.abs(errY) < SYNC_Y_RELEASE) {
    syncY = null;   // re-synced: stop correcting
  }
}

// Map a LOCAL sim frame onto the server's recorded bird path (our own ghost
// snapshot buffer, stamped with server frames). Returns { y, v } at that
// frame, or null when the buffer can't say (no snapshots yet). Used to ride
// the bird along the server's timeline during a catch-up fast-forward, so it
// never freezes mid-air while the world scrolls and drops back into pipes.
function ownGhostTrack(localFrame) {
  const g = ghosts.get(myName);
  if (!g || g.buf.length < 2) return null;
  const buf = g.buf;
  const last = buf[buf.length - 1];
  if (last.lf == null || last.f == null) return null;
  // Local frame L corresponds to server frame L + Δ, where Δ is the offset
  // between the newest snapshot's server frame and our frame when it landed.
  const target = localFrame + (last.f - last.lf);
  let i = buf.length - 1;
  while (i > 0 && buf[i - 1].f > target) i--;
  if (i === 0) return { y: buf[0].y, v: 0 };          // before the buffer: hold
  const b = buf[i], a = buf[i - 1];
  if (b.f <= a.f) return null;
  const v = Math.max(-450, Math.min(450, (b.y - a.y) / ((b.f - a.f) / 240)));
  if (target >= b.f) {                                 // past the buffer: extrapolate
    const dt = (target - b.f) / 240;
    return { y: b.y + v * dt, v };
  }
  const f = (target - a.f) / (b.f - a.f);
  return { y: a.y + (b.y - a.y) * f, v };
}

// Per-frame application of the queued corrections (called from loop()).
function applyPositionSync(dtMs) {
  if (!sim || mySpectating || sim.state !== PHASE.Playing) return;

  // X: drain the queued world fast-forward, spread over frames at up to 3x
  // normal speed so the catch-up reads as a brief fast-forward, not a teleport.
  // The bird rides the server's recorded path (ownGhostTrack) instead of
  // freezing, so collisions after catch-up stay fair.
  if (syncCatchUp > 0) {
    const normal = Math.max(1, Math.round(dtMs / (1000 / 240)));
    const chunk = Math.min(syncCatchUp, Math.max(2, normal * 3));
    sim.fastForward(chunk, ownGhostTrack);
    syncCatchUp -= chunk;
  }

  // Y: glide the bird (and nudge its velocity toward the server's) onto the
  // server's track. The target keeps moving with the server's vertical speed.
  if (syncY) {
    const ageSec = (performance.now() - syncY.atMs) / 1000;
    if (ageSec > 0.6) {
      // Stale extrapolation (a stall or a dropped snapshot stream): the
      // longer it lives, the more baseY + velY·age flies apart from reality
      // — a wild yank. Drop it; the next snapshot re-establishes it if the
      // error is still there.
      syncY = null;
    } else {
      const targetY = syncY.baseY + syncY.velY * ageSec;
      const errY = targetY - sim.birdY;
      if (Math.abs(errY) > 2) {
        const k = Math.min(1, 6 * dtMs / 1000);
        sim.birdY += errY * k;
        sim.birdV += (syncY.velY - sim.birdV) * Math.min(1, 3 * dtMs / 1000);
      }
    }
  }
}

function loop(now) {
  requestAnimationFrame(loop);
  animateMenu(now);
  let dtMs = now - last; last = now;
  if (!sim || screen !== 'game') return;

  // A hidden tab (or a struggling device) can freeze requestAnimationFrame
  // for seconds. The old 250 ms cap DISCARDED the backlog, so the client sim
  // fell permanently behind the server's — and every sync mechanism (flap
  // alignment, catch-up, Y correction) assumes client frame ≈ server frame
  // minus a constant. Catch the FULL backlog up instead: stepping is cheap
  // (µs per tick), so the one-off burst on resume is a few ms — and a world
  // that fast-forwards through the missed seconds reads far better than a
  // sim that stays diverged for the rest of the round.
  if (dtMs > 60000) dtMs = 60000;   // hidden >60 s: let ghost sync clean up the rest
  const stalled = dtMs > 500;       // a real stall: any queued sync state is stale
  acc += dtMs;
  const stepMs = 1000 / 240;
  let steps = 0;
  while (acc >= stepMs && steps < 14400) { sim.step(); acc -= stepMs; steps++; }
  if (steps === 14400) acc = 0;     // >60 s backlog: the remainder is the server's to arbitrate
  if (stalled) {
    // Queued fast-forwards were measured against a frame count that just
    // jumped by thousands of ticks — draining them now would double-correct
    // the world past the server. A stale syncY would extrapolate velY over
    // the whole stall and yank the bird out of the sky. Both are stale; drop
    // them. The next ghost snapshot re-measures from a clean slate.
    syncCatchUp = 0;
    syncY = null;
  }

  pingTick(now);

  // MP: keep our predictor bird on the server's authoritative track — drain any
  // queued world fast-forward (we fell behind on ticks) and glide our altitude
  // back onto the server's. No-op in SP / while spectating / when dead.
  if (mp) applyPositionSync(dtMs);

  // SP: report the run's score once, for the all-time leaderboard
  if (!mp && sim.state === PHASE.Dead && !spScoreSent) {
    spScoreSent = true;
    submitSpScore();
  }

  // MP: positions, deaths and scores are computed by the SERVER's sim and
  // arrive as 5 Hz ghost snapshots (interpolated below). The client only sends
  // flap commands — never its own position — so cheaters can't claim a spot.
  let leaderName = null;

  // music state machine: dead -> dead track, MP waiting room -> lobby,
  // otherwise gameplay music follows the difficulty level (pipes/4, the same
  // value that ramps pipe speed/gap/spacing). ?musicLevel=N overrides it for
  // quickly auditioning any recorded phase.
  if (sim.state === PHASE.Dead) audio.setTrack('dead');
  else if (mp && !roundStarted) audio.setTrack('lobby');
  else audio.setGameplay(musicLevel() ?? sim.level());

  // Spectate camera: after dying in MP, glide the view toward whoever is in
  // the lead (highest score, survivors preferred) instead of staring at an
  // empty frozen field.
  if (mp && sim.state === PHASE.Dead) {
    // Spectate living players only. When nobody is left alive (you were the
    // last bird standing, round over) there is no one to spectate: freeze the
    // world and glide back to your own death spot instead of watching a
    // corpse fly around.
    let lead = null;
    for (const g of ghosts.values()) {
      if (g.Name === myName || g.Dead) continue;
      if (!lead || g.Score > lead.Score) lead = g;
    }
    // A spectator always keeps the world scrolling (their hidden bird died
    // long ago); a living player spectates only while someone is left to watch.
    sim.spectate = mySpectating ? true : !!lead;
    const leadPos = lead ? ghostRenderPos(lead, now) : null;
    // Same camera as a player's: the watched bird sits pinned at the exact
    // screen spot its own bird would occupy, so the course ahead of it is
    // always the same width players see. (The old centered view showed pipes
    // creeping in late at the screen edge.)
    const target = leadPos ? leadPos.x - BIRD_X + W - viewW : sim.distance + W - viewW;
    camPan += (target - camPan) * Math.min(1, (dtMs / 1000) * 3);
    if (lead) leaderName = lead.Name;
  } else {
    // World X at the left edge of the view. Widescreen shifts it left of the
    // bird so the extra width reveals the path already flown; the bird stays
    // pinned at the same spot relative to the RIGHT edge (see render.js).
    camPan = sim.distance + W - viewW;
  }
  // Pipe culling follows the camera, not the bird: spectating pans the view
  // away from sim.distance, and a bird-relative cull unrendered pipes while
  // they were still on screen.
  sim.cullLeft = camPan - sim.distance;

  // overlay text
  let overlay = null;
  sim.mpWaiting = mp && !roundStarted;   // suppress the canvas ready hint (the ready-up screen owns it)
  if (mp && !roundStarted) {
    // Re-evaluate the ready-up screen every frame: it appears when the
    // waiting room is truly idle and steps aside while a round is live.
    const wantReadyup = readyupShouldShow();
    if (wantReadyup && $('readyup').hidden) { $('readyup').hidden = false; updateReadyButtons(); }
    else $('readyup').hidden = !wantReadyup;
    if (wantReadyup) {
      // The ready-up screen carries the hint; nothing to draw on the canvas.
    }
    else if (performance.now() - lastGhostMs < 1500) {
      overlay = 'Round in progress — tap or SPACE to ready up for the next round';
    }
    else overlay = myReady ? 'Ready! Waiting for others…' : 'Tap or press SPACE to ready up';
  }
  else if (mp && sim.state === PHASE.Dead) {
    // Deliberately static: this draws through the semi-transparent results
    // overlay, and swapping it with the ready state read as "the background
    // text keeps changing". Readiness shows as the green READY stamp + roster.
    const who = leaderName ? `Spectating ${leaderName}… ` : '';
    overlay = mySpectating
      ? who + 'hit “Join next game” to fly the next round'
      : who + '(tap or SPACE to ready up)';
  }

  // The ready-up and results overlays each carry their own "Main Menu"
  // button, so the top-left Menu corner button is redundant while either is
  // up — hide it there (Settings stays); it returns for live play.
  $('btn-menu').hidden = !$('readyup').hidden || !$('results').hidden;
  // The spectator's live-round control: the centered float. It stands in for
  // the ready-up / results overlays' own copies, so it hides whenever either
  // overlay is up (that copy is the visible one). Players never see it.
  $('btn-join-next').hidden = !mp || !mySpectating || !$('readyup').hidden || !$('results').hidden;
  // Hide our own bird while spectating (we have no sim of our own to fly);
  // re-applied every frame so it also covers between-round sims.
  if (sim) sim.hideBird = mySpectating;

  // Interpolate ghost snapshots into this frame's positions; prune anyone the
  // server stopped reporting (they left or the round ended).
  const s = cv.width / viewW;   // backing-store px per world px (DPI-aware)
  ctx.setTransform(s, 0, 0, s, 0, 0);
  const ghostList = [];
  for (const g of [...ghosts.values()]) {
    if (g.Name === myName) continue;
    if (!g.buf.length || now - g.buf[g.buf.length - 1].t > 3000) { ghosts.delete(g.Name); continue; }
    const pos = ghostRenderPos(g, now);
    ghostList.push({
      Name: g.Name, Y: pos.y, Dead: g.Dead, ScreenX: pos.x - camPan,
      Leader: g.Name === leaderName, Skin: g.Skin,
    });
  }
  // Real-time roster: repaint whenever fresh ghost scores have landed since
  // the last frame (the lobby panel used to lag until the round ended). Our
  // OWN score changes count too — a solo round gets no ghosts at all.
  if (mp && sim.score !== lastRosterScore) { lastRosterScore = sim.score; rosterDirty = true; }
  if (mp && rosterDirty) {
    rosterDirty = false;
    const merged = mergeLiveScores(lastLobbyPlayers.filter(p => !p.spectator));
    if (!$('sidebar').hidden) renderPlayerList($('roster'), merged);
  }
  draw(ctx, sim, overlay, ghostList, fpsEnabled ? fps : null, camPan, mySkin(), viewW,
       liveScoreEnabled && !mySpectating);

  frames++;
  if (now - fpsAt >= 500) { fps = Math.round(frames * 1000 / (now - fpsAt)); frames = 0; fpsAt = now; }
}
requestAnimationFrame(loop);

// ---------- menu wiring ----------
$('btn-sp').addEventListener('click', () => { audio.init().then(() => { audio.resume(); applyVolumes(); startSP(); }); });
$('btn-mp').addEventListener('click', () => {
  audio.init().then(() => { audio.resume(); applyVolumes(); });
  if (accountName) {                 // signed in: the account IS the name, no prompt
    myName = accountName;
    startMP();
    return;
  }
  $('join-err').textContent = '';
  // Prefill with the remembered name (cookie) so returning players keep it.
  $('name').value = rememberedName() || 'Bird' + Math.floor(Math.random() * 900 + 100);
  show('join');
  $('name').focus();
  $('name').select();
});
$('btn-join').addEventListener('click', doJoin);
$('name').addEventListener('keydown', e => { if (e.key === 'Enter') doJoin(); });
$('btn-join-back').addEventListener('click', () => { show('menu'); if (audio.ctx) audio.setTrack('title'); });
$('btn-menu').addEventListener('click', leaveToMenu);
$('btn-skins').addEventListener('click', showSkins);
$('btn-skins-back').addEventListener('click', () => { show('menu'); if (audio.ctx) audio.setTrack('title'); });
$('btn-lb').addEventListener('click', showLeaderboard);
$('btn-lb-back').addEventListener('click', () => { show('menu'); if (audio.ctx) audio.setTrack('title'); });

// ---------- menu: logo pulses to the title track's beat ----------
// The title.wav is a four-on-the-floor anthem at TITLE_BPM; while the main
// menu is up, the logo punches on every beat, phase-locked to the audio
// clock when the music is running (free-running the same tempo before the
// first user gesture unlocks audio).
const menuTitle = document.querySelector('#menu .title');
const reduceMotion = window.matchMedia
  ? window.matchMedia('(prefers-reduced-motion: reduce)').matches : false;
let menuTitleTransform = '';
function animateMenu(nowMs) {
  if (!menuTitle) return;
  const hidden = $('menu').hidden || reduceMotion;
  if (hidden) {
    if (menuTitleTransform) { menuTitle.style.transform = ''; menuTitleTransform = ''; }
    return;
  }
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
  try { localStorage.setItem(MUTE_KEY, muted ? '1' : '0'); } catch { }
  applyMute();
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
function saveVolumes() { try { localStorage.setItem(VOL_KEY, JSON.stringify(vols)); } catch { } }
function applyVolumes() {
  audio.setMusicVolume(vols.music);
  audio.setSfxVolume(vols.sfx);
  $('vol-music').value = vols.music;
  $('vol-sfx').value = vols.sfx;
  $('vol-music-val').textContent = vols.music;
  $('vol-sfx-val').textContent = vols.sfx;
}
$('btn-settings').addEventListener('click', () => { applyVolumes(); $('settings').hidden = false; });
// Settings lives beside Main Menu on the ready-up / results overlays now
// (the in-game corner gear is gone). Both copies open the same overlay.
$('btn-settings-ru').addEventListener('click', () => { applyVolumes(); $('settings').hidden = false; });
$('btn-settings-rs').addEventListener('click', () => { applyVolumes(); $('settings').hidden = false; });
$('btn-settings-back').addEventListener('click', () => { $('settings').hidden = true; });
$('vol-music').addEventListener('input', e => { vols.music = +e.target.value; saveVolumes(); applyVolumes(); });
$('vol-sfx').addEventListener('input', e => { vols.sfx = +e.target.value; saveVolumes(); applyVolumes(); });
applyVolumes();   // no-op before audio init; buses pick values up on init

// ---------- settings: FPS counter (client-side only, persisted) ----------
const FPS_KEY = 'fwyf-fps';
let fpsEnabled = true;
try { fpsEnabled = localStorage.getItem(FPS_KEY) !== '0'; } catch { }
function applyFpsSetting() {
  $('fps-toggle').textContent = fpsEnabled ? 'On' : 'Off';
}
$('fps-toggle').addEventListener('click', () => {
  fpsEnabled = !fpsEnabled;
  try { localStorage.setItem(FPS_KEY, fpsEnabled ? '1' : '0'); } catch { }
  applyFpsSetting();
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
}
$('live-toggle').addEventListener('click', () => {
  liveScoreEnabled = !liveScoreEnabled;
  try { localStorage.setItem(LIVE_KEY, liveScoreEnabled ? '1' : '0'); } catch { }
  applyLiveSetting();
});
applyLiveSetting();

// ---------- main-screen name editor ----------
// The cookie is the single source of truth: the join screen prefills from it
// and single-player score submission reads it, so editing here covers both.
function syncMenuName() {
  const el = $('menu-name');
  if (el) el.value = rememberedName();
}
function saveMenuName() {
  const el = $('menu-name');
  if (!el) return;
  if (accountName) return;           // signed in: the account name is fixed
  const n = el.value.trim().slice(0, 16);
  el.value = n;
  if (!n) return;                 // never wipe a name with a blank field
  setCookie(NAME_COOKIE, n);
  myName = n;
}
$('menu-name').addEventListener('change', saveMenuName);
$('menu-name').addEventListener('keydown', e => { if (e.key === 'Enter') { saveMenuName(); e.target.blur(); } });
syncMenuName();

// ---------- version badge (bottom-left of the landing page) ----------
fetch('api/version')
  .then(r => (r.ok ? r.json() : null))
  .then(d => { if (d && d.version) $('app-version').textContent = 'v' + d.version; })
  .catch(() => { });

// Browsers need a gesture before audio: the first tap OR keypress starts the
// theme. Browsers that already allow autoplay for this origin (common after
// earlier plays on the same server) get the menu music right on load.
function kickIn() {
  return audio.init().then(() => {
    audio.resume();
    applyVolumes();
    if (screen === 'menu') audio.setTrack('title');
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
window.addEventListener('pointerdown', firstGesture);
window.addEventListener('keydown', firstGesture);
audio.init().then(() => {
  if (audio.ctx && audio.ctx.state === 'running' && screen === 'menu') audio.setTrack('title');
}).catch(() => { });

// ---------- testing hooks ----------
// ?musicLevel=N pins the gameplay music to phase N+1's difficulty target —
// the quickest way to audition every recorded phase without playing that far.
const queryParams = new URLSearchParams(location.search);
function musicLevel() {
  const v = parseInt(queryParams.get('musicLevel'), 10);
  return Number.isFinite(v) ? v : null;
}
// Console access for debugging: flappyAudio.debugState()
window.flappyAudio = audio;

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
  // Keep the test bird alive: pin it mid-air and make new pipe gaps huge so
  // only the scripted events (never physics) can end the run.
  setInterval(() => {
    if (sim && sim.state === PHASE.Playing) { sim.birdY = 250; sim.birdV = 0; sim.gapSize = () => 400; }
  }, 100);

  window.addEventListener('pointerdown', async function auto() {
    window.removeEventListener('pointerdown', auto);
    await audio.init();
    t0.at = performance.now();
    startSP();
    tlog('run started — ' + dbg());

    // 5 phases map onto difficulty levels 0/3/5/8/10 (see audio.js
    // phaseForLevel). Expectations below use those boundaries.

    // 1) Normal phase change: level 0 -> 3 (phase 1 -> 2) during the entry.
    //    At the entry's end: Entry 2 (the phase-1 hold loop is skipped
    //    because phase 2 was already pending).
    setTimeout(() => { if (sim) sim.spawned = 12; tlog('difficulty -> level 3 (phase 2): ' + dbg()); }, 3000);
    setTimeout(() => tlog('after phase-1 entry end (expect entry phase 2) — ' + dbg()), 9000);

    // 2) Multi-level jump DURING the phase-2 entry: level 3 -> 8 (phase 2 ->
    //    4). Expect the chain Entry 3 -> Entry 4 (hold loops skipped).
    setTimeout(() => { if (sim) sim.spawned = 32; tlog('JUMP difficulty -> level 8 (phase 4) mid-entry: ' + dbg()); }, 10000);
    setTimeout(() => tlog('mid jump-chain (expect entry phase 4) — ' + dbg()), 26000);
    setTimeout(() => tlog('after jump chain (expect loop phase 4) — ' + dbg()), 30000);

    // 3) Death overrides the phrase boundary, then immediate restart.
    setTimeout(() => { if (sim) sim.state = PHASE.Dead; tlog('DEATH (forced): ' + dbg()); }, 37000);
    setTimeout(() => {
      tlog('dead track — ' + dbg());
      startSP();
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

function doJoin() {
  myName = accountName || $('name').value.trim() || 'Bird';
  if (myName.length > 16) myName = myName.slice(0, 16);
  setCookie(NAME_COOKIE, myName);   // remember for next visit
  $('join-err').textContent = '';
  startMP();
}