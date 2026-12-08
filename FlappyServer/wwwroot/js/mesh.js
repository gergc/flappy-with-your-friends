const TAU = Math.PI * 2;
export const DEPTH_Y = 0.17;

function rgb(hex) {
  const n = Number.parseInt(hex.slice(1), 16);
  return [(n >> 16) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
}

export class MeshBuilder {
  constructor() { this.vertices = []; }

  triangle(a, b, c, color, center) {
    const u = b.map((v, i) => v - a[i]), v = c.map((x, i) => x - a[i]);
    let normal = [u[1] * v[2] - u[2] * v[1], u[2] * v[0] - u[0] * v[2], u[0] * v[1] - u[1] * v[0]];
    const length = Math.hypot(...normal);
    if (length < 0.00001) return;
    if (center && normal.reduce((sum, n, i) => sum + n * (a[i] - center[i]), 0) < 0) {
      normal = normal.map(n => -n);
    }
    const diffuse = (-0.36 * normal[0] - 0.62 * normal[1] + 0.7 * normal[2]) / length;
    const light = 0.62 + 0.43 * Math.max(0, diffuse);
    const tint = rgb(color).map(c => Math.min(1, c * light));
    for (const point of [a, b, c]) this.vertices.push(...point, ...tint);
  }

  box(x, y, z, w, h, d, color) {
    const p = [
      [x, y, z], [x + w, y, z], [x + w, y + h, z], [x, y + h, z],
      [x, y, z + d], [x + w, y, z + d], [x + w, y + h, z + d], [x, y + h, z + d],
    ];
    const center = [x + w / 2, y + h / 2, z + d / 2];
    for (const [a, b, c, e] of [[0, 1, 2, 3], [4, 5, 6, 7], [0, 1, 5, 4], [1, 2, 6, 5], [2, 3, 7, 6], [3, 0, 4, 7]]) {
      this.triangle(p[a], p[b], p[c], color, center);
      this.triangle(p[a], p[c], p[e], color, center);
    }
  }

  oval(x, y, z, sx, sy, sz, color, roll = 0, rings = 5, sides = 10) {
    const center = [x, y, z];
    const sin = Math.sin(roll), cos = Math.cos(roll);
    const p = (r, s) => {
      const lat = Math.PI * r / rings - Math.PI / 2;
      const lon = TAU * s / sides;
      const xx = sx * Math.cos(lat) * Math.cos(lon), yy = sy * Math.sin(lat);
      return [x + xx * cos - yy * sin, y + xx * sin + yy * cos, z + sz * Math.cos(lat) * Math.sin(lon)];
    };
    for (let r = 0; r < rings; r++) {
      for (let s = 0; s < sides; s++) {
        const a = p(r, s), b = p(r, s + 1), c = p(r + 1, s + 1), d = p(r + 1, s);
        this.triangle(a, b, c, color, center);
        this.triangle(a, c, d, color, center);
      }
    }
  }

  cylinder(radius, depth, color, sides = 16) {
    const p = (i, y) => [radius * Math.cos(TAU * i / sides), y, depth * Math.sin(TAU * i / sides)];
    for (let i = 0; i < sides; i++) {
      const a = p(i, 0), b = p(i + 1, 0), c = p(i + 1, 1), d = p(i, 1);
      this.triangle(a, b, c, color, [0, 0.5, 0]);
      this.triangle(a, c, d, color, [0, 0.5, 0]);
      this.triangle([0, 0, 0], a, b, color, [0, 0.5, 0]);
      this.triangle([0, 1, 0], c, d, color, [0, 0.5, 0]);
    }
  }

  wedge(a, b, c, d, color) {
    const center = a.map((v, i) => (v + b[i] + c[i] + d[i]) / 4);
    this.triangle(a, b, c, color, center);
    this.triangle(a, c, d, color, center);
    this.triangle(a, d, b, color, center);
    this.triangle(b, d, c, color, center);
  }

  finish() { return new Float32Array(this.vertices); }
}

export function makeMesh(build) {
  const mesh = new MeshBuilder();
  build(mesh);
  return mesh.finish();
}

// This uses the same colored triangles as WebGL for small previews and the
// fallback if the browser cannot start a hardware-accelerated context.
export function projectMesh(vertices, angle = 0) {
  const faces = [], sin = Math.sin(angle), cos = Math.cos(angle);
  for (let i = 0; i < vertices.length; i += 18) {
    const points = [];
    let depth = 0;
    for (let j = i; j < i + 18; j += 6) {
      const x = vertices[j], y = vertices[j + 1], z = vertices[j + 2];
      const height = x * sin + y * cos;
      points.push([x * cos - y * sin, height, z]);
      depth += z - height * 0.09;
    }
    const fill = 'rgb(' + [...vertices.subarray(i + 3, i + 6)].map(c => Math.round(c * 255)).join(',') + ')';
    faces.push({ points, depth, fill });
  }
  return faces.sort((a, b) => a.depth - b.depth);
}

export function paintMesh(ctx, faces, x, y, z = 0, sx = 1, sy = 1, sz = 1) {
  for (const { points, fill } of faces) {
    ctx.fillStyle = fill;
    ctx.beginPath();
    for (const [i, [a, b, c]] of points.entries()) {
      const px = x + a * sx, py = y + b * sy + (z + c * sz) * DEPTH_Y;
      if (i === 0) ctx.moveTo(px, py);
      else ctx.lineTo(px, py);
    }
    ctx.closePath();
    ctx.fill();
  }
}