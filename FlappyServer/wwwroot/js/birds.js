import { bakeMeshSprite, makeMesh } from './mesh.js';
import { TICK } from './sim.js';

// Models share the simulation origin. These proportions never feed into
// collision detection. Four values give the body, wing, head and bill colors.
const palettes = {
  default: ['#ffd34d', '#f39823', '#ffe57b', '#ff822b'],
  pigeon: ['#9cacc6', '#627089', '#68a69a', '#788595'],
  robin: ['#a17b61', '#705141', '#8a765f', '#634032'],
  cardinal: ['#f03743', '#b51a34', '#ff4451', '#ff9142'],
  raven: ['#36435c', '#243045', '#475370', '#252b3a'],
  falcon: ['#ccaa83', '#657b98', '#62698c', '#dbb24d'],
  goose: ['#f3eee0', '#c8c5bb', '#fff6df', '#f28d38'],
  hawk: ['#d3a375', '#925634', '#b8803b', '#da9d37'],
  eagle: ['#87502e', '#542f24', '#faf6dc', '#ffc035'],
  albatross: ['#f1f2ea', '#333f59', '#fff7e1', '#e9ba66'],
  cassowary: ['#283043', '#3d4c61', '#43a9e7', '#8399a9'],
  ostrich: ['#563b48', '#e8e1d7', '#deb594', '#eab56f'],
  quetzalcoatlus: ['#679589', '#767091', '#9e672e', '#e6aa54'],
};

const models = new Map(), portrait = new Map();
const WING_POSES_PER_RADIAN = 8;
const DETROIT_CAP = 1, MAGIC_WAND = 2, BACON = 8, COFFEE = 16;
const CLOUD_CAP = 32, BERRY_BEANIE = 64, FLIGHT_GOGGLES = 128;
const DAWNBLADE = 512, LANTERN = 1024, LOLLIPOP = 2048, PENNANT = 4096, SUNFLOWER = 8192;
const STAR_SHADES = 1 << 19, SHARK_FIN = 1 << 20, ANTENNA_HEADBAND = 1 << 21, PINWHEEL = 1 << 22;
const SHOP_HANDHELD = DAWNBLADE | LANTERN | LOLLIPOP | PENNANT | SUNFLOWER | PINWHEEL;
const HELD_ACCESSORIES = MAGIC_WAND | BACON | COFFEE | SHOP_HANDHELD;
const HATS = DETROIT_CAP | CLOUD_CAP | BERRY_BEANIE | SHARK_FIN | ANTENNA_HEADBAND;
const MESH_ACCESSORIES = HATS | HELD_ACCESSORIES | FLIGHT_GOGGLES | STAR_SHADES;
export const LIOPLEURODON = 4;
// The Liopleurodon accessory no longer replaces the bird on its own: it
// unlocks the matching "Special" skin (see Skins.cs), which the player can
// equip like any other — or switch away from. The preview canvases use the
// `skin` hint to show what the accessory unlocks.
export const ACCESSORY_OPTIONS = [
  { flag: DETROIT_CAP, name: 'Detroit-style baseball cap' },
  { flag: MAGIC_WAND, name: 'Magical wand' },
  { flag: LIOPLEURODON, name: 'Liopleurodon', skin: 'liopleurodon' },
  { flag: BACON, name: 'Slice of bacon' },
  { flag: COFFEE, name: 'Cup of coffee' },
];
const crownSeats = {
  default: [6, -13], cardinal: [9, -17], goose: [9, -21],
  cassowary: [10, -22], ostrich: [8, -22], quetzalcoatlus: [10, -13],
};

function crown(m, x, y) {
  m.box(x - 5.5, y - 2, -3, 11, 2.5, 6, '#f5b82d');
  for (const offset of [-4, 0, 4]) {
    const point = x + offset;
    m.wedge([point - 2, y - 2, 2.8], [point + 2, y - 2, 2.8], [point, y - 2, -2.8],
      [point, y - (offset === 0 ? 8 : 6), 0.7], '#ffda60');
  }
  m.oval(x, y - 1.1, 3, 1.35, 0.9, 0.7, '#c84354', 0, 3, 7);
}

function baseballCap(m, x, y) {
  m.oval(x, y - 1.5, 0, 7.4, 4.6, 6.2, '#14274b', 0.11);
  m.oval(x + 6.5, y + 0.5, 0, 8.2, 1.05, 6.1, '#213a61', 0.12);
  m.oval(x + 0.5, y - 6, 0, 1.1, 0.8, 0.9, '#395579');
  // Draw the Old English D with diamond terminals and an angular bowl.
  const point = ([dx, dy]) => [x + dx + 1, y + dy - 2.9, 6.3];
  const stroke = (a, b, c, d) => {
    m.triangle(point(a), point(b), point(c), '#fff3de');
    m.triangle(point(a), point(c), point(d), '#fff3de');
  };
  stroke([-3, -2], [-1.6, -1.5], [-1.6, 1.5], [-3, 2]);
  stroke([-3.7, -2], [-2.5, -2.8], [-1.5, -2], [-2.5, -1.2]);
  stroke([-3.7, 2], [-2.5, 1.2], [-1.5, 2], [-2.5, 2.8]);
  stroke([-2.5, -2.2], [0.3, -2.6], [1.45, -1.4], [-1.8, -1.4]);
  stroke([0.3, -2.6], [2.7, -1.1], [2.2, 0], [1, -0.8]);
  stroke([2.2, 0], [2.7, 1.1], [0.3, 2.6], [1, 0.8]);
  stroke([-1.8, 1.4], [1.45, 1.4], [0.3, 2.6], [-2.5, 2.2]);
  stroke([0.05, 0], [1, -0.8], [2.2, 0], [1, 0.8]);
}

function magicWand(m, x, y, z, grip) {
  m.oval(x + 7, y - 7, z, 13, 1.3, 1.1, '#633178', -0.78, 4, 10);
  m.oval(x, y, z + 1, 2.2, 2.2, 1.8, grip, 0, 4, 10);
  const tipX = x + 16, tipY = y - 16;
  const center = [tipX, tipY, z + 1];
  for (let i = 0; i < 5; i++) {
    const angle = i * Math.PI * 2 / 5 - Math.PI / 2;
    const point = (a, r) => [tipX + Math.cos(a) * r, tipY + Math.sin(a) * r, z];
    m.wedge(point(angle - Math.PI / 5, 3), point(angle, 6.3), point(angle + Math.PI / 5, 3),
      center, i % 2 ? '#ffbd39' : '#ffe781');
  }
  m.oval(tipX, tipY, z, 3, 3, 1.4, '#ffa9e0', 0, 4, 8);
}

function baconSlice(m, x, y, z) {
  const sections = [[0, 0], [3, 2], [7, 2], [10, 5], [14, 5], [17, 8]];
  const point = (section, offset, depth) => [x + section[0], y + section[1] + offset, z + depth];
  for (let i = 1; i < sections.length; i++) {
    const a = sections[i - 1], b = sections[i];
    for (const [top, bottom, color] of [[-3, -1, '#b43d2b'], [-1, 0.5, '#ffcf98'], [0.5, 3, '#de6849']]) {
      m.triangle(point(a, top, 0.8), point(a, bottom, 0.8), point(b, top, 0.8), color);
      m.triangle(point(a, bottom, 0.8), point(b, bottom, 0.8), point(b, top, 0.8), color);
    }
    m.triangle(point(a, -3, -0.8), point(b, -3, -0.8), point(a, 3, -0.8), '#a84330');
    m.triangle(point(a, 3, -0.8), point(b, -3, -0.8), point(b, 3, -0.8), '#a84330');
  }
}

function coffeeCup(m, x, y, z) {
  const cupX = x + 7, cupY = y - 3;
  const ceramic = '#6cd1c8';
  m.box(cupX - 8, cupY - 3, z - 1, 4, 1.5, 2, ceramic);
  m.box(cupX - 8, cupY - 2, z - 1, 1.5, 5, 2, ceramic);
  m.box(cupX - 8, cupY + 2, z - 1, 4, 1.5, 2, ceramic);
  m.oval(cupX, cupY, z, 5.5, 6, 4.5, ceramic);
  m.oval(cupX, cupY - 4, z, 5.8, 2, 4.7, '#fff1d5');
  m.oval(cupX, cupY - 4.8, z, 4.6, 1.4, 3.8, '#573222');
}

function shopHandheld(m, flags, x, y, z) {
  if (flags & DAWNBLADE) {
    m.box(x-1, y-6, z, 2, 10, 2, '#784733');
    m.box(x-5, y-7, z, 10, 2, 3, '#f6bb4b');
    m.wedge([x-2,y-7,z], [x+2,y-7,z], [x,y-7,z+3], [x+2,y-24,z+1], '#b9efff');
  } else if (flags & LANTERN) {
    m.oval(x, y+2, z, 4, 5, 2, '#6f5442');
    m.box(x-4, y+4, z, 8, 10, 5, '#ffce63');
    for (const dx of [-4,3]) m.box(x+dx, y+4, z+5, 1, 10, 1, '#573c3e');
    for (const dy of [3,14]) m.box(x-5, y+dy, z, 10, 2, 6, '#354755');
  } else if (flags & LOLLIPOP) {
    m.box(x-1, y-12, z, 2, 16, 2, '#fff4cf');
    m.oval(x, y-15, z, 7, 7, 2.6, '#d8336a');
    for (let i=0; i<25; i++) {
      const a=i*0.32, radius=0.7+i*0.19;
      m.oval(x+Math.cos(a)*radius, y-15+Math.sin(a)*radius, z+2.1, 1, 1, .65, '#ffdfc0', 0, 3, 6);
    }
  } else if (flags & PENNANT) {
    m.box(x-1, y-22, z, 2, 26, 2, '#be8e64');
    m.wedge([x+1,y-21,z], [x+1,y-10,z], [x+1,y-16,z+2], [x+17,y-17,z], '#ff5862');
    m.box(x+4,y-20,z+1,2,9,1,'#fff4bd');
  } else if (flags & SUNFLOWER) {
    m.box(x-1,y-16,z,2,20,2,'#367b49');
    m.oval(x+3,y-5,z,4,2,1,'#62b45a',-.6);
    for (let i=0; i<8; i++) {
      const a=i*Math.PI/4;
      m.oval(x+Math.cos(a)*5,y-16+Math.sin(a)*5,z,4,2,1.3,'#ffcc3c',a);
    }
    m.oval(x,y-16,z+1.5,3.8,3.8,2,'#70462d');
  }
}

function bill(m, x, y, length, width, color, hook = 0) {
  m.wedge([x, y - 3, -width], [x, y - 3, width], [x - 1, y + 2, 0], [x + length, y + hook, 0], color);
}

// Each wing pose carries its spindle position. All birds share one rotating wheel.
const pinwheelHubs = new WeakMap();
export function pinwheelHub(mesh) { return pinwheelHubs.get(mesh); }
export const pinwheelRotor = makeMesh(m => {
  for (const [i, color] of ['#f95175', '#ffca39', '#4bd7b0', '#578df4'].entries()) {
    const angle = i * Math.PI / 2;
    const point = (x, y, z) => [x * Math.cos(angle) - y * Math.sin(angle), x * Math.sin(angle) + y * Math.cos(angle), z];
    m.triangle([0, 0, 0], point(7, -3, 1), point(5, 3, 1.5), color);
    m.triangle([0, 0, 0], point(5, 3, 1.5), point(2, 4, -.7), color);
  }
  m.oval(0, 0, 1.8, 1.4, 1.4, 1, '#fff3ba', 0, 4, 8);
});

function starShades(m, x, y, z) {
  const size = Math.max(.65, Math.min(1, (z + 1) / 8));
  const point = (u, v, w) => [x + u * size, y + v * size, z + w * size];
  // In profile only the near star and its folding arm are visible.
  const temple = [[-10.6, -.8, -3], [-8.5, -1.6, -.1], [-5.6, -.8, 1.5], [-3.2, -.45, 2.2]];
  for (let i = 1; i < temple.length; i++) {
    const [ax, ay, az] = temple[i - 1], [bx, by, bz] = temple[i];
    const a = point(ax, ay - .65, az), b = point(bx, by - .65, bz);
    const c = point(bx, by + .8, bz), d = point(ax, ay + .8, az);
    m.triangle(a, b, c, '#76318c');
    m.triangle(a, c, d, '#76318c');
  }
  m.oval(...point(-5.3, -.85, 1.95), .85 * size, .85 * size, .35 * size, '#f5bf63', 0, 4, 8);

  // Keep the broad face of the lens in the sprite plane, centered on the eye.
  const outline = [[0,-5.9], [1.65,-2.05], [5.65,-1.75], [2.7,.95], [3.55,5.05],
    [0,2.75], [-3.6,5.0], [-2.75,.95], [-5.8,-1.65], [-1.65,-2.05]];
  const rim = outline.map(([u,v]) => point(u, v, 2.05));
  const glass = outline.map(([u,v]) => point(u * .77, v * .77, 2.45));
  const center = point(0, 0, 2.6);
  for (let i = 0; i < rim.length; i++) {
    const j = (i + 1) % rim.length;
    m.triangle(rim[i], rim[j], glass[j], '#542357');
    m.triangle(rim[i], glass[j], glass[i], '#8d418c');
    m.triangle(glass[i], glass[j], center, outline[i][1] + outline[j][1] < 0 ? '#ffdf72' : '#d98a32');
  }
  m.oval(...point(-.85, -.85, 2.7), 1.65 * size, .45 * size, .18 * size, '#fff7cc', -.65, 4, 10);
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

function flightGoggles(m, x, y, z) {
  // Fit the visor to the visible cheek. Narrow-headed birds have a shallower eye anchor.
  const size = Math.max(.64, Math.min(1, (z + 1) / 8));
  const point = (dx, dy, dz) => [x + dx * size, y + dy * size, z + dz * size];
  const strap = [[-10.5, -1.1, -4], [-8.3, -.8, -.05], [-6, -.6, 1], [-3.8, -.4, 1.25]];
  for (let i = 1; i < strap.length; i++) {
    const [ax, ay, az] = strap[i - 1], [bx, by, bz] = strap[i];
    const a = point(ax, ay - 1.1, az), b = point(bx, by - 1.1, bz);
    const c = point(bx, by + 1.1, bz), d = point(ax, ay + 1.1, az);
    m.triangle(a, b, c, '#263746');
    m.triangle(a, c, d, '#263746');
  }
  m.box(...point(-7.1, -1.85, .65), 1.35 * size, 2.55 * size, .6 * size, '#f7ae52');

  // Rounded brow, tapered temple and a raised nose cutout follow the bill in profile.
  const outline = [[-5.8,-1.6], [-4.9,-2.9], [-2.3,-3.7], [2.4,-3.7], [4.7,-3.1],
    [5.6,-2.1], [5.6,-.6], [4.1,-.3], [3.3,1.8], [2.2,2.7], [-1.3,3.1], [-3.2,2.6], [-5.3,.8]];
  const rim = outline.map(([u,v]) => point(u, v, 1.35 - u*u*.032));
  const glass = outline.map(([u,v]) => point(u*.83, v*.72, 2.05 - u*u*.030));
  const dome = point(0, -.2, 2.45);
  for (let i = 0; i < rim.length; i++) {
    const j = (i + 1) % rim.length;
    m.triangle(rim[i], rim[j], glass[j], '#263746');
    m.triangle(rim[i], glass[j], glass[i], i >= 1 && i <= 4 ? '#7197a2' : '#263746');
    m.triangle(glass[i], glass[j], dome, '#40bace');
  }
  // The eye reads through the tinted shield, even at the in-game sprite size.
  m.oval(...point(1, .1, 2.5), 1.25 * size, 1.45 * size, .25 * size, '#13516b', -.08, 4, 10);
  m.oval(...point(-2, -1.35, 2.55), 1.65 * size, .42 * size, .22 * size, '#dbffff', -.32, 4, 10);
}

export function wingBeat(frame, flapFrame) {
  if (flapFrame == null || frame <= flapFrame) return 0;
  const age = (frame - flapFrame) * 1000 / TICK;
  if (age < 70) return -1.12 * Math.sin(age / 70 * Math.PI / 2);
  // Hold the bottom of the stroke briefly so sparse render frames still show it.
  if (age < 120) return -1.12;
  if (age < 205) return -0.23 - 0.89 * Math.cos((age - 120) / 85 * Math.PI);
  if (age < 305) return 0.33 * (1 + Math.cos((age - 205) / 100 * Math.PI));
  return 0;
}

function buildBird(id, admin, accessories) {
  const liopleurodon = id === 'liopleurodon';
  const [body, wing, head, beak] = liopleurodon
    ? ['#286a6b', '#327d7c', '#327778', '#e9ce94'] : palettes[id];
  const hinges = [];
  const antennae = [];
  let hubIndex;
  const mesh = makeMesh(m => {
    const drawEye = (x, y, z, pale) => {
      if (accessories & STAR_SHADES) starShades(m, x, y, z);
      else if (accessories & FLIGHT_GOGGLES) flightGoggles(m, x, y, z);
      else eye(m, x, y, z, pale);
    };
    const hingedWing = (x, y, z, draw, mirror = true, holdAccessory = true) => {
      const start = m.vertices.length;
      draw();
      const end = m.vertices.length;
      hinges.push({ start, end, x, y, z });
      if (mirror) {
        const v = m.vertices;
        for (let i = start; i < end; i += 6)
          v.push(v[i], v[i + 1], -v[i + 2], v[i + 3] * 0.84, v[i + 4] * 0.84, v[i + 5] * 0.84);
        hinges.push({ start: end, end: v.length, x, y, z: -z });
      }
      if (holdAccessory && z > 0 && (accessories & HELD_ACCESSORIES)) {
        const start = m.vertices.length;
        const gripX = x + 1, gripY = y + 4, gripZ = z + 8;
        shopHandheld(m, accessories, gripX, gripY, gripZ);
        if (accessories & PINWHEEL) {
          m.box(gripX - .8, gripY - 15, gripZ, 1.6, 18, 1.6, '#d69d69');
          const hub = [gripX, gripY - 15, gripZ + 2];
          hubIndex = m.vertices.length;
          m.triangle(hub, [gripX - 1, gripY - 13, gripZ + 1], [gripX + 1, gripY - 13, gripZ + 1], '#e6bd79');
        }
        if (accessories & MAGIC_WAND) magicWand(m, gripX, gripY, gripZ, wing);
        if (accessories & BACON) baconSlice(m, gripX, gripY + 3, gripZ + 2);
        if (accessories & COFFEE) coffeeCup(m, gripX, gripY + 1, gripZ);
        if (accessories & (BACON | COFFEE))
          m.oval(gripX, gripY + 2, gripZ + 2.5, 2.2, 2.2, 1.8, wing, 0, 4, 10);
        hinges.push({ start, end: m.vertices.length, x, y, z });
      }
    };

    const [headX, headY] = liopleurodon ? [11, -6] : crownSeats[id] ?? [7, -14];
    const hat = accessories & HATS;
    if (admin) crown(m, headX, headY - (accessories & BERRY_BEANIE ? 9 : hat ? 6 : 0));
    if (accessories & CLOUD_CAP) {
      m.oval(headX, headY - 1.5, 0, 7.4, 4.5, 6.1, '#82c5f5');
      m.oval(headX + 5.2, headY + 0.5, 0, 7.4, 0.9, 5.3, '#e4f6ff');
    } else if (accessories & BERRY_BEANIE) {
      m.oval(headX, headY - 1.5, 0, 6.8, 5.3, 6, '#b13869');
      m.oval(headX, headY + 0.8, 0, 7.1, 2.1, 6.3, '#e97292');
      m.oval(headX, headY - 6.5, 0, 2.9, 2.7, 2.8, '#ffc5d1');
    } else if (accessories & SHARK_FIN) {
      m.oval(headX, headY, 0, 7, 1.6, 4, '#475d76');
      m.wedge([headX - 6, headY, 0], [headX + 6, headY, 0], [headX + 1, headY, 3],
        [headX - 5, headY - 13, 0], '#7891ab');
    } else if (accessories & ANTENNA_HEADBAND) {
      m.oval(headX, headY, 0, 6.5, 1.6, 5.5, '#766ca2');
      for (const side of [-1, 1]) {
        const start = m.vertices.length;
        const baseX = headX + side * 3, z = side * 2.8;
        m.oval(baseX + side * 1.5, headY - 5, z, .8, 5.8, .8, '#7f7697', side * .28, 4, 8);
        m.oval(baseX + side * 3, headY - 10, z, 2.3, 2.5, 2.2, '#baff45', 0, 5, 10);
        antennae.push({ start, end: m.vertices.length, baseY: headY, side });
      }
    } else if (accessories & DETROIT_CAP) baseballCap(m, headX, headY);
    if (liopleurodon) {
      m.wedge([-10, -2, -3], [-10, -3, 3], [-9, 4, 0], [-21, 0, 0], body);
      m.oval(-4, 0, 0, 13, 6.5, 6, body, -0.12, 6, 10);
      m.oval(-3, 3, 0, 11, 4.2, 5.6, beak, -0.12, 6, 10);
      hingedWing(-7, 2, 4, () => m.wedge(
        [-9, 1, 4], [-4, 3, 5], [-12, 7, 8], [-15, 9, 12], wing), true, false);
      hingedWing(3, 3, 4, () => m.wedge(
        [1, 2, 4], [6, 3, 5], [0, 8, 8], [-3, 12, 13], wing));
      m.oval(9, -2.2, 0, 6.5, 5, 5.4, head, -0.08, 6, 10);
      m.oval(15, -1.8, 0, 7, 3.2, 4.5, head, 0.08, 5, 10);
      m.oval(14, 1.2, 0, 7.6, 1.5, 4, '#263333', -0.02, 5, 10);
      m.oval(14, 2.7, 0, 7.5, 1.4, 3.9, beak, -0.04, 5, 10);
      for (const x of [13, 16, 19]) {
        m.wedge([x - 0.6, 0.6, 3.5], [x + 0.6, 0.6, 3.5],
          [x, 0.6, 2.9], [x, 2, 3.5], '#fff3de');
      }
      drawEye(10, -3.2, 4.6, true);
      return;
    }
    if (id === 'goose') {
      feather(m, -11, 2, 0, 9, 4, wing);
      m.oval(-4, 4, 0, 14, 8.5, 8, body, -0.08, 10, 24);
      hingedWing(0, 1, 2.5, () => {
        m.oval(-7, 3, 6, 10, 4, 3, wing, 0.16);
        feather(m, -5, 4, 8, 11, 2.6, '#a6a59e');
      });
      m.oval(6, -5, 0, 4, 10, 3.5, body, 0.22);
      m.oval(8, -12, 0, 3.3, 7.5, 3.3, head, -0.12);
      m.oval(10, -17, 0, 5.5, 4.7, 4.3, head, 0, 9, 20);
      bill(m, 14, -15, 7.5, 2.6, beak, 1);
      drawEye(11, -18, 3.6, true);
      for (const z of [-2, 3]) {
        m.oval(-2, 11, z, 1.2, 3, 1.1, beak, -0.25, 4, 7);
        m.wedge([-3, 14, z - 1.7], [-3, 14, z + 1.7], [-2, 12, z],
          [3, 14, z], beak);
      }
      return;
    }
    if (id === 'ostrich' || id === 'cassowary') {
      const ostrich = id === 'ostrich';
      m.oval(-4, 3, 0, 13, 10, 8, body);
      hingedWing(0, 2, 2.5, () => m.oval(-7, 4, 6, 10, 5, 3, wing, -0.12));
      feather(m, -9, 2, 1, 11, 5, wing);
      m.oval(6, -7, 0, 3.5, ostrich ? 14 : 10, 3, head, 0.18);
      m.oval(8, ostrich ? -18 : -15, 0, 5, 5, 4, head);
      const eyeY = ostrich ? -19 : -16;
      drawEye(10, eyeY, 3.5, ostrich);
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
      hingedWing(4, 0, 3, () => m.wedge([4, 0, 3], [-11, 3, 8], [-17, 13, 5], [-14, -8, 15], wing), false);
      hingedWing(4, -1, -2, () => m.wedge([4, -1, -2], [-9, 3, -8], [-17, 4, -13], [-11, -7, -15], '#52516d'), false);
      drawEye(10, -11, 2.5);
      return;
    }

    const classic = id === 'default';
    const seabird = id === 'albatross';
    const raptor = ['falcon', 'hawk', 'eagle'].includes(id);
    const tail = classic ? 8 : id === 'raven' ? 16 : 12;
    feather(m, -8, 2, 1, tail, raptor ? 5 : 4, wing);
    m.oval(-2, 2, 0, seabird ? 15 : 13, classic ? 13 : 10, 9, body, -0.12, 10, 24);
    if (id === 'robin') m.oval(5, 5, 2, 8, 8, 7, '#ed8750', -0.28);
    if (id === 'falcon' || id === 'hawk') {
      m.oval(4, 7, 4, 8, 6, 6, '#edd8b4');
      for (const y of [6, 9, 12]) m.oval(5, y, 8, 4, 0.8, 1.25, '#a3765d', -0.08, 3, 7);
    }
    hingedWing(0, seabird ? -1 : 1, 3.5, () => {
      if (seabird) {
        feather(m, 2, 1, 5, 22, 5, wing);
        m.oval(-5, 0, 8, 12, 4, 3, '#f9efe1', 0.15);
      } else {
        m.oval(-6, 4, 8, raptor ? 11 : 9, raptor ? 4 : 5, 3.5, wing, 0.24);
        feather(m, -5, 4, 9, raptor ? 12 : 8, 3, wing);
      }
      if (id === 'pigeon') {
        m.oval(-5, 3, 11, 1.15, 4, 1.1, '#34475d', -0.62, 4, 8);
        m.oval(-9, 3, 11, 1.15, 3.5, 1.1, '#34475d', -0.62, 4, 8);
      }
    });
    if (id === 'pigeon') m.oval(5, -1, 4, 6, 7, 6, '#66969c', -0.2);
    const hx = classic ? 6 : 7, hy = classic ? -5 : -8;
    m.oval(hx, hy, 0, classic ? 9 : 7.5, classic ? 9 : 7, classic ? 8 : 6.5, head, 0, 9, 20);
    if (id === 'cardinal') {
      m.wedge([1, -11, -3], [8, -12, 4], [10, -9, 0], [0, -23, 0], '#ed3244');
      m.oval(11, -5, 3, 5, 4.4, 4, '#3c2434');
    }
    if (id === 'falcon') m.oval(9, -4, 5, 2.3, 4.5, 2, '#424965', -0.28, 4, 8);
    if (id === 'eagle') m.oval(5, -2, 3, 5.5, 4.5, 4.4, '#f8efd5', 0.3, 4, 9);
    bill(m, hx + 5, hy + 3, seabird ? 12 : id === 'raven' ? 10 : raptor ? 7 : 8, classic ? 5 : 4, beak, raptor ? 4 : 0);
    drawEye(hx + 2, hy - 1, classic ? 7.5 : 6.2, classic || seabird);
  });
  if (hubIndex != null) pinwheelHubs.set(mesh, mesh.subarray(hubIndex, hubIndex + 3));
  return { mesh, hinges, antennae, hubIndex, poses: new Map([[0, mesh]]) };
}

export function birdModel(skin, admin = false, wingAngle = 0, accessories = 0) {
  // The bird follows the equipped skin; the Liopleurodon model is simply a
  // skin id now (granted by the accessory), never forced on top of one.
  const id = skin === 'liopleurodon' || Object.hasOwn(palettes, skin) ? skin : 'default';
  accessories &= MESH_ACCESSORIES;
  const key = `${id}:${Number(admin)}:${accessories}`;
  if (!models.has(key)) models.set(key, buildBird(id, admin, accessories));
  const { mesh, hinges, antennae, hubIndex, poses } = models.get(key);
  // Reuse a small set of poses so WebGL buffers and Canvas sprites can be reused.
  const step = Math.round(Math.max(-1.125, Math.min(0.675, wingAngle)) * WING_POSES_PER_RADIAN);
  if (!poses.has(step)) {
    const posed = new Float32Array(mesh);
    const angle = step / WING_POSES_PER_RADIAN;
    // Extend the wing from its shoulder during the sweep. A shallow rotation
    // stays inside the body's silhouette on compact birds like the pigeon.
    const sweep = angle * (angle < 0 ? 1.25 : 1.8);
    const sweepCos = Math.cos(sweep), sweepSin = Math.sin(sweep);
    const extension = 1 + Math.abs(sweepSin) * 0.4;
    const tiltCos = Math.cos(angle * 0.22), tiltSin = Math.sin(angle * 0.22);
    const spread = Math.abs(sweepSin) * 0.58;
    for (const { start, end, x, y, z } of hinges) {
      const tilt = tiltSin * Math.sign(z);
      for (let i = start; i < end; i += 6) {
        const localX = (mesh[i] - x) * extension;
        const localY = mesh[i + 1] - y, localZ = mesh[i + 2] - z;
        const foldedY = localY * tiltCos - localZ * tilt;
        posed[i] = x + localX * sweepCos - foldedY * sweepSin;
        posed[i + 1] = y + localX * sweepSin + foldedY * sweepCos;
        posed[i + 2] = z + localY * tilt + localZ * (tiltCos + spread);
      }
    }
    for (const { start, end, baseY, side } of antennae) {
      for (let i = start; i < end; i += 6) {
        const flex = Math.max(0, (baseY - mesh[i + 1]) / 11) ** 2;
        posed[i] += angle * flex * (3.5 + side);
        posed[i + 1] -= angle * flex * 2;
      }
    }
    if (hubIndex != null) pinwheelHubs.set(posed, posed.subarray(hubIndex, hubIndex + 3));
    poses.set(step, posed);
  }
  return poses.get(step);
}

export function drawModeCardBird(canvas, skin, x, y, scale, facing = 1) {
  const ctx = canvas.getContext('2d');
  ctx.save();
  ctx.translate(x, y);
  ctx.scale(scale * facing, scale);
  drawBirdSprite(ctx, skin);
  ctx.restore();
}

export function drawBirdSprite(ctx, skin, admin = false, accessories = 0) {
  const mesh = birdModel(skin, admin, 0, accessories);
  if (!portrait.has(mesh)) {
    let spriteMesh = mesh;
    const hub = pinwheelHub(mesh);
    if (hub) {
      spriteMesh = new Float32Array(mesh.length + pinwheelRotor.length);
      spriteMesh.set(mesh);
      spriteMesh.set(pinwheelRotor, mesh.length);
      for (let i = mesh.length; i < spriteMesh.length; i += 6)
        for (let axis = 0; axis < 3; axis++) spriteMesh[i + axis] += hub[axis];
    }
    portrait.set(mesh, bakeMeshSprite(ctx.canvas.ownerDocument, spriteMesh));
  }
  const { sprite, left, top, width, height } = portrait.get(mesh);
  // Tall-crown birds shrink so the crown fits; the liopleurodon model has no
  // crown seat, so its lookup simply comes up empty.
  const tallCrown = (crownSeats[skin]?.[1] ?? 0) <= -17;
  const scale = admin && (tallCrown || (accessories & HATS))
    ? 0.6 : accessories & MESH_ACCESSORIES ? 0.72 : 0.84;
  ctx.save();
  ctx.rotate(-0.06);
  ctx.drawImage(sprite, left * scale, top * scale, width * scale, height * scale);
  ctx.restore();
}
