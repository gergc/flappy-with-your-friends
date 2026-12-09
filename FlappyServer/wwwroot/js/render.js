import { ADMIN_NAME_GOLD } from './player-name.js';
// Port of FlappyClient GameRenderer.cs to canvas 2D.
import { H, GROUND, PIPE_W, PHASE, COUNTDOWN, GO_SHOW, TICK } from './sim.js';

const SCORE_PALETTES = [
  { top: '#fff4c2', bottom: '#ff9d22', spark: '#fff283' },
  { top: '#d8fffc', bottom: '#2de0ff', spark: '#8bfff5' },
  { top: '#ffe0fa', bottom: '#ff59b5', spark: '#ff9fe9' },
  { top: '#f0ffd2', bottom: '#abf52d', spark: '#dafe85' },
];
const SCORE_PULSE_MS = 480;
const IMPACT_RAY_LENGTHS = [15, 23, 13, 28, 17, 24, 14];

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

export function drawOverlay(ctx, sim, overlay, ghosts, fps, width, scoreFeedback, crashes = []) {
  ctx.clearRect(0, 0, width, H);
  for (const ghost of ghosts) drawGhostLabel(ctx, ghost);
  for (const crash of crashes) drawImpact(ctx, crash);
  drawHud(ctx, sim, overlay, fps, width, scoreFeedback);
}

function drawImpact(ctx, { impact, cameraX, progress, pipeWidth = PIPE_W }) {
  const birdX = impact.x - cameraX;
  let x = birdX, y = impact.edgeY;
  let direction = impact.surface === 'ground' || impact.surface === 'lowerPipe' ? -Math.PI / 2 : Math.PI / 2;
  if (impact.pipeX != null) {
    const left = impact.pipeX - cameraX;
    const right = left + pipeWidth;
    if (birdX < left || birdX > right) {
      const upper = impact.surface === 'upperPipe';
      x = Math.max(left, Math.min(right, birdX));
      y = Math.max(upper ? 0 : impact.edgeY, Math.min(upper ? impact.edgeY : H - GROUND, impact.y));
      direction = Math.atan2(impact.y - y, birdX - x);
    }
  }

  const spread = 1 - (1 - progress) ** 2;
  ctx.save();
  ctx.globalAlpha = Math.min(1, (1 - progress) * 2);
  ctx.lineCap = 'round';
  ctx.beginPath();
  for (const [index, length] of IMPACT_RAY_LENGTHS.entries()) {
    const angle = direction + (index - 3) * 0.42;
    const start = 4 + spread * (index % 2 ? 17 : 24);
    const end = start + length * (0.85 + 0.77 * spread - 0.95 * progress);
    const dx = Math.cos(angle), dy = Math.sin(angle);
    ctx.moveTo(x + dx * start, y + dy * start);
    ctx.lineTo(x + dx * end, y + dy * end);
  }
  ctx.strokeStyle = '#8a461f';
  ctx.lineWidth = 5 - progress * 2;
  ctx.stroke();
  ctx.strokeStyle = '#ffdf60';
  ctx.lineWidth = 2.8 - progress * 1.25;
  ctx.stroke();
  ctx.restore();
}

function drawGhostLabel(ctx, gh) {
  ctx.save();
  ctx.fillStyle = gh.Admin ? ADMIN_NAME_GOLD : '#f0fff8';
  ctx.shadowColor = '#183d42';
  ctx.shadowBlur = 3;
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
    text(ctx, 'Tap or press Space to flap and start the game', cx, 120, 16, '#fff');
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
  if (Array.isArray(overlay)) {
    ctx.font = 'bold 15px "Segoe UI", sans-serif';
    let x = cx - ctx.measureText(overlay.join('')).width / 2;
    overlay.forEach((part, i) => {
      text(ctx, part, x, H - 40, 15, i === 1 ? ADMIN_NAME_GOLD : '#fff', 'left');
      x += ctx.measureText(part).width;
    });
  } else if (overlay) {
    text(ctx, overlay, cx, H - 40, 15, '#fff');
  }

  if (fps != null) {
    text(ctx, fps + ' FPS', vw - 8, 20, 12, 'rgba(255,255,255,0.9)', 'right');
  }
}
