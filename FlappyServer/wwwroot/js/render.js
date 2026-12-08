// Port of FlappyClient GameRenderer.cs to canvas 2D.
import { W, H, GROUND, PIPE_W, BIRD_X, BIRD_R, PHASE, COUNTDOWN, GO_SHOW, TICK, clampBirdAngle } from './sim.js';

const SKY_TOP = '#8ed6df', SKY_BOT = '#c9eef2';
const SCORE_PALETTES = [
  { top: '#fff4c2', bottom: '#ff9d22', spark: '#fff283' },
  { top: '#d8fffc', bottom: '#2de0ff', spark: '#8bfff5' },
  { top: '#ffe0fa', bottom: '#ff59b5', spark: '#ff9fe9' },
  { top: '#f0ffd2', bottom: '#abf52d', spark: '#dafe85' },
];
const SCORE_PULSE_MS = 480;

export class ScoreFeedback {
  update(sim, now, animated) {
    if (this.sim !== sim || sim.score < this.score) {
      this.sim = sim;
      this.delta = 0;
      this.changedAt = -Infinity;
    } else if (sim.score > this.score && animated) {
      this.delta = sim.score - this.score;
      this.changedAt = now;
    }
    this.score = sim.score;
    if (!animated) this.changedAt = -Infinity;
    return { delta: this.delta, progress: Math.min(1, Math.max(0, (now - this.changedAt) / SCORE_PULSE_MS)) };
  }
}

// Bird-skin palettes, keyed by the ids the server lists in /api/skins.
// Keep in sync with FlappyServer/Skins.cs.
const SKIN_COLORS = {
  default: { body: '#ffd23e', line: '#8a6d1f', wing: '#f4b81f', beak: '#f28018', beakLine: '#a85a10' },
  pigeon: { body: '#9aa7b5', line: '#4c5866', wing: '#6e7d8d', beak: '#d97757', beakLine: '#8f4630' },
  robin: { body: '#c96f45', line: '#6b3a20', wing: '#8a5a33', beak: '#3d2b1f', beakLine: '#241a12' },
  cardinal: { body: '#e23b3b', line: '#7a1616', wing: '#b52a2a', beak: '#f5a623', beakLine: '#a86f10' },
  raven: { body: '#34343f', line: '#14141c', wing: '#22222c', beak: '#1c1c24', beakLine: '#000000' },
  falcon: { body: '#c2955a', line: '#5f4326', wing: '#8a6236', beak: '#4a4a52', beakLine: '#2b2b31' },
  hawk: { body: '#8a5a33', line: '#452a13', wing: '#6b4223', beak: '#ffcf3e', beakLine: '#8a6d1f' },
  eagle: { body: '#5b3a1e', line: '#2b1a0a', wing: '#46290f', beak: '#ffcf3e', beakLine: '#8a6d1f' },
  albatross: { body: '#f4f1e8', line: '#8f897d', wing: '#d8d3c6', beak: '#f0b429', beakLine: '#a87c12' },
  cassowary: { body: '#2b3a55', line: '#131c2c', wing: '#1d2a40', beak: '#e0b53f', beakLine: '#96771f' },
  ostrich: { body: '#c9b899', line: '#6b5d43', wing: '#9c8c6d', beak: '#d99e8a', beakLine: '#9c6a58' },
  quetzalcoatlus: { body: '#3f8f7a', line: '#1c4a3d', wing: '#2e6f5e', beak: '#e07b39', beakLine: '#94501c' },
};
export function skinColors(id) { return SKIN_COLORS[id] || SKIN_COLORS.default; }

// Draws one bird centered at the origin (ctx pre-translated/rotated by the
// caller). flap in [0,1] swings the wing — used by the menu/skin previews.
export function drawBirdSprite(ctx, skinId, flap = 0) {
  const c = skinColors(skinId);
  ctx.fillStyle = c.body;
  ctx.strokeStyle = c.line;
  ctx.lineWidth = 2;
  ctx.beginPath(); ctx.arc(0, 0, BIRD_R, 0, Math.PI * 2); ctx.fill(); ctx.stroke();

  // wing (rotates a little as it flaps)
  ctx.save();
  ctx.translate(-4, 3);
  ctx.rotate(-0.9 + flap * 1.4);
  ctx.fillStyle = c.wing;
  ellipse(ctx, 0, 0, 8, 5);
  ctx.restore();

  // eye
  ctx.fillStyle = '#fff';
  ctx.beginPath(); ctx.arc(6, -4, 5, 0, Math.PI * 2); ctx.fill();
  ctx.strokeStyle = c.line; ctx.lineWidth = 1.5; ctx.stroke();
  ctx.fillStyle = '#222';
  ctx.beginPath(); ctx.arc(7.5, -4, 2.2, 0, Math.PI * 2); ctx.fill();

  // beak
  ctx.fillStyle = c.beak;
  ctx.strokeStyle = c.beakLine;
  ctx.beginPath();
  ctx.moveTo(10, 1); ctx.lineTo(20, 4); ctx.lineTo(10, 8);
  ctx.closePath(); ctx.fill(); ctx.stroke();
}

// camPan: world X at the left edge of the view. Normally equals
// sim.distance + W - viewW (see main.js); after dying in MP it glides toward
// the leader so you can spectate them.
// viewW: visible world width in world px. 360 on normal screens; wider on
// widescreen displays. The bird is ALWAYS pinned so the same amount of course
// is visible AHEAD of it (W - BIRD_X) — extra width only reveals the path
// already flown, so widescreen never buys an unfair look at incoming pipes.
// mySkin: the local player's equipped skin id ('default' when unset).
// scoreFeedback: the current score animation, or null when live scores are hidden.
export function draw(ctx, sim, overlay, ghosts, fps, camPan, mySkin, viewW = W, scoreFeedback = null) {
  const vw = viewW || W;
  const pan = camPan == null ? sim.distance + W - vw : camPan;
  ctx.clearRect(0, 0, vw, H);
  drawBackground(ctx, sim.timeSeconds(), vw);
  if (ghosts) for (const ghost of ghosts) drawGhost(ctx, ghost);
  drawPipes(ctx, sim, pan, vw);
  drawGround(ctx, sim, pan, vw);
  drawBird(ctx, sim, pan, mySkin, vw);
  drawHud(ctx, sim, overlay, fps, vw, scoreFeedback);
}

// Screen X of the local player's bird. Widescreen shows more of where you
// came from; the bird stays at the same distance from the RIGHT edge, so the
// visible course ahead of it never changes.
export function birdScreenX(viewW = W) {
  return (viewW || W) - (W - BIRD_X);
}

function drawBackground(ctx, t, vw) {
  const g = ctx.createLinearGradient(0, 0, 0, H);
  g.addColorStop(0, SKY_TOP); g.addColorStop(1, SKY_BOT);
  ctx.fillStyle = g;
  ctx.fillRect(0, 0, vw, H);

  ctx.fillStyle = 'rgba(255,255,255,0.75)';
  for (let i = 0; i < 3; i++) {
    const cx = ((t * 18 + i * 160) % (vw + 120)) - 60;
    const cy = 70 + i * 55;
    ellipse(ctx, cx, cy, 34, 14);
    ellipse(ctx, cx + 24, cy - 10, 22, 12);
    ellipse(ctx, cx - 24, cy - 6, 20, 10);
  }
}

function ellipse(ctx, x, y, rx, ry) {
  ctx.beginPath();
  ctx.ellipse(x, y, rx, ry, 0, 0, Math.PI * 2);
  ctx.fill();
}

function drawPipes(ctx, sim, pan, vw) {
  const shift = sim.distance - pan;   // world->screen offset when spectating
  for (const p of sim.pipes) {
    const x = p.X + shift;
    if (x > vw || x + PIPE_W < 0) continue;
    const topH = p.GapY;
    const botY = p.GapY + p.Gap;
    const botH = H - GROUND - botY;
    ctx.fillStyle = '#7ac54a';
    ctx.fillRect(x, 0, PIPE_W, topH);
    ctx.fillRect(x - 4, topH - 26, PIPE_W + 8, 26);
    ctx.fillRect(x, botY, PIPE_W, botH);
    ctx.fillRect(x - 4, botY, PIPE_W + 8, 26);
    ctx.strokeStyle = '#3d701c';
    ctx.lineWidth = 2;
    ctx.strokeRect(x, -2, PIPE_W, topH + 2);
    ctx.strokeRect(x - 4, topH - 26, PIPE_W + 8, 26);
    ctx.strokeRect(x, botY, PIPE_W, botH + 2);
    ctx.strokeRect(x - 4, botY, PIPE_W + 8, 26);
  }
}

function drawGround(ctx, sim, pan, vw) {
  const gy = H - GROUND;
  ctx.fillStyle = '#ded895';
  ctx.fillRect(0, gy, vw, GROUND);
  ctx.fillStyle = '#c9b458';
  ctx.fillRect(0, gy, vw, 14);
  ctx.strokeStyle = '#5f8a2b';
  ctx.lineWidth = 3;
  ctx.beginPath(); ctx.moveTo(0, gy); ctx.lineTo(vw, gy); ctx.stroke();

  ctx.strokeStyle = 'rgba(120,100,40,0.5)';
  ctx.lineWidth = 4;
  const off = -(pan % 24);
  ctx.beginPath();
  for (let x = off - 24; x < vw + 24; x += 24) { ctx.moveTo(x, gy + 2); ctx.lineTo(x + 12, gy + 12); }
  ctx.stroke();
}

function drawBird(ctx, sim, pan, mySkin, vw) {
  // Spectators have no bird of their own to draw (hideBird is set while
  // spectating); the field shows the course and everyone else's ghosts.
  if (sim.hideBird) return;
  // Dead bird stays pinned at its death spot in world space; the camera pan
  // decides where that lands on screen.
  const worldX = sim.deathWorldX != null ? sim.deathWorldX : sim.worldX();
  let x = worldX - pan;
  // Alive: pinned to the right-hand play position, whatever the view width —
  // widescreen reveals the path behind, never more course ahead.
  if (sim.deathWorldX == null) x = birdScreenX(vw);

  const tilt = clampBirdAngle(sim.renderAngle ?? sim.birdAngle);
  ctx.save();
  const y = sim.renderY ?? sim.birdY;
  const visibleY = sim.multiplayer && sim.state === PHASE.Playing
    ? Math.max(-BIRD_R, Math.min(H - GROUND - BIRD_R, y)) : y;
  ctx.translate(x, visibleY);
  ctx.rotate(tilt);
  drawBirdSprite(ctx, mySkin || 'default');
  ctx.restore();
}

function drawGhost(ctx, gh) {
  // Ghosts wear the player's equipped skin (server-verified), so custom
  // birds are visible in multiplayer; the name label keeps them identifiable.
  const c = skinColors(gh.Skin);
  ctx.save();
  ctx.globalAlpha = 0.5;
  ctx.translate(gh.ScreenX, gh.Y);
  ctx.rotate(gh.Angle);
  drawBirdSprite(ctx, gh.Skin || 'default');
  ctx.restore();
  ctx.save();
  ctx.fillStyle = c.line;
  ctx.globalAlpha = 0.9;
  ctx.font = 'bold 11px "Segoe UI", sans-serif';
  ctx.textAlign = 'center';
  ctx.fillText(gh.Name + (gh.Dead ? ' ✕' : ''), gh.ScreenX, gh.Y - 20);
  if (gh.Leader) {
    // Crown the current leader so spectating players know who they're watching.
    ctx.globalAlpha = 1;
    ctx.fillStyle = '#ffd23e';
    ctx.font = 'bold 13px "Segoe UI", sans-serif';
    ctx.fillText('★ LEADER', gh.ScreenX, gh.Y - 34);
  }
  ctx.restore();
}

function text(ctx, str, x, y, size, fill, align = 'center') {
  ctx.font = `bold ${size}px "Segoe UI", sans-serif`;
  ctx.textAlign = align;
  ctx.fillStyle = 'rgba(0,0,0,0.55)';
  ctx.fillText(str, x + 2, y + 2);
  ctx.fillStyle = fill;
  ctx.fillText(str, x, y);
}

function drawScore(ctx, x, score, { delta, progress }) {
  const value = String(score);
  const size = Math.min(76, 330 / value.length);
  const palette = SCORE_PALETTES[Math.floor(score / 5) % SCORE_PALETTES.length];
  const pulse = Math.sin(Math.PI * Math.min(1, progress * 1.55)) * (1 - progress);
  ctx.save();
  ctx.translate(x, 64);
  ctx.textAlign = 'center';
  ctx.textBaseline = 'middle';
  ctx.font = `italic 900 ${size}px "Arial Black", "Segoe UI", sans-serif`;
  const halfWidth = ctx.measureText(value).width / 2;

  if (progress < 1) {
    ctx.save();
    ctx.globalAlpha = (1 - progress) ** 1.5;
    ctx.strokeStyle = palette.spark;
    ctx.lineWidth = 3;
    ctx.lineCap = 'round';
    ctx.beginPath();
    for (const direction of [-1, 1]) {
      for (const ray of [-1, 0, 1]) {
        const start = direction * (halfWidth + 14 + progress * 30);
        const height = ray * (12 + progress * 15);
        ctx.moveTo(start, height);
        ctx.lineTo(start + direction * (10 - progress * 5), height + ray * 5);
      }
    }
    ctx.stroke();
    text(ctx, '+' + delta, Math.min(142, halfWidth + 40 + progress * 10),
      20 - progress * 36, 24, palette.spark);
    ctx.restore();
  }

  ctx.translate(0, -pulse * 8);
  ctx.scale(1 + pulse * 0.45, 1 + pulse * 0.3);
  ctx.lineJoin = 'round';
  ctx.strokeStyle = '#271638';
  ctx.lineWidth = 10;
  ctx.strokeText(value, 0, 0);
  ctx.strokeStyle = palette.top;
  ctx.lineWidth = 3;
  ctx.strokeText(value, 0, 0);
  const fill = ctx.createLinearGradient(0, -size * 0.45, 0, size * 0.45);
  fill.addColorStop(0, palette.top);
  fill.addColorStop(1, palette.bottom);
  ctx.fillStyle = fill;
  ctx.fillText(value, 0, 0);
  ctx.restore();
}

function drawHud(ctx, sim, overlay, fps, vw, scoreFeedback) {
  const cx = vw / 2;
  // mpWaiting: the MP waiting room draws its own ready-up screen over the
  // field, so the canvas's generic "tap to flap" hint would show through it.
  if (sim.state === PHASE.Ready && !sim.mpWaiting) {
    text(ctx, 'Tap or press Space to flap', cx, 120, 20, '#fff');
  }
  if (sim.roundFrame != null && sim.roundFrame < COUNTDOWN) {
    const n = Math.ceil((COUNTDOWN - sim.roundFrame) / TICK);
    text(ctx, String(n), cx, 200, 64, '#fff');
  }
  if (sim.state === PHASE.Playing && sim.roundFrame >= COUNTDOWN && sim.roundFrame < COUNTDOWN + GO_SHOW) {
    text(ctx, 'GO!', cx, 200, 56, '#7ce27c');
  }
  if (scoreFeedback && (sim.state === PHASE.Playing || sim.state === PHASE.Countdown)) {
    drawScore(ctx, cx, sim.score, scoreFeedback);
  }
  if (sim.state === PHASE.Dead && overlay == null) {
    text(ctx, 'Game Over', cx, 180, 28, '#fff');
    text(ctx, 'Score: ' + sim.score, cx, 225, 18, '#fff');
    text(ctx, 'Click or press Space to retry', cx, 250, 14, '#fff');
  }
  if (overlay) text(ctx, overlay, cx, H - 40, 15, '#fff');

  if (fps != null) {
    text(ctx, fps + ' FPS', vw - 8, 20, 12, 'rgba(255,255,255,0.9)', 'right');
  }
}
