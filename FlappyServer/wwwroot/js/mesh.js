const TAU = Math.PI * 2;
export const DEPTH_Y = 0.17;

function rgb(hex) {
  const n = Number.parseInt(hex.slice(1), 16);
  return [(n >> 16) / 255, ((n >> 8) & 255) / 255, (n & 255) / 255];
}

function litColor(color, nx, ny, nz) {
  const facing = (-0.36 * nx - 0.62 * ny + 0.7 * nz) / Math.hypot(nx, ny, nz);
  const light = Math.min(1, 0.62 + 0.38 * Math.max(0, facing));
  return color.map(channel => channel * light);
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
    const tint = litColor(rgb(color), ...normal);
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

  oval(x, y, z, sx, sy, sz, color, roll = 0, rings = 8, sides = 16) {
    const base = rgb(color);
    const sin = Math.sin(roll), cos = Math.cos(roll);
    const rows = Array.from({ length: rings + 1 }, (_, r) => {
      const lat = Math.PI * r / rings - Math.PI / 2;
      const radial = r === 0 || r === rings ? 0 : Math.cos(lat);
      const by = Math.sin(lat);
      return Array.from({ length: sides }, (_, s) => {
        const lon = TAU * s / sides;
        const bx = radial * Math.cos(lon), bz = radial * Math.sin(lon);
        const xx = sx * bx, yy = sy * by;
        // Ellipsoid normals use inverse radii before the same roll as the position.
        const nx = bx / sx, ny = by / sy;
        return [x + xx * cos - yy * sin, y + xx * sin + yy * cos, z + sz * bz,
          ...litColor(base, nx * cos - ny * sin, nx * sin + ny * cos, bz / sz)];
      });
    });
    for (let r = 0; r < rings; r++) {
      for (let s = 0; s < sides; s++) {
        const next = (s + 1) % sides;
        const a = rows[r][s], b = rows[r][next], c = rows[r + 1][next], d = rows[r + 1][s];
        if (r > 0) this.vertices.push(...a, ...b, ...c);
        if (r < rings - 1) this.vertices.push(...a, ...c, ...d);
      }
    }
  }

  cylinder(radius, depth, color, sides = 32, { y = 0, height = 1, top = 1 } = {}) {
    const base = rgb(color);
    const rings = Array.from({ length: sides }, (_, i) => {
      const angle = TAU * i / sides;
      const cos = Math.cos(angle), sin = Math.sin(angle);
      const tint = litColor(base, cos / radius, (top - 1) / height, sin / depth);
      return [[radius * cos * top, y, depth * sin * top, ...tint],
        [radius * cos, y + height, depth * sin, ...tint]];
    });
    const topColor = litColor(base, 0, -1, 0);
    const bottomColor = litColor(base, 0, 1, 0);
    for (let i = 0; i < sides; i++) {
      const [a, d] = rings[i], [b, c] = rings[(i + 1) % sides];
      this.vertices.push(...a, ...b, ...c, ...a, ...c, ...d);
      this.vertices.push(0, y, 0, ...topColor, ...a.slice(0, 3), ...topColor, ...b.slice(0, 3), ...topColor);
      this.vertices.push(0, y + height, 0, ...bottomColor, ...c.slice(0, 3), ...bottomColor, ...d.slice(0, 3), ...bottomColor);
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

function rasterizeTriangle(image, depths, a, b, c) {
  const bx = b[0] - a[0], by = b[1] - a[1], cx = c[0] - a[0], cy = c[1] - a[1];
  const area = bx * cy - by * cx;
  if (Math.abs(area) < 0.00001) return;
  const left = Math.max(0, Math.ceil(Math.min(a[0], b[0], c[0]) - 0.5));
  const right = Math.min(image.width - 1, Math.floor(Math.max(a[0], b[0], c[0]) - 0.5));
  const top = Math.max(0, Math.ceil(Math.min(a[1], b[1], c[1]) - 0.5));
  const bottom = Math.min(image.height - 1, Math.floor(Math.max(a[1], b[1], c[1]) - 0.5));
  const inverseArea = 1 / area;
  const colors = image.data;
  for (let y = top; y <= bottom; y++) {
    const py = y + 0.5 - a[1];
    for (let x = left; x <= right; x++) {
      const px = x + 0.5 - a[0];
      const wb = (px * cy - py * cx) * inverseArea;
      const wc = (bx * py - by * px) * inverseArea;
      const wa = 1 - wb - wc;
      if (wa < -1e-6 || wb < -1e-6 || wc < -1e-6) continue;
      const pixel = y * image.width + x;
      const depth = a[2] * wa + b[2] * wb + c[2] * wc;
      if (depth <= depths[pixel]) continue;
      depths[pixel] = depth;
      const offset = pixel * 4;
      colors[offset] = 255 * (a[3] * wa + b[3] * wb + c[3] * wc);
      colors[offset + 1] = 255 * (a[4] * wa + b[4] * wb + c[4] * wc);
      colors[offset + 2] = 255 * (a[5] * wa + b[5] * wb + c[5] * wc);
      colors[offset + 3] = 255;
    }
  }
}

// The Canvas fallback and portraits bake each mesh into an antialiased
// sprite. Use the same depth and vertex colors as the WebGL projection so
// overlapping parts, such as the body and wing, meet at a smooth edge.
export function bakeMeshSprite(document, mesh, sx = 1, sy = 1, sz = 1) {
  const vertices = new Float32Array(mesh);
  let left = Infinity, top = Infinity, right = -Infinity, bottom = -Infinity;
  for (let i = 0; i < vertices.length; i += 6) {
    const x = vertices[i] * sx, y = vertices[i + 1] * sy, z = vertices[i + 2] * sz;
    const projectedY = y + z * DEPTH_Y;
    vertices[i] = x;
    vertices[i + 1] = projectedY;
    vertices[i + 2] = z - y * 0.09;
    left = Math.min(left, x); top = Math.min(top, projectedY);
    right = Math.max(right, x); bottom = Math.max(bottom, projectedY);
  }
  const sprite = document.createElement('canvas');
  left = Math.floor(left) - 1; top = Math.floor(top) - 1;
  const width = Math.ceil(right) - left + 1, height = Math.ceil(bottom) - top + 1;
  const density = Math.min(width < 120 && height < 120 ? 3 : 2, 2048 / Math.max(width, height));
  sprite.width = Math.ceil(width * density); sprite.height = Math.ceil(height * density);
  for (let i = 0; i < vertices.length; i += 6) {
    vertices[i] = (vertices[i] - left) * sprite.width / width;
    vertices[i + 1] = (vertices[i + 1] - top) * sprite.height / height;
  }
  const ctx = sprite.getContext('2d');
  const image = ctx.createImageData(sprite.width, sprite.height);
  const depths = new Float32Array(sprite.width * sprite.height).fill(-Infinity);
  for (let i = 0; i < vertices.length; i += 18) {
    rasterizeTriangle(image, depths, vertices.subarray(i, i + 6), vertices.subarray(i + 6, i + 12),
      vertices.subarray(i + 12, i + 18));
  }
  ctx.putImageData(image, 0, 0);
  return { sprite, left, top, width, height };
}
