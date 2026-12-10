// Launch positions are fractions of the two-line wordmark. Both rocket travel
// and spark decay follow the music clock, including after a skipped frame.
const shells = [
  { at: 0,    x: .18, y: .32, dx: -.15, dy: -.40, color: '#275ed9' },
  { at: .20,  x: .80, y: .24, dx:  .14, dy: -.37, color: '#c33383' },
  { at: .48,  x: .44, y: .15, dx: -.03, dy: -.47, color: '#087e80' },
  { at: .78,  x: .09, y: .74, dx: -.18, dy: -.19, color: '#b75b12' },
  { at: 1.06, x: .90, y: .69, dx:  .17, dy: -.18, color: '#7042c5' },
];
const flight = .22;
const burn = .72;

function streak(ctx, x, y, tipX, tipY) {
  ctx.beginPath();
  ctx.moveTo(x, y);
  ctx.lineTo(tipX, tipY);
  ctx.stroke();
}

export function drawTitleFireworks(canvas, title, age) {
  const layer = canvas.getBoundingClientRect();
  if (!layer.width || !layer.height) return;
  const ctx = canvas.getContext('2d');
  if (!ctx) return;
  const dpr = Math.min(window.devicePixelRatio || 1, 2);
  const width = Math.round(layer.width * dpr), height = Math.round(layer.height * dpr);
  if (canvas.width !== width || canvas.height !== height) {
    canvas.width = width;
    canvas.height = height;
  }
  ctx.setTransform(dpr, 0, 0, dpr, 0, 0);
  ctx.clearRect(0, 0, layer.width, layer.height);
  ctx.lineCap = 'round';
  const word = title.getBoundingClientRect();
  const radius = Math.max(17, Math.min(38, word.width * .075));
  for (const shell of shells) {
    const t = age - shell.at;
    if (t < 0 || t >= flight + burn) continue;
    const x = word.left - layer.left + word.width * shell.x;
    const y = word.top - layer.top + word.height * shell.y;
    const burstX = Math.max(radius, Math.min(layer.width - radius, x + shell.dx * word.width));
    const burstY = Math.max(radius - layer.top, y + shell.dy * word.height);
    ctx.strokeStyle = shell.color;
    if (t < flight) {
      const p = t / flight, tail = Math.max(0, p - .45);
      const tipX = x + (burstX - x) * p, tipY = y + (burstY - y) * p;
      ctx.lineWidth = 3;
      streak(ctx, x + (burstX - x) * tail, y + (burstY - y) * tail, tipX, tipY);
      ctx.fillStyle = '#fff8c7';
      ctx.beginPath();
      ctx.arc(tipX, tipY, 2.2, 0, Math.PI * 2);
      ctx.fill();
      continue;
    }
    const p = (t - flight) / burn;
    const spread = 1 - (1 - p) ** 2;
    ctx.lineWidth = 2.6 - p;
    ctx.globalAlpha = 1 - p * p;
    for (let ray = 0; ray < 14; ray++) {
      const angle = ray * 2 * Math.PI / 14 + shell.x * 3;
      const length = radius * (ray % 2 ? .72 : 1) * spread;
      const dx = Math.cos(angle), dy = Math.sin(angle);
      const tipX = burstX + length * dx, tipY = burstY + length * dy + radius * .38 * p * p;
      const trail = Math.min(length, radius * .28 * (1 - p));
      streak(ctx, tipX - dx * trail, tipY - dy * trail, tipX, tipY);
      ctx.fillStyle = '#fff7cf';
      ctx.fillRect(tipX - 1, tipY - 1, 2, 2);
    }
    ctx.globalAlpha = 1;
  }
}
