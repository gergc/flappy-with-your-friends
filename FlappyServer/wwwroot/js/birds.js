import { makeMesh, projectMesh, paintMesh } from './mesh.js';

// Models share the simulation origin. These proportions never feed into
// collision detection. Four values give the body, wing, head and bill colors.
const palettes = {
  default: ['#ffd34d', '#f39823', '#ffe57b', '#ff822b'],
  pigeon: ['#9cacc6', '#627089', '#68a69a', '#788595'],
  robin: ['#a17b61', '#705141', '#8a765f', '#634032'],
  cardinal: ['#f03743', '#b51a34', '#ff4451', '#ff9142'],
  raven: ['#36435c', '#243045', '#475370', '#252b3a'],
  falcon: ['#ccaa83', '#657b98', '#62698c', '#dbb24d'],
  hawk: ['#d3a375', '#925634', '#b8803b', '#da9d37'],
  eagle: ['#87502e', '#542f24', '#faf6dc', '#ffc035'],
  albatross: ['#f1f2ea', '#333f59', '#fff7e1', '#e9ba66'],
  cassowary: ['#283043', '#3d4c61', '#43a9e7', '#8399a9'],
  ostrich: ['#563b48', '#e8e1d7', '#deb594', '#eab56f'],
  quetzalcoatlus: ['#679589', '#767091', '#9e672e', '#e6aa54'],
};

const models = new Map(), portrait = new Map();

function bill(m, x, y, length, width, color, hook = 0) {
  m.wedge([x, y - 3, -width], [x, y - 3, width], [x - 1, y + 2, 0], [x + length, y + hook, 0], color);
}

function feather(m, x, y, z, length, height, color) {
  m.wedge([x, y - height, z], [x, y + height, z - 3], [x, y, z + 3],
    [x - length, y + height * 0.6, z], color);
}

function eye(m, x, y, z, pale = false) {
  m.oval(x, y, z, 2.5, 2.8, 1.45, pale ? '#f7f0cd' : '#ffc958', 0, 4, 8);
  m.oval(x + 0.8, y, z + 1.15, 1.45, 1.65, 0.8, '#182236', 0, 4, 8);
  m.oval(x + 1.05, y - 0.55, z + 1.85, 0.5, 0.55, 0.3, '#ffffff', 0, 3, 6);
}

function buildBird(id) {
  const [body, wing, head, beak] = palettes[id];
  return makeMesh(m => {
    if (id === 'ostrich' || id === 'cassowary') {
      const ostrich = id === 'ostrich';
      m.oval(-4, 3, 0, 13, 10, 8, body);
      m.oval(-7, 4, 6, 10, 5, 3, wing, -0.12);
      feather(m, -9, 2, 1, 11, 5, wing);
      m.oval(6, -7, 0, 3.5, ostrich ? 14 : 10, 3, head, 0.18);
      m.oval(8, ostrich ? -18 : -15, 0, 5, 5, 4, head);
      const eyeY = ostrich ? -19 : -16;
      eye(m, 10, eyeY, 3.5, ostrich);
      bill(m, 10, eyeY + 3, 7, 2, beak);
      for (const z of [-2, 3]) {
        m.oval(-2, 12, z, 1.4, 7, 1.1, ostrich ? head : '#a18c83', -0.25, 4, 7);
        m.oval(0, 18, z, 4, 1.2, 1.5, beak, 0, 4, 7);
      }
      if (!ostrich) {
        m.wedge([3, -17, -3], [10, -17, 3], [10, -14, 0], [6, -28, 0], '#bc8d63');
        m.oval(8, -7, 2, 2.4, 5, 1.8, '#f33f50', 0.2, 4, 8);
      }
      return;
    }

    if (id === 'quetzalcoatlus') {
      m.oval(-4, 2, 0, 10, 5.5, 5, body);
      m.oval(3, -4, 0, 3, 10, 3, body, 0.55);
      m.oval(9, -10, 0, 5, 4, 3, head);
      m.wedge([4, -11, -2], [7, -11, 2], [12, -9, 0], [1, -23, 0], '#d88d43');
      bill(m, 12, -8, 18, 2, beak, -1);
      m.wedge([4, 0, 3], [-11, 3, 8], [-17, 13, 5], [-14, -8, 15], wing);
      m.wedge([4, -1, -2], [-9, 3, -8], [-17, 4, -13], [-11, -7, -15], '#52516d');
      eye(m, 10, -11, 2.5);
      return;
    }

    const classic = id === 'default';
    const seabird = id === 'albatross';
    const raptor = ['falcon', 'hawk', 'eagle'].includes(id);
    const tail = classic ? 8 : id === 'raven' ? 16 : 12;
    feather(m, -8, 2, 1, tail, raptor ? 5 : 4, wing);
    m.oval(-2, 2, 0, seabird ? 15 : 13, classic ? 13 : 10, 9, body, -0.12, 7, 14);
    if (id === 'robin') m.oval(5, 5, 2, 8, 8, 7, '#ed8750', -0.28);
    if (id === 'falcon' || id === 'hawk') {
      m.oval(4, 7, 4, 8, 6, 6, '#edd8b4');
      for (const y of [6, 9, 12]) m.oval(5, y, 8, 4, 0.8, 1.25, '#a3765d', -0.08, 3, 7);
    }
    if (seabird) {
      feather(m, 2, 1, 5, 22, 5, wing);
      m.oval(-5, 0, 8, 12, 4, 3, '#f9efe1', 0.15);
    } else {
      m.oval(-6, 4, 8, raptor ? 11 : 9, raptor ? 4 : 5, 3.5, wing, 0.24, 5, 10);
      feather(m, -5, 4, 9, raptor ? 12 : 8, 3, wing);
    }
    if (id === 'pigeon') {
      m.oval(-5, 3, 11, 1.15, 4, 1.1, '#34475d', -0.62, 4, 8);
      m.oval(-9, 3, 11, 1.15, 3.5, 1.1, '#34475d', -0.62, 4, 8);
      m.oval(5, -1, 4, 6, 7, 6, '#66969c', -0.2);
    }
    const hx = classic ? 6 : 7, hy = classic ? -5 : -8;
    m.oval(hx, hy, 0, classic ? 9 : 7.5, classic ? 9 : 7, classic ? 8 : 6.5, head, 0, 6, 12);
    if (id === 'cardinal') {
      m.wedge([1, -11, -3], [8, -12, 4], [10, -9, 0], [0, -23, 0], '#ed3244');
      m.oval(11, -5, 3, 5, 4.4, 4, '#3c2434');
    }
    if (id === 'falcon') m.oval(9, -4, 5, 2.3, 4.5, 2, '#424965', -0.28, 4, 8);
    if (id === 'eagle') m.oval(5, -2, 3, 5.5, 4.5, 4.4, '#f8efd5', 0.3, 4, 9);
    bill(m, hx + 5, hy + 3, seabird ? 12 : id === 'raven' ? 10 : raptor ? 7 : 8, classic ? 5 : 4, beak, raptor ? 4 : 0);
    eye(m, hx + 2, hy - 1, classic ? 7.5 : 6.2, classic || seabird);
  });
}

export function birdModel(skin) {
  const id = Object.hasOwn(palettes, skin) ? skin : 'default';
  if (!models.has(id)) models.set(id, buildBird(id));
  return models.get(id);
}

export function drawBirdSprite(ctx, skin) {
  const mesh = birdModel(skin);
  if (!portrait.has(mesh)) portrait.set(mesh, projectMesh(mesh, -0.06));
  paintMesh(ctx, portrait.get(mesh), 0, 0, 0, 0.84, 0.84, 0.84);
}