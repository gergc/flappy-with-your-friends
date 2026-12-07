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

// ---------- canvas ----------
const cv = $('cv');
const ctx = cv.getContext('2d');
cv.width = 720; cv.height = 1200;   // 2x supersampled 360x600 world

function fit() {
  const narrow = window.innerWidth < 720;
  const sideW = narrow ? 0 : 280;          // desktop: roster beside the field
  const sideH = narrow ? 138 : 0;          // mobile: roster strip below it
  const scale = Math.min((window.innerWidth - sideW) / 360, (window.innerHeight - sideH) / 600);
  cv.style.width = Math.floor(360 * scale) + 'px';
  cv.style.height = Math.floor(600 * scale) + 'px';
}
window.addEventListener('resize', fit);

// ---------- screens ----------
function show(name) {
  screen = name;
  $('menu').hidden = name !== 'menu';
  $('game').hidden = name !== 'game';
  $('join').hidden = name !== 'join';
  if (name === 'menu') { $('results').hidden = true; $('sidebar').hidden = true; }
}

function startSP() {
  mp = false;
  roundStarted = false;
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
  $('results').hidden = false;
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
    // waiting room / after death: toggle ready for the next round
    myReady = !myReady;
    send({ type: 'ready', ready: myReady });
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

// ---------- game loop ----------
let acc = 0, last = performance.now();

function loop(now) {
  requestAnimationFrame(loop);
  if (!sim || screen !== 'game') return;

  let dtMs = now - last; last = now;
  if (dtMs > 250) dtMs = 250;
  acc += dtMs;
  const stepMs = 1000 / 240;
  while (acc >= stepMs) { sim.step(); acc -= stepMs; }

  // MP: report death once, stream ghosts ~20 Hz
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

  // overlay text
  let overlay = null;
  if (mp && !roundStarted) overlay = myReady ? 'Ready! Waiting for others…' : 'Tap or press SPACE to ready up';
  else if (mp && sim.state === PHASE.Dead) overlay = myReady ? 'Spectating… (ready for next round)' : 'Tap or SPACE to ready for next round';

  // prune stale ghosts
  ctx.setTransform(2, 0, 0, 2, 0, 0);
  const ghostList = [...ghosts.values()].map(g => ({
    Name: g.Name, Y: g.Y, Dead: g.Dead, ScreenX: g.X - sim.distance,
  }));
  draw(ctx, sim, overlay, ghostList, fps);

  frames++;
  if (now - fpsAt >= 500) { fps = Math.round(frames * 1000 / (now - fpsAt)); frames = 0; fpsAt = now; }
}
requestAnimationFrame(loop);

// ---------- menu wiring ----------
$('btn-sp').addEventListener('click', () => { audio.init().then(() => { audio.resume(); applyVolumes(); startSP(); }); });
$('btn-mp').addEventListener('click', () => { audio.init().then(() => { audio.resume(); applyVolumes(); $('join-err').textContent = ''; $('name').value = 'Bird' + Math.floor(Math.random() * 900 + 100); show('join'); $('name').focus(); }); });
$('btn-join').addEventListener('click', doJoin);
$('name').addEventListener('keydown', e => { if (e.key === 'Enter') doJoin(); });
$('btn-join-back').addEventListener('click', () => { show('menu'); if (audio.ctx) audio.setTrack('menu'); });
$('btn-menu').addEventListener('click', leaveToMenu);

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
  $('join-err').textContent = '';
  startMP();
}