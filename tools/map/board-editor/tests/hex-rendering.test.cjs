const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const source = fs.readFileSync(path.join(__dirname, '..', 'app.js'), 'utf8');
function rendering() {
  class Path {
    constructor() { this.points = []; }
    moveTo(x, y) { this.points.push([x, y]); }
    lineTo(x, y) { this.points.push([x, y]); }
    closePath() {}
  }
  const strokes = [];
  const ctx = { lineJoin: 'miter', lineCap: 'butt', fill() {}, save() {}, restore() {},
    stroke(path) { strokes.push({ path, join: this.lineJoin, cap: this.lineCap }); } };
  const cell = offset => ({ id: 0, polygons: [[[
    { x: offset, y: 0 }, { x: offset + 10, y: 0 }, { x: offset + 5, y: .01 },
  ]]] });
  const state = { project: { atomicTopology: { source: 'hex-resample', edges: [] },
    cells: [cell(0)], regions: [{ id: 0, cellIds: [0] }] },
    selected: new Set(), transform: { scale: 1 }, generationPreviewCells: null };
  const context = vm.createContext({ state, ctx, Path2D: Path,
    cellPolygons: cell => cell.polygons, coordinatesToPoints: polygons => polygons });
  for (const [first, next] of [['function tracePointPolygon(', 'function pointInCell('],
    ['function drawHexResampleOutlines()', 'function draw()'],
    ['function drawCells()', 'function drawCachedVectorBitmap(']]) {
    vm.runInContext(source.slice(source.indexOf(first), source.indexOf(next, source.indexOf(first))), context);
  }
  return { context, strokes, state, cell };
}
test('Hex fills defer outline drawing to a single final rounded stroke', () => {
  const { context, strokes } = rendering();
  context.drawCells();
  assert.equal(strokes.length, 0, 'fill pass stroked a second outline');
  context.drawHexResampleOutlines();
  assert.equal(strokes.length, 1);
  assert.equal(strokes[0].join, 'round');
  assert.equal(strokes[0].cap, 'round');
});
test('switching render data cannot reuse a previous workspace outline', () => {
  const { context, strokes, state, cell } = rendering();
  context.drawCells();
  context.drawHexResampleOutlines();
  state.project.cells = [cell(100)];
  state.vectorRenderCache = null;
  context.drawCells();
  context.drawHexResampleOutlines();
  assert(strokes[1].path.points.every(([x]) => x >= 100));
});
