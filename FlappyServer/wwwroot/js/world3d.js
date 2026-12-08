import { BIRD_X, BIRD_R, GROUND, H, PHASE, PIPE_W, W, clampBirdAngle } from './sim.js';
import { birdModel } from './birds.js';
import { DEPTH_Y, makeMesh, paintMesh, projectMesh } from './mesh.js';

const FLOOR = H - GROUND;
const TITLE_SKINS = ['cardinal', 'pigeon', 'albatross', 'default', 'quetzalcoatlus', 'robin'];
const PORTRAIT_RADIUS = 40;
const SUN_DEPTH = -350;
const sky = new Float32Array([
  0, 0, 0, 0.40, 0.68, 0.79, 1, 0, 0, 0.40, 0.68, 0.79, 1, 1, 0, 0.95, 0.91, 0.76,
  0, 0, 0, 0.40, 0.68, 0.79, 1, 1, 0, 0.95, 0.91, 0.76, 0, 1, 0, 0.95, 0.91, 0.76,
]);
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
const hill = makeMesh(m => m.oval(0, 0, 0, 1, 1, 0.76, '#579b8a', 0, 5, 12));
const distantHill = makeMesh(m => m.oval(0, 0, 0, 1, 1, 0.8, '#87baac', 0, 5, 12));
const pine = makeMesh(m => {
  for (let i = 0; i < 3; i++) {
    const y = i * 12;
    m.wedge([-12 - 4 * i, y + 8, -7], [12 + 4 * i, y + 8, -7],
      [0, y + 9, 12 + 2 * i], [0, y - 24, 0], i === 0 ? '#608f71' : '#4b866c');
  }
  m.box(-2, 30, -2, 4, 12, 5, '#8c775e');
});
const terrain = makeMesh(m => {
  m.box(0, 0, -12, 1, 16, 30, '#78af63');
  m.box(0, 16, -12, 1, 7, 30, '#497d62');
  m.box(0, 23, -12, 1, 83, 30, '#ddbb86');
});
const stone = makeMesh(m => m.oval(0, 0, 0, 7, 2.5, 1.5, '#b39376', 0.16, 3, 6));
const tube = makeMesh(m => m.cylinder(30, 18, '#47ac83', 20));
const rim = makeMesh(m => m.cylinder(33, 21, '#7bc792', 20));
const band = makeMesh(m => m.cylinder(31, 19, '#2b806b', 20));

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
    varying vec3 v_color;
    void main() {
      vec3 p = a_point * u_size;
      p.xy = vec2(p.x * u_roll.x - p.y * u_roll.y, p.x * u_roll.y + p.y * u_roll.x);
      p += u_origin;
      float y = p.y + p.z * ${DEPTH_Y};
      gl_Position = vec4(2.0 * p.x / u_view.x - 1.0, 1.0 - 2.0 * y / u_view.y,
        (p.y * 0.09 - p.z) / 1900.0, 1.0);
      float fog = clamp((-p.z - 20.0) / 790.0, 0.0, 0.75) * 0.45;
      if (u_origin.z < -1100.0) fog = 0.0;
      v_color = mix(a_color, vec3(0.75, 0.88, 0.85), fog);
    }
  `);
  const fragment = shader(gl, gl.FRAGMENT_SHADER, `
    precision mediump float;
    uniform float u_alpha;
    varying vec3 v_color;
    void main() { gl_FragColor = vec4(v_color, u_alpha); }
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

export class WorldRenderer {
  constructor(canvas, { transparent = false } = {}) {
    this.canvas = canvas;
    this.transparent = transparent;
    this.revision = 0;
    this.objects = [];
    this.gl = canvas.getContext('webgl', { alpha: transparent, depth: true, antialias: true });
    this.projected = new Map();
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
    for (const field of ['origin', 'size', 'roll', 'view', 'alpha'])
      this.uniform[field] = gl.getUniformLocation(this.program, 'u_' + field);
    gl.enable(gl.DEPTH_TEST);
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
    if (this.transparent) gl.clearColor(0, 0, 0, 0);
    else gl.clearColor(0.63, 0.79, 0.82, 1);
  }

  add(mesh, x, y, z, sx = 1, sy = 1, sz = 1, angle = 0, alpha = 1) {
    this.objects.push({ mesh, x, y, z, sx, sy, sz, angle, alpha });
  }

  addSun(width, time, horizontal = 0.76) {
    const x = Math.min(width * horizontal, Math.max(width / 2, width - 60));
    const y = 90 - SUN_DEPTH * DEPTH_Y;
    const scale = 1 + Math.sin(time * 2.3) * 0.075;
    this.add(sunRays, x, y + 6 * DEPTH_Y, SUN_DEPTH - 6, scale, scale, 1, time * 0.24);
    this.add(sun, x, y, SUN_DEPTH);
  }

  landscape(width, cameraX, time, sunTime = null) {
    this.objects.length = 0;
    // The sky plane has a depth of its own. Offset its ground-space y so
    // it fills the viewport under the same side-on projection as the meshes.
    this.add(sky, 0, 1250 * DEPTH_Y, -1250, width, H);
    if (sunTime != null) this.addSun(width, sunTime);
    const tile = 285;
    const wrap = (n, size) => ((n % size) + size) % size;
    for (let x = -270 - wrap(cameraX * 0.14, tile); x < width + 240; x += tile) {
      this.add(distantHill, x + 167, 551, -410, 174, 102, 46);
      this.add(hill, x + 48, 566, -220, 186, 100, 55);
    }
    for (let x = -130 - wrap(cameraX * 0.29, 152); x < width + 45; x += 152) {
      this.add(pine, x, 488, -78, 0.77, 0.90, 0.85);
      this.add(pine, x + 36, 505, -54, 0.7, 0.7, 0.8);
      this.add(pine, x + 101, 481, -98, 0.92, 1.18, 1);
    }
    for (let i = 0; i < 4; i++) {
      const slide = wrap(i * (width + 200) / 4 + time * (7 + i), width + 200);
      this.add(cloud, slide - 90, 138 + (i % 3) * 48, -175 - i * 14, 0.88 + i * 0.08, 0.72, 0.82);
    }
    this.add(terrain, -1, FLOOR, 0, width + 2);
    for (let x = -wrap(cameraX, 54); x < width + 12; x += 54) {
      this.add(stone, x, 562, 19);
      this.add(stone, x + 30, 582, 19, 0.68, 0.75);
    }
  }

  drawMenuBackdrop(width, time) {
    this.landscape(width, time * 19, time);
    this.paint(width);
  }

  drawMenuForeground(width, time) {
    this.objects.length = 0;
    this.addSun(width, time, 0.87);
    const path = width + 104;
    for (let i = 0; i < TITLE_SKINS.length; i++) {
      const x = ((time * (36 + i * 5) + i * path / TITLE_SKINS.length) % path) - 52;
      const y = 112 + (i % 3) * 118 + Math.sin(time * 1.24 + i) * 12;
      const size = i % 2 ? 0.72 : 1.04;
      this.add(birdModel(TITLE_SKINS[i]), x, y, -16 + i * 3, size, size, size, Math.sin(time * 1.24 + i) * 0.18);
    }
    this.paint(width);
  }

  game(sim, width, cameraX, skin, ghosts, admin = false, animateSun = true) {
    const time = sim.timeSeconds();
    this.landscape(width, cameraX, time, animateSun ? time : 0);
    const shift = sim.distance - cameraX;
    for (const pipe of sim.pipes) {
      const x = pipe.X + shift + PIPE_W / 2, top = pipe.GapY, bottom = top + pipe.Gap;
      if (x + 34 < 0 || x - 34 > width) continue;
      this.add(tube, x, -25, 0, 1, top + 25);
      this.add(rim, x, top - 19, 0, 1, 19);
      this.add(band, x, top - 22, 0, 1, 4);
      this.add(tube, x, bottom, 0, 1, FLOOR - bottom + 21);
      this.add(rim, x, bottom, 0, 1, 19);
      this.add(band, x, bottom + 18, 0, 1, 4);
    }

    if (!sim.hideBird) {
      const worldX = sim.renderX ?? sim.deathWorldX;
      const x = worldX == null ? width - (W - BIRD_X) : worldX - cameraX;
      const y = sim.renderY ?? sim.birdY;
      const visibleY = sim.multiplayer && sim.state === PHASE.Playing ? Math.max(-BIRD_R, Math.min(FLOOR - BIRD_R, y)) : y;
      this.add(birdModel(skin, admin), x, visibleY - 28 * DEPTH_Y, 28, 1, 1, 1, clampBirdAngle(sim.renderAngle ?? sim.birdAngle));
    }
    for (const ghost of ghosts) {
      this.add(birdModel(ghost.Skin, ghost.Admin), ghost.ScreenX, ghost.Y - 25 * DEPTH_Y, 25, 1, 1, 1, ghost.Angle, 0.58);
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
    for (const item of this.objects) {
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

  paintSprite(ctx, item) {
    // Project each model once so the fallback can animate it without
    // drawing its triangles individually on every frame.
    const radius = item.mesh === sunRays ? 58 : PORTRAIT_RADIUS;
    let sprite = this.sprites.get(item.mesh);
    if (!sprite) {
      sprite = this.canvas.ownerDocument.createElement('canvas');
      sprite.width = sprite.height = radius * 4;
      const portrait = sprite.getContext('2d');
      portrait.setTransform(2, 0, 0, 2, sprite.width / 2, sprite.height / 2);
      paintMesh(portrait, projectMesh(item.mesh), 0, 0);
      this.sprites.set(item.mesh, sprite);
    }
    ctx.save();
    ctx.globalAlpha = item.alpha;
    ctx.translate(item.x, item.y + item.z * DEPTH_Y);
    ctx.rotate(item.angle);
    ctx.scale(item.sx, item.sy);
    ctx.drawImage(sprite, -radius, -radius, radius * 2, radius * 2);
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
    gradient.addColorStop(0, '#66adca');
    gradient.addColorStop(1, '#f2e8c2');
    ctx.fillStyle = gradient;
    ctx.fillRect(0, 0, width, H);
    for (const item of this.objects.slice(1).sort((a, b) => a.z - b.z)) {
      if (item.mesh === sun || item.mesh === sunRays) {
        this.paintSprite(ctx, item);
        continue;
      }
      if (!this.projected.has(item.mesh)) this.projected.set(item.mesh, projectMesh(item.mesh));
      const faces = item.angle ? projectMesh(item.mesh, item.angle) : this.projected.get(item.mesh);
      ctx.globalAlpha = item.alpha;
      paintMesh(ctx, faces, item.x, item.y, item.z, item.sx, item.sy, item.sz);
    }
    ctx.globalAlpha = 1;
  }
}
