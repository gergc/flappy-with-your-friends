import { BIRD_R, GROUND, H, PHASE, PIPE_W, TICK, W, clampBirdAngle } from './sim.js';
import { birdModel, pinwheelHub, pinwheelRotor, wingBeat } from './birds.js';
import { DEPTH_Y, bakeMeshSprite, makeMesh } from './mesh.js';

import { snowPine, kelp, drawThemeHorizon, drawRoadside, drawThemeAtmosphere, drawCityPipe } from './theme-scenery.js';

// Particle geometry is shared across birds and frames in both rendering backends.
const trails = [
  [256, 'spark', ['#fff2aa', '#ffba48']],
  [16384, 'ember', ['#ff713a', '#ffd050']],
  [32768, 'bubble', ['#74e4ef', '#a3bcff']],
  [131072, 'petal', ['#ff97b1', '#ffcfdf']],
  [262144, 'pulse', ['#5af9ff', '#ff69db']],
  [1 << 23, 'planes', ['#fff6dc', '#e4f5ff']],
].map(([flag, shape, colors]) => ({ flag, shape, meshes: colors.map(color => makeMesh(m => {
  if (shape === 'planes') {
    const nose = [-7, 0, 0], fold = [3, 1.4, 0];
    m.triangle(nose, fold, [5, -2.5, 3.5], color);
    m.triangle(nose, [5, -3, -3.5], fold, '#adc9dc');
    m.triangle(nose, [3, 2.8, 0], fold, '#718fa6');
  } else if (shape === 'pulse') {
    m.box(-2,-2,0,4,4,2,color);
  } else if (shape === 'spark') {
    m.oval(0,0,0,4,1,1,color);
    m.oval(0,0,0,1,4,1,color);
  } else if (shape === 'bubble') {
    m.oval(0,0,0,3,3,2,color);
    m.oval(-1,-1,2,1,.7,.5,'#f6ffff');
  } else {
    m.oval(0,0,0,4,2,1.5,color);
  }
})) }));
const trailMeshes = new Set(trails.flatMap(trail => trail.meshes));
const AURORA = 1 << 16, MORE_BIRDS = 1 << 24;
// Reuse one strip per animation phase in both WebGL and the sprite fallback.
const auroraFrames = Array.from({ length: 48 }, (_, frame) => makeMesh(m => {
  const phase = frame * Math.PI * 2 / 48;
  const colors = ['#64f2c9', '#849fff', '#f2a4ee'];
  const edge = (step, band) => {
    const t = step / 24;
    const gain = Math.max(0, (t - .12) / .88);
    const wave = 8 * gain * Math.sin(t * 8 - phase);
    const width = (1 - t) * (3 + Math.sin(t * Math.PI) * 4);
    return [-68 * t, wave + (band / 3 - .5) * width, 0];
  };
  for (let step = 0; step < 24; step++) {
    for (let band = 0; band < colors.length; band++) {
      const a = edge(step, band), b = edge(step, band + 1);
      const c = edge(step + 1, band + 1), d = edge(step + 1, band);
      m.triangle(a, b, c, colors[band]);
      m.triangle(a, c, d, colors[band]);
    }
  }
}));
for (const mesh of auroraFrames) trailMeshes.add(mesh);
const snowman = makeMesh(m => {
  m.oval(0,-7,0,10,8,9,'#e9f9ff');
  m.oval(0,-18,0,7,7,6,'#fbffff');
  m.oval(0,-13,2,7,2,6,'#c4394a');
  m.box(-5,-29,-3,10,7,7,'#263952');
  m.box(-8,-24,-4,16,2,9,'#263952');
  for (const x of [-2,3]) m.oval(x,-20,5,1,1,1,'#243349');
  m.wedge([0,-19,5],[2,-16,6],[0,-17,7],[8,-18,7],'#ef8c34');
});
const FLOOR = H - GROUND;
const RIM_HEIGHT = 19;
const TUBE_INSET = 12;
const TITLE_SKINS = ['cardinal', 'pigeon', 'albatross', 'default', 'quetzalcoatlus', 'robin'];
const TITLE_WING_SPEED = 0.55;
const TITLE_LIFT_SECONDS = 0.42;
const SUN_DEPTH = -350;
const SPRITE_VARIANTS = 12;
const PINE_BASE = 42;
const ROOT_INSET = 2;
const daylightFog = [0.75, 0.88, 0.85];
const cityFog = [0.25, 0.17, 0.40];
function skyMesh(top, bottom) {
  return new Float32Array([
    0, 0, 0, ...top, 1, 0, 0, ...top, 1, 1, 0, ...bottom,
    0, 0, 0, ...top, 1, 1, 0, ...bottom, 0, 1, 0, ...bottom,
  ]);
}
const skyColors = {
  winter: ['#8dbedb', '#f6faff'],
  underwater: ['#269fac', '#075476'],
  cityscape: ['#11132e', '#422472'],
  classic: ['#66adca', '#f2e8c2'],
  'golden-hour': ['#745186', '#ffc48d'],
  'night-flight': ['#142344', '#6876a7'],
};
const skies = Object.fromEntries(Object.entries(skyColors).map(([id, colors]) => [
  id, skyMesh(...colors.map(color => color.slice(1).match(/../g).map(channel => parseInt(channel, 16) / 255))),
]));
const sun = makeMesh(m => {
  m.oval(0, 0, 0, 29, 29, 13, '#ffb52d', 0, 10, 24);
  m.oval(-2, -3, 7, 26.5, 26, 11, '#ffdd49', 0, 10, 24);
});
const sunRays = makeMesh(m => {
  for (let i = 0; i < 12; i++) {
    const angle = i * Math.PI / 6;
    const dx = Math.cos(angle), dy = Math.sin(angle);
    const point = (radius, tangent, z) => [radius * dx - tangent * dy, radius * dy + tangent * dx, z];
    const long = i % 2 === 0;
    const halfWidth = long ? 6 : 4;
    m.wedge(point(34, -halfWidth, 0), point(34, halfWidth, 0),
      point(38, 0, 5), point(long ? 53 : 46, 0, 0), long ? '#ffc035' : '#ffe264');
  }
});
const cloud = makeMesh(m => {
  m.oval(-25, 4, 0, 29, 13, 13, '#eaf7f1');
  m.oval(27, 4, 0, 40, 13, 15, '#eff9f2');
  m.oval(0, -7, 1, 35, 22, 18, '#f7fcf2', -0.12);
});
const NEAR_HILL_DEPTH = 0.76;
const FAR_HILL_DEPTH = 0.8;
const hill = makeMesh(m => m.oval(0, 0, 0, 1, 1, NEAR_HILL_DEPTH, '#579b8a', 0, 12, 28));
const distantHill = makeMesh(m => m.oval(0, 0, 0, 1, 1, FAR_HILL_DEPTH, '#87baac', 0, 10, 24));
const RIDGES = [
  { mesh: distantHill, offset: 167, y: 551, z: -410, sx: 174, sy: 102, sz: 46, depth: FAR_HILL_DEPTH, treeSize: 0.26 },
  { mesh: hill, offset: 48, y: 566, z: -220, sx: 186, sy: 100, sz: 55, depth: NEAR_HILL_DEPTH, treeSize: 0.47 },
];
const RIDGE_TREES = [
  { x: -0.54, z: 0.55, size: 0.88 },
  { x: -0.12, z: 0.43, size: 1 },
  { x: 0.44, z: 0.61, size: 0.76 },
];
const pine = makeMesh(m => {
  for (let i = 0; i < 3; i++) {
    const y = i * 12;
    m.cylinder(12 + i * 4, 9 + i * 2, i === 0 ? '#608f71' : '#4b866c', 16,
      { y: y - 24, height: 33, top: 0.07 });
  }
  m.box(-2, 30, -2, 4, PINE_BASE - 30, 5, '#8c775e');
});
function groundMesh(surface, edge, base) {
  return makeMesh(m => {
    m.box(0, 0, -12, 1, 16, 30, surface);
    m.box(0, 16, -12, 1, 7, 30, edge);
    m.box(0, 23, -12, 1, 83, 30, base);
  });
}
const terrain = groundMesh('#78af63', '#497d62', '#ddbb86');
const stone = makeMesh(m => m.oval(0, 0, 0, 7, 2.5, 1.5, '#b39376', 0.16, 3, 6));
const tube = makeMesh(m => m.cylinder(30, 18, '#47ac83'));
const rim = makeMesh(m => m.cylinder(33, 21, '#7bc792'));
const band = makeMesh(m => m.cylinder(31, 19, '#2b806b'));
// Cylinder radius, depth, aqua tint strength, and edge reflection strength.
const glassMaterials = new Map([
  [tube, [30, 18, 0.24, 0.31]],
  [rim, [33, 21, 0.44, 0.59]],
  [band, [31, 19, 0.44, 0.59]],
]);
const noGlass = [0, 0, 0, 0];
const moon = makeMesh(m => {
  m.oval(0, 0, 0, 24, 24, 10, '#dceaff', 0, 10, 24);
  m.oval(-7, -7, 9, 4.8, 3.5, 1, '#acbfe4');
  m.oval(6, 4, 9, 5, 5, 1, '#b8cdea');
});
const star = makeMesh(m => m.oval(0, 0, 0, 1.5, 1.5, 1, '#dde9ff', 0, 4, 7));
const stars = [[.08, 65], [.17, 135], [.31, 44], [.46, 90], [.60, 27], [.69, 130], [.86, 34], [.95, 110]];
const scenery = [hill, distantHill, pine, terrain, stone, cloud];
const pipeMeshes = [tube, rim, band];

function tint(mesh, channels) {
  const tinted = new Float32Array(mesh);
  for (let i = 0; i < tinted.length; i += 6) {
    for (let channel = 0; channel < 3; channel++)
      tinted[i + 3 + channel] = Math.min(1, mesh[i + 3 + channel] * channels[channel]);
  }
  return tinted;
}

function themedMeshes(landscapeTint, pipeTint) {
  return new Map([
    ...scenery.map(mesh => [mesh, tint(mesh, landscapeTint)]),
    ...pipeMeshes.map(mesh => [mesh, tint(mesh, pipeTint)]),
  ]);
}
const worldThemes = {
  winter: new Map([
    [stone, tint(stone, [1.12, 1.55, 1.85])], [pine, snowPine], [terrain, groundMesh('#f4fdff', '#accddf', '#8baebc')],
    [hill, tint(hill, [2.45, 1.62, 1.83])], [distantHill, tint(distantHill, [1.65, 1.33, 1.48])],
    [tube, makeMesh(m => m.cylinder(30, 18, '#78bace'))], [rim, makeMesh(m => m.cylinder(33, 21, '#e5f7fc'))],
  ]),
  underwater: new Map([
    [pine, kelp], [terrain, groundMesh('#709a90', '#438782', '#52797c')],
    [hill, tint(hill, [.21, .62, .87])], [distantHill, tint(distantHill, [.22, .71, .89])],
    [tube, makeMesh(m => m.cylinder(30, 18, '#29b8c3'))], [rim, makeMesh(m => m.cylinder(33, 21, '#7cdddb'))],
    [band, makeMesh(m => m.cylinder(31, 19, '#268d98'))], [stone, tint(stone, [.62, 1.1, 1.15])],
  ]),
  cityscape: new Map([[terrain, groundMesh('#252639', '#171a2c', '#101427')]]),
  'golden-hour': themedMeshes([1.25, 0.74, 0.75], [1.65, 0.88, 0.48]),
  'night-flight': themedMeshes([0.54, 0.61, 0.86], [0.76, 1.05, 1.24]),
};

function makeTitleClouds() {
  const count = 5 + Math.floor(Math.random() * 6);
  // Spread the starting positions across the sky. Each cloud keeps its own
  // height, speed and direction as it drifts across the title screen.
  const clouds = Array.from({ length: count }, (_, i) => ({
    position: (i + 0.25 + Math.random() * 0.5) / count,
    y: 64 + Math.random() * 172,
    size: 0.5 + Math.random() * 0.36,
    speed: (4 + Math.random() * 8) * (Math.random() < 0.5 ? -1 : 1),
  }));
  if (clouds.every(c => Math.sign(c.speed) === Math.sign(clouds[0].speed)))
    clouds[Math.floor(Math.random() * count)].speed *= -1;
  return clouds;
}

function wrap(value, size) {
  return ((value % size) + size) % size;
}

function shader(gl, type, source) {
  const id = gl.createShader(type);
  gl.shaderSource(id, source);
  gl.compileShader(id);
  if (!gl.getShaderParameter(id, gl.COMPILE_STATUS)) throw new Error(gl.getShaderInfoLog(id));
  return id;
}

function createProgram(gl) {
  const vertex = shader(gl, gl.VERTEX_SHADER, `
    attribute vec3 a_point;
    attribute vec3 a_color;
    uniform vec3 u_origin;
    uniform vec3 u_size;
    uniform vec2 u_roll;
    uniform vec2 u_view;
    uniform vec3 u_fogColor;
    varying mediump vec3 v_color;
    varying mediump vec3 v_pipePoint;
    void main() {
      v_pipePoint = a_point;
      vec3 p = a_point * u_size;
      p.xy = vec2(p.x * u_roll.x - p.y * u_roll.y, p.x * u_roll.y + p.y * u_roll.x);
      p += u_origin;
      float y = p.y + p.z * ${DEPTH_Y};
      gl_Position = vec4(2.0 * p.x / u_view.x - 1.0, 1.0 - 2.0 * y / u_view.y,
        (p.y * 0.09 - p.z) / 1900.0, 1.0);
      float fog = clamp((-p.z - 20.0) / 790.0, 0.0, 0.75) * 0.45;
      if (u_origin.z < -1100.0) fog = 0.0;
      v_color = mix(a_color, u_fogColor, fog);
    }
  `);
  const fragment = shader(gl, gl.FRAGMENT_SHADER, `
    #ifdef GL_FRAGMENT_PRECISION_HIGH
      precision highp float;
    #else
      precision mediump float;
    #endif
    uniform float u_alpha;
    uniform vec4 u_glass;
    uniform vec4 u_backdropScale;
    uniform sampler2D u_backdrop;
    varying mediump vec3 v_color;
    varying mediump vec3 v_pipePoint;

    float reflection(float position, float center, float width) {
      float distance = (position - center) / width;
      return exp(-distance * distance);
    }

    void main() {
      if (u_glass.x == 0.0) {
        gl_FragColor = vec4(v_color, u_alpha);
        return;
      }

      float across = v_pipePoint.x / u_glass.x;
      float cap = step(v_pipePoint.y, 0.0001) + step(0.9999, v_pipePoint.y);
      float radius = length(vec2(across, v_pipePoint.z / u_glass.y));
      float edge = mix(abs(across), radius, cap);
      float rimLight = reflection(edge, 0.91, 0.055);
      float shine = (reflection(across, -0.52, 0.075) * 0.63
        + reflection(across, -0.43, 0.23) * 0.09
        + reflection(across, 0.77, 0.11) * 0.22) * (1.0 - cap);

      // Sample the water behind the pipe, bending it more toward the curved edges.
      vec2 offset = vec2(-across * (5.0 + abs(across) * 10.0), v_pipePoint.z * 0.19);
      vec2 samplePoint = gl_FragCoord.xy * u_backdropScale.xy + offset * u_backdropScale.zw;
      vec3 water = texture2D(u_backdrop, samplePoint).rgb;
      vec3 color = mix(water * vec3(0.83, 1.01, 1.02), vec3(0.17, 0.76, 0.79), u_glass.z);
      color = mix(color, vec3(0.045, 0.35, 0.42), cap * (1.0 - rimLight) * 0.28);
      color = mix(color, vec3(0.81, 1.0, 0.99), shine);
      color = mix(color, vec3(0.81, 1.0, 0.99), rimLight * u_glass.w);
      color = mix(color, vec3(0.05, 0.43, 0.50), smoothstep(0.97, 1.0, edge) * 0.44);
      gl_FragColor = vec4(color, 1.0);
    }
  `);
  const program = gl.createProgram();
  gl.attachShader(program, vertex);
  gl.attachShader(program, fragment);
  gl.linkProgram(program);
  gl.deleteShader(vertex);
  gl.deleteShader(fragment);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program));
  return program;
}

function finishGlassSprite({ sprite }, tint) {
  const ctx = sprite.getContext('2d');
  const gradient = ctx.createLinearGradient(1, 0, sprite.width - 1, 0);
  const pane = `rgba(43, 194, 201, ${tint})`;
  gradient.addColorStop(0, 'rgba(38, 141, 152, 0.75)');
  gradient.addColorStop(0.06, 'rgba(188, 250, 249, 0.52)');
  gradient.addColorStop(0.16, pane);
  gradient.addColorStop(0.24, 'rgba(205, 255, 252, 0.77)');
  gradient.addColorStop(0.34, pane);
  gradient.addColorStop(0.84, pane);
  gradient.addColorStop(0.95, 'rgba(188, 250, 249, 0.56)');
  gradient.addColorStop(1, 'rgba(38, 141, 152, 0.75)');
  ctx.save();
  ctx.globalCompositeOperation = 'source-in';
  ctx.fillStyle = gradient;
  ctx.fillRect(0, 0, sprite.width, sprite.height);
  ctx.restore();
}

export class WorldRenderer {
  constructor(canvas, { transparent = false } = {}) {
    this.canvas = canvas;
    this.transparent = transparent;
    this.revision = 0;
    this.theme = 'classic';
    this.objects = [];
    this.titleClouds = transparent ? makeTitleClouds() : [];
    this.gl = canvas.getContext('webgl', { alpha: transparent, depth: true, antialias: true });
    this.sprites = new Map();
    if (!this.gl) {
      this.fallback = canvas.getContext('2d');
      return;
    }
    canvas.addEventListener('webglcontextlost', event => event.preventDefault());
    canvas.addEventListener('webglcontextrestored', () => this.init());
    this.init();
  }

  init() {
    const gl = this.gl;
    this.revision++;
    this.program = createProgram(gl);
    this.buffers = new Map();
    this.point = gl.getAttribLocation(this.program, 'a_point');
    this.color = gl.getAttribLocation(this.program, 'a_color');
    this.uniform = {};
    for (const field of ['origin', 'size', 'roll', 'view', 'alpha', 'fogColor', 'glass', 'backdropScale'])
      this.uniform[field] = gl.getUniformLocation(this.program, 'u_' + field);
    const format = this.transparent ? gl.RGBA : gl.RGB;
    this.backdrop = { texture: gl.createTexture(), format, width: 1, height: 1 };
    gl.bindTexture(gl.TEXTURE_2D, this.backdrop.texture);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    gl.texImage2D(gl.TEXTURE_2D, 0, format, 1, 1, 0, format, gl.UNSIGNED_BYTE, null);
    gl.enable(gl.DEPTH_TEST);
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
    if (this.transparent) gl.clearColor(0, 0, 0, 0);
    else gl.clearColor(0.63, 0.79, 0.82, 1);
  }

  add(mesh, x, y, z, sx = 1, sy = 1, sz = 1, angle = 0, alpha = 1) {
    const glass = this.theme === 'underwater' ? glassMaterials.get(mesh) : undefined;
    this.objects.push({ mesh: worldThemes[this.theme]?.get(mesh) ?? mesh, x, y, z, sx, sy, sz, angle, alpha, glass });
  }

  get usesSunAndClouds() {
    return this.theme !== 'underwater' && this.theme !== 'cityscape';
  }

  addSun(width, time, horizontal = 0.76, screenY = 90) {
    const x = Math.min(width * horizontal, Math.max(width / 2, width - 60));
    const y = screenY - SUN_DEPTH * DEPTH_Y;
    if (this.theme === 'night-flight') {
      for (const [position, height] of stars)
        this.add(star, width * position, height + 450 * DEPTH_Y, -450);
      this.add(moon, x, y, SUN_DEPTH);
      return;
    }
    const scale = 1 + Math.sin(time * 2.3) * 0.075;
    this.add(sunRays, x, y + 6 * DEPTH_Y, SUN_DEPTH - 6, scale, scale, 1, time * 0.24);
    this.add(sun, x, y, SUN_DEPTH);
  }

  plantPine(x, surfaceY, z, size, width) {
    if (x + 20 * size < 0 || x - 20 * size > width) return;
    this.add(pine, x, surfaceY + ROOT_INSET - PINE_BASE * size, z, size, size, size);
  }

  addRidge(x, ridge, mirror, width) {
    const { mesh, y, z, sx, sy, sz, depth, treeSize } = ridge;
    this.add(mesh, x, y, z, sx, sy, sz);
    for (const tree of RIDGE_TREES) {
      // The front slope is an ellipsoid. Sample its surface where the tree
      // stands and tuck the trunk just into it.
      const surfaceY = y - sy * Math.sqrt(1 - tree.x ** 2 - tree.z ** 2);
      this.plantPine(x + tree.x * mirror * sx, surfaceY, z + tree.z * sz * depth, treeSize * tree.size, width);
    }
  }

  landscape(width, cameraX) {
    this.objects.length = 0;
    // The sky plane has a depth of its own. Offset its ground-space y so
    // it fills the viewport under the same side-on projection as the meshes.
    this.add(skies[this.theme] ?? skies.classic, 0, 1250 * DEPTH_Y, -1250, width, H);
    drawThemeHorizon(this, width, cameraX, FLOOR);
    if (this.theme === 'cityscape') drawRoadside(this, width, cameraX, FLOOR);
    else {
      const tile = 285;
      const hillScroll = cameraX * 0.14;
      let tileIndex = Math.floor(hillScroll / tile);
      for (let x = -270 - wrap(hillScroll, tile); x < width + 240; x += tile, tileIndex++) {
        const mirror = tileIndex % 2 === 0 ? 1 : -1;
        for (const ridge of RIDGES) this.addRidge(x + ridge.offset, ridge, mirror, width);
      }
      for (let x = -130 - wrap(cameraX * 0.29, 152); x < width + 45; x += 152) {
        this.plantPine(x, FLOOR, -9, 0.76, width);
        this.plantPine(x + 39, FLOOR, -5, 0.64, width);
        this.plantPine(x + 104, FLOOR, -11, 0.93, width);
      }
      if (this.theme === 'winter') {
        for (let x = 85 - wrap(cameraX * 0.29, 456); x < width + 15; x += 456)
          this.add(snowman, x, FLOOR, -4, .92, .92, .92);
      }
      for (let x = -wrap(cameraX, 54); x < width + 12; x += 54) {
        this.add(stone, x, 562, 19);
        this.add(stone, x + 30, 582, 19, 0.68, 0.75);
      }
    }
    this.add(terrain, -1, FLOOR, 0, width + 2);
  }

  drawMenuBackdrop(width, time, theme) {
    this.theme = theme;
    this.landscape(width, time * 19);
    this.paint(width);
  }

  drawMenuForeground(width, time, animate = true, theme = 'classic') {
    this.theme = theme;
    this.objects.length = 0;
    drawThemeAtmosphere(this, width, time);
    if (this.usesSunAndClouds) {
      this.addSun(width, time, 0.87);
      const cloudDepth = -188;
      for (const { position, y, size, speed } of this.titleClouds) {
        const x = wrap(width * position + time * speed, width);
        const height = y - cloudDepth * DEPTH_Y;
        this.add(cloud, x, height, cloudDepth, size, size * 0.82, size);
        // Draw the clipped remainder on the opposite edge so wrapping doesn't pop.
        if (x < 54 * size) this.add(cloud, x + width, height, cloudDepth, size, size * 0.82, size);
        if (x + 67 * size > width) this.add(cloud, x - width, height, cloudDepth, size, size * 0.82, size);
      }
    }
    const path = width + 104;
    for (let i = 0; i < TITLE_SKINS.length; i++) {
      const x = ((time * (36 + i * 5) + i * path / TITLE_SKINS.length) % path) - 52;
      const size = i % 2 ? 0.72 : 1.04;
      const period = 1.08 + (i % 3) * 0.16;
      const cycle = (time + i * 0.41) % period;
      const lifting = cycle < TITLE_LIFT_SECONDS;
      const progress = lifting ? cycle / TITLE_LIFT_SECONDS
        : (cycle - TITLE_LIFT_SECONDS) / (period - TITLE_LIFT_SECONDS);
      const easing = (1 - Math.cos(progress * Math.PI)) / 2;
      const lift = 13 * (lifting ? easing : 1 - easing);
      const y = 112 + (i % 3) * 118 - lift;
      const pitch = (lifting ? -0.15 : 0.1) * Math.sin(progress * Math.PI);
      const wing = animate ? wingBeat(cycle * TICK * TITLE_WING_SPEED, 0) : 0;
      this.add(birdModel(TITLE_SKINS[i], false, wing), x, y, -16 + i * 3, size, size, size, pitch);
    }
    this.paint(width);
  }

  addPipe(x, top, bottom, scale) {
    if (this.theme === 'cityscape') {
      drawCityPipe(this, x, top, bottom, scale, FLOOR);
      return;
    }
    // End each tube inside its rim so the two end caps never overlap.
    this.add(tube, x, -25, 0, scale, top + 25 - TUBE_INSET);
    this.add(rim, x, top - RIM_HEIGHT, 0, scale, RIM_HEIGHT);
    this.add(band, x, top - 22, 0, scale, 4);
    this.add(tube, x, bottom + TUBE_INSET, 0, scale, FLOOR - bottom + 21 - TUBE_INSET);
    this.add(rim, x, bottom, 0, scale, RIM_HEIGHT);
    this.add(band, x, bottom + 18, 0, scale, 4);
  }

  addBird(skin, admin, wing, flags, x, y, z, scale, angle, time) {
    if (flags & (AURORA | MORE_BIRDS)) {
      // Rotate the attachment with the body, independent of the flapping wings.
      const tailX = x + scale * (-12 * Math.cos(angle) - 4 * Math.sin(angle));
      const tailY = y + scale * (-12 * Math.sin(angle) + 4 * Math.cos(angle));
      if (flags & AURORA) {
        const frame = Math.floor(time * 32) % auroraFrames.length;
        this.add(auroraFrames[frame], tailX, tailY, z - scale, scale, scale, scale, angle);
      } else {
        for (let i = 0; i < 3; i++) {
          const age = (time * .72 + i / 3) % 1;
          const size = scale * .42 * Math.min(1, age * 9) * (1 - age ** 2);
          if (!size) continue;
          const pitch = .28 - age * .45;
          this.addBirdModel(skin, admin, wing, flags, tailX - 78 * age * scale,
            tailY + (24 * age * age + 4 * Math.sin(age * Math.PI * 2)) * scale, z - 2 * scale,
            size, pitch, time);
        }
      }
    } else {
      this.addTrail(flags, x, y, z, scale, time);
    }
    this.addBirdModel(skin, admin, wing, flags, x, y, z, scale, angle, time);
  }

  addBirdModel(skin, admin, wing, flags, x, y, z, scale, angle, time) {
    const mesh = birdModel(skin, admin, wing, flags);
    this.add(mesh, x, y, z, scale, scale, scale, angle);
    const hub = pinwheelHub(mesh);
    if (!hub) return;
    const [hx, hy, hz] = hub;
    this.add(pinwheelRotor, x + scale * (hx * Math.cos(angle) - hy * Math.sin(angle)),
      y + scale * (hx * Math.sin(angle) + hy * Math.cos(angle)), z + hz * scale,
      scale, scale, scale, angle + time * 7);
  }

  addTrail(flags, x, y, z, scale, time) {
    const trail = trails.find(effect => flags & effect.flag);
    if (!trail) return;
    const count = trail.shape === 'planes' ? 5 : 9;
    for (let i = 0; i < count; i++) {
      const age = (time * .9 + i / count) % 1;
      const phase = age * 7 + time * 2;
      if (trail.shape === 'planes') {
        const bank = Math.sin(age * Math.PI * 2 + i);
        const size = scale * (1 - age * .55);
        this.add(trail.meshes[i % trail.meshes.length], x - (20 + age * 68) * scale,
          y + (28 * age * age + bank * age * 7) * scale, z - 2, size, size, size,
          -.65 * age + bank * .14, 1 - age * .8);
        continue;
      }
      let dy = Math.sin(phase + i) * age * 9;
      if (trail.shape === 'bubble' || trail.shape === 'ember') dy -= age * age * 15;
      if (trail.shape === 'petal') dy += age * age * 14;
      if (trail.shape === 'pulse') dy = (i % 2 ? 1 : -1) * Math.sin(phase) * 7;
      const size = scale * (1 - .85 * age);
      this.add(trail.meshes[i % trail.meshes.length], x - (16 + age * 54) * scale,
        y + dy * scale, z - 2, size, size, size, phase, 1 - age * .75);
    }
  }

  drawPreview(skin, admin, accessories, theme, now) {
    this.theme = theme;
    const width = H * this.canvas.width / this.canvas.height;
    const seconds = now / 1000;
    this.landscape(width, seconds * 72);
    if (this.usesSunAndClouds) {
      this.addSun(width, seconds, 0.92, 95);
      const cloudX = wrap(width * 0.16 + 150 - seconds * 12, width + 300) - 150;
      this.add(cloud, cloudX, 170, -175, 2, 2, 2);
    }
    this.addPipe(width * .8, 200, 372, 1.25);
    const scale = Math.min(5, width / 160);
    drawThemeAtmosphere(this, width, now / 1000);
    const wing = wingBeat((now % 420) * TICK / 1000, 0);
    this.addBird(skin, admin, wing, accessories, width / 2, 288, 28, scale, -.10, seconds);
    this.paint(width);
  }

  game(sim, width, cameraX, skin, ghosts, { admin = false, accessories = 0, animateSun = true, wing = 0, theme = 'classic' } = {}) {
    this.theme = theme;
    const time = sim.timeSeconds();
    this.landscape(width, cameraX);
    // The bird's lane follows the right edge as the viewport widens.
    if (this.usesSunAndClouds) {
      this.addSun(width, animateSun ? time : 0, 1, 64);
      const cloudPath = width + 200;
      for (let i = 0; i < 4; i++) {
        const slide = (i * cloudPath / 4 + time * (7 + i)) % cloudPath;
        this.add(cloud, slide - 90, 138 + (i % 3) * 48, -175 - i * 14, 0.88 + i * 0.08, 0.72, 0.82);
      }
    }
    drawThemeAtmosphere(this, width, time);
    const shift = sim.distance - cameraX;
    const pipeWidth = sim.tuning.pipeWidth, pipeScale = pipeWidth / PIPE_W;
    for (const pipe of sim.pipes) {
      const x = pipe.X + shift + pipeWidth / 2, top = pipe.GapY, bottom = top + pipe.Gap;
      if (x + 34 * pipeScale < 0 || x - 34 * pipeScale > width) continue;
      this.addPipe(x, top, bottom, pipeScale);
    }

    if (!sim.hideBird) {
      const worldX = sim.renderX ?? sim.deathWorldX;
      const x = worldX == null ? width - (W - sim.birdX) : worldX - cameraX;
      const y = sim.renderY ?? sim.birdY;
      const visibleY = sim.multiplayer && sim.state === PHASE.Playing ? Math.max(-BIRD_R, Math.min(FLOOR - BIRD_R, y)) : y;
      this.addBird(skin, admin, wing, accessories, x, visibleY - 28 * DEPTH_Y, 28, 1, clampBirdAngle(sim.renderAngle ?? sim.birdAngle), time);
    }
    for (const ghost of ghosts) {
      // Rivals are solid birds, not translucent ghosts — and they sit well
      // behind the local bird (player z=28) so overlaps read as depth,
      // never as "am I in front of myself?" confusion.
      this.addBird(ghost.Skin, ghost.Admin, ghost.Wing, ghost.Accessories, ghost.ScreenX, ghost.Y - 12 * DEPTH_Y, 12, 1, ghost.Angle, time);
    }
    this.paint(width);
  }

  paint(width) {
    const gl = this.gl;
    if (!gl) {
      if (this.fallback) this.paintFallback(width);
      return;
    }
    if (gl.isContextLost()) return;
    gl.viewport(0, 0, this.canvas.width, this.canvas.height);
    gl.clear(gl.COLOR_BUFFER_BIT | gl.DEPTH_BUFFER_BIT);
    gl.useProgram(this.program);
    gl.enableVertexAttribArray(this.point);
    gl.enableVertexAttribArray(this.color);
    gl.uniform2f(this.uniform.view, width, H);
    gl.uniform3fv(this.uniform.fogColor, this.theme === 'cityscape' ? cityFog : daylightFog);
    let glass = noGlass;
    let copiedBackdrop = false;
    gl.uniform4fv(this.uniform.glass, glass);
    for (const item of this.objects) {
      const material = item.glass ?? noGlass;
      if (material !== glass) {
        glass = material;
        gl.uniform4fv(this.uniform.glass, glass);
      }
      if (item.glass && !copiedBackdrop) {
        gl.uniform4f(this.uniform.backdropScale, 1 / this.canvas.width, 1 / this.canvas.height, 1 / width, 1 / H);
        this.copyBackdrop();
        copiedBackdrop = true;
      }
      let buffer = this.buffers.get(item.mesh);
      if (!buffer) {
        buffer = gl.createBuffer();
        gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
        gl.bufferData(gl.ARRAY_BUFFER, item.mesh, gl.STATIC_DRAW);
        this.buffers.set(item.mesh, buffer);
      } else {
        gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
      }
      gl.vertexAttribPointer(this.point, 3, gl.FLOAT, false, 24, 0);
      gl.vertexAttribPointer(this.color, 3, gl.FLOAT, false, 24, 12);
      gl.uniform3f(this.uniform.origin, item.x, item.y, item.z);
      gl.uniform3f(this.uniform.size, item.sx, item.sy, item.sz);
      gl.uniform2f(this.uniform.roll, Math.cos(item.angle), Math.sin(item.angle));
      gl.uniform1f(this.uniform.alpha, item.alpha);
      gl.depthMask(item.alpha === 1);
      gl.drawArrays(gl.TRIANGLES, 0, item.mesh.length / 6);
    }
    gl.depthMask(true);
  }

  copyBackdrop() {
    const gl = this.gl;
    const { width, height } = this.canvas;
    const backdrop = this.backdrop;
    // Reuse the same scene for all the pipes and keep their normal depth testing.
    gl.bindTexture(gl.TEXTURE_2D, backdrop.texture);
    if (backdrop.width === width && backdrop.height === height) {
      gl.copyTexSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 0, 0, width, height);
    } else {
      gl.copyTexImage2D(gl.TEXTURE_2D, 0, backdrop.format, 0, 0, width, height, 0);
      backdrop.width = width;
      backdrop.height = height;
    }
  }

  paintSprite(ctx, item) {
    // Rays and banking birds can reuse an unscaled projection while they animate.
    // Pipes and scenery keep their separately scaled horizontal and depth axes.
    const animate = item.mesh === sunRays || item.angle !== 0 || trailMeshes.has(item.mesh);
    const sx = animate ? 1 : item.sx, sy = animate ? 1 : item.sy, sz = animate ? 1 : item.sz;
    const key = `${sx}/${sy}/${sz}`;
    let variants = this.sprites.get(item.mesh);
    if (!variants) {
      variants = new Map();
      this.sprites.set(item.mesh, variants);
    }
    if (!variants.has(key)) {
      const limit = item.mesh === terrain || item.mesh === worldThemes[this.theme]?.get(terrain) ? 2 : SPRITE_VARIANTS;
      if (variants.size >= limit) variants.delete(variants.keys().next().value);
      const baked = bakeMeshSprite(this.canvas.ownerDocument, item.mesh, sx, sy, sz);
      if (item.glass) finishGlassSprite(baked, item.glass[2]);
      variants.set(key, baked);
    }
    const { sprite, left, top, width, height } = variants.get(key);
    ctx.save();
    ctx.globalAlpha = item.alpha;
    ctx.translate(item.x, item.y + item.z * DEPTH_Y);
    if (animate) {
      ctx.rotate(item.angle);
      ctx.scale(item.sx, item.sy);
    }
    ctx.drawImage(sprite, left, top, width, height);
    ctx.restore();
  }

  paintFallback(width) {
    const ctx = this.fallback;
    ctx.setTransform(this.canvas.width / width, 0, 0, this.canvas.height / H, 0, 0);
    if (this.transparent) {
      ctx.clearRect(0, 0, width, H);
      for (const item of this.objects) this.paintSprite(ctx, item);
      return;
    }

    const gradient = ctx.createLinearGradient(0, 0, 0, H);
    const [top, bottom] = skyColors[this.theme] ?? skyColors.classic;
    gradient.addColorStop(0, top);
    gradient.addColorStop(1, bottom);
    ctx.fillStyle = gradient;
    ctx.fillRect(0, 0, width, H);
    for (const item of this.objects.slice(1).sort((a, b) => a.z - b.z)) this.paintSprite(ctx, item);
  }
}
