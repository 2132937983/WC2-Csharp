"use strict";

// Executed in the geometry Worker. Input cells are private structured clones;
// ownership and persistent Hex adjacency are never changed by smoothing.
function sampleBezier(controls, tolerance, depth = 0, output = [controls[0]]) {
  const distance = (point, start, end) => {
    const dx = end.x - start.x, dy = end.y - start.y;
    const lengthSquared = dx * dx + dy * dy;
    const t = lengthSquared ? Math.max(0, Math.min(1,
      ((point.x - start.x) * dx + (point.y - start.y) * dy) / lengthSquared)) : 0;
    return Math.hypot(point.x - start.x - t * dx, point.y - start.y - t * dy);
  };
  const a = controls[0], d = controls.at(-1);
  let flat = true, previousDirection = null;
  for (let index = 1; index < controls.length; index++) {
    if (distance(controls[index], a, d) > tolerance) flat = false;
    const dx = controls[index].x - controls[index - 1].x;
    const dy = controls[index].y - controls[index - 1].y;
    const length = Math.hypot(dx, dy);
    if (length < 1e-12) continue;
    const direction = { x: dx / length, y: dy / length };
    // A flatness bound alone can leave visibly angled samples near an endpoint.
    if (previousDirection && direction.x * previousDirection.x +
        direction.y * previousDirection.y < Math.cos(Math.PI / 30)) flat = false;
    previousDirection = direction;
  }
  if (depth >= 10 || flat) {
    output.push(d);
    return output;
  }
  const middle = (p, q) => ({ x: (p.x + q.x) / 2, y: (p.y + q.y) / 2 });
  const left = [a], right = [d];
  let level = controls;
  while (level.length > 1) {
    level = level.slice(1).map((point, index) => middle(level[index], point));
    left.push(level[0]);
    right.push(level.at(-1));
  }
  sampleBezier(left, tolerance, depth + 1, output);
  sampleBezier(right.reverse(), tolerance, depth + 1, output);
  return output;
}
function sampleCubic(a, b, c, d, tolerance) {
  return sampleBezier([a, b, c, d], tolerance);
}

// Quintic Hermite segment: prescribed velocity and acceleration at both ends.
// Adjacent segments use the same derivatives, including zero curvature where
// a curve joins an unchanged straight edge.
function smoothCornerControls(a, b, startVelocity, endVelocity, startAcceleration, endAcceleration) {
  return [a,
    { x: a.x + startVelocity.x / 5, y: a.y + startVelocity.y / 5 },
    { x: a.x + 2 * startVelocity.x / 5 + startAcceleration.x / 20,
      y: a.y + 2 * startVelocity.y / 5 + startAcceleration.y / 20 },
    { x: b.x - 2 * endVelocity.x / 5 + endAcceleration.x / 20,
      y: b.y - 2 * endVelocity.y / 5 + endAcceleration.y / 20 },
    { x: b.x - endVelocity.x / 5, y: b.y - endVelocity.y / 5 }, b];
}

function smoothHexBoundaries({ cells, regions, atomicTopology, candidates, range, smoothingPasses },
  reportProgress = () => {}) {
  const cellPolygons = cell => cell.polygons || (cell.polygon ? [[cell.polygon]] : []);
  const vertexKeys = new WeakMap();
  const vertexKey = point => {
    let key = vertexKeys.get(point);
    if (key === undefined) {
      key = `${point.x.toFixed(4)},${point.y.toFixed(4)}`;
      vertexKeys.set(point, key);
    }
    return key;
  };
  const edgeKey = (first, second) => {
    const a = vertexKey(first), b = vertexKey(second);
    return a < b ? `${a}|${b}` : `${b}|${a}`;
  };
  // Junction positions were established by inset. Keep branch attachment points
  // fixed here and round their incident edges; only degree-2 teeth may collapse.
  const spikeMoves = new Map();
  // The C++ outer-point list only contains three-way logical junctions. A
  // hex boundary can also contain degree-2 teeth between two logical owners.
  // Find those through the persistent atom adjacency (rank 0 only), then
  // collapse a non-adjacent set so a whole zigzag cannot flip in one pass.
  const regionByCell = new Map();
  for (const region of regions)
    for (const cellId of region.cellIds) regionByCell.set(cellId, region.id);
  const cellByAtom = new Map();
  for (const cell of cells)
    for (const atomId of cell.atomicCellIds || []) cellByAtom.set(atomId, cell.id);
  const pairKey = (first, second) => first < second ? `${first}|${second}` : `${second}|${first}`;
  const rankByCellPair = new Map();
  for (const edge of atomicTopology?.edges || []) {
    const first = cellByAtom.get(edge.first), second = cellByAtom.get(edge.second);
    if (first == null || second == null || first === second) continue;
    const key = pairKey(first, second);
    rankByCellPair.set(key, Math.max(rankByCellPair.get(key) ?? 0, edge.rank ?? 0));
  }
  const edgeUses = new Map();
  const vertexPoints = new Map();
  for (const cell of cells) for (const polygon of cellPolygons(cell))
    for (const ring of polygon) for (let index = 0; index < ring.length; index++) {
      const first = ring[index], second = ring[(index + 1) % ring.length];
      const key = edgeKey(first, second);
      if (!edgeUses.has(key)) edgeUses.set(key, []);
      edgeUses.get(key).push({ cellId: cell.id, regionId: regionByCell.get(cell.id), first, second });
      vertexPoints.set(vertexKey(first), first);
      vertexPoints.set(vertexKey(second), second);
    }
  const boundaryGraph = new Map();
  const connect = (first, second) => {
    const a = vertexKey(first), b = vertexKey(second);
    if (!boundaryGraph.has(a)) boundaryGraph.set(a, new Set());
    if (!boundaryGraph.has(b)) boundaryGraph.set(b, new Set());
    boundaryGraph.get(a).add(b);
    boundaryGraph.get(b).add(a);
  };
  for (const uses of edgeUses.values()) {
    if (uses.length !== 2 || uses[0].regionId == null ||
        uses[0].regionId === uses[1].regionId) continue;
    if ((rankByCellPair.get(pairKey(uses[0].cellId, uses[1].cellId)) ?? 1) !== 0) continue;
    connect(uses[0].first, uses[0].second);
  }

  // Hard coastline / country / geography vertices stay fixed, even if another
  // free edge reaches the same point. Ownership comes from atomic topology.
  const protectedVertices = new Set();
  for (const uses of edgeUses.values()) {
    const hard = uses.length !== 2 || (uses[0].regionId !== uses[1].regionId &&
      (rankByCellPair.get(pairKey(uses[0].cellId, uses[1].cellId)) ?? 1) !== 0);
    if (hard) for (const use of uses) {
      protectedVertices.add(vertexKey(use.first));
      protectedVertices.add(vertexKey(use.second));
    }
  }
  const candidateCount = candidates.length;
  candidates = candidates.filter(candidate => {
    const key = vertexKey(candidate.point), neighbors = boundaryGraph.get(key);
    return !protectedVertices.has(key) && neighbors?.has(vertexKey(candidate.previous)) &&
      neighbors.has(vertexKey(candidate.next));
  });
  reportProgress("边界索引", 1, 1);
  for (const candidate of candidates) {
    if (boundaryGraph.get(vertexKey(candidate.point))?.size !== 2) continue;
    const first = { x: candidate.previous.x - candidate.point.x,
      y: candidate.previous.y - candidate.point.y };
    const second = { x: candidate.next.x - candidate.point.x,
      y: candidate.next.y - candidate.point.y };
    const denominator = Math.hypot(first.x, first.y) * Math.hypot(second.x, second.y);
    if (denominator < 1e-9) continue;
    const angle = Math.acos(Math.max(-1, Math.min(1,
      (first.x * second.x + first.y * second.y) / denominator)));
    const sharpLimit = Math.PI * 2 / 3;
    if (angle >= sharpLimit) continue;
    spikeMoves.set(vertexKey(candidate.point), {
      x: (candidate.previous.x + candidate.next.x) / 2,
      y: (candidate.previous.y + candidate.next.y) / 2,
    });
  }
  for (let pass = 0; pass < smoothingPasses; pass++) {
    const passTeeth = [];
    for (const [key, neighbors] of boundaryGraph) {
      if (neighbors.size !== 2 || protectedVertices.has(key)) continue;
      const point = spikeMoves.get(key) || vertexPoints.get(key);
      const [firstKey, secondKey] = [...neighbors];
      const previous = spikeMoves.get(firstKey) || vertexPoints.get(firstKey);
      const next = spikeMoves.get(secondKey) || vertexPoints.get(secondKey);
      if (!point || !previous || !next) continue;
      const a = { x: previous.x - point.x, y: previous.y - point.y };
      const b = { x: next.x - point.x, y: next.y - point.y };
      const denominator = Math.hypot(a.x, a.y) * Math.hypot(b.x, b.y);
      if (denominator < 1e-9) continue;
      const angle = Math.acos(Math.max(-1, Math.min(1,
        (a.x * b.x + a.y * b.y) / denominator)));
      if (angle >= Math.PI * 5 / 6) continue;
      const tooth = { key, neighbors: [firstKey, secondKey], previous, next, angle };
      passTeeth.push(tooth);
    }
    passTeeth.sort((first, second) => first.angle - second.angle);
    const blockedTeeth = new Set();
    const passMoves = new Map();
    for (const tooth of passTeeth) {
      if (blockedTeeth.has(tooth.key)) continue;
      passMoves.set(tooth.key, {
        x: (tooth.previous.x + tooth.next.x) / 2,
        y: (tooth.previous.y + tooth.next.y) / 2,
      });
      blockedTeeth.add(tooth.key);
      tooth.neighbors.forEach(key => blockedTeeth.add(key));
    }
    for (const [key, point] of passMoves) spikeMoves.set(key, point);
    reportProgress("去除毛刺", pass + 1, smoothingPasses);
    if (!passMoves.size) break;
  }
  const middleTeeth = [...boundaryGraph].filter(([key, neighbors]) =>
    neighbors.size === 2 && !protectedVertices.has(key)).map(([key, neighbors]) => {
    const tooth = { key, neighbors: [...neighbors] };
    const point = spikeMoves.get(tooth.key) || vertexPoints.get(tooth.key);
    const previous = spikeMoves.get(tooth.neighbors[0]) || vertexPoints.get(tooth.neighbors[0]);
    const next = spikeMoves.get(tooth.neighbors[1]) || vertexPoints.get(tooth.neighbors[1]);
    if (!point || !previous || !next) return null;
    const a = { x: previous.x - point.x, y: previous.y - point.y };
    const b = { x: next.x - point.x, y: next.y - point.y };
    const denominator = Math.hypot(a.x, a.y) * Math.hypot(b.x, b.y);
    if (denominator < 1e-9) return null;
    const angle = Math.acos(Math.max(-1, Math.min(1,
      (a.x * b.x + a.y * b.y) / denominator)));
    return angle < Math.PI * 179 / 180 ? { ...tooth, previous, next, angle } : null;
  }).filter(Boolean);
  const changedCellIds = new Set();
  if (spikeMoves.size) {
    for (const cell of cells) cell.polygons = cellPolygons(cell).map(polygon =>
      polygon.map(ring => ring.map(point => {
        const moved = spikeMoves.get(vertexKey(point));
        if (moved) changedCellIds.add(cell.id);
        return moved ? { ...moved } : point;
      })));
  }
  const smoothingCandidates = candidates.map(candidate => ({
    ...candidate,
    collapsedSpike: spikeMoves.has(vertexKey(candidate.point)),
    point: spikeMoves.get(vertexKey(candidate.point)) || candidate.point,
    previous: spikeMoves.get(vertexKey(candidate.previous)) || candidate.previous,
    next: spikeMoves.get(vertexKey(candidate.next)) || candidate.next,
  }));
  const scheduledKeys = new Set(candidates.map(candidate => vertexKey(candidate.point)));
  for (const tooth of middleTeeth) {
    if (scheduledKeys.has(tooth.key)) continue;
    const point = vertexPoints.get(tooth.key);
    if (!point) continue;
    smoothingCandidates.push({
      originalKey: tooth.key,
      collapsedSpike: spikeMoves.has(tooth.key),
      point: spikeMoves.get(tooth.key) || point,
      previous: spikeMoves.get(vertexKey(tooth.previous)) || tooth.previous,
      next: spikeMoves.get(vertexKey(tooth.next)) || tooth.next,
    });
    scheduledKeys.add(tooth.key);
  }
  const edgePlans = new Map();
  const candidateEdges = [];
  const addEndpointPlan = (first, second, endpoint, points) => {
    const key = edgeKey(first, second);
    let plan = edgePlans.get(key);
    if (!plan) {
      plan = { vertices: new Map(), endpoints: new Map() };
      edgePlans.set(key, plan);
    }
    plan.vertices.set(vertexKey(first), { ...first });
    plan.vertices.set(vertexKey(second), { ...second });
    plan.endpoints.set(vertexKey(endpoint), points.map(point => ({ ...point })));
    return key;
  };
  for (const candidate of smoothingCandidates) {
    const point = candidate.point, previous = candidate.previous, next = candidate.next;
    const first = { x: point.x + (previous.x - point.x) * range,
      y: point.y + (previous.y - point.y) * range };
    const second = { x: point.x + (next.x - point.x) * range,
      y: point.y + (next.y - point.y) * range };
    const normalize = vector => {
      const length = Math.hypot(vector.x, vector.y) || 1;
      return { x: vector.x / length, y: vector.y / length };
    };
    const incoming = normalize({ x: point.x - previous.x, y: point.y - previous.y });
    const outgoing = normalize({ x: next.x - point.x, y: next.y - point.y });
    const middleTangent = normalize({ x: incoming.x + outgoing.x, y: incoming.y + outgoing.y });
    const firstLength = Math.hypot(point.x - first.x, point.y - first.y);
    const secondLength = Math.hypot(second.x - point.x, second.y - point.y);
    if (firstLength < 1e-9 || secondLength < 1e-9) continue;
    const middleSpeed = 2 * firstLength * secondLength / (firstLength + secondLength);
    const middleVelocity = { x: middleTangent.x * middleSpeed, y: middleTangent.y * middleSpeed };
    const middleAcceleration = { x: (outgoing.x - incoming.x) * middleSpeed,
      y: (outgoing.y - incoming.y) * middleSpeed };
    const zero = { x: 0, y: 0 };
    const firstControls = smoothCornerControls(first, point,
      { x: incoming.x * firstLength, y: incoming.y * firstLength }, middleVelocity,
      zero, middleAcceleration);
    const secondControls = smoothCornerControls(point, second, middleVelocity,
      { x: outgoing.x * secondLength, y: outgoing.y * secondLength },
      middleAcceleration, zero);
    const tolerance = Math.max(1e-6, Math.min(firstLength, secondLength) * .005);
    const firstCurve = sampleBezier(firstControls, tolerance);
    const secondCurve = sampleBezier(secondControls, tolerance);
    firstCurve[firstCurve.length - 1] = { ...point };
    secondCurve[0] = { ...point };
    const firstKey = addEndpointPlan(previous, point, point, [...firstCurve].reverse());
    const secondKey = addEndpointPlan(point, next, point, secondCurve);
    candidateEdges.push([firstKey, secondKey]);
  }
  const replacements = new Map();
  // Only accept plans for a known two-sided free edge. This is checked before
  // either polygon is edited; a one-sided plan cannot leave a crack.
  const movedEdgeUses = new Map();
  for (const uses of edgeUses.values()) {
    if (uses.length !== 2 || uses[0].regionId === uses[1].regionId ||
        (rankByCellPair.get(pairKey(uses[0].cellId, uses[1].cellId)) ?? 1) !== 0) continue;
    const first = spikeMoves.get(vertexKey(uses[0].first)) || uses[0].first;
    const second = spikeMoves.get(vertexKey(uses[0].second)) || uses[0].second;
    const key = edgeKey(first, second);
    movedEdgeUses.set(key, (movedEdgeUses.get(key) || 0) + uses.length);
  }
  for (const [key, plan] of edgePlans) {
    if (movedEdgeUses.get(key) !== 2) continue;
    const keys = [...plan.vertices.keys()].sort();
    if (keys.length !== 2) continue;
    const [startKey, endKey] = keys;
    const start = plan.vertices.get(startKey), end = plan.vertices.get(endKey);
    const startCurve = plan.endpoints.get(startKey);
    const endCurve = plan.endpoints.get(endKey);
    const points = startCurve ? [...startCurve] : [{ ...start }];
    if (endCurve) points.push(...[...endCurve].reverse());
    else points.push({ ...end });
    replacements.set(key, { from: startKey, points });
  }
  const useCounts = new Map();
  const closeEnough = (first, second) => Math.abs(first.x - second.x) < 1e-7 &&
    Math.abs(first.y - second.y) < 1e-7;
  for (const cell of cells) cell.polygons = cellPolygons(cell).map(polygon =>
    polygon.map(ring => {
      const output = [];
      for (let index = 0; index < ring.length; index++) {
        const start = ring[index], end = ring[(index + 1) % ring.length];
        const key = edgeKey(start, end), replacement = replacements.get(key);
        const points = !replacement ? [start] :
          (replacement.from === vertexKey(start)
            ? replacement.points.slice(0, -1)
            : [...replacement.points].reverse().slice(0, -1));
        if (replacement) {
          useCounts.set(key, (useCounts.get(key) || 0) + 1);
          changedCellIds.add(cell.id);
        }
        for (const point of points)
          if (!output.length || !closeEnough(output.at(-1), point)) output.push({ ...point });
      }
      return output;
    }));
  const successful = candidateEdges.filter(keys => keys.every(key => useCounts.get(key) === 2)).length;

  const statistics = {
    candidates: smoothingCandidates.length, successful, movedVertices: spikeMoves.size,
    protectedCandidates: candidateCount - candidates.length,
    sharedEdges: replacements.size,
    pairedEdges: [...useCounts.values()].filter(count => count === 2).length,
    unmatchedEdges: [...replacements.keys()].filter(key => useCounts.get(key) !== 2).length,
    skippedPlans: edgePlans.size - replacements.size,
    curvePoints: [...replacements.values()].reduce((sum, edge) => sum + edge.points.length, 0),
  };
  reportProgress("曲线生成", 1, 1);
  return { cells: cells.filter(cell => changedCellIds.has(cell.id)), statistics };
}

