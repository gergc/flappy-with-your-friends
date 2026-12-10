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

const skyline = makeMesh(m => {
  for (const [x, w, h] of [[0,34,80],[39,52,144],[96,32,104],[132,43,120],[183,43,64]]) {
    m.box(x, -h, 0, w, h, 10, '#77a3bb');
    m.box(x + 4, -h - 4, 0, w - 8, 4, 8, '#9abac8');
    for (let col = 5; col < w - 4; col += 10)
      m.box(x + col, -h + 8, 11, 4, h - 12, 1, '#a5ced9');
  }
});
const roadside = makeMesh(m => {
  m.box(-2, -48, 0, 4, 49, 4, '#856753');
  m.box(-8, -45, 0, 16, 3, 5, '#86694e');
  for (const start of [-5, 5]) {
    for (let i = 0; i < 8; i++) {
      const x = start + i * 14, y = -44 + 7 * Math.sin(i * Math.PI / 8);
      const y2 = -44 + 7 * Math.sin((i + 1) * Math.PI / 8);
      m.triangle([x,y,1],[x+14,y2,1],[x,y+1,1], '#445762');
      m.triangle([x,y+1,1],[x+14,y2,1],[x+14,y2+1,1], '#445762');
    }
  }
});
const billboard = makeMesh(m => {
  for (const x of [-16, 16]) m.box(x, -42, 0, 4, 43, 4, '#675d54');
  m.box(-30, -65, 0, 60, 29, 5, '#465d6a');
  m.box(-28, -63, 5, 56, 25, 1, '#b5e1d7');
  m.oval(-7, -51, 7, 9, 6, 1, '#ffcb52');
  m.oval(-3, -53, 8, 1.5, 1.5, 1, '#344b5d');
  m.triangle([0,-51,8], [5,-50,8], [0,-48,8], '#ec8457');
  m.box(14, -50, 7, 7, 11, 2, '#4da778');
  m.box(13, -50, 8, 9, 3, 2, '#82c797');
});
const plane = makeMesh(m => {
  m.oval(0, 0, 0, 22, 3.4, 3.5, '#fcfbeb');
  m.wedge([-19, 0, 0], [-20, -10, 0], [-13, -6, 0], [-11, 1, 1], '#3979a2');
  m.wedge([4, 0, 3], [-11, 9, 3], [-5, 1, 2], [1, -1, 4], '#c1e6ef');
  m.oval(14, -1.5, 2.3, 3, 1, 1.3, '#3b7290');
});

const building = makeMesh(m => {
  m.box(-30, 0, -12, 60, 1, 21, '#8a9da6');
  m.box(21, 0, 9, 9, 1, 2, '#687b87');
});
const windows = makeMesh(m => {
  for (const x of [-21, -7, 7]) {
    m.box(x, 0, 10, 8, 10, 2, '#507487');
    m.box(x+1, 1, 12, 6, 7, .5, '#a9dbed');
  }
});
const parapet = makeMesh(m => m.box(-32, 0, -13, 64, 1, 26, '#c1cbd0'));

export function drawCityPipe(scene, x, top, bottom, scale, floor) {
  for (const [start, end] of [[-24, top], [bottom, floor+20]]) {
    scene.add(building, x, start, 0, scale, end-start);
    for (let y = start + 9; y + 11 < end - 5; y += 22) scene.add(windows, x, y, 0, scale);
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
    for (let x = -wrap(camera * .09, 248); x < width; x += 248)
      scene.add(skyline, x, floor+5, -445);
  }
}

export function drawRoadside(scene, width, camera, floor) {
  for (let x = -112 - wrap(camera * .29, 112); x < width + 8; x += 112)
    scene.add(roadside, x, floor, -12);
  for (let x = 240 - wrap(camera * .23, 710); x < width + 35; x += 710)
    scene.add(billboard, x, floor, -28);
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
    for (let i = 0; i < 3; i++) {
      const x = wrap(width * (.16 + i * .35) + time * (10 + i * 3), width + 64) - 32;
      scene.add(plane, x, 104 + i * 62, -170, .7 + i * .12, .7 + i * .12);
    }
  }
}
