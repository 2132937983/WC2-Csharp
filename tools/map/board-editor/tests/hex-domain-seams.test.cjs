const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');

async function partition(samples, domainRings = null, discardPolicy = null, options = {}) {
  const { instance } = await WebAssembly.instantiate(fs.readFileSync(
    path.join(__dirname, '..', 'wasm', 'board_geometry.wasm')),
  { env: { emscripten_notify_memory_growth() {} } });
  const w = instance.exports;
  w._initialize?.();
  const boundary = Array.from({ length: 41 }, (_, i) =>
    [25 + 6 * Math.sin(i * .31) + .01347 * i, i]);
  const domains = domainRings || [[[[0, 0], ...boundary, [0, 40]]],
    [[...boundary.slice().reverse(), [50, 0], [50, 40]]]];
  const values = [domains.length];
  domains.forEach((rings, owner) => {
    values.push(owner, owner, rings.length);
    for (const ring of rings) {
      values.push(ring.length);
      for (const point of ring) values.push(...point);
    }
  });
  const pointer = w.alloc_f64(values.length);
  new Float64Array(w.memory.buffer, pointer, values.length).set(values);
  const area = options.area || { x: 0, y: 0, width: 50, height: 40 };
  assert(w.hex_resample_begin(pointer, values.length, area.x, area.y, area.width, area.height, samples));
  w.free_f64(pointer);
  if (discardPolicy) {
    const policyPointer = w.alloc_f64(discardPolicy.length);
    new Float64Array(w.memory.buffer, policyPointer, discardPolicy.length).set(discardPolicy);
    assert(w.hex_resample_set_domain_policy(policyPointer, discardPolicy.length));
    w.free_f64(policyPointer);
  }
  while (w.hex_resample_run_batch(65536) < w.hex_resample_total()) {}
  const targetPointer = w.alloc_f64(domains.length);
  new Float64Array(w.memory.buffer, targetPointer, domains.length).set(
    options.targets || Array(domains.length).fill(8));
  assert(w.hex_partition_domains(targetPointer, domains.length));
  w.free_f64(targetPointer);
  assert(w.hex_resample_finish());
  const output = new Float64Array(w.memory.buffer, w.result_pointer(), w.result_length());
  const polygons = [];
  let cursor = 1;
  for (let owner = 0; owner < output[0]; owner++) {
    const polygonCount = output[cursor++];
    for (let i = 0; i < polygonCount; i++) {
      const ringCount = output[cursor++], polygon = [];
      for (let j = 0; j < ringCount; j++) {
        const pointCount = output[cursor++], points = [];
        for (let k = 0; k < pointCount; k++) points.push([output[cursor++], output[cursor++]]);
        let area = 0, perimeter = 0;
        for (let k = 0; k < pointCount; k++) {
          const a = points[k], b = points[(k + 1) % pointCount];
          area += a[0] * b[1] - a[1] * b[0];
          perimeter += Math.hypot(a[0] - b[0], a[1] - b[1]);
        }
        polygon.push({ area: Math.abs(area) / 2, perimeter, points });
      }
      polygons.push({ owner, componentIndex: i, rings: polygon });
    }
  }
  const adjacencyCount = output[cursor++];
  cursor += adjacencyCount * 4;
  const insetCount = output[cursor++];
  cursor += insetCount * 7;
  const version = output[cursor++];
  cursor += 9; // lattice geometry
  const atomCount = output[cursor++], atoms = [];
  for (let i = 0; i < atomCount; i++) {
    const atom = { id: output[cursor++], column: output[cursor++], row: output[cursor++],
      owner: output[cursor++], domain: output[cursor++],
      x: output[cursor++], y: output[cursor++], partial: version >= 2 ? Boolean(output[cursor++]) : false };
    if (version >= 3) atom.componentIndex = output[cursor++];
    if (version >= 4) {
      atom.area = output[cursor++];
      const rings = output[cursor++];
      for (let ring=0;ring<rings;ring++) { const points=output[cursor++]; cursor += points*2; }
    }
    atoms.push(atom);
  }
  const edgeCount = output[cursor++], edges = [];
  for (let i = 0; i < edgeCount; i++) {
    const edge = { first: output[cursor++], second: output[cursor++], rank: output[cursor++] };
    if (version >= 3) edge.length = output[cursor++];
    if (version >= 4) { const segments=output[cursor++]; cursor += segments*4; }
    edges.push(edge);
  }
  assert.equal(cursor, output.length, 'workspace payload was not fully decoded');
  polygons.workspace = { atoms, edges };
  return polygons;
}
test('evidence59: clipped coastal pieces have atom support and one connected component per logical owner', async t => {
  const fixture = require('./fixtures/evidence59-domains.json');
  const domains = fixture.domains.map(domain => domain.polygons.flatMap(polygon => polygon));
  const counts = new Map();
  for (const domain of fixture.domains) counts.set(domain.geographicDomainId,
    (counts.get(domain.geographicDomainId) || 0) + 1);
  const mean = fixture.domains.reduce((sum, domain) => sum + domain.area, 0) / fixture.targetCellCount;
  const policies = fixture.domains.map(domain => Number(domain.kind === 'land' &&
    domain.area < mean && counts.get(domain.geographicDomainId) === 1));
  const polygons = await partition(fixture.targetCellCount, domains, policies,
    { area: fixture.area, targets: fixture.domains.map(domain => domain.target) });
  const owners = new Set(polygons.map(polygon => polygon.owner));
  const atoms = polygons.workspace.atoms;
  const supported = new Set(atoms.map(atom => `${atom.owner}:${atom.componentIndex}`));
  const unsupported = polygons.filter(polygon => !supported.has(`${polygon.owner}:${polygon.componentIndex}`));
  t.diagnostic(JSON.stringify({ polygons: polygons.length, logicalOwners: owners.size,
    unsupported: unsupported.length, atoms: atoms.length }));
  assert.equal(unsupported.length, 0, 'coastal polygon has no underlying clipped Hex piece');
  assert.equal(polygons.length, owners.size, 'a logical owner still contains disconnected coastal satellites');
  const graph = new Map(atoms.map(atom => [atom.id, []]));
  for (const edge of polygons.workspace.edges) {
    const first = atoms[edge.first], second = atoms[edge.second];
    assert(first && second);
    if (edge.rank === 0) {
      assert.equal(first.domain, second.domain);
      assert(Math.abs(first.column - second.column) <= 1 && Math.abs(first.row - second.row) <= 1);
      assert(first.column !== second.column || first.row !== second.row,
        'disconnected pieces in one Hex were connected back together');
    }
    if (first.owner === second.owner) {
      assert.equal(edge.rank, 0);
      graph.get(first.id).push(second.id); graph.get(second.id).push(first.id);
    }
  }
  const reached = new Set();
  let components = 0;
  for (const atom of atoms) {
    if (reached.has(atom.id)) continue;
    ++components;
    const queue = [atom.id];
    while (queue.length) {
      const id = queue.pop();
      if (reached.has(id)) continue;
      reached.add(id);
      queue.push(...graph.get(id).filter(next => !reached.has(next)));
    }
  }
  assert.equal(components, owners.size, 'logical owner has disconnected underlying Hex components');
  const expectedArea = fixture.domains.reduce((sum, domain) => sum + domain.area, 0);
  const actualArea = polygons.reduce((sum, polygon) => sum + polygon.rings.reduce((sum, ring, index) =>
    sum + (index ? -ring.area : ring.area), 0), 0);
  assert(Math.abs(actualArea - expectedArea) < .001, `map coverage changed: ${actualArea} / ${expectedArea}`);
});
test('seam cleanup preserves the area of a genuine island and its surrounding domain', async () => {
  const island = [[20, 10], [30, 10], [30, 30], [20, 30]];
  const polygons = await partition(1024, [
    [[[0, 0], [50, 0], [50, 40], [0, 40]], island.slice().reverse()], [island],
  ]);
  const areas = [0, 0];
  for (const polygon of polygons) areas[polygon.owner < 8 ? 0 : 1] +=
    polygon.rings.reduce((sum, ring, index) => sum + (index ? -ring.area : ring.area), 0);
  assert(Math.abs(areas[0] - 1800) < 1e-4);
  assert(Math.abs(areas[1] - 200) < 1e-4);
});
test('a thin enclosed domain with no Hex center remains a distinct hard domain', async () => {
  const lake = [[10, 19.4], [40, 19.4], [40, 20.1], [10, 20.1]];
  const polygons = await partition(64, [
    [[[0, 0], [50, 0], [50, 40], [0, 40]], lake.slice().reverse()], [lake],
  ]);
  const lakeAtoms = polygons.workspace.atoms.filter(atom => atom.domain === 1);
  assert(lakeAtoms.length > 0);
  assert(lakeAtoms.every(atom => atom.partial), 'fixture unexpectedly contains an ordinary lake center');
  const lakeOwners = new Set(lakeAtoms.map(atom => atom.owner));
  const area = polygons.filter(polygon => lakeOwners.has(polygon.owner))
    .reduce((sum, polygon) => sum + polygon.rings.reduce((sum, ring, index) =>
      sum + (index ? -ring.area : ring.area), 0), 0);
  assert(Math.abs(area - 21) < 1e-4, `protected lake erased or crossed: ${area}`);
  const graph = new Map(lakeAtoms.map(atom => [atom.id, []]));
  for (const edge of polygons.workspace.edges) {
    if (!graph.has(edge.first) || !graph.has(edge.second)) continue;
    assert.equal(edge.rank, 0);
    graph.get(edge.first).push(edge.second);
    graph.get(edge.second).push(edge.first);
  }
  const reached = new Set(), queue = [lakeAtoms[0].id];
  while (queue.length) {
    const id = queue.pop();
    if (reached.has(id)) continue;
    reached.add(id);
    queue.push(...graph.get(id).filter(neighbor => !reached.has(neighbor)));
  }
  assert.equal(reached.size, lakeAtoms.length);
});
test('an explicitly discardable tiny island may still join its surrounding domain', async () => {
  const island = [[20, 19.4], [20.2, 19.4], [20.2, 19.6], [20, 19.6]];
  const polygons = await partition(64, [
    [[[0, 0], [50, 0], [50, 40], [0, 40]], island.slice().reverse()], [island],
  ], [0, 1]);
  assert(!polygons.workspace.atoms.some(atom => atom.domain === 1));
  const area = polygons.reduce((sum, polygon) => sum + polygon.rings.reduce((sum, ring, index) =>
    sum + (index ? -ring.area : ring.area), 0), 0);
  assert(Math.abs(area - 2000) < 1e-4);
});
test('a narrow curved hard domain remains covered beside two neighboring domains', async () => {
  const left = Array.from({ length: 81 }, (_, i) => [25 + 5 * Math.sin(i * .21), i / 2]);
  const right = left.map(([x, y]) => [x + .7, y]);
  const polygons = await partition(4096, [
    [[[0, 0], ...left, [0, 40]]],
    [[...left, ...right.slice().reverse()]],
    [[...right.slice().reverse(), [50, 0], [50, 40]]],
  ]);
  const total = polygons.reduce((sum, polygon) => sum + polygon.rings.reduce((sum, ring, index) =>
    sum + (index ? -ring.area : ring.area), 0), 0);
  assert(Math.abs(total - 2000) < 1e-4, `coverage changed: ${total}`);
  assert(polygons.some(polygon => polygon.owner >= 8 && polygon.owner < 16));
});
for (const samples of [256, 1024, 4096]) {
  test(`hard-domain seams at ${samples} Hex samples contain no needle holes or satellite slivers`, async () => {
    const polygons = await partition(samples);
    if (samples >= 1024) {
      const owners = new Set(polygons.map(polygon => polygon.owner));
      assert.equal(polygons.length, owners.size,
        'boundary repair created a disconnected satellite polygon for an owner');
    }
    const thin = polygons.flatMap(polygon => polygon.rings.filter(ring =>
      ring.area / Math.max(ring.perimeter, 1e-12) < 1e-5));
    assert.equal(thin.length, 0, 'rounding mismatch left a hairline ring');
    const area = polygons.reduce((sum, polygon) => sum + polygon.rings.reduce((sum, ring, index) =>
      sum + (index ? -ring.area : ring.area), 0), 0);
    assert(Math.abs(area - 2000) < 1e-4, `hard-domain coverage changed: ${area}`);
    const { atoms, edges } = polygons.workspace;
    const byId = new Map(atoms.map(atom => [atom.id, atom]));
    const graph = new Map(atoms.map(atom => [atom.id, []]));
    for (const edge of edges) {
      const first = byId.get(edge.first), second = byId.get(edge.second);
      assert(first && second, 'dangling atom reference');
      if (first.domain !== second.domain) assert.equal(edge.rank, 3);
      if (first.owner !== second.owner) continue;
      graph.get(first.id).push(second.id);
      graph.get(second.id).push(first.id);
    }
    assert(atoms.some(atom => atom.partial), 'boundary slots are missing from persistent topology');
    const owners = new Map();
    for (const atom of atoms) {
      if (!owners.has(atom.owner)) owners.set(atom.owner, []);
      owners.get(atom.owner).push(atom.id);
    }
    for (const members of owners.values()) {
      const reached = new Set(), queue = [members[0]];
      while (queue.length) {
        const id = queue.pop();
        if (reached.has(id)) continue;
        reached.add(id);
        queue.push(...graph.get(id).filter(neighbor => !reached.has(neighbor)));
      }
      assert.equal(reached.size, members.length, 'halo ownership is disconnected from its Hex roots');
    }
  });
}
