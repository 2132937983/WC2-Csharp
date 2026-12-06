const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

async function triangulate(areas) {
  const { instance } = await WebAssembly.instantiate(fs.readFileSync(
    path.join(__dirname, '..', 'wasm', 'board_geometry.wasm')),
    { env: { emscripten_notify_memory_growth() {} } });
  const w = instance.exports; w._initialize?.();
  const input = [areas.length];
  for (const rings of areas) {
    input.push(rings.length);
    for (const ring of rings) { input.push(ring.length); for (const p of ring) input.push(...p); }
  }
  const pointer = w.alloc_f64(input.length);
  new Float64Array(w.memory.buffer, pointer, input.length).set(input);
  const success = w.triangulate_areas(pointer, input.length);
  w.free_f64(pointer);
  const output = new Float64Array(w.memory.buffer, w.result_pointer(), w.result_length()).slice();
  return { success, output };
}
const square = (x, y, w, h) => [[x,y],[x+w,y],[x+w,y+h],[x,y+h]];
function area(output) {
  let cursor = 1, sum = 0;
  for (let i = 0; i < output[0]; i++) {
    const count = output[cursor++]; assert(count > 0);
    for (let j = 0; j < count; j++) {
      const [ax, ay, bx, by, cx, cy] = output.slice(cursor, cursor + 6); cursor += 6;
      sum += Math.abs((bx-ax)*(cy-ay)-(by-ay)*(cx-ax))/2;
    }
  }
  assert.equal(cursor, output.length);
  return sum;
}
test('triangulation preserves holes regardless of input winding and duplicate closing points', async () => {
  const outside = square(0,0,10,10); outside.push(outside[0]);
  const { success, output } = await triangulate([[outside, square(3,3,4,4)]]);
  assert.equal(success,1); assert(Math.abs(area(output)-84)<1e-7);
});
test('touching rings and self-touching even-odd contours normalize before triangulation', async () => {
  const cases = [
    { rings: [square(0,0,10,10),square(0,3,4,4)], expected:84 },
    { rings: [[[0,0],[2,2],[0,2],[2,0]]], expected:2 },
    { rings: [square(0,0,2,2),square(2,2,2,2)], expected:8 },
  ];
  for (const { rings, expected } of cases) {
    const { success, output } = await triangulate([rings]);
    assert.equal(success,1); assert(Math.abs(area(output)-expected)<1e-7);
  }
});
test('render mesh retains narrow nonempty regions that four-decimal rounding erased', async () => {
  const { success, output } = await triangulate([[square(0,0,.00002,1)], [square(1,0,2,2)]]);
  assert.equal(success,1); assert(Math.abs(area(output)-4.00002)<1e-8);
});
test('an empty region reports its exact index instead of a generic triangulator failure', async () => {
  const { success, output } = await triangulate([[square(0,0,1,1)], [[[0,0],[1,0],[2,0]]]]);
  assert.equal(success,0); assert.equal(output[0],-1); assert.equal(output[1],1);
});
