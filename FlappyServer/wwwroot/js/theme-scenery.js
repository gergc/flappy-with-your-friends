import { makeMesh, DEPTH_Y } from './mesh.js';

const wrap = (value, period) => ((value % period) + period) % period;

export const snowPine = makeMesh(m => {
  m.box(-2, 17, -2, 4, 25, 5, '#876d59');
  for (let layer = 2; layer >= 0; layer--) {
    const r = 12 + 4 * layer, y = -24 + layer * 12;
    m.cylinder(r, r * .76, '#42756f', 18, { y, height: 31, top: .06 });
    m.cylinder(r * .89, r * .7, '#f4fcff', 18, { y: y - 2, height: 26, top: .04 });
  }
});

const peak = makeMesh(m => {
  const apex = [-8, -130, 0], left = [-112, 0, 0], face = [12, 0, 24], right = [94, 0, -4];
  m.triangle(left, apex, face, '#96bdcf');
  m.triangle(face, apex, right, '#7094af');
  const snow = [[-53, -74, 1], [-37, -84, 4], [-30, -67, 8], [-15, -78, 10],
    [0, -72, 13], [8, -88, 7], [30, -80, 0]];
  for (let i = 1; i < snow.length; i++) m.triangle(snow[i-1], [-8, -131, 2], snow[i], i < 5 ? '#f4fbff' : '#d8e8f4');
});

export const kelp = makeMesh(m => {
  for (let blade = 0; blade < 5; blade++) {
    const length = 38 + (blade % 3) * 12;
    let previous;
    for (let step = 0; step <= 8; step++) {
      const t = step / 8, x = (blade - 2) * (3 + t * 5) + t * 5 * Math.sin(t * 7 + blade);
      const y = 42 - t * length, r = (1 - t * t) * 3.5;
      const edge = [[x-r, y, 0], [x, y, 2], [x+r, y, 0]];
      if (previous) {
        for (let j = 0; j < 2; j++) {
          const color = j ? '#409b80' : '#237f77';
          m.triangle(previous[j], previous[j+1], edge[j], color);
          m.triangle(edge[j], previous[j+1], edge[j+1], color);
        }
      }
      previous = edge;
    }
  }
});

const bubble = makeMesh(m => {
  const point = (i, r) => [Math.cos(i * Math.PI / 12) * r, Math.sin(i * Math.PI / 12) * r, 0];
  for (let i = 0; i < 24; i++) {
    const tint = i >= 14 && i <= 18 ? '#c3ffff' : '#63c7d2';
    m.triangle(point(i, 10), point(i+1, 10), point(i, 8.8), tint);
    m.triangle(point(i, 8.8), point(i+1, 10), point(i+1, 8.8), tint);
  }
  m.oval(-3.5, -4, 1, 2.1, 1.4, 1, '#d9ffff', -.6, 4, 8);
});
const snowflakes = makeMesh(m => {
  for (let i = 0; i < 22; i++) {
    const x = (i * 71) % 192, y = (i * 113) % 208, r = 1 + i % 3 * .45;
    m.triangle([x-r,y,0], [x,y-r*1.4,0], [x+r,y,0], '#ffffff');
    m.triangle([x-r,y,0], [x+r,y,0], [x,y+r*1.4,0], '#ffffff');
  }
});

function citySkyline(towers, facade, roof) {
  return makeMesh(m => {
    for (const [x, width, height, lights] of towers) {
      m.box(x, -height, 0, width, height, 9, facade);
      m.box(x + 4, -height - 6, 1, width - 9, 6, 7, roof);
      if (lights === 'cyan') {
        m.box(x + width / 2, -height - 31, 2, 2, 25, 3, roof);
        m.box(x + width / 2, -height - 33, 3, 2, 3, 3, '#c964b7');
        for (let y = -height + 13; y < -height + 68; y += 14)
          m.box(x + 8, y, 9, width * 0.46, 4, 1, '#347e9b');
      } else if (lights === 'magenta') {
        m.box(x + 6, -31, 9, width - 17, 8, 2, '#a74799');
        m.box(x + 10, -height + 13, 9, 4, 4, 1, '#a77860');
      }
    }
  });
}

const cityLayers = [
  { mesh: citySkyline([[0, 39, 158], [38, 48, 179], [85, 31, 147], [114, 66, 165],
    [179, 35, 191], [213, 46, 153], [260, 49, 182], [312, 41, 154]], '#393462', '#443c6b'),
  depth: -620, period: 354, scroll: 0.07 },
  { mesh: citySkyline([[4, 44, 116], [52, 56, 176, 'cyan'], [110, 42, 129], [156, 69, 121],
    [227, 31, 150], [265, 62, 108], [330, 40, 140], [372, 50, 122]], '#252746', '#32385e'),
  depth: -340, period: 426, scroll: 0.15 },
  { mesh: citySkyline([[12, 61, 91, 'magenta'], [75, 38, 110], [117, 50, 79], [170, 70, 105, 'magenta'],
    [244, 44, 87], [290, 59, 69, 'magenta'], [354, 46, 93]], '#241d3b', '#35294b'),
  depth: -105, period: 410, scroll: 0.25 },
];

const roadside = makeMesh(m => {
  m.box(0, 0, 0, 188, 2, 2, '#414263');
  m.box(42, -6, 0, 19, 6, 4, '#282943');
  m.box(46, -4, 4, 11, 2, 1, '#36b5bb');
  m.box(137, -6, 0, 16, 6, 4, '#30263f');
  m.box(140, -4, 4, 10, 2, 1, '#c35abc');
  m.box(35, 8, 0, 34, 2, 2, '#26515f');
  m.box(44, 14, 0, 13, 2, 2, '#223741');
  m.box(126, 11, 0, 31, 2, 2, '#512f58');
  m.box(136, 17, 0, 12, 2, 2, '#3a263f');
});

const airTaxi = makeMesh(m => {
  m.box(-16, -2, -3, 31, 8, 8, '#303454');
  m.wedge([14, -2, -3], [22, 3, 1], [14, 6, 5], [14, -2, 5], '#3d466d');
  m.box(-11, -8, -2, 19, 6, 6, '#414b72');
  m.triangle([4, -7, 4.5], [11, -2, 4.5], [2, -2, 4.5], '#53b6c3');
  m.box(-15, -1, 5, 3, 2, 1, '#e2ac64');
  m.box(-9, 6, -1, 17, 2, 5, '#b75dd3');
});
const transitShuttle = makeMesh(m => {
  m.box(-19, -7, -3, 36, 13, 8, '#343353');
  m.wedge([16, -7, -3], [22, 1, 1], [16, 6, 5], [16, -7, 5], '#4a4a72');
  for (let x = -14; x < 10; x += 7) m.box(x, -4, 5, 4, 3, 1, '#c99961');
  m.box(12, -4, 5, 4, 3, 1, '#578eaa');
  m.box(-10, 6, -1, 22, 2, 5, '#8864bd');
});
const hovercar = makeMesh(m => {
  m.box(-13, -2, -2, 27, 7, 6, '#414466');
  m.box(-6, -6, -1, 12, 4, 4, '#4f597f');
  m.box(11, -2, 4, 4, 2, 1, '#6faff4');
  m.box(-7, 5, 0, 13, 2, 4, '#8461b7');
});
const cityTraffic = [
  { mesh: airTaxi, position: 0.20, height: 143, depth: -162, scale: 0.94, speed: 20 },
  { mesh: transitShuttle, position: 0.62, height: 80, depth: -257, scale: 0.72, speed: -13 },
  { mesh: hovercar, position: 0.88, height: 188, depth: -310, scale: 0.62, speed: 9 },
];

const building = makeMesh(m => {
  m.box(-30, 0, -12, 60, 1, 21, '#2e2b45');
  m.box(-30, 0, 9, 6, 1, 2, '#423b59');
  m.box(19, 0, 9, 11, 1, 2, '#211f36');
});
const towerPanels = makeMesh(m => {
  m.box(-16, 1, 9, 23, 9, 1, '#3e3b54');
  m.box(-13, 3, 10, 7, 4, 1, '#c6925f');
  m.box(-4, 3, 10, 7, 4, 1, '#986954');
  m.box(21, 15, 11, 3, 20, 1, '#c25aa9');
  m.box(-16, 34, 9, 14, 5, 1, '#4a465f');
});
const parapet = makeMesh(m => m.box(-32, 0, -13, 64, 1, 26, '#43e6ef'));

export function drawCityPipe(scene, x, top, bottom, scale, floor) {
  for (const [start, end] of [[-24, top], [bottom, floor+20]]) {
    scene.add(building, x, start, 0, scale, end-start);
    for (let y = start + 14; y + 39 < end - 5; y += 66) scene.add(towerPanels, x, y, 0, scale);
  }
  scene.add(parapet, x, top-5, 0, scale, 5);
  scene.add(parapet, x, bottom, 0, scale, 5);
}

export function drawThemeHorizon(scene, width, camera, floor) {
  if (scene.theme === 'winter') {
    for (let x = -120 - wrap(camera * .08, 335); x < width + 112; x += 335) {
      scene.add(peak, x, floor-12, -510, 1.25, 1.2);
      scene.add(peak, x+145, floor-12, -490, 1, .82);
    }
  } else if (scene.theme === 'cityscape') {
    for (const { mesh, depth, period, scroll } of cityLayers) {
      for (let x = -wrap(camera * scroll, period); x < width; x += period)
        scene.add(mesh, x, floor + 5 - depth * DEPTH_Y, depth);
    }
  }
}

export function drawRoadside(scene, width, camera, floor) {
  for (let x = -wrap(camera * .57, 188); x < width; x += 188)
    scene.add(roadside, x, floor - 4, 24);
}

export function drawThemeAtmosphere(scene, width, time) {
  if (scene.theme === 'underwater') {
    const z = -135;
    for (let i = 0; i < Math.ceil(width / 100) + 1; i++) {
      const size = .55 + (i % 4) * .36;
      const x = i * 100 + Math.sin(time * .7 + i) * 9;
      const y = 525 - wrap(i * 137 + time * (11 + i % 4 * 3), 555);
      scene.add(bubble, x, y - z * DEPTH_Y, z, size, size, size, 0, .72);
    }
  } else if (scene.theme === 'winter') {
    for (let x = -192 + wrap(time * 7, 192); x < width; x += 192)
      for (let y = -208 + wrap(time * 24, 208); y < 550; y += 208)
        scene.add(snowflakes, x, y, -95, 1, 1, 1, 0, .8);
  } else if (scene.theme === 'cityscape') {
    const margin = 32;
    for (const { mesh, position, height, depth, scale, speed } of cityTraffic) {
      const x = wrap(width * position + margin + time * speed, width + 2 * margin) - margin;
      const y = height + 2 * Math.sin(time * 0.9 + position * 8) - depth * DEPTH_Y;
      scene.add(mesh, x, y, depth, Math.sign(speed) * scale, scale, scale);
    }
  }
}
