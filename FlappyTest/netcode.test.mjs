import assert from 'node:assert/strict';
import { execFileSync, spawn } from 'node:child_process';
import { once } from 'node:events';
import { mkdtemp, rm, writeFile } from 'node:fs/promises';
import { createServer } from 'node:net';
import { tmpdir } from 'node:os';
import { join } from 'node:path';
import { setTimeout as delay } from 'node:timers/promises';
import { fileURLToPath } from 'node:url';
import { test } from 'node:test';
import { PHASE, Sim, COUNTDOWN, TICK, BIRD_X, BIRD_R, PIPE_W, PIPE_SPEED, PIPE_SPACING, W, H, GROUND, MAX_VIEW_WIDTH } from '../FlappyServer/wwwroot/js/sim.js';
import { BIRD_REAR_CLEARANCE } from '../FlappyServer/wwwroot/js/bird-hitbox.js';
import { MULTIPLAYER_VERSION, ServerClock, RoundPrediction, ghostPosition, ghostFlapFrame, updateGhosts } from '../FlappyServer/wwwroot/js/netcode.js';
import { drawOverlay, ScoreFeedback } from '../FlappyServer/wwwroot/js/render.js';
import { birdModel, wingBeat } from '../FlappyServer/wwwroot/js/birds.js';
import { DEPTH_Y, bakeMeshSprite, makeMesh } from '../FlappyServer/wwwroot/js/mesh.js';
import { WorldRenderer } from '../FlappyServer/wwwroot/js/world3d.js';
import { AudioEngine, MUSIC_MAX_LEVEL } from '../FlappyServer/wwwroot/js/audio.js';
import { setPlayerName } from '../FlappyServer/wwwroot/js/player-name.js';

const start = { roundId: 10, seed: 1234, startAtMs: 5000, startYOffset: 0, spectating: false };
const at = frame => frame * 1000 / TICK + 0.01;
const birdSkins = ['default', 'pigeon', 'robin', 'cardinal', 'raven', 'falcon', 'goose', 'hawk', 'eagle',
  'albatross', 'cassowary', 'ostrich', 'quetzalcoatlus'];

test('fixed shifts accept both endpoints, one endpoint and impossible constraints', () => {
  const sim = new Sim(17, { tuning: { ...new Sim(17).tuning, minGapShift: 90, maxGapShift: 90 } });
  for (let i = 0; i < 16; i++) {
    assert.ok([10, 190].includes(sim.sampleGapY(10, 190, 100)));
    assert.equal(sim.sampleGapY(20, 190, 100), 190);
    assert.equal(sim.sampleGapY(10, 175, 100), 10);
    const fallback = sim.sampleGapY(50, 150, 100);
    assert.ok(fallback >= 50 && fallback <= 150);
  }
});

test('reused name elements show gold only for admins and render the name as text', () => {
  const classes = new Set();
  const name = { classList: { toggle(key, on) { if (on) classes.add(key); else classes.delete(key); } } };
  setPlayerName(name, '<Player>', true);
  assert.equal(name.textContent, '<Player>');
  assert.equal(classes.has('admin-name'), true);
  setPlayerName(name, 'Guest', false);
  assert.equal(name.textContent, 'Guest');
  assert.equal(classes.has('admin-name'), false);
});

test('the ranked match cue schedules two notes on the effects bus and respects mute and zero effects volume', async () => {
  const audio = new AudioEngine();
  const starts = [];
  const parameter = { setValueAtTime() {}, exponentialRampToValueAtTime() {} };
  audio.sfxGain = { gain: { value: 1 } };
  const gain = {
    gain: parameter,
    connect(bus) { assert.equal(bus, audio.sfxGain); },
  };
  audio.ctx = {
    state: 'running',
    currentTime: 0,
    createGain: () => gain,
    createOscillator: () => ({
      frequency: parameter,
      connect: () => gain,
      start(time) { starts.push(time); },
      stop() {},
    }),
  };
  await audio.matchFound();
  assert.deepEqual(starts, [0, 0.24]);
  audio.setMuted(true);
  await audio.matchFound();
  audio.setMuted(false);
  audio.setSfxVolume(0);
  await audio.matchFound();
  assert.deepEqual(starts, [0, 0.24]);
});

test('solo predicts takeoff and collision while the server confirms the final score and impact', () => {
  const round = new RoundPrediction(start, 0, new ServerClock(), 'easy');
  const sim = round.sim;
  round.advance(1000);
  assert.equal(sim.state, PHASE.Ready);
  assert.equal(sim.frame, 0);

  const first = round.flap(1000);
  assert.equal(first.seq, 1);
  assert.equal(sim.state, PHASE.Playing);
  assert.ok(sim.birdV < 0);
  round.advance(1050);
  assert.ok(sim.birdY < sim.baseY());

  const state = {
    roundId: start.roundId, serverTimeMs: 1100, frame: 16,
    course: { spawned: 4, rngState: 1234, distance: 14, pipes: [] },
    players: [{ playerId: 0, x: 104, y: 470, v: 450, angle: 1.125, inputAck: 1, score: 2 }],
  };
  assert.equal(round.reconcile(state, 1100), true);
  assert.equal(round.soloLevel, 1);
  assert.equal(sim.score, 2);
  assert.equal(round.pending.length, 0);
  round.advance(1180);
  assert.equal(sim.state, PHASE.Dead);
  assert.equal(round.finished, false);
  assert.equal(sim.frame, 36, 'the course stops at the predicted collision');
  assert.equal(sim.score, 2);

  const impact = { surface: 'ground', x: 116, y: 506, edgeY: 520 };
  const final = { ...state, frame: 36, serverTimeMs: 1185,
    players: [{ ...state.players[0], score: 3, deathFrame: 36, impact }] };
  assert.equal(round.reconcile(final, 1185, true), true);
  assert.equal(sim.state, PHASE.Dead);
  assert.equal(sim.score, 3);
  assert.equal(sim.impact, impact);
  assert.equal(round.flap(1200), null);
});

for (const difficulty of ['easy', 'hard']) {
  test(`solo ${difficulty} animates a predicted pipe hit once through replay and confirmation`, () => {
    const round = new RoundPrediction(start, 0, null, difficulty);
    const server = new Sim(start.seed, { difficulty });
    round.flap(0);
    server.flap();
    server.step();
    server.birdY = 260;
    server.setBirdVelocity(100);
    server.pipes = [{ X: server.birdX + 32, GapY: 320, Gap: 150 }];
    const player = { playerId: 0, inputAck: 1 };
    round.reconcile(capture(server, player), at(1));
    server.step();
    const delayed = capture(server, player);
    while (server.state === PHASE.Playing && server.frame < TICK) server.step();
    assert.equal(server.impact?.surface, 'upperPipe');
    const contact = at(server.frame);
    round.advance(contact);
    const sim = round.sim, fall = round.fall;
    assert.ok(fall.pipeHit);
    assert.equal(sim.birdY, server.birdY);
    round.advance(contact + 100);
    const droppedY = sim.birdY;
    assert.ok(droppedY > server.birdY);
    assert.equal(sim.frame, server.frame);
    assert.equal(sim.distance, server.distance);
    assert.equal(round.finished, false);

    assert.ok(round.reconcile(delayed, contact + 100));
    assert.equal(round.fall, fall, 'a pre-contact checkpoint does not start a second bonk');
    assert.equal(sim.birdY, droppedY);
    round.advance(contact + 190);
    const beforeResult = sim.birdY;
    const final = capture(server, { ...player, deathFrame: server.frame, impact: server.impact, score: 7 });
    assert.ok(round.reconcile(final, contact + 190, true));
    assert.equal(round.fall, fall);
    assert.equal(sim.impact, server.impact);
    assert.equal(sim.score, 7);
    assert.equal(sim.birdY, beforeResult, 'confirmation continues the fall from the visible pose');
    round.advance(contact + 215);
    assert.ok(sim.birdY > beforeResult);
  });
}

test('solo can recover from a provisional collision and previews only newly passed pipes', () => {
  const startAt = 1000;
  const round = new RoundPrediction(start, 0, null, 'easy');
  round.flap(startAt);
  const server = new Sim(start.seed);
  server.flap();
  server.frame = 16;
  server.birdY = 260;
  server.setBirdVelocity(100);
  server.pipes = [{ X: server.birdX, GapY: 320, Gap: 150 }];
  assert.ok(round.reconcile(capture(server, { playerId: 0, inputAck: 1 }), startAt + at(20)));
  assert.equal(round.sim.state, PHASE.Dead);
  assert.ok(round.fall.pipeHit);
  round.advance(startAt + at(22));
  assert.ok(round.sim.birdY > round.sim.impact.y);

  server.frame = 18;
  server.birdY = 260;
  server.setBirdVelocity(0);
  server.pipes = [
    { X: -120, GapY: 160, Gap: 200 },
    { X: BIRD_X - BIRD_REAR_CLEARANCE - PIPE_W + 4, GapY: 160, Gap: 200 },
  ];
  assert.ok(round.reconcile(capture(server, { playerId: 0, inputAck: 1, score: 4 }), startAt + at(22)));
  assert.equal(round.sim.state, PHASE.Playing);
  assert.equal(round.fall, null);
  assert.equal(round.sim.impact, null);
  assert.equal(round.sim.deathWorldX, null);
  assert.equal(round.sim.score, 4, 'restoring a passed pipe does not count it again');
  round.advance(startAt + at(24));
  assert.equal(round.sim.score, 5, 'a newly passed pipe scores before its checkpoint arrives');
  assert.ok(round.flap(startAt + at(25)), 'control resumes after the server corrects a predicted death');
});

test('Hard solo keeps its flap frames and course motion through delayed and bunched checkpoints', () => {
  const startAt = 1000;
  const round = new RoundPrediction(start, 0, new ServerClock(), 'hard');
  const server = new Sim(start.seed, { difficulty: 'hard' });
  server.flap();
  assert.equal(round.flap(startAt).frame, 0);
  const second = round.flap(startAt + at(35));
  assert.equal(second.frame, 35);

  function stepTo(sim, frame) {
    while (sim.frame < frame) {
      if (sim.frame === second.frame) sim.flap();
      sim.step();
    }
  }

  function receive(frame, time, ack) {
    stepTo(server, frame);
    assert.ok(round.reconcile(capture(server, { playerId: 0, inputAck: ack }), startAt + time));
  }

  receive(0, 170, 1);
  receive(12, 171, 1);
  round.advance(startAt + at(45));
  assert.equal(round.sim.frame, 45);
  assert.deepEqual(round.pending, [second]);
  assert.equal(round.sim.flapFrame, 35);

  receive(36, 315, 2);
  const expected = new Sim(start.seed, { difficulty: 'hard' });
  expected.flap();
  stepTo(expected, 75);
  assert.equal(round.sim.frame, expected.frame);
  assert.ok(Math.abs(round.sim.distance - expected.distance) < 1e-9);
  assert.ok(Math.abs(round.sim.birdY - expected.birdY) < 1e-9);
  assert.ok(Math.abs(round.yOffset) < 1e-9);
  assert.deepEqual(round.pending, []);

  round.advance(startAt + 1000);
  receive(200, 1005, 2);
  assert.equal(round.sim.frame, 241, 'a fresh checkpoint does not interrupt course motion');
});

test('solo caps prediction during an outage and resumes after a fresh checkpoint', () => {
  const tuning = { ...new Sim(start.seed).tuning, flapStrength: 0, gravity: 0 };
  const round = new RoundPrediction({ ...start, tuning }, 0, null, 'easy');
  const server = new Sim(start.seed, { tuning });
  assert.ok(round.flap(1000));
  server.flap();

  round.advance(2300);
  assert.equal(round.sim.frame, TICK);
  assert.equal(round.flap(2300), null, 'an outage does not queue inputs at a stalled frame');
  while (server.frame < 120) server.step();
  assert.ok(round.reconcile(capture(server, { playerId: 0, inputAck: 1 }), 2305));
  assert.equal(round.sim.frame, 313);
  assert.equal(round.flap(2306).frame, 313);
});

test('solo spectators extrapolate between checkpoints and wait for the authoritative collision', () => {
  const round = new RoundPrediction({ ...start, spectating: true }, 0, null, 'hard');
  const server = new Sim(start.seed, { difficulty: 'hard' });
  server.flap();
  while (server.frame < 100) server.step();
  server.birdY = 504;
  server.setBirdVelocity(450);
  const state = capture(server, { playerId: 0, inputAck: 1 });

  assert.ok(round.reconcile(state, 1000));
  round.advance(1080);
  assert.equal(round.sim.frame, 119);
  assert.equal(round.sim.state, PHASE.Playing);
  assert.equal(round.flap(1080), null);

  server.step();
  server.step();
  assert.equal(server.state, PHASE.Dead);
  const final = capture(server, { playerId: 0, inputAck: 1, deathFrame: server.frame, impact: server.impact });
  assert.ok(round.reconcile(final, 1085, true));
  assert.equal(round.sim.frame, server.frame);
  assert.equal(round.sim.impact, server.impact);
});

function makeRound() {
  const clock = new ServerClock();
  clock.observe(5000, 0);
  clock.sample(0, 80, 5040);
  return new RoundPrediction(start, 1, clock);
}

function capture(sim, bird = {}) {
  return {
    roundId: start.roundId, frame: sim.frame, serverTimeMs: start.startAtMs + at(sim.frame),
    course: {
      distance: sim.distance, spawned: sim.spawned, rngState: sim.rngState,
      pipes: sim.pipes.map(p => ({ x: p.X, gapY: p.GapY, gap: p.Gap })),
    },
    players: [{ playerId: 1, name: 'Pilot', skin: 'default', x: sim.worldX(),
      y: sim.birdY, v: sim.birdV, angle: sim.birdAngle, score: 0, inputAck: 0, flapFrame: sim.flapFrame, ...bird }],
  };
}

function worldAt(frame) {
  const sim = new Sim(start.seed);
  sim.multiplayer = true;
  sim.predictCollisions = false; // This fixture advances the course without a pilot.
  sim.state = PHASE.Countdown;
  while (sim.frame < frame) sim.step();
  return sim;
}

test('an alive checkpoint replays pending inputs, and an ack removes rejected prediction', () => {
  const round = makeRound();
  const server = worldAt(800);
  server.birdY = 300;
  server.setBirdVelocity(450);
  assert.ok(round.reconcile(capture(server), at(800)));
  assert.ok(round.sim.birdY > server.birdY, 'the client predicts ahead of the server');
  const flap = round.flap(at(801));
  assert.equal(flap.seq, 1);
  assert.equal(round.sim.birdV, -340, 'the player feels immediate feedback');
  assert.equal(round.sim.birdAngle, -0.5);
  assert.equal(round.sim.flapFrame, flap.frame, 'the visual stroke starts with the immediately predicted flap');

  while (server.frame < 820) server.step();
  server.birdY = 260;
  server.setBirdVelocity(35);
  const live = capture(server);
  assert.ok(round.reconcile(live, at(830)));
  assert.deepEqual(round.pending, [flap]);
  const target = round.sim.frame;
  const withReplay = worldAt(820);
  withReplay.birdY = server.birdY;
  withReplay.setBirdVelocity(server.birdV);
  while (withReplay.frame < target) {
    if (withReplay.frame === Math.max(flap.frame, live.frame)) withReplay.flap();
    withReplay.step();
  }
  assert.equal(round.sim.birdY, withReplay.birdY);
  assert.equal(round.sim.birdV, withReplay.birdV);
  assert.equal(round.sim.birdAngle, withReplay.birdAngle);
  assert.equal(round.sim.flapFrame, withReplay.flapFrame, 'replayed inputs keep the correct animation tick');

  while (server.frame < target + 1) server.step();
  const rejected = capture(server, { inputAck: flap.seq, score: 2 });
  assert.ok(round.reconcile(rejected, at(server.frame)));
  assert.deepEqual(round.pending, []);
  while (server.frame < round.sim.frame) server.step();
  assert.equal(round.sim.birdY, server.birdY);
  assert.equal(round.sim.birdAngle, server.birdAngle);
  assert.equal(round.sim.score, 2);
  assert.equal(round.sim.flapFrame, null, 'an acknowledged but rejected flap does not keep animating');
  assert.equal(round.reconcile(live, at(server.frame)), false, 'ignore an older checkpoint');
  assert.equal(round.reconcile({ ...rejected, roundId: 9 }, at(server.frame)), false);
});

for (const mode of ['race', 'endurance']) {
  test(`${mode} pilot predicts a pipe hit and reconciles the fall from delayed server poses`, () => {
    const clock = new ServerClock();
    clock.observe(start.startAtMs, 0);
    const pilot = new RoundPrediction({ ...start, mode }, 1, clock);
    const observer = new RoundPrediction({ ...start, mode, spectating: mode === 'race' }, 2, clock);
    const server = worldAt(800);
    server.predictCollisions = true;
    server.birdY = 250;
    server.setBirdVelocity(60);
    server.pipes = [{ X: server.birdX + 20, GapY: 320, Gap: 150 }];
    const snapshot = () => ({
      ...capture(server, { x: server.deathWorldX ?? server.worldX(), deathFrame, impact: server.impact }),
      team: mode === 'endurance' ? { pilotId: 1, controlEpoch: 1, playerIds: [1, 2] } : null,
    });
    let deathFrame = null;
    const first = snapshot();
    assert.ok(pilot.reconcile(first, at(800)));
    assert.ok(observer.reconcile(first, at(800)));
    const contact = pilot.sim.impact, fall = pilot.fall;
    assert.equal(contact.surface, 'upperPipe');
    assert.equal(pilot.confirmedDead, false);
    const hitFrame = pilot.sim.frame;
    server.step();
    const stale = snapshot();
    pilot.advance(at(818));
    const fallingY = pilot.sim.birdY;
    assert.ok(fallingY > contact.y);
    assert.ok(pilot.reconcile(stale, at(818)));
    assert.equal(pilot.fall, fall);
    assert.equal(pilot.sim.birdY, fallingY);
    observer.advance(at(818));
    assert.equal(observer.fall, null, 'other players do not invent a hit');
    while (server.frame < hitFrame) server.step();
    assert.equal(server.state, PHASE.Dead);
    deathFrame = server.frame;
    while (server.frame < 820) server.step();
    assert.ok(pilot.reconcile(snapshot(), at(822)));
    assert.equal(pilot.confirmedDead, true);
    assert.equal(pilot.fall, fall, 'confirmation does not replay the impact');
    assert.ok(pilot.sim.birdY >= fallingY);
    while (server.frame < pilot.sim.frame) server.step();
    assert.equal(pilot.sim.birdY, server.birdY, 'server-reported gravity is applied exactly once');
    assert.equal(pilot.flap(at(823)), null);
  });
}

test('a corrected multiplayer pipe hit clears feedback and replays the tap sent during the fall', () => {
  const round = makeRound();
  const server = worldAt(800);
  server.birdY = 260;
  server.pipes = [{ X: server.birdX, GapY: 320, Gap: 150 }];
  round.reconcile(capture(server), at(800));
  assert.ok(round.fall.pipeHit);
  const input = round.flap(at(806));
  assert.ok(input.frame > round.sim.frame);
  server.step();
  server.pipes = [];
  server.setBirdVelocity(0);
  round.reconcile(capture(server), at(810));
  assert.equal(round.fall, null);
  assert.equal(round.sim.impact, null);
  assert.equal(round.sim.deathWorldX, null);
  assert.equal(round.sim.state, PHASE.Playing);
  assert.equal(round.sim.flapFrame, input.frame);
});

test('the last multiplayer hit stops the course while the fall continues behind the results', () => {
  const client = makeRound();
  const server = worldAt(800);
  server.birdY = 35;
  server.setBirdVelocity(-180);
  const deathFrame = server.frame;
  const x = server.worldX();
  const impact = { surface: 'upperPipe', x, y: server.birdY, pipeX: x + 10, edgeY: 65 };
  const snapshot = () => ({ ...capture(server, { deathFrame, x, impact, score: 4 }), courseStopFrame: deathFrame });
  server.state = PHASE.Dead;
  server.courseStopFrame = deathFrame;
  const course = snapshot().course;
  assert.ok(client.reconcile(snapshot(), at(800)));
  const spectator = new RoundPrediction({ ...start, spectating: true }, 99, client.clock);
  assert.ok(spectator.reconcile(snapshot(), at(800)));
  spectator.advance(at(850));
  assert.deepEqual(capture(spectator.sim).course, course);
  const resultFrame = deathFrame + TICK * 3 / 4;
  while (server.frame < resultFrame) server.step();
  client.advance(at(resultFrame + 4));
  const visibleY = client.sim.birdY;
  assert.ok(visibleY < H - GROUND - BIRD_R);
  assert.ok(client.reconcile(snapshot(), at(resultFrame + 4), true));
  assert.equal(client.sim.birdY, visibleY, 'a delayed results packet does not rewind the fall');
  client.advance(at(resultFrame + 30));
  assert.ok(client.sim.birdY > visibleY);
  client.advance(at(resultFrame + 3 * TICK));
  assert.equal(client.sim.birdY, H - GROUND - BIRD_R);
  assert.equal(client.sim.birdV, 0);
  assert.deepEqual(capture(client.sim).course, course);
  assert.equal(client.sim.timeSeconds(), deathFrame / TICK);
  assert.equal(client.sim.score, 4);
});

test('a suspended client resumes from the new course and only confirmed death ends input', () => {
  const round = makeRound();
  const beforeGo = worldAt(COUNTDOWN - 2);
  assert.ok(round.reconcile(capture(beforeGo), at(beforeGo.frame)));
  assert.equal(round.flap(at(COUNTDOWN - 1)), null);
  round.advance(at(36000));
  assert.ok(round.sim.frame <= beforeGo.frame + TICK, 'cap unsupported speculation');
  assert.equal(round.flap(at(36000)), null);

  const server = worldAt(36000);
  server.birdY = 250;
  server.setBirdVelocity(0);
  assert.ok(round.reconcile(capture(server), at(server.frame)));
  while (server.frame < round.sim.frame) server.step();
  assert.deepEqual(capture(round.sim).course, capture(server).course);
  assert.ok(round.flap(at(server.frame)));
  const impact = { surface: 'upperPipe', x: server.worldX(), y: 65, edgeY: 77, pipeX: server.worldX() - 8 };
  const death = capture(server, { deathFrame: server.frame - 4, y: 65, angle: 0.25, score: 4, impact });
  assert.ok(round.reconcile(death, at(server.frame), true));
  assert.equal(round.sim.state, PHASE.Dead);
  assert.equal(round.sim.deathWorldX, death.players[0].x);
  assert.equal(round.sim.birdY, 65);
  assert.equal(round.sim.birdAngle, 0.25, 'the final pose comes from the server');
  assert.deepEqual(round.sim.impact, impact, 'the collision marker uses the server impact');
  assert.equal(round.sim.score, 4);
  assert.equal(round.flap(at(server.frame + 1)), null);
});

test('coalesced checkpoints keep distinct players and interpolate by tick', () => {
  const ghosts = new Map();
  const players = [
    { playerId: 1, name: 'Bird', x: 100, y: 40, angle: -0.5, flapFrame: 7 },
    { playerId: 2, name: 'Bird', x: 100, y: 80, angle: -0.25 },
  ];
  updateGhosts(ghosts, { frame: 10, players });
  updateGhosts(ghosts, { frame: 50,
    players: [
      { ...players[0], x: 140, y: 80, angle: 0.5, flapFrame: 38 },
      { ...players[1], x: 120, y: 120, angle: 0.75, deathFrame: 30 },
    ] });
  assert.deepEqual(ghostPosition(ghosts.get(1), 30), { x: 120, y: 60, angle: 0, dead: false });
  assert.deepEqual(ghostPosition(ghosts.get(2), 20), { x: 110, y: 90, angle: 0, dead: false });
  assert.deepEqual(ghostPosition(ghosts.get(2), 40), { x: 120, y: 110, angle: 0.5, dead: true });
  assert.deepEqual(ghostPosition(ghosts.get(2), 70), { x: 120, y: 120, angle: 0.75, dead: true });
  assert.equal(ghostFlapFrame(ghosts.get(1), 6), undefined);
  assert.equal(ghostFlapFrame(ghosts.get(1), 30), 7);
  assert.equal(ghostFlapFrame(ghosts.get(1), 38), 38);
  assert.equal(ghostFlapFrame(ghosts.get(2), 40), undefined);
  updateGhosts(ghosts, { frame: 60, players: [players[0]] });
  assert.equal(ghosts.has(2), false);

  const round = makeRound();
  const first = round.renderFrame(1000);
  round.clock.sample(1000, 1200, 6100);
  assert.ok(round.renderFrame(1200) >= first);
  const previous = round.renderFrame(1200);
  round.clock.leadMs = 40;
  assert.ok(round.renderFrame(1216) - previous <= 5, 'buffer changes do not teleport remote birds');
});

test('a remote crash keeps its impact and continues falling between snapshots', () => {
  const ghosts = new Map();
  const sim = new Sim(1);
  sim.birdY = 250;
  sim.setBirdVelocity(120);
  const impact = { surface: 'upperPipe', x: 100, y: 250, edgeY: 260 };
  const player = { playerId: 1, x: 100, y: sim.birdY, v: sim.birdV, angle: sim.birdAngle,
    deathFrame: 730, impact };
  updateGhosts(ghosts, { frame: 730, players: [player] });
  const ghost = ghosts.get(1);
  assert.equal(ghost.impact, impact);
  assert.equal(ghost.deathFrame, 730);
  for (let tick = 0; tick < 12; tick++) sim.fallAfterDeath();
  const dropped = { x: 100, y: sim.birdY, angle: sim.birdAngle, dead: true };
  assert.deepEqual(ghostPosition(ghost, 742, sim.tuning), dropped);
  sim.fallAfterDeath(18);
  assert.deepEqual(ghostPosition(ghost, 760, sim.tuning), { ...dropped, y: sim.birdY, angle: sim.birdAngle });
  assert.deepEqual(ghostPosition(ghost, 2000, sim.tuning), { ...dropped, y: H - GROUND - BIRD_R, angle: 0 });
});

test('score feedback pulses on an increase, resets between runs, and respects reduced motion', () => {
  const feedback = new ScoreFeedback();
  const sim = { score: 0 };
  assert.equal(feedback.update(sim, 0, true).progress, 1);
  sim.score = 2;
  assert.deepEqual(feedback.update(sim, 100, true), { delta: 2, progress: 0 });
  assert.deepEqual(feedback.update(sim, 340, true), { delta: 2, progress: 0.5 });
  assert.equal(feedback.update(sim, 580, true).progress, 1);
  sim.score++;
  assert.equal(feedback.update(sim, 600, false).progress, 1);
  assert.equal(feedback.update(sim, 601, true).progress, 1);
  assert.deepEqual(feedback.update({ score: 0 }, 602, true), { delta: 0, progress: 1 });
});

test('Endurance prediction uses a single score and discards commands when pilot control changes', () => {
  const clock = new ServerClock();
  clock.observe(5000, 0);
  const a = new RoundPrediction({ ...start, mode: 'endurance' }, 1, clock);
  const b = new RoundPrediction({ ...start, mode: 'endurance' }, 2, clock);
  const observer = new RoundPrediction({ ...start, mode: 'endurance', spectating: true }, 3, clock);
  const course = worldAt(820);
  course.fixedDifficulty = true;
  course.birdY = 230;
  course.setBirdVelocity(0);
  const state = { ...capture(course, { score: 7 }), team: { pilotId: 1, controlEpoch: 1, playerIds: [1, 2], bestScore: 9 } };
  for (const client of [a, b, observer]) {
    assert.ok(client.reconcile(state, at(820)));
    assert.equal(client.sim.score, 7);
    assert.equal(client.sim.fixedDifficulty, true);
  }
  assert.equal(b.flap(at(820)), null);
  assert.equal(observer.flap(at(820)), null);
  assert.equal(a.flap(at(820)).controlEpoch, 1);
  assert.deepEqual(a.passTo(2), { type: 'passControl', roundId: start.roundId, controlEpoch: 1, playerId: 2 });
  assert.equal(a.passTo(3), null);
  const handoff = { ...state, team: { ...state.team, pilotId: 2, controlEpoch: 2 } };
  assert.ok(a.reconcile(handoff, at(820)));
  assert.ok(b.reconcile(handoff, at(820)));
  assert.deepEqual(a.pending, []);
  assert.equal(a.flap(at(820)), null);
  assert.equal(a.reconcile(state, at(821)), false);
  assert.deepEqual(b.flap(at(821)), { type: 'flap', roundId: start.roundId, seq: 1, frame: b.sim.frame, controlEpoch: 2 });
  assert.equal(b.sim.score, 7);
  assert.equal(b.team.bestScore, 9);
});

test('the solo crash marker identifies the pipe edge that hit the bird', () => {
  const sim = new Sim(42);
  sim.state = PHASE.Playing;
  sim.birdY = 311;
  sim.pipes = [{ X: BIRD_X, GapY: 300, Gap: 160, passed: false }];
  sim.step();
  assert.equal(sim.state, PHASE.Dead);
  assert.deepEqual(sim.impact, {
    surface: 'upperPipe', x: sim.worldX(), y: sim.birdY, edgeY: 300, pipeX: BIRD_X,
  });
  const impact = sim.impact;
  sim.step();
  assert.equal(sim.impact, impact);
});

test('pipe collision follows the body, head and beak as the bird pitches', () => {
  const cases = [
    { name: 'empty upper corner', left: 12, edge: -12 },
    { name: 'head', left: 11, edge: -9, surface: 'upperPipe' },
    { name: 'beak beyond the old square', left: 15.5, edge: -1, surface: 'upperPipe' },
    { name: 'extra clearance at the visible beak tip', left: 17.25, edge: -1 },
    { name: 'empty corner beside the beak', left: 15.5, edge: -4 },
    { name: 'level bird clears the pipe', left: 6, edge: -12.5 },
    { name: 'nose-up bird hits the same pipe', left: 6, edge: -12.5, velocity: -200, surface: 'upperPipe' },
    { name: 'body', left: -8, edge: 12, surface: 'lowerPipe' },
    { name: 'body just touching the pipe', left: -8, edge: 13.05, lower: true },
    { name: 'extra clearance at the visible belly', left: -8, edge: 13.5, lower: true },
  ];
  for (const { name, left, edge, velocity = 0, surface, lower = surface === 'lowerPipe' } of cases) {
    const sim = new Sim(42);
    sim.profile = { ...sim.tuning, gravity: 0, startSpeed: TICK };
    sim.state = PHASE.Playing;
    sim.setBirdVelocity(velocity);
    sim.birdY = 260 - velocity / TICK;
    sim.pipes = [{ X: BIRD_X + left + 1, GapY: 260 + edge - (lower ? 160 : 0), Gap: 160 }];
    sim.step();
    assert.equal(sim.impact?.surface, surface, name);
    if (surface) assert.equal(sim.impact.edgeY, 260 + edge, name);
  }
});

test('a checkpoint restores scoring at the same rear clearance as the live step', () => {
  const sim = new Sim(42);
  sim.profile = { ...sim.tuning, gravity: 0, startSpeed: TICK };
  sim.state = PHASE.Playing;
  sim.restoreCourse(0, { distance: 0, spawned: 0, rngState: 42, pipes: [
    { x: BIRD_X - PIPE_W - 13.25, gapY: 160, gap: 200 },
  ] });
  assert.equal(sim.pipes[0].passed, false);
  sim.step();
  assert.equal(sim.score, 0);
  sim.step();
  assert.equal(sim.score, 1);
});

test('impact rays spread from the contact point into open space and fade', () => {
  function burst(impact, progress) {
    const rays = [];
    let start;
    const ctx = {
      clearRect() {}, save() {}, restore() {}, beginPath() {}, stroke() {},
      moveTo(x, y) { start = { x, y }; },
      lineTo(x, y) { rays.push({ start, end: { x, y } }); },
    };
    drawOverlay(ctx, { state: PHASE.Playing }, null, [], null, W, null, [{ impact, cameraX: 100, progress }]);
    return { rays, alpha: ctx.globalAlpha };
  }

  const floor = H - GROUND;
  const ground = { surface: 'ground', x: 170, y: floor - BIRD_R, edgeY: floor };
  const early = burst(ground, 0);
  const late = burst(ground, 0.85);
  assert.equal(early.rays.length, 7);
  assert.ok(early.rays.every(ray => ray.end.y < ray.start.y && ray.start.y < floor));
  assert.ok(late.rays[3].start.y < early.rays[3].start.y);
  assert.ok(late.alpha < early.alpha);

  const pipe = { surface: 'upperPipe', x: 194, y: 250, edgeY: 280, pipeX: 200 };
  assert.ok(burst(pipe, 0).rays.every(ray => ray.end.x < ray.start.x && ray.start.x < 100));
  assert.ok(burst({ ...pipe, x: 212, y: 285 }, 0).rays.every(ray => ray.end.y > ray.start.y && ray.start.y > 280));
});

test('Aurora stays fixed at the tail and More Birds emits miniature copies of the equipped bird', () => {
  const scene = new WorldRenderer({ getContext: () => null });
  const draw = (flags, time, angle) => {
    scene.objects.length = 0;
    scene.addBird('goose', true, -.5, flags, 100, 150, 28, 2, angle, time);
    return [...scene.objects];
  };
  const [ribbon] = draw(1 << 16, 0, 0);
  const [later] = draw(1 << 16, .4, 0);
  assert.deepEqual([ribbon.x, ribbon.y], [76, 158]);
  assert.deepEqual([later.x, later.y], [ribbon.x, ribbon.y]);
  assert.equal(draw(1 << 16, .4, Math.PI / 2)[0].y, 126);
  let tipMoved = false;
  for (let i = 0; i < ribbon.mesh.length; i += 6) {
    if (ribbon.mesh[i] >= -6) assert.equal(later.mesh[i+1], ribbon.mesh[i+1]);
    if (ribbon.mesh[i] < -50 && Math.abs(later.mesh[i+1] - ribbon.mesh[i+1]) > 1) tipMoved = true;
  }
  assert.ok(tipMoved);
  const flags = (1 << 24) | (1 << 19);
  const flock = draw(flags, .2, 0);
  assert.equal(flock.length, 4);
  const parent = flock.at(-1);
  for (const clone of flock.slice(0, -1)) {
    assert.equal(clone.mesh, parent.mesh);
    assert.ok(clone.sx > 0 && clone.sx < parent.sx && clone.x < parent.x);
  }
});

test('the pinwheel spins on its wing mount, antenna tips flex and paper planes bank away', () => {
  const scene = new WorldRenderer({ getContext: () => null });
  const flags = (1 << 19) | (1 << 21) | (1 << 22);
  for (const skin of ['default', 'goose', 'liopleurodon']) {
    scene.objects.length = 0;
    scene.addBird(skin, false, 0, flags, 150, 100, 20, 1, 0, 0);
    scene.addBird(skin, false, 0, flags, 150, 100, 20, 1, 0, .2);
    scene.addBird(skin, false, -1, flags, 150, 100, 20, 1, 0, .2);
    const [body, rotor, , spinning, , flapping] = scene.objects;
    assert.ok(body.mesh.every(Number.isFinite));
    assert.equal(rotor.mesh, spinning.mesh);
    assert.notEqual(rotor.angle, spinning.angle);
    assert.notEqual(spinning.x, flapping.x);
    const stalks = birdModel(skin, false, 0, 1 << 21);
    const bent = birdModel(skin, false, -1, 1 << 21);
    let top = 1;
    for (let i = 7; i < stalks.length; i += 6) if (stalks[i] < stalks[top]) top = i;
    assert.notEqual(stalks[top], bent[top]);
  }
  scene.objects.length = 0;
  scene.addTrail(1 << 23, 150, 100, 20, 1, 0);
  const planes = scene.objects;
  assert.ok(planes.length > 1 && planes.every(p => p.x < 150));
  assert.ok(planes.at(-1).y > planes[0].y && planes.at(-1).angle < planes[0].angle);
});

test('bacon and coffee add distinct wing-mounted meshes and can be equipped together', () => {
  for (const skin of ['default', 'liopleurodon']) {
    const base = birdModel(skin);
    const bacon = birdModel(skin, false, 0, 8);
    const coffee = birdModel(skin, false, 0, 16);
    for (const [flag, mesh] of [[8, bacon], [16, coffee]]) {
      assert.ok(mesh.length > base.length && mesh.every(Number.isFinite));
      const start = base.findIndex((value, i) => value !== mesh[i]);
      assert.ok(start >= 0);
      const end = start + mesh.length - base.length;
      assert.deepEqual(mesh.slice(end), base.slice(start));
      const flapping = birdModel(skin, false, -1, flag);
      assert.ok(flapping.slice(start, end).some((value, i) => value !== mesh[start + i]));
    }
    assert.notDeepEqual(bacon, coffee);
    const all = birdModel(skin, true, 0, 31);
    assert.ok(all.length > Math.max(bacon.length, coffee.length) && all.every(Number.isFinite));
  }
});

test('each equipped species has a distinct finite 3D mesh', () => {
  const shapes = new Set();
  for (const id of birdSkins) {
    const mesh = birdModel(id);
    assert.equal(mesh.length % 18, 0);
    assert.ok(mesh.length > 0 && mesh.every(Number.isFinite));
    const positions = mesh.filter((_, i) => i % 6 < 3);
    assert.ok(positions.some((n, i) => i % 3 === 2 && n > 0));
    const crowned = birdModel(id, true);
    const stroke = birdModel(id, false, -1);
    assert.ok(crowned.length > mesh.length && crowned.every(Number.isFinite));
    assert.deepEqual(crowned.slice(-mesh.length), mesh, `${id} retains its body geometry when crowned`);
    assert.equal(stroke.length, mesh.length);
    assert.ok(stroke.some((value, i) => value !== mesh[i]), `${id} has a wing that moves`);
    assert.ok(stroke.every((value, i) => i % 6 < 3 || value === mesh[i]));
    const crownedStroke = birdModel(id, true, -1);
    const crownLength = crowned.length - mesh.length;
    assert.deepEqual(crownedStroke.slice(0, crownLength), crowned.slice(0, crownLength));
    assert.deepEqual(crownedStroke.slice(crownLength), stroke);
    shapes.add(positions.join(','));
  }
  assert.equal(shapes.size, birdSkins.length);
  assert.equal(birdModel('unknown-species'), birdModel('default'));
});

test('each bird exposes its wings beyond the body silhouette during both parts of a flap', () => {
  function silhouette(mesh) {
    let image;
    const canvas = { getContext: () => ({
      createImageData: (width, height) => ({ width, height, data: new Uint8ClampedArray(width * height * 4) }),
      putImageData: pixels => { image = pixels; },
    }) };
    const { left, top, width, height } = bakeMeshSprite({ createElement: () => canvas }, mesh);
    const visible = new Set();
    for (let y = 0; y < height; y++) {
      const row = Math.floor((y + 0.5) * image.height / height);
      for (let x = 0; x < width; x++) {
        const column = Math.floor((x + 0.5) * image.width / width);
        if (image.data[(row * image.width + column) * 4 + 3]) visible.add(`${left + x},${top + y}`);
      }
    }
    return visible;
  }

  for (const skin of birdSkins) {
    for (const admin of [false, true]) {
      const resting = silhouette(birdModel(skin, admin));
      for (const seconds of [0.07, 0.205]) {
        const stroke = silhouette(birdModel(skin, admin, wingBeat(TICK * seconds, 0)));
        const outsideRest = [...stroke].filter(pixel => !resting.has(pixel)).length;
        assert.ok(outsideRest >= resting.size * 0.08, `${skin} has a visible stroke at ${seconds}s`);
      }
    }
  }
});

test('a flap drives one downstroke and recovery, then returns to the resting wings', () => {
  const solo = new Sim(42);
  assert.equal(solo.flapFrame, null);
  solo.flap();
  const flap = solo.flapFrame;
  assert.equal(flap, 0);
  assert.equal(wingBeat(flap, flap), 0);
  assert.ok(wingBeat(flap + TICK * 0.07, flap) < -1);
  assert.ok(wingBeat(flap + TICK * 0.11, flap) < -1);
  assert.ok(wingBeat(flap + TICK * 0.205, flap) > 0.6);
  assert.equal(wingBeat(flap + TICK * 0.31, flap), 0);
  solo.reset();
  assert.equal(solo.flapFrame, null);
});

test('the title picks five to ten clouds with varied heights and drift in both directions', t => {
  let random = () => 0.01;
  t.mock.method(Math, 'random', () => random());
  const canvas = { getContext: () => null };
  const sparse = new WorldRenderer(canvas, { transparent: true });
  random = () => 0.95;
  const dense = new WorldRenderer(canvas, { transparent: true });
  assert.equal(sparse.titleClouds.length, 5);
  assert.equal(dense.titleClouds.length, 10);
  for (const scene of [sparse, dense]) {
    assert.ok(scene.titleClouds.some(c => c.speed < 0));
    assert.ok(scene.titleClouds.some(c => c.speed > 0));
  }
  let sample = 0;
  random = () => (++sample * 37 % 101) / 101;
  const scattered = new WorldRenderer(canvas, { transparent: true });
  assert.ok(new Set(scattered.titleClouds.map(c => c.y)).size > 1);

  const width = 320;
  function visibleClouds(time) {
    sparse.drawMenuForeground(width, time);
    return sparse.objects.slice(2, -6).filter(c => c.x >= 0 && c.x < width);
  }
  const clouds = visibleClouds(0);
  const moved = visibleClouds(0.75);
  assert.equal(moved.length, 5);
  for (const [i, cloud] of moved.entries()) {
    assert.equal(cloud.y, clouds[i].y);
    assert.equal(Math.sign(cloud.x - clouds[i].x), Math.sign(sparse.titleClouds[i].speed));
  }
  const first = sparse.titleClouds[0];
  const seam = width * (1 - first.position) / first.speed;
  for (const time of [seam - 0.1, seam + 0.1]) {
    assert.equal(visibleClouds(time).length, 5);
    assert.equal(Math.abs(sparse.objects[2].x - sparse.objects[3].x), width,
      'a cloud crossing the edge also draws its clipped portion on the opposite edge');
  }
});

test('the title birds lift during slower flaps, glide down, and repeat sooner', () => {
  const scene = new WorldRenderer({ getContext: () => null }, { transparent: true });
  function pose(time, animate = true) {
    scene.drawMenuForeground(320, time, animate);
    return scene.objects.at(-6);
  }
  const resting = birdModel('cardinal');
  const start = pose(0);
  const lifting = pose(0.2);
  const crest = pose(0.42);
  const gliding = pose(0.75);
  assert.equal(start.mesh, resting);
  assert.notEqual(lifting.mesh, resting);
  assert.ok(crest.y < lifting.y && lifting.y < start.y);
  assert.ok(lifting.angle < 0 && gliding.angle > 0);
  assert.ok(gliding.y > crest.y && gliding.y < start.y);
  assert.equal(gliding.mesh, resting);
  const nextBeat = pose(1.2);
  assert.notEqual(nextBeat.mesh, resting, 'the next stroke starts sooner than on the prior title build');
  assert.equal(pose(1.2, false).mesh, resting);
});

test('landscape pines are rooted at the ground and hill slopes, with smaller trees at a distance', () => {
  const world = new WorldRenderer({ getContext: () => null });
  world.landscape(1000, 125, 3);
  const pine = world.objects.find(item => item.z === -9).mesh;
  const trunkBase = Math.max(...pine.filter((_, i) => i % 6 === 1));
  const sizes = { far: [], near: [], ground: [] };
  let ridge, radiusZ;
  for (const item of world.objects) {
    if (item.z === -410 || item.z === -220) {
      ridge = item;
      radiusZ = item.sz * Math.max(...item.mesh.filter((_, i) => i % 6 === 2));
    }
    if (item.mesh !== pine) continue;
    const rootY = item.y + trunkBase * item.sy;
    let surfaceY = H - GROUND, layer = 'ground';
    if (item.z < -100) {
      const dx = (item.x - ridge.x) / ridge.sx, dz = (item.z - ridge.z) / radiusZ;
      surfaceY = ridge.y - ridge.sy * Math.sqrt(1 - dx ** 2 - dz ** 2);
      layer = ridge.z === -410 ? 'far' : 'near';
    }
    assert.ok(rootY >= surfaceY && rootY < surfaceY + 3, `${layer} roots meet their surface`);
    sizes[layer].push(item.sy);
  }
  assert.ok(Object.values(sizes).every(layer => layer.length > 0));
  assert.ok(Math.max(...sizes.far) < Math.min(...sizes.near));
  assert.ok(Math.max(...sizes.near) < Math.min(...sizes.ground));
});

test('rounded meshes share lighting at their seams and retain hard edges at pipe caps', () => {
  const oval = makeMesh(m => m.oval(0, 0, 0, 8, 4, 2, '#ffbb55', 0.3));
  const colors = new Map();
  for (let i = 0; i < oval.length; i += 6) {
    const point = oval.slice(i, i + 3).join(',');
    const color = oval.slice(i + 3, i + 6).join(',');
    if (colors.has(point)) assert.equal(color, colors.get(point));
    colors.set(point, color);
  }
  assert.ok(new Set(colors.values()).size > 8);
  assert.ok(Array.from({ length: oval.length / 18 }, (_, face) => {
    const i = face * 18;
    return oval[i + 3] !== oval[i + 9] && oval[i + 9] !== oval[i + 15];
  }).some(Boolean));

  const pipe = makeMesh(m => m.cylinder(30, 18, '#47ac83'));
  assert.deepEqual(pipe.slice(0, 3), pipe.slice(42, 45), 'the top cap and side share the same rim');
  assert.notDeepEqual(pipe.slice(3, 6), pipe.slice(45, 48), 'the cap and wall have different surface normals');
});

test('fallback sprites blend vertex colors and hide farther surfaces', () => {
  let image;
  const canvas = { getContext: () => ({
    createImageData: (width, height) => ({ width, height, data: new Uint8ClampedArray(width * height * 4) }),
    putImageData: pixels => { image = pixels; },
  }) };
  const vertices = new Float32Array([
    0, -5 * DEPTH_Y, 5, 1, 0, 0,
    12, -5 * DEPTH_Y, 5, 0, 1, 0,
    0, 12 - 5 * DEPTH_Y, 5, 1, 0, 0,
    0, 0, 0, 0, 0, 1,
    12, 0, 0, 0, 0, 1,
    0, 12, 0, 0, 0, 1,
  ]);
  const bounds = bakeMeshSprite({ createElement: () => canvas }, vertices);
  function sample(x, y) {
    const column = Math.floor((x - bounds.left) * image.width / bounds.width);
    const row = Math.floor((y - bounds.top) * image.height / bounds.height);
    const index = (row * image.width + column) * 4;
    return image.data.slice(index, index + 4);
  }
  const [r1, g1, b1, alpha1] = sample(2, 2);
  const [r2, g2, b2, alpha2] = sample(8, 2);
  assert.ok(r1 > r2 && g1 < g2);
  assert.deepEqual([b1, b2, alpha1, alpha2], [0, 0, 255, 255]);
});

test('single-player pipe history survives widening the view', () => {
  const sim = new Sim(42);
  sim.state = PHASE.Playing;
  const offWideScreen = { X: W - MAX_VIEW_WIDTH - PIPE_W - 12, GapY: 130, Gap: 160, passed: true };
  const behindBird = { X: -240, GapY: 130, Gap: 160, passed: true };
  const upcoming = { X: W + 40, GapY: 130, Gap: 160, passed: false };
  sim.pipes = [offWideScreen, behindBird, upcoming];
  sim.step();
  assert.ok(behindBird.X + PIPE_W < 0, 'the pipe is off screen at ordinary width');
  assert.ok(behindBird.X + MAX_VIEW_WIDTH - W + PIPE_W > 0, 'the pipe is visible after widening');
  assert.deepEqual(sim.pipes, [behindBird, upcoming]);
  assert.equal(sim.score, 0, 'keeping a passed pipe does not score it again');
});

test('Hard solo gets a longer approach at the speed cap while Easy and multiplayer retain the regular start', () => {
  const easy = new Sim(42);
  const hard = new Sim(42, { difficulty: 'hard' });
  easy.flap();
  hard.flap();
  easy.step();
  hard.step();
  assert.equal(easy.speed(), PIPE_SPEED);
  assert.equal(hard.speed(), PIPE_SPEED * 1.8);
  assert.ok(hard.distance > easy.distance);
  assert.equal(hard.pipes[0].Gap, easy.pipes[0].Gap);
  assert.equal(hard.pipes[0].GapY, easy.pipes[0].GapY);
  assert.equal(hard.birdY, easy.birdY);
  assert.equal(easy.birdX, BIRD_X);
  assert.ok(Math.abs(easy.pipes[0].X + easy.distance - (W + 40)) < 0.001);
  assert.ok(hard.birdX < easy.birdX);
  assert.equal(hard.worldX(), hard.distance + hard.birdX);
  assert.ok((hard.pipes[0].X - hard.birdX - BIRD_R) / hard.speed() > 1);
  hard.reset();
  assert.equal(hard.speed(), PIPE_SPEED * 1.8);
  hard.multiplayer = true;
  assert.equal(hard.speed(), PIPE_SPEED);
  assert.equal(hard.birdX, BIRD_X);
});

test('Hard solo can clear first pipes near both extremes of the gap range', () => {
  const openings = [
    { seed: 307, flaps: [60, 96], checkGap: y => y < 61 },
    { seed: 43, flaps: [276], checkGap: y => y > 299 },
  ];
  for (const { seed, flaps, checkGap } of openings) {
    const hard = new Sim(seed, { difficulty: 'hard' });
    hard.flap();
    hard.step();
    assert.ok(checkGap(hard.pipes[0].GapY));
    while (hard.frame < TICK * 2 && hard.state === PHASE.Playing && hard.score === 0) {
      if (flaps.includes(hard.frame)) hard.flap();
      hard.step();
    }
    assert.equal(hard.score, 1, 'first pipe cleared for seed ' + seed);
  }
});

test('Pipe spacing follows scroll speed from the beginning of a Hard run', () => {
  const easy = new Sim(43);
  const hard = new Sim(43, { difficulty: 'hard' });
  for (let level = 0; level <= 12; level++) {
    easy.spawned = hard.spawned = level * 4;
    assert.equal(easy.speed(), PIPE_SPEED * (1 + Math.min(0.8, level * 0.08)));
    assert.equal(easy.spacing(), Math.max(330, PIPE_SPACING - level * 10));
    assert.equal(hard.speed(), PIPE_SPEED * 1.8);
    assert.equal(hard.spacing(), 330);
  }
  hard.reset();
  hard.flap();
  while (hard.pipes.length < 2 && hard.frame < TICK * 2 && hard.state === PHASE.Playing) {
    if (hard.frame === 276) hard.flap();
    hard.step();
  }
  assert.equal(hard.pipes.length, 2);
  assert.ok(Math.abs(hard.pipes[1].X - hard.pipes[0].X - 330) < 0.001);
});

test('Only Hard solo caps vertical changes between pipe opening centers', () => {
  const gapCenter = pipe => pipe.GapY + pipe.Gap / 2;
  for (const seed of [42, 43, 307]) {
    const easy = new Sim(seed);
    const hard = new Sim(seed, { difficulty: 'hard' });
    const multiplayer = new Sim(seed, { difficulty: 'hard' });
    multiplayer.multiplayer = true;
    let largestEasyShift = 0;
    for (let i = 0; i < 64; i++) {
      for (const sim of [easy, hard, multiplayer]) sim.addPipe(W);
      const pipe = hard.pipes[i];
      assert.equal(pipe.Gap, easy.pipes[i].Gap);
      assert.deepEqual(multiplayer.pipes[i], easy.pipes[i]);
      if (i === 0) {
        assert.deepEqual(pipe, easy.pipes[i]);
        continue;
      }
      assert.ok(pipe.GapY >= 60 && pipe.GapY + pipe.Gap <= H - GROUND - 60);
      assert.ok(Math.abs(gapCenter(pipe) - gapCenter(hard.pipes[i - 1])) <= 90);
      largestEasyShift = Math.max(largestEasyShift, Math.abs(gapCenter(easy.pipes[i]) - gapCenter(easy.pipes[i - 1])));
    }
    assert.ok(largestEasyShift > 90);
    hard.reset();
    hard.addPipe(W);
    assert.deepEqual(hard.pipes[0], easy.pipes[0]);
  }
});

test('A run can start directly at the fastest recorded music phase', () => {
  const audio = new AudioEngine();
  const clips = [];
  audio.ctx = {};
  audio.phases = Array.from({ length: 5 }, (_, i) => ({ number: i + 1 }));
  audio._playClip = (...args) => clips.push(args);
  audio.startRun(MUSIC_MAX_LEVEL);
  assert.equal(audio.pending, 4);
  audio.startRun();
  assert.equal(audio.pending, 0);
  assert.deepEqual(clips, [['entry', 4, 0], ['entry', 0, 0]]);
});

test('Title loop timing starts on the first repeat of the decoded audio', () => {
  const audio = new AudioEngine();
  const duration = 11.375;
  audio.buf.title = { duration };
  audio.mode = 'track';
  audio.cur = { name: 'title' };
  audio._titleStartAt = 2;
  audio.ctx = { state: 'running', currentTime: 1.75 };
  assert.equal(audio.titleLoopAge(), null);
  audio.ctx.currentTime = 2 + duration - 0.01;
  assert.equal(audio.titleLoopAge(), null);
  audio.ctx.currentTime = 2 + duration;
  assert.equal(audio.titleLoopAge(), 0);
  audio.ctx.currentTime = 2 + duration + 0.25;
  assert.equal(audio.titleLoopAge(), 0.25);
  audio.ctx.currentTime = 2 + 2 * duration + 0.5;
  assert.equal(audio.titleLoopAge(), 0.5);
  audio.ctx.state = 'suspended';
  assert.equal(audio.titleLoopAge(), null);
  audio.ctx.state = 'running';
  audio.cur.name = 'lobby';
  assert.equal(audio.titleLoopAge(), null);
});

function orderedDelay(pattern) {
  const queue = [];
  let n = 0, through = 0;
  return {
    push(value, now) {
      through = Math.max(through, now + pattern[n++ % pattern.length]);
      queue.push({ at: through, value });
    },
    drain(now, deliver) {
      while (queue.length && queue[0].at <= now) deliver(queue.shift().value);
    },
  };
}

async function localPort() {
  const server = createServer().listen(0, '127.0.0.1');
  await once(server, 'listening');
  const port = server.address().port;
  await new Promise(resolve => server.close(resolve));
  return port;
}

test('browser predictor matches a live C# server through asymmetric latency and jitter',
  { skip: !process.env.FLAPPY_TEST_POSTGRES, timeout: 25000 }, async t => {
    const project = fileURLToPath(new URL('../FlappyServer/', import.meta.url));
    const configuration = process.env.FLAPPY_TEST_BUILD_CONFIGURATION ?? 'Debug';
    const dll = join(project, 'bin', configuration, 'net10.0', 'FlappyServer.dll');
    const data = await mkdtemp(join(tmpdir(), 'flappy-netcode-'));
    const customRace = {
      ...new Sim(0).tuning, startSpeed: 217, maxSpeed: 350, speedGain: 5.5, startGap: 169,
      maxGapShift: 74, pipeWidth: 56, firstPipeLead: 51, birdX: 84, startY: 272,
      gravity: 775, flapStrength: 335, startYSpread: 26,
    };
    const gameplayFile = join(data, 'gameplay.json');
    await writeFile(gameplayFile, JSON.stringify({ race: customRace }));
    const databaseEnv = { ...process.env, FLAPPY_POSTGRES: process.env.FLAPPY_TEST_POSTGRES };
    execFileSync('dotnet', [dll, '--import-json', data], { cwd: project, env: databaseEnv });
    const port = await localPort();
    const child = spawn('dotnet', [dll], {
      cwd: project,
      stdio: 'ignore',
      env: { ...databaseEnv, PORT: String(port) },
    });
    const exited = once(child, 'exit');
    const sockets = [];
    t.after(async () => {
      for (const socket of sockets) socket.close();
      child.kill();
      await exited;
      await rm(data, { recursive: true, force: true });
    });

    const url = 'http://127.0.0.1:' + port;
    for (let i = 0; ; i++) {
      if (await fetch(url + '/health').then(r => r.ok, () => false)) break;
      assert.ok(i < 80 && child.exitCode == null, 'the loopback server started');
      await delay(40);
    }
    const versionResponse = await fetch(url + '/api/version');
    assert.ok(versionResponse.ok, 'the test clients can load the current build stamp');
    const { version: build, build: stamp } = await versionResponse.json();

    const clock = new ServerClock();
    // Both queues preserve WebSocket order, including head-of-line blocking.
    const up = orderedDelay([55, 135, 80, 65, 120, 95, 50]);
    const down = orderedDelay([75, 40, 105, 45, 60, 85, 55]);
    const socket = new WebSocket(url.replace('http', 'ws') + '/ws?build=' + encodeURIComponent(stamp));
    const peer = new WebSocket(url.replace('http', 'ws') + '/ws?build=' + encodeURIComponent(stamp));
    sockets.push(socket, peer);
    await Promise.all(sockets.map(ws => once(ws, 'open')));
    socket.onmessage = event => down.push(JSON.parse(event.data), performance.now());
    const peerCheckpoints = new Map();
    const checkpointKey = m => m.roundId + '/' + m.frame + '/' + m.serverTimeMs;
    peer.onmessage = event => {
      const m = JSON.parse(event.data);
      if (m.type === 'roundState') peerCheckpoints.set(checkpointKey(m), m.players);
    };
    const password = 'prediction-test';
    socket.send(JSON.stringify({ type: 'join', name: 'Pilot', version: MULTIPLAYER_VERSION, build,
      lobby: { mode: 'race', password } }));
    await once(socket, 'message');
    const rooms = await (await fetch(url + '/api/lobbies', { headers: { 'X-Flappy-Build': stamp } })).json();
    peer.send(JSON.stringify({ type: 'join', name: 'Wing', version: MULTIPLAYER_VERSION, build,
      lobby: { id: rooms.lobbies[0].id, password } }));
    await once(peer, 'message');

    const probes = new Map();
    const sentInputs = new Map();
    let playerId, prediction, reference, state, result;
    let tickMeasured = 0, sharedCheckpoints = 0;
    let maxPosError = 0, maxVelocityError = 0, maxCourseError = 0, maxAngleError = 0;
    let nextPing = 0, pingSeq = 0, readyAt = null, ready = false, passAt = null;
    const deadline = performance.now() + 18500;

    while (!result && performance.now() < deadline) {
      const now = performance.now();
      up.drain(now, m => {
        if (m.type === 'ping') probes.set(m.t, m.sentAt);
        socket.send(JSON.stringify(m));
      });
      down.drain(now, m => {
        switch (m.type) {
          case 'joined':
            assert.equal(m.version, MULTIPLAYER_VERSION);
            playerId = m.playerId;
            readyAt = now + 1300;
            break;
          case 'pong':
            clock.sample(probes.get(m.t), now, m.serverTimeMs);
            probes.delete(m.t);
            break;
          case 'roundStart':
            assert.deepEqual(m.tuning, customRace);
            clock.observe(m.serverTimeMs, now);
            prediction = new RoundPrediction(m, playerId, clock);
            reference = new Sim(m.seed, { tuning: m.tuning });
            reference.multiplayer = true;
            reference.startYOffset = m.startYOffset;
            reference.reset();
            reference.state = PHASE.Countdown;
            break;
          case 'roundState': {
            state = m;
            const peerBirds = peerCheckpoints.get(checkpointKey(m));
            if (peerBirds) {
              assert.deepEqual(m.players, peerBirds);
              sharedCheckpoints++;
            }
            prediction.reconcile(m, now);
            const own = m.players.find(p => p.playerId === playerId);
            if (!own || own.deathFrame != null) break;
            while (reference.frame < m.frame) {
              if (sentInputs.has(reference.frame)) reference.flap();
              reference.step();
            }
            maxPosError = Math.max(maxPosError, Math.abs(reference.birdY - own.y));
            maxVelocityError = Math.max(maxVelocityError, Math.abs(reference.birdV - own.v));
            maxCourseError = Math.max(maxCourseError, Math.abs(reference.distance - m.course.distance));
            maxAngleError = Math.max(maxAngleError, Math.abs(reference.birdAngle - own.angle));
            if (m.frame > COUNTDOWN && own.inputAck > 0) tickMeasured++;
            if (own.score > 0) passAt ??= now;
            break;
          }
          case 'roundResult':
            result = m;
            prediction.reconcile(m.state, now, true);
            break;
        }
      });
      if (playerId != null && now >= nextPing) {
        nextPing = now + (ready ? 1000 : 190);
        up.push({ type: 'ping', t: ++pingSeq, sentAt: now }, now);
      }
      if (!ready && readyAt != null && now >= readyAt) {
        ready = true;
        up.push({ type: 'ready', ready: true }, now);
        peer.send(JSON.stringify({ type: 'ready', ready: true }));
      }
      if (prediction && !prediction.finished && (passAt == null || now - passAt < 1600)) {
        prediction.advance(now);
        const sim = prediction.sim;
        const pipe = sim.pipes.find(p => p.X + sim.tuning.pipeWidth > sim.birdX - BIRD_R);
        const goal = pipe ? pipe.GapY + pipe.Gap / 2 + 15 : 300;
        if (sim.birdY > goal && sim.birdV > -100) {
          const input = prediction.flap(now);
          if (input) {
            sentInputs.set(input.frame, input.seq);
            up.push(input, now);
          }
        }
      }
      await delay(5);
    }
    assert.ok(result && state, 'the real round completed');
    assert.ok(result.standings[0].score > 0 && result.standings[0].playerId === playerId);
    assert.ok(tickMeasured > 20, 'compare several seconds of authoritative snapshots');
    assert.ok(sharedCheckpoints > 20, 'both clients get the same authoritative bird poses at each shared tick');
    assert.ok(Math.max(maxPosError, maxVelocityError, maxCourseError, maxAngleError) < 1e-8,
      'intended inputs and authoritative course match across runtimes: ' +
      JSON.stringify({ maxPosError, maxVelocityError, maxCourseError, maxAngleError }));
    const final = result.state.players.find(p => p.playerId === playerId);
    assert.ok(result.state.frame - final.deathFrame >= TICK * 3 / 4);
    assert.deepEqual(prediction.pending, []);
    assert.equal(prediction.sim.state, PHASE.Dead);
    assert.equal(prediction.sim.birdAngle, final.angle);
  });
