export function renderRankGuide(list, ranks) {
  const number = new Intl.NumberFormat(undefined, { maximumFractionDigits: 0 });
  list.replaceChildren();
  for (let i = ranks.length - 1; i >= 0; i--) {
    const tier = ranks[i], next = ranks[i + 1];
    const min = number.format(tier.minRating);
    const range = document.createElement('span');
    if (!next) range.textContent = min + '+';
    else {
      const max = number.format(next.minRating - 1);
      range.textContent = i === 0 ? '≤ ' + max : min + '–' + max;
    }
    const row = document.createElement('li');
    row.append(rankBadge(tier.name, true), range);
    list.append(row);
  }
}

// Each tier has its own plumage, bill and markings at chat-icon size.
const birds = {
  Sparrow:   ['#954e34', '#b87a50', '#fff1cf', '#d4a26c', [[35, 24], [46, 29], [35, 33]]],
  Wren:      ['#a36734', '#d39a50', '#ffedb0', '#f1c172', [[35, 25], [47, 26], [35, 31]]],
  Finch:     ['#ba7239', '#f8ca3e', '#fff5ab', '#f29856', [[35, 23], [48, 30], [35, 35]]],
  Starling:  ['#4e538e', '#6c77ac', '#e6dbff', '#ffcf45', [[35, 26], [50, 29], [35, 31]]],
  Puffin:    ['#326885', '#25384f', '#fff7e9', '#ff753e', [[33, 20], [46, 26], [48, 36], [33, 36]]],
  Toucan:    ['#397e6b', '#28374a', '#fff3ae', '#ff9f2e', [[32, 19], [51, 22], [56, 32], [33, 35]]],
  Macaw:     ['#a34f7f', '#f35a50', '#ffe9be', '#fff2d3', [[35, 22], [47, 25], [48, 32], [43, 39], [35, 33]]],
  Cockatoo:  ['#9474a8', '#fff5e4', '#ffe780', '#5c556a', [[35, 23], [46, 25], [45, 34], [38, 39], [35, 31]]],
  Peacock:   ['#386aaf', '#4f9ee7', '#8bf4be', '#e3dbac', [[35, 24], [46, 28], [35, 32]]],
  Albatross: ['#587fa5', '#fff8e9', '#b1d5f2', '#ffc593', [[34, 23], [51, 24], [52, 30], [49, 35], [35, 31]]],
};

export function rankBadge(rank, showName = false) {
  const badge = document.createElement('span');
  badge.className = 'rank-badge';
  if (!showName) badge.title = rank;

  const bird = Object.hasOwn(birds, rank) && birds[rank];
  if (bird) {
    const canvas = document.createElement('canvas');
    canvas.width = canvas.height = 112;
    if (showName) canvas.setAttribute('aria-hidden', 'true');
    else {
      canvas.setAttribute('role', 'img');
      canvas.setAttribute('aria-label', rank + ' rank');
    }
    drawBadge(canvas.getContext('2d'), rank, bird);
    badge.append(canvas);
  }
  if (showName || !bird) badge.append(rank);
  return badge;
}

function drawBadge(ctx, rank, [rim, plumage, cheek, bill, billShape]) {
  ctx.scale(2, 2);

  function polygon(color, points, outline) {
    ctx.beginPath();
    points.forEach(([x, y], i) => i ? ctx.lineTo(x, y) : ctx.moveTo(x, y));
    ctx.closePath();
    ctx.fillStyle = color;
    ctx.fill();
    if (outline) {
      ctx.strokeStyle = outline;
      ctx.lineWidth = 2;
      ctx.lineJoin = 'round';
      ctx.stroke();
    }
  }

  function oval(color, x, y, rx, ry) {
    ctx.beginPath();
    ctx.ellipse(x, y, rx, ry, 0, 0, Math.PI * 2);
    ctx.fillStyle = color;
    ctx.fill();
  }

  polygon('#273141', [[28, 1], [52, 10], [52, 36], [44, 46], [28, 55], [12, 46], [4, 36], [4, 10]]);
  polygon(rim, [[28, 4], [49, 12], [49, 35], [42, 44], [28, 51], [14, 44], [7, 35], [7, 12]]);
  polygon('#222e43', [[28, 8], [45, 15], [45, 35], [39, 42], [28, 47], [17, 42], [11, 35], [11, 15]]);

  if (rank === 'Wren') polygon(plumage, [[18, 39], [10, 22], [19, 25], [25, 34]]);
  if (rank === 'Cockatoo') polygon(cheek, [[20, 25], [13, 12], [22, 15], [22, 8], [32, 19]]);
  if (rank === 'Peacock') {
    polygon(cheek, [[22, 23], [16, 12], [28, 20], [29, 10], [32, 21]]);
    oval(cheek, 16, 12, 3, 3);
    oval(cheek, 29, 10, 3, 3);
  }

  oval(plumage, 26, 33, 13, 11);
  oval(plumage, 29, 24, 11, 10);
  oval(cheek, 31, 34, 8, 7);
  if (rank === 'Starling') {
    oval(cheek, 18, 32, 1.5, 1.5);
    oval(cheek, 21, 38, 1.5, 1.5);
    oval(cheek, 23, 28, 1, 1);
  }
  polygon(bill, billShape.map(([x, y]) => [x - 2, y]), '#273141');
  oval('#172231', 31, 23, 3, 3.5);
  oval('#fff9eb', 32, 22, 1, 1);
}
