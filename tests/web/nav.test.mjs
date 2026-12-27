import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { dirname, resolve } from 'node:path';
import { PAGE_COUNT, READING_PAGE, CONTROL_PAGE, nextPage, nextPcIndex, decideSwipe } from '../../android/app/src/main/assets/www/nav.js';
import { TABLE_VERSION, CFG_VERSION, ID, CONTRACT } from '../../android/app/src/main/assets/www/contract.js';

const root = resolve(dirname(fileURLToPath(import.meta.url)), '../..');
const canonical = JSON.parse(readFileSync(resolve(root, 'contracts/phonebox-control.v1.json'), 'utf8'));

test('horizontal pages are exactly two and never wrap', () => {
  assert.equal(PAGE_COUNT, 2);
  assert.equal(READING_PAGE, 0);
  assert.equal(CONTROL_PAGE, 1);
  assert.equal(nextPage(0, 1), 1);
  assert.equal(nextPage(1, 1), 1);
  assert.equal(nextPage(1, -1), 0);
  assert.equal(nextPage(0, -1), 0);
  assert.equal(nextPage(0, 0), 0);
});

test('vertical neighbours never wrap and are absent for a single PC', () => {
  assert.equal(nextPcIndex(0, 1, 3), 1);
  assert.equal(nextPcIndex(1, -1, 3), 0);
  assert.equal(nextPcIndex(2, 1, 3), null);
  assert.equal(nextPcIndex(0, -1, 3), null);
  assert.equal(nextPcIndex(0, 1, 1), null);
  assert.equal(nextPcIndex(-1, 1, 3), null);
});

test('left swipe goes forward, right swipe goes back, edges stay put', () => {
  assert.deepEqual(decideSwipe({ dx: -90, dy: 4, dt: 180, page: 0 }), { type: 'page', page: 1 });
  assert.deepEqual(decideSwipe({ dx: 90, dy: -4, dt: 180, page: 1 }), { type: 'page', page: 0 });
  assert.deepEqual(decideSwipe({ dx: -90, dy: 4, dt: 180, page: 1 }), { type: 'none' });
  assert.deepEqual(decideSwipe({ dx: 90, dy: 4, dt: 180, page: 0 }), { type: 'none' });
});

test('the gesture needs travel, a clean horizontal dominance and bounded time', () => {
  assert.deepEqual(decideSwipe({ dx: 47, dy: 0, dt: 120, page: 0 }), { type: 'none' });
  assert.deepEqual(decideSwipe({ dx: 90, dy: 75, dt: 120, page: 0 }), { type: 'none' });
  assert.deepEqual(decideSwipe({ dx: 90, dy: 0, dt: 900, page: 0 }), { type: 'none' });
  assert.deepEqual(decideSwipe({ dx: NaN, dy: 0, dt: 120, page: 0 }), { type: 'none' });
});

test('vertical up/down directly targets the next/previous paired computer', () => {
  assert.deepEqual(decideSwipe({ dx: 3, dy: -100, dt: 220, page: 0, pcIndex: 0, pcCount: 3 }), { type: 'pc', index: 1 });
  assert.deepEqual(decideSwipe({ dx: 3, dy: 100, dt: 220, page: 1, pcIndex: 1, pcCount: 3 }), { type: 'pc', index: 0 });
  assert.deepEqual(decideSwipe({ dx: 3, dy: -100, dt: 220, page: 0, pcIndex: 2, pcCount: 3 }), { type: 'none' });
  assert.deepEqual(decideSwipe({ dx: 3, dy: -100, dt: 220, page: 0, pcIndex: 0, pcCount: 1 }), { type: 'none' });
});

test('vertical movement is left to controls/scroll regions but horizontal still turns the page', () => {
  assert.deepEqual(decideSwipe({ dx: 2, dy: -100, dt: 220, page: 0, pcIndex: 0, pcCount: 2, allowVertical: false }), { type: 'none' });
  assert.deepEqual(decideSwipe({ dx: -100, dy: 2, dt: 220, page: 0, pcIndex: 0, pcCount: 2, allowVertical: false }), { type: 'page', page: 1 });
});

test('phone compiled table is exactly the canonical v1 contract', () => {
  assert.equal(TABLE_VERSION, canonical.version);
  assert.equal(CFG_VERSION, canonical.cfgVersion);
  assert.equal(CONTRACT.length, canonical.entries.length);
  assert.deepEqual(CONTRACT.map((e) => e.id), canonical.entries.map((e) => e.id));
  assert.deepEqual(CONTRACT.map((e) => e.key), canonical.entries.map((e) => e.key));
  assert.deepEqual(CONTRACT.map((e) => e.kind), canonical.entries.map((e) => e.kind));
  assert.deepEqual(CONTRACT.map((e) => e.label), canonical.entries.map((e) => e.label));
  assert.equal(ID.MasterVolume, 101);
  assert.equal(ID.SystemShutdown, 301);
  assert.equal(new Set(CONTRACT.map((e) => e.id)).size, CONTRACT.length);
});
