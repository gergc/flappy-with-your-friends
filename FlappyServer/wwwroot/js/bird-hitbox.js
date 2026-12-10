// Mirror of FlappyCore/BirdHitbox.cs. Dimensions are in game units, relative
// to the default bird's origin. Every skin uses this shape.
export const birdHitboxShape = {
  body: { x: -2, y: 2, radiusX: 13, radiusY: 12.5 },
  head: { x: 6, y: -5, radius: 8.5 },
  beak: [[11, -5], [19, -2], [10, 0]],
};
export const BIRD_HITBOX_SCALE = 0.9;
export const BIRD_PIPE_REACH = 20 * BIRD_HITBOX_SCALE;
export const BIRD_REAR_CLEARANCE = 16 * BIRD_HITBOX_SCALE;

const { body, head, beak } = birdHitboxShape;
const bodyRadiusX = body.radiusX * BIRD_HITBOX_SCALE;
const bodyRadiusY = body.radiusY * BIRD_HITBOX_SCALE;
const headRadius = head.radius * BIRD_HITBOX_SCALE;
const inverseX = 1 / (bodyRadiusX * bodyRadiusX);
const inverseY = 1 / (bodyRadiusY * bodyRadiusY);
const clamp = (value, low, high) => Math.max(low, Math.min(value, high));

export class BirdHitbox {
  constructor(angle) {
    const cos = Math.cos(angle), sin = Math.sin(angle);
    const scaleAndRotate = (x, y) => [
      BIRD_HITBOX_SCALE * (x * cos - y * sin),
      BIRD_HITBOX_SCALE * (x * sin + y * cos),
    ];
    this.body = scaleAndRotate(body.x, body.y);
    this.head = scaleAndRotate(head.x, head.y);
    this.beak = beak.map(([x, y]) => scaleAndRotate(x, y));
    this.xx = cos * cos * inverseX + sin * sin * inverseY;
    this.xy = cos * sin * (inverseX - inverseY);
    this.yy = sin * sin * inverseX + cos * cos * inverseY;
  }

  overlaps(left, top, right, bottom) {
    if (left >= right || top >= bottom) return false;
    const [headCenterX, headCenterY] = this.head;
    const headX = clamp(headCenterX, left, right) - headCenterX;
    const headY = clamp(headCenterY, top, bottom) - headCenterY;
    const [bodyX, bodyY] = this.body;
    return headX * headX + headY * headY < headRadius * headRadius
      || this.bodyOverlaps(left - bodyX, top - bodyY, right - bodyX, bottom - bodyY)
      || this.beakOverlaps(left, top, right, bottom);
  }

  bodyOverlaps(left, top, right, bottom) {
    // The ellipse's quadratic has its minimum at the origin or on an edge.
    const { xx, xy, yy } = this;
    return (left <= 0 && right >= 0 && top <= 0 && bottom >= 0)
      || this.insideBody(left, clamp(-xy * left / yy, top, bottom))
      || this.insideBody(right, clamp(-xy * right / yy, top, bottom))
      || this.insideBody(clamp(-xy * top / xx, left, right), top)
      || this.insideBody(clamp(-xy * bottom / xx, left, right), bottom);
  }

  insideBody(x, y) {
    return this.xx * x * x + 2 * this.xy * x * y + this.yy * y * y < 1 - 1e-12;
  }

  beakOverlaps(left, top, right, bottom) {
    const [a, b, c] = this.beak;
    if (left >= Math.max(a[0], b[0], c[0]) || right <= Math.min(a[0], b[0], c[0])
      || top >= Math.max(a[1], b[1], c[1]) || bottom <= Math.min(a[1], b[1], c[1])) return false;

    return onInsideOfEdge(a, b, left, top, right, bottom)
      && onInsideOfEdge(b, c, left, top, right, bottom)
      && onInsideOfEdge(c, a, left, top, right, bottom);
  }
}

function onInsideOfEdge(a, b, left, top, right, bottom) {
  // Choose the rectangle corner furthest inside this directed edge.
  const dx = b[0] - a[0], dy = b[1] - a[1];
  const x = dy > 0 ? left : right;
  const y = dx > 0 ? bottom : top;
  return dx * (y - a[1]) - dy * (x - a[0]) > 0;
}
