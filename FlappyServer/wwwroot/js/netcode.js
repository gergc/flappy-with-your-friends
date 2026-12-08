import { Sim, PHASE, TICK, COUNTDOWN } from './sim.js';

export const MULTIPLAYER_VERSION = 2;
const TICKS_PER_MS = TICK / 1000;
const SNAPSHOT_MS = 50;
const MAX_PREDICTION_TICKS = TICK;
const MAX_PENDING_INPUTS = 64;

// Keeps clock offset and packet delay separate. The lowest RTT sample is
// least affected by queues; the recent RTT spread sets the jitter allowance.
export class ServerClock {
  constructor() {
    this.offset = -Infinity;
    this.samples = [];
    this.leadMs = 100;
  }

  observe(serverTimeMs, receivedAt) {
    if (!this.samples.length) this.offset = Math.max(this.offset, serverTimeMs - receivedAt);
  }

  sample(sentAt, receivedAt, serverTimeMs) {
    const rtt = receivedAt - sentAt;
    if (rtt < 0 || rtt > 2000) return;
    this.samples = this.samples.filter(s => receivedAt - s.at < 16000);
    this.samples.push({ rtt, offset: serverTimeMs - (sentAt + receivedAt) / 2, at: receivedAt });
    const best = this.samples.reduce((a, b) => a.rtt < b.rtt ? a : b);
    const worst = Math.max(...this.samples.map(s => s.rtt));
    this.offset = best.offset;
    this.leadMs = Math.min(300, Math.max(40, best.rtt / 2 + (worst - best.rtt) + 25));
  }

  frame(startAtMs, now) {
    return Math.max(0, Math.floor((now + this.offset - startAtMs) * TICKS_PER_MS));
  }
}

export class RoundPrediction {
  constructor(start, playerId, clock) {
    this.id = start.roundId;
    this.startAtMs = start.startAtMs;
    this.playerId = playerId;
    this.spectating = start.spectating;
    this.clock = clock;
    this.sim = new Sim(start.seed);
    this.sim.multiplayer = true;
    this.sim.startYOffset = start.startYOffset;
    this.sim.reset();
    this.sim.state = PHASE.Countdown;

    this.pending = [];
    this.recentFlaps = [];
    this.nextSeq = 1;
    this.applied = 0;
    this.checkpointFrame = -1;
    this.checkpointTime = -Infinity;
    this.clockFrame = 0;
    this.remoteFrame = null;
    this.remoteTime = null;
    this.finished = false;
    this.yOffset = 0;
    this.vOffset = 0;
    this.visualTime = null;
  }

  timeline(now) {
    const clockFrame = this.clock.frame(this.startAtMs, now);
    this.clockFrame = Math.max(this.clockFrame, this.checkpointFrame, clockFrame);
    return this.clockFrame;
  }

  renderFrame(now) {
    const target = this.timeline(now) - Math.ceil((this.clock.leadMs + 2 * SNAPSHOT_MS) * TICKS_PER_MS);
    if (this.remoteFrame == null) {
      this.remoteFrame = target;
    } else {
      const elapsed = Math.max(0, now - this.remoteTime) * TICKS_PER_MS;
      this.remoteFrame = Math.max(this.remoteFrame, Math.min(target, this.remoteFrame + 1.25 * elapsed));
    }
    this.remoteTime = now;
    return this.remoteFrame;
  }

  targetFrame(now) {
    const frame = this.timeline(now);
    const lead = frame < COUNTDOWN ? 0 : Math.ceil(this.clock.leadMs * TICKS_PER_MS);
    return Math.min(frame + lead, Math.max(0, this.checkpointFrame) + MAX_PREDICTION_TICKS);
  }

  decayVisual(now) {
    if (this.visualTime != null) {
      if (now <= this.visualTime) return;
      const factor = Math.exp(-(now - this.visualTime) / 65);
      this.yOffset *= factor;
      this.vOffset *= factor;
    }
    this.visualTime = now;
  }

  advance(now) {
    this.decayVisual(now);
    if (!this.finished) this.advanceTo(this.targetFrame(now));
  }

  advanceTo(frame) {
    while (this.sim.frame < frame) {
      this.applyInputs();
      this.sim.step();
    }
    this.applyInputs();
  }

  applyInputs() {
    while (this.applied < this.pending.length && this.pending[this.applied].frame <= this.sim.frame) {
      this.sim.flap();
      this.applied++;
    }
  }

  flap(now) {
    this.advance(now);
    if (this.finished || this.spectating || this.sim.state !== PHASE.Playing
      || this.clockFrame < COUNTDOWN || this.pending.length >= MAX_PENDING_INPUTS
      || this.clockFrame - this.checkpointFrame >= MAX_PREDICTION_TICKS) return null;

    while (this.recentFlaps.length && now - this.recentFlaps[0] >= 1000) this.recentFlaps.shift();
    if (this.recentFlaps.length >= 18) return null;
    this.recentFlaps.push(now);
    const input = { type: 'flap', roundId: this.id, seq: this.nextSeq++, frame: this.sim.frame };
    this.pending.push(input);
    this.applyInputs();
    return input;
  }

  reconcile(state, now, final = false) {
    if (this.finished || state.roundId !== this.id || state.frame < this.checkpointFrame
      || (!final && state.frame === this.checkpointFrame && state.serverTimeMs <= this.checkpointTime)) return false;
    const own = state.players.find(p => p.playerId === this.playerId);
    if (!this.spectating && !own) return false;

    const sim = this.sim;
    this.advance(now);
    const previousFrame = sim.frame;
    const wasFlying = sim.state === PHASE.Playing;
    const visibleY = sim.birdY + this.yOffset;
    const visibleV = sim.birdV + this.vOffset;

    this.clock.observe(state.serverTimeMs, now);
    this.checkpointFrame = state.frame;
    this.checkpointTime = state.serverTimeMs;
    sim.restoreCourse(state.frame, state.course);
    sim.state = state.frame < COUNTDOWN ? PHASE.Countdown : PHASE.Playing;
    if (own) {
      sim.birdY = own.y;
      sim.birdV = own.v;
      sim.score = own.score;
      if (own.deathFrame != null) {
        sim.state = PHASE.Dead;
        sim.deathWorldX = own.x;
        sim.landed = false;
        for (let tick = own.deathFrame; tick < state.frame && !sim.landed; tick++) sim.fallAfterDeath();
      }
    }
    this.pending = !own || own.deathFrame != null || final
      ? [] : this.pending.filter(input => input.seq > own.inputAck);
    this.applied = 0;
    if (final) {
      // Finish the cosmetic drop if the last snapshot froze on the death tick.
      if (sim.state === PHASE.Dead) while (!sim.landed) sim.fallAfterDeath();
      this.finished = true;
    } else {
      this.advanceTo(Math.max(previousFrame, this.targetFrame(now)));
    }

    if (wasFlying && sim.state === PHASE.Playing && !this.spectating
      && Math.abs(previousFrame - sim.frame) <= Math.ceil(2 * SNAPSHOT_MS * TICKS_PER_MS)) {
      this.yOffset = Math.max(-60, Math.min(60, visibleY - sim.birdY));
      this.vOffset = Math.max(-200, Math.min(200, visibleV - sim.birdV));
    } else {
      this.yOffset = 0;
      this.vOffset = 0;
    }
    return true;
  }
}

// Timestamp the remote tracks with the simulation frame, so a burst of
// arrivals retains the original spacing and a dead bird stays at its last X.
export function updateGhosts(ghosts, state) {
  const present = new Set();
  for (const player of state.players) {
    present.add(player.playerId);
    let ghost = ghosts.get(player.playerId);
    if (!ghost) {
      ghost = { id: player.playerId, name: player.name, skin: player.skin, buf: [] };
      ghosts.set(player.playerId, ghost);
    }
    ghost.dead = player.deathFrame != null;
    ghost.score = player.score;
    const sample = { frame: state.frame, x: player.x, y: player.y, deathFrame: player.deathFrame };
    if (ghost.buf.at(-1)?.frame === state.frame) ghost.buf.pop();
    ghost.buf.push(sample);
    if (ghost.buf.length > 16) ghost.buf.shift();
  }
  for (const id of ghosts.keys()) if (!present.has(id)) ghosts.delete(id);
}

export function ghostPosition(ghost, frame) {
  const buf = ghost.buf;
  const newest = buf.at(-1);
  if (frame <= buf[0].frame || buf.length === 1)
    return { x: buf[0].x, y: buf[0].y, dead: buf[0].deathFrame != null };
  if (frame >= newest.frame && newest.deathFrame != null)
    return { x: newest.x, y: newest.y, dead: true };

  let i = buf.length - 1;
  while (i > 1 && buf[i - 1].frame > frame) i--;
  const a = buf[i - 1], b = buf[i];
  if (a.deathFrame != null) return { x: a.x, y: a.y, dead: true };
  const end = b.deathFrame ?? b.frame;
  const target = Math.min(frame, end + (b.deathFrame == null ? SNAPSHOT_MS * TICKS_PER_MS : 0));
  const f = (target - a.frame) / Math.max(1, end - a.frame);
  return { x: a.x + (b.x - a.x) * f, y: a.y + (b.y - a.y) * f, dead: b.deathFrame != null && frame >= end };
}
