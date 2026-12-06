const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const context = vm.createContext({});
vm.runInContext(fs.readFileSync(path.join(__dirname, '..', 'project-save.js'), 'utf8'), context);
const { jsonChunks, projectForSave } = context.boardProjectSaver;

test('chunked project encoding matches JSON including repeated snapshots and typed arrays', () => {
  const geometry = { points: [[1, 2], [3, 4]], label: '海陆边界\n"测试"', empty: undefined };
  const value = { cells: [geometry], history: [geometry, geometry],
    labels: new Uint16Array([1, 2, 65535]), date: new Date('2026-12-04T00:00:00Z'),
    unknown: [undefined, NaN, Infinity], hidden: { toJSON() { return undefined; } } };
  assert.equal([...jsonChunks(value, 12)].join(''), JSON.stringify(value));
});
test('large arrays are emitted in multiple chunks and round trip without one large JSON string', () => {
  const value = { cells: Array.from({ length: 10000 }, (_, id) => ({ id, x: id / 3 })) };
  const chunks = [...jsonChunks(value, 4096)];
  assert(chunks.length > 20);
  assert(chunks.every(chunk => chunk.length < 8192));
  assert.deepEqual(JSON.parse(chunks.join('')), value);
});
test('cycle errors are explicit rather than silently hanging', () => {
  const value = {};
  value.self = value;
  assert.throws(() => [...jsonChunks(value)], /循环引用/);
});
test('saving reads live inputs without cloning the full geometry or changing the current project', () => {
  const cells = [{ id: 5 }];
  const state = { project: { cells, workspace: { stage: 'hex', documents: [{ id: 'previous' }] } },
    domainPolygons: [{ id: 'domain' }], vectorDomainComponents: [{ id: 'hard-domain' }],
    selected: new Set([5]), selectedBlockIds: new Set([2]), guideImages: new Map() };
  const output = projectForSave(state);
  assert.equal(output.cells, cells);
  assert.equal(output.workspace.liveInputs.domainPolygons, state.domainPolygons);
  assert.equal(output.workspace.liveRuntime.vectorDomainComponents, state.vectorDomainComponents);
  assert.equal(state.project.workspace.liveInputs, undefined);
  assert.deepEqual(JSON.parse([...jsonChunks(output)].join('')).workspace.liveRuntime.selectedCellIds, [5]);
});
