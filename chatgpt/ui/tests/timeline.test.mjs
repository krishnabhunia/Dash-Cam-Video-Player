import assert from 'node:assert/strict';
import test from 'node:test';
import {clock, dateOf, dayStart, fragments, group, partAt, playbackPlan, recordingTime} from '../timeline.mjs';

const parts = [
  {startMs:1000, endMs:5000, front:'a', rear:'r'},
  {startMs:5000, endMs:5701, front:'b', rear:null},
  {startMs:6000, endMs:6600, front:null, rear:'s'},
  {startMs:7000, endMs:15000, front:'c', rear:'s'}
];

test('selection uses camera-local IST even if the PC is in another timezone', () => {
  const start = dayStart('2026-11-29');
  assert.equal(clock(start - 1), '23:59:59');
  assert.equal(dateOf(start - 1), '2026-11-28');
  assert.equal(clock(start), '00:00:00');
});

test('half-open intervals select the correct file at a boundary and no file in a gap', () => {
  assert.equal(partAt(parts, 4999).front, 'a');
  assert.equal(partAt(parts, 5000).front, 'b');
  assert.equal(partAt(parts, 5701), null);
  assert.equal(partAt(parts, 0), null);
  assert.equal(partAt([], 123), null);
});

test('compressed playback crosses gaps once and returns the selected-camera wall clock', () => {
  const plan = playbackPlan(parts, 'front', 4990);
  assert.deepEqual(plan.map(p => p.elapsedMs), [0, 10, 711]);
  assert.equal(recordingTime(plan, 0), 4990);
  assert.equal(recordingTime(plan, .01), 5000);
  assert.equal(recordingTime(plan, .710), 5700);
  assert.equal(recordingTime(plan, .711), 7000);
  assert.equal(recordingTime(plan, 999), 14999);
  assert.equal(playbackPlan(parts, 'both', 5701)[0].startMs, 6000);
  assert.deepEqual(group(parts, 400), [{startMs:1000,endMs:15000}]);
});

test('media fragments cover the exact plan without submitting an interval across source boundaries', () => {
  const plan = playbackPlan(parts, 'both', 4999);
  const chunks = [...fragments(plan)];
  let duration = 0;
  for (const {start, end, offset} of chunks) {
    assert.ok(plan.some(p => p.startMs <= start && end <= p.endMs));
    assert.ok(end - start >= 1 && end - start < 4240);
    assert.equal(offset, duration/1000);
    duration += end - start;
  }
  assert.equal(duration, 1 + 701 + 600 + 8000);
});
