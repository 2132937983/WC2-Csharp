const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const { Worker } = require('node:worker_threads');
const context = vm.createContext({});
vm.runInContext(fs.readFileSync(path.join(__dirname, '..', 'hex-smoothing.js'), 'utf8'), context);
const { smoothHexBoundaries, sampleCubic, smoothCornerControls } = context;
const p = (x, y) => ({ x, y });
const cell = (id, points) => ({ id, atomicCellIds: [id], polygons: [[points]] });
const key = point => `${point.x.toFixed(7)},${point.y.toFixed(7)}`;
function edgeUses(cells) {
  const uses = new Map();
  for (const cell of cells) for (const polygon of cell.polygons) for (const ring of polygon)
    ring.forEach((a, index) => {
      const b = ring[(index + 1) % ring.length];
      assert.notEqual(key(a), key(b), 'zero-length output edge');
      const pair = [key(a), key(b)].sort().join('|');
      const entries = uses.get(pair) || [];
      entries.push([key(a), key(b)]);
      uses.set(pair, entries);
    });
  return uses;
}
function area(cells) {
  return cells.reduce((sum, cell) => sum + cell.polygons.reduce((sum, polygon) =>
    sum + polygon.reduce((sum, ring) => sum + Math.abs(ring.reduce((twice, a, index) => {
      const b = ring[(index + 1) % ring.length];
      return twice + a.x * b.y - a.y * b.x;
    }, 0)) / 2, 0), 0), 0);
}
function junction(rank = 0) {
  return {
    cells: [cell(0, [p(0, 0), p(10, 0), p(5, 5)]),
      cell(1, [p(10, 0), p(10, 10), p(0, 10), p(5, 5)]),
      cell(2, [p(0, 10), p(0, 0), p(5, 5)])],
    regions: [0, 1, 2].map(id => ({ id, cellIds: [id] })),
    atomicTopology: { edges: [{ first: 0, second: 1, rank },
      { first: 1, second: 2, rank }, { first: 2, second: 0, rank }] },
    candidates: [{ point: p(5, 5), previous: p(10, 0), next: p(0, 0) }],
    range: .42, smoothingPasses: 2,
  };
}
test('junction stays attached and every curved segment is shared in opposite directions', () => {
  const input = junction();
  const topology = JSON.stringify(input.atomicTopology);
  const result = smoothHexBoundaries(input);
  assert.equal(result.statistics.successful, 1);
  assert.equal(result.statistics.pairedEdges, 2);
  assert.equal(result.statistics.unmatchedEdges, 0);
  assert.equal(JSON.stringify(input.atomicTopology), topology);
  assert(Math.abs(area(result.cells) - 100) < 1e-8, 'coverage area changed');
  for (const entries of edgeUses(result.cells).values()) {
    assert(entries.length <= 2);
    if (entries.length === 2) assert.deepEqual(entries[0], [...entries[1]].reverse());
  }
  for (const output of result.cells)
    assert(output.polygons[0][0].some(point => key(point) === key(p(5, 5))));
});
test('hard boundaries and their junctions remain unchanged', () => {
  const input = junction(2), before = JSON.stringify(input.cells);
  const result = smoothHexBoundaries(input);
  assert.equal(JSON.stringify(input.cells), before);
  assert.equal(result.cells.length, 0);
  assert.equal(result.statistics.protectedCandidates, 1);
});
test('two-owner zigzag is cleaned even without outer-point candidates', () => {
  const boundary = [p(5, 0), p(4, 2), p(5, 4), p(4, 6), p(5, 8), p(5, 10)];
  const input = { cells: [cell(0, [p(0, 0), ...boundary, p(0, 10)]),
    cell(1, [...boundary.slice().reverse(), p(10, 0), p(10, 10)])],
    regions: [{ id: 0, cellIds: [0] }, { id: 1, cellIds: [1] }],
    atomicTopology: { edges: [{ first: 0, second: 1, rank: 0 }] },
    candidates: [], range: .42, smoothingPasses: 2 };
  const result = smoothHexBoundaries(input);
  assert(result.statistics.movedVertices > 0);
  assert.equal(result.statistics.unmatchedEdges, 0);
  assert(Math.abs(area(result.cells) - 100) < 1e-8);
  edgeUses(result.cells);
});
test('internal edges of one logical owner are not smoothed', () => {
  const input = junction();
  input.regions = [{ id: 0, cellIds: [0, 1, 2] }];
  assert.equal(smoothHexBoundaries(input).cells.length, 0);
});
test('gentle degree-2 bends are rounded without needing a sharp-tooth candidate', () => {
  const boundary = [p(5, 0), p(4.8, 2), p(5, 4)];
  const input = { cells: [cell(0, [p(0, 0), ...boundary, p(0, 4)]),
    cell(1, [...boundary.slice().reverse(), p(10, 0), p(10, 4)])],
    regions: [{ id: 0, cellIds: [0] }, { id: 1, cellIds: [1] }],
    atomicTopology: { edges: [{ first: 0, second: 1, rank: 0 }] },
    candidates: [], range: .42, smoothingPasses: 1 };
  const result = smoothHexBoundaries(input);
  assert.equal(result.statistics.movedVertices, 0);
  assert.equal(result.statistics.successful, 1);
  assert.equal(result.statistics.pairedEdges, 2);
  assert(Math.abs(area(result.cells) - 40) < 1e-8);
  edgeUses(result.cells);
});
test('curve derivatives match across the corner and have zero curvature at straight joins', () => {
  const first = smoothCornerControls(p(0, 0), p(1, 1), p(1, 0), p(1, 1), p(0, 0), p(0, 1));
  const second = smoothCornerControls(p(1, 1), p(2, 3), p(1, 1), p(0, 2), p(0, 1), p(0, 0));
  const derivatives = (controls, end) => {
    const [a, b, c] = end ? controls.slice(-3).reverse() : controls.slice(0, 3);
    const sign = end ? -1 : 1;
    return [p(sign * 5 * (b.x - a.x), sign * 5 * (b.y - a.y)),
      p(20 * (c.x - 2 * b.x + a.x), 20 * (c.y - 2 * b.y + a.y))];
  };
  const close = (a, b) => assert(Math.hypot(a.x - b.x, a.y - b.y) < 1e-10);
  derivatives(first, true).forEach((value, index) => close(value, derivatives(second, false)[index]));
  close(derivatives(first, false)[1], p(0, 0));
  close(derivatives(second, true)[1], p(0, 0));
});
test('adaptive sampling simplifies straight curves and respects a curved error bound', () => {
  assert.equal(sampleCubic(p(0, 0), p(1, 0), p(2, 0), p(3, 0), .001).length, 2);
  const tolerance = .01;
  const sampled = sampleCubic(p(0, 0), p(0, 1), p(1, 1), p(1, 0), tolerance);
  assert(sampled.length > 2 && sampled.length < 80);
  for (let i = 0; i <= 1000; i++) {
    const t = i / 1000, exact = p(3 * t * t - 2 * t ** 3, 3 * t * (1 - t));
    let nearest = Infinity;
    for (let index = 1; index < sampled.length; index++) {
      const a = sampled[index - 1], b = sampled[index], dx = b.x - a.x, dy = b.y - a.y;
      const s = Math.max(0, Math.min(1, ((exact.x - a.x) * dx + (exact.y - a.y) * dy) / (dx * dx + dy * dy)));
      nearest = Math.min(nearest, Math.hypot(exact.x - a.x - s * dx, exact.y - a.y - s * dy));
    }
    assert(nearest <= tolerance);
  }
});
test('geometry Worker reports smoothing progress and returns results without a WASM dependency', async t => {
  const worker = new Worker(`
    const { parentPort, workerData } = require('node:worker_threads');
    const fs = require('node:fs'), vm = require('node:vm'), path = require('node:path');
    global.self = {
      location: { href: 'http://localhost/geometry-worker.js' },
      postMessage: message => parentPort.postMessage(message),
      addEventListener: (type, listener) => parentPort.on(type, data => listener({data})),
    };
    global.fetch = async () => { throw Error('WASM intentionally unavailable'); };
    global.importScripts = name => vm.runInThisContext(fs.readFileSync(
      path.join(path.dirname(workerData), name.split('?')[0]), 'utf8'));
    vm.runInThisContext(fs.readFileSync(workerData, 'utf8'));
  `, { eval: true, workerData: path.join(__dirname, '..', 'geometry-worker.js') });
  t.after(() => worker.terminate());
  const progress = [];
  const result = await new Promise((resolve, reject) => {
    const timeout = setTimeout(() => reject(Error('smoothing Worker timed out')), 5000);
    worker.once('error', reject);
    worker.on('message', message => {
      if (message.type === 'progress') progress.push(message.phase);
      if (message.type === 'error') { clearTimeout(timeout); reject(Error(message.error)); }
      if (message.type === 'hex-smoothing-result') {
        clearTimeout(timeout);
        resolve(message.result);
      }
    });
    worker.postMessage({ type: 'hex-smoothing', id: 7, input: junction() });
  });
  assert.equal(result.statistics.successful, 1);
  assert(progress.includes('边界索引'));
  assert(progress.includes('曲线生成'));
});
