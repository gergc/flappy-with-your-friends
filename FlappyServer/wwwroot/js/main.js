// Flappy Bird web client: screens, game loop, MP over WebSocket, audio state.
import { Sim, PHASE } from './sim.js';
import { draw, drawBirdSprite } from './render.js';
import { AudioEngine } from './audio.js';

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
let sentScore = false;
let ghosts = new Map();       // name -> {Name,Y,Dead,Score,X}
let lastGhostAt = 0;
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

// Size the canvas to the viewport AND the device pixel ratio, so the game
// stays crisp under OS display scaling, browser zoom, and high-DPI screens.
function fit() {
  const narrow = window.innerWidth < 720;
  const sideW = narrow ? 0 : 280;          // desktop: roster beside the field
  const sideH = narrow ? 138 : 0;          // mobile: roster strip below it
  const scale = Math.min((window.innerWidth - sideW) / 360, (window.innerHeight - sideH) / 600);
  const cssW = Math.max(1, Math.floor(360 * scale));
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
  if (name === 'menu') { $('results').hidden = true; $('sidebar').hidden = true; syncMenuName(); refreshChat(); }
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

function chatAuthor() {
  // Same identity as single-player scoring: the remembered cookie name, or a
  // fresh anonymous "Bird###" for people who never set one.
  return accountName || rememberedName() || 'Bird' + Math.floor(Math.random() * 900 + 100);
}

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
    who.textContent = m.name;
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
  chatInput.value = '';
  try {
    const res = await fetch('/api/chat', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ name: chatAuthor(), text }),
    });
    if (res.ok) await refreshChat();   // pull the transcript back, newest last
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
setInterval(() => {
  if (!$('menu').hidden && Date.now() - lastChatPush > 10000) refreshChat();
}, 4000);

function startSP() {
  mp = false;
  roundStarted = false;
  spScoreSent = false;
  ghosts.clear();
  sim = new Sim(Sim.randomSeed());
  $('sidebar').hidden = true;
  $('results').hidden = true;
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
  sentScore = false;
  ghosts.clear();
  sim = new Sim(0);
  sim.state = PHASE.Ready;
  $('sidebar').hidden = false;
  $('results').hidden = true;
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
      renderRoster(m.players);
      break;
    case 'roundStart': {
      sim = new Sim(m.seed);
      sim.startYOffset = Math.round(Math.random() * 60 - 30);
      sim.reset();
      sim.state = PHASE.Countdown;
      roundStarted = true;
      myReady = false;
      sentScore = false;
      ghosts.clear();
      camPan = 0;
      $('results').hidden = true;
      audio.resume();
      audio.startRun();                // new MP round: fresh phase-1 entry
      break;
    }
    case 'ghost':
      ghosts.set(m.name, { Name: m.name, Y: m.y, Dead: m.dead, Score: m.score, X: m.x, Skin: m.skin || 'default' });
      break;
    case 'flap':
      audio.quack();   // hear every player's quack
      break;
    case 'roundResult': {
      renderResults(m.standings);
      creditRoundXp();   // the server just credited this round's XP — show it
      break;
    }
    case 'error':
      flashJoin(m.reason || 'Server error.');
      break;
  }
}

function renderRoster(players) {
  const ul = $('roster');
  ul.textContent = '';
  const sorted = [...players].sort((a, b) => b.score - a.score || a.name.localeCompare(b.name));
  for (const p of sorted) {
    const li = document.createElement('li');
    if (p.name === myName) li.className = 'me';
    const name = document.createElement('span');
    name.className = 'name';
    name.textContent = (p.ready ? '✔ ' : '') + p.name
      + (p.level != null ? `  ·  Lv ${p.level}` : '');   // account level, guests have none
    const score = document.createElement('span');
    score.className = 'score';
    score.textContent = roundStarted || p.finished ? String(p.score) : (p.ready ? 'ready' : '…');
    li.append(name, score);
    ul.append(li);
  }
}

function renderResults(standings) {
  const ol = $('standings');
  ol.textContent = '';
  standings.forEach(s => {
    const li = document.createElement('li');
    li.textContent = `${s.name}${s.level != null ? ` (Lv ${s.level})` : ''} — ${s.score}`;
    ol.append(li);
  });
  updateResultsHint();
  $('results').hidden = false;
}

// The results screen used to swallow every tap, so touch players could never
// ready up for the next round and the screen hung forever. Tapping it (or
// pressing SPACE) toggles ready. Readiness shows as the big green READY stamp
// — the hint text itself never changes (it used to swap wording, which was
// also visible as changing text in the background behind the overlay).
function updateResultsHint() {
  $('ready-badge').hidden = !myReady;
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
function flapInput() {
  audio.resume();
  if (screen !== 'game' || !sim) return;

  if (mp && (!roundStarted || sim.state === PHASE.Dead)) {
    // waiting room / after death / results screen: toggle ready for next round
    myReady = !myReady;
    send({ type: 'ready', ready: myReady });
    if (!$('results').hidden) updateResultsHint();
    return;
  }
  if (sim.state === PHASE.Dead) { startSP(); return; }   // SP retry

  sim.flap();
  audio.quack();
  if (mp) send({ type: 'flap' });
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
// Taps on the results overlay must reach the ready-up handler too — the
// overlay covers the canvas, and ignoring its taps is what used to leave
// players stuck on "ROUND OVER" forever.
$('results').addEventListener('pointerdown', e => { e.preventDefault(); flapInput(); });

// ---------- game loop ----------
// Rendering runs on requestAnimationFrame, i.e. vsync: the game draws once
// per monitor refresh (60/120/144 Hz…), never faster. The 240 Hz figure
// below is only the fixed physics tick that keeps every MP client's
// simulation bit-identical; it is not a frame-rate target.
let acc = 0, last = performance.now();

function loop(now) {
  requestAnimationFrame(loop);
  if (!sim || screen !== 'game') return;

  let dtMs = now - last; last = now;
  if (dtMs > 250) dtMs = 250;
  acc += dtMs;
  const stepMs = 1000 / 240;
  let steps = 0;
  while (acc >= stepMs && steps < 120) { sim.step(); acc -= stepMs; steps++; }
  if (steps === 120) acc = 0;   // tab was hidden a long time: skip the backlog

  // SP: report the run's score once, for the all-time leaderboard
  if (!mp && sim.state === PHASE.Dead && !spScoreSent) {
    spScoreSent = true;
    submitSpScore();
  }

  // MP: report death once, stream ghosts ~30 Hz
  let leaderName = null;
  if (mp) {
    if (sim.state === PHASE.Dead && !sentScore) {
      sentScore = true;
      send({ type: 'score', score: sim.score, finished: true });
    }
    if ((sim.state === PHASE.Playing || sim.state === PHASE.Dead) && now - lastGhostAt > 1000 / 30) {
      lastGhostAt = now;
      // Dead ghosts stay pinned to their death spot in world space: streaming
      // the live worldX would slide corpses along the bottom of survivors'
      // screens instead of leaving them behind on the flight path.
      const gx = sim.deathWorldX != null ? sim.deathWorldX : sim.worldX();
      send({ type: 'ghost', name: myName, y: Math.round(sim.birdY), dead: sim.state === PHASE.Dead, score: sim.score, x: Math.round(gx) });
    }
  }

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
    sim.spectate = !!lead;   // world scrolls only while there's someone to watch
    const target = lead ? Math.max(0, lead.X - 180) : sim.distance;
    camPan += (target - camPan) * Math.min(1, (dtMs / 1000) * 3);
    if (lead) leaderName = lead.Name;
  } else {
    camPan = sim.distance;
  }
  // Pipe culling follows the camera, not the bird: spectating pans the view
  // away from sim.distance, and a bird-relative cull unrendered pipes while
  // they were still on screen.
  sim.cullLeft = camPan - sim.distance;

  // overlay text
  let overlay = null;
  if (mp && !roundStarted) overlay = myReady ? 'Ready! Waiting for others…' : 'Tap or press SPACE to ready up';
  else if (mp && sim.state === PHASE.Dead) {
    // Deliberately static: this draws through the semi-transparent results
    // overlay, and swapping it with the ready state read as "the background
    // text keeps changing". Readiness shows as the green READY stamp + roster.
    const who = leaderName ? `Spectating ${leaderName}… ` : '';
    overlay = who + '(tap or SPACE to ready up)';
  }

  // prune stale ghosts
  const s = cv.width / 360;   // backing-store px per world px (DPI-aware)
  ctx.setTransform(s, 0, 0, s, 0, 0);
  const ghostList = [...ghosts.values()].map(g => ({
    Name: g.Name, Y: g.Y, Dead: g.Dead, ScreenX: g.X - camPan, Leader: g.Name === leaderName, Skin: g.Skin,
  }));
  draw(ctx, sim, overlay, ghostList, fps, camPan, mySkin());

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
$('btn-gear').addEventListener('click', () => { applyVolumes(); $('settings').hidden = false; });
$('btn-settings-back').addEventListener('click', () => { $('settings').hidden = true; });
$('vol-music').addEventListener('input', e => { vols.music = +e.target.value; saveVolumes(); applyVolumes(); });
$('vol-sfx').addEventListener('input', e => { vols.sfx = +e.target.value; saveVolumes(); applyVolumes(); });
applyVolumes();   // no-op before audio init; buses pick values up on init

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