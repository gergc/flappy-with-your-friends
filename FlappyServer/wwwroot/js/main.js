// Flappy Bird web client: screens, game loop, MP over WebSocket, audio state.
import { Sim, PHASE } from './sim.js';
import { draw } from './render.js';
import { AudioEngine } from './audio.js';

const $ = id => document.getElementById(id);
const audio = new AudioEngine();

// ---------- state ----------
let screen = 'menu';          // menu | game
let mp = false;
let sim = null;
let ws = null;
let myName = '';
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
  if (name === 'menu') { $('results').hidden = true; $('sidebar').hidden = true; }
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
      if (e.name === myName || e.name === rememberedName()) li.className = 'me';
      li.textContent = `${i + 1}. ${e.name} — ${e.score}`;
      ol.append(li);
    });
  } catch {
    const li = document.createElement('li');
    li.textContent = 'Could not load the leaderboard.';
    ol.append(li);
  }
}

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
  audio.setGameplay(sim.level());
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
      break;
    }
    case 'ghost':
      ghosts.set(m.name, { Name: m.name, Y: m.y, Dead: m.dead, Score: m.score, X: m.x });
      break;
    case 'flap':
      audio.quack();   // hear every player's quack
      break;
    case 'roundResult':
      renderResults(m.standings);
      break;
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
    name.textContent = (p.ready ? '✔ ' : '') + p.name;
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
    li.textContent = `${s.name} — ${s.score}`;
    ol.append(li);
  });
  updateResultsHint();
  $('results').hidden = false;
}

// The results screen used to swallow every tap, so touch players could never
// ready up for the next round and the screen hung forever. Tapping it (or
// pressing SPACE) now toggles ready, and the hint reflects the state.
function updateResultsHint() {
  $('results-hint').textContent = myReady
    ? 'Ready! Waiting for the other players…'
    : 'Tap anywhere (or press SPACE) to ready up for the next round';
}

function submitSpScore() {
  // Single-player scores feed the same all-time leaderboard. SP players get a
  // persistent anonymous name (saved in the cookie) on their first run.
  if (!sim) return;
  let name = rememberedName();
  if (!name) { name = 'Bird' + Math.floor(Math.random() * 900 + 100); setCookie(NAME_COOKIE, name); }
  fetch('/api/score', {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ name, score: sim.score }),
  }).catch(() => { });
}

function leaveToMenu() {
  if (ws) { ws.onclose = null; ws.close(); ws = null; }
  mp = false; sim = null;
  show('menu');
  if (audio.ctx) audio.setTrack('menu');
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
  if (e.code === 'Space') { e.preventDefault(); if (screen === 'game') flapInput(); }
  if (e.code === 'Escape' && screen === 'game') leaveToMenu();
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

  // MP: report death once, stream ghosts ~20 Hz
  let leaderName = null;
  if (mp) {
    if (sim.state === PHASE.Dead && !sentScore) {
      sentScore = true;
      send({ type: 'score', score: sim.score, finished: true });
    }
    if ((sim.state === PHASE.Playing || sim.state === PHASE.Dead) && now - lastGhostAt > 50) {
      lastGhostAt = now;
      send({ type: 'ghost', name: myName, y: Math.round(sim.birdY), dead: sim.state === PHASE.Dead, score: sim.score, x: Math.round(sim.worldX()) });
    }
  }

  // music state machine (same rules as the desktop client)
  if (sim.state === PHASE.Dead) audio.setTrack('sad');
  else if (mp && !roundStarted) audio.setTrack('waiting');
  else audio.setGameplay(sim.level());

  // Spectate camera: after dying in MP, glide the view toward whoever is in
  // the lead (highest score, survivors preferred) instead of staring at an
  // empty frozen field.
  if (mp && sim.state === PHASE.Dead) {
    sim.spectate = true;   // world keeps scrolling so ghosts stay in sync
    let lead = null;
    for (const g of ghosts.values()) {
      if (g.Name === myName) continue;
      if (!lead || g.Score > lead.Score || (g.Score === lead.Score && !g.Dead && lead.Dead)) lead = g;
    }
    const target = lead ? Math.max(0, lead.X - 180) : sim.distance;
    camPan += (target - camPan) * Math.min(1, (dtMs / 1000) * 3);
    if (lead) leaderName = lead.Name;
  } else {
    camPan = sim.distance;
  }

  // overlay text
  let overlay = null;
  if (mp && !roundStarted) overlay = myReady ? 'Ready! Waiting for others…' : 'Tap or press SPACE to ready up';
  else if (mp && sim.state === PHASE.Dead) {
    const who = leaderName ? `Spectating ${leaderName}… ` : 'Spectating… ';
    overlay = myReady ? who + '(ready for next round)' : who + '(tap or SPACE to ready)';
  }

  // prune stale ghosts
  const s = cv.width / 360;   // backing-store px per world px (DPI-aware)
  ctx.setTransform(s, 0, 0, s, 0, 0);
  const ghostList = [...ghosts.values()].map(g => ({
    Name: g.Name, Y: g.Y, Dead: g.Dead, ScreenX: g.X - camPan, Leader: g.Name === leaderName,
  }));
  draw(ctx, sim, overlay, ghostList, fps, camPan);

  frames++;
  if (now - fpsAt >= 500) { fps = Math.round(frames * 1000 / (now - fpsAt)); frames = 0; fpsAt = now; }
}
requestAnimationFrame(loop);

// ---------- menu wiring ----------
$('btn-sp').addEventListener('click', () => { audio.init().then(() => { audio.resume(); applyVolumes(); startSP(); }); });
$('btn-mp').addEventListener('click', () => {
  audio.init().then(() => { audio.resume(); applyVolumes(); });
  $('join-err').textContent = '';
  // Prefill with the remembered name (cookie) so returning players keep it.
  $('name').value = rememberedName() || 'Bird' + Math.floor(Math.random() * 900 + 100);
  show('join');
  $('name').focus();
  $('name').select();
});
$('btn-join').addEventListener('click', doJoin);
$('name').addEventListener('keydown', e => { if (e.key === 'Enter') doJoin(); });
$('btn-join-back').addEventListener('click', () => { show('menu'); if (audio.ctx) audio.setTrack('menu'); });
$('btn-menu').addEventListener('click', leaveToMenu);
$('btn-lb').addEventListener('click', showLeaderboard);
$('btn-lb-back').addEventListener('click', () => { show('menu'); if (audio.ctx) audio.setTrack('menu'); });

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

// Browsers need a gesture before audio: first tap on the menu starts the theme.
window.addEventListener('pointerdown', function firstTap() {
  window.removeEventListener('pointerdown', firstTap);
  audio.init().then(() => { audio.resume(); applyVolumes(); if (screen === 'menu') audio.setTrack('menu'); });
}, { once: true });

function doJoin() {
  myName = $('name').value.trim() || 'Bird';
  if (myName.length > 16) myName = myName.slice(0, 16);
  setCookie(NAME_COOKIE, myName);   // remember for next visit
  $('join-err').textContent = '';
  startMP();
}