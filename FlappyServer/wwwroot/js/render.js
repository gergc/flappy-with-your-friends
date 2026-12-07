// Port of FlappyClient GameRenderer.cs to canvas 2D.
import { W, H, GROUND, PIPE_W, BIRD_X, BIRD_R, PHASE, GO_SHOW } from './sim.js';

const SKY_TOP = '#8ed6df', SKY_BOT = '#c9eef2';

// camPan: world X at the left edge of the view. Normally equals sim.distance;
// after dying in MP it glides toward the leader so you can spectate them.
export function draw(ctx, sim, overlay, ghosts, fps, camPan) {
  const pan = camPan == null ? sim.distance : camPan;
  ctx.clearRect(0, 0, W, H);
  drawBackground(ctx, sim.timeSeconds());
  if (ghosts) for (let i = 0; i < ghosts.length; i++) drawGhost(ctx, ghosts[i], i);
  drawPipes(ctx, sim, pan);
  drawGround(ctx, sim, pan);
  drawBird(ctx, sim, pan);
  drawHud(ctx, sim, overlay, fps);
}

function drawBackground(ctx, t) {
  const g = ctx.createLinearGradient(0, 0, 0, H);
  g.addColorStop(0, SKY_TOP); g.addColorStop(1, SKY_BOT);
  ctx.fillStyle = g;
  ctx.fillRect(0, 0, W, H);

  ctx.fillStyle = 'rgba(255,255,255,0.75)';
  for (let i = 0; i < 3; i++) {
    const cx = ((t * 18 + i * 160) % (W + 120)) - 60;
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

function drawPipes(ctx, sim, pan) {
  const shift = sim.distance - pan;   // world->screen offset when spectating
  for (const p of sim.pipes) {
    const x = p.X + shift;
    if (x > W || x + PIPE_W < 0) continue;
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

function drawGround(ctx, sim, pan) {
  const gy = H - GROUND;
  ctx.fillStyle = '#ded895';
  ctx.fillRect(0, gy, W, GROUND);
  ctx.fillStyle = '#c9b458';
  ctx.fillRect(0, gy, W, 14);
  ctx.strokeStyle = '#5f8a2b';
  ctx.lineWidth = 3;
  ctx.beginPath(); ctx.moveTo(0, gy); ctx.lineTo(W, gy); ctx.stroke();

  ctx.strokeStyle = 'rgba(120,100,40,0.5)';
  ctx.lineWidth = 4;
  const off = -(pan % 24);
  ctx.beginPath();
  for (let x = off - 24; x < W + 24; x += 24) { ctx.moveTo(x, gy + 2); ctx.lineTo(x + 12, gy + 12); }
  ctx.stroke();
}

function drawBird(ctx, sim, pan) {
  // Dead bird stays pinned at its death spot in world space; the camera pan
  // decides where that lands on screen.
  const worldX = sim.deathWorldX != null ? sim.deathWorldX : sim.worldX();
  let x = worldX - pan;
  if (sim.deathWorldX == null) x = BIRD_X;   // alive: bird is always at BIRD_X

  const tilt = Math.max(-0.5, Math.min(1.2, sim.birdV / 400));
  ctx.save();
  ctx.translate(x, sim.birdY);
  ctx.rotate(tilt);

  ctx.fillStyle = '#ffd23e';
  ctx.strokeStyle = '#8a6d1f';
  ctx.lineWidth = 2;
  ctx.beginPath(); ctx.arc(0, 0, BIRD_R, 0, Math.PI * 2); ctx.fill(); ctx.stroke();

  // wing
  ctx.fillStyle = '#f4b81f';
  ellipse(ctx, -4, 3, 8, 5);

  // eye
  ctx.fillStyle = '#fff';
  ctx.beginPath(); ctx.arc(6, -4, 5, 0, Math.PI * 2); ctx.fill();
  ctx.strokeStyle = '#8a6d1f'; ctx.lineWidth = 1.5; ctx.stroke();
  ctx.fillStyle = '#222';
  ctx.beginPath(); ctx.arc(7.5, -4, 2.2, 0, Math.PI * 2); ctx.fill();

  // beak
  ctx.fillStyle = '#f28018';
  ctx.strokeStyle = '#a85a10';
  ctx.beginPath();
  ctx.moveTo(10, 1); ctx.lineTo(20, 4); ctx.lineTo(10, 8);
  ctx.closePath(); ctx.fill(); ctx.stroke();
  ctx.restore();
}

function drawGhost(ctx, gh, i) {
  const hue = [210, 280, 120, 30, 340, 180, 60, 250][i % 8];
  ctx.save();
  ctx.globalAlpha = 0.45;
  ctx.fillStyle = `hsl(${hue} 70% 55%)`;
  ctx.strokeStyle = 'rgba(0,0,0,0.5)';
  ctx.lineWidth = 1.5;
  ctx.beginPath(); ctx.arc(gh.ScreenX, gh.Y, BIRD_R, 0, Math.PI * 2); ctx.fill(); ctx.stroke();
  ctx.globalAlpha = 0.8;
  ctx.fillStyle = '#fff';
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

function drawHud(ctx, sim, overlay, fps) {
  const cx = W / 2;
  if (sim.state === PHASE.Ready) {
    text(ctx, 'Tap or press Space to flap', cx, 120, 20, '#fff');
  }
  if (sim.state === PHASE.Countdown) {
    const n = Math.ceil(sim.countdownRemaining());
    text(ctx, String(n), cx, 200, 64, '#fff');
  }
  if (sim.state === PHASE.Playing && sim.frame < GO_SHOW && sim.frame > 0) {
    text(ctx, 'GO!', cx, 200, 56, '#7ce27c');
  }
  if (sim.state === PHASE.Playing || sim.state === PHASE.Countdown) {
    text(ctx, String(sim.score), cx, 60, 42, '#fff');
  }
  if (sim.state === PHASE.Dead && overlay == null) {
    text(ctx, 'Game Over', cx, 180, 28, '#fff');
    text(ctx, 'Score: ' + sim.score, cx, 225, 18, '#fff');
    text(ctx, 'Click or press Space to retry', cx, 250, 14, '#fff');
  }
  if (overlay) text(ctx, overlay, cx, H - 40, 15, '#fff');

  if (fps != null) {
    text(ctx, fps + ' FPS', W - 8, 20, 12, 'rgba(255,255,255,0.9)', 'right');
  }
}