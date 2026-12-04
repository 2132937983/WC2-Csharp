let wasm = null;
let wasmError = null;

function wasmFunction(name) {
  return wasm?.[name] || wasm?.[`_${name}`];
}

async function loadWasm() {
  try {
    const url = new URL("wasm/board_geometry.wasm?v=32", self.location.href);
    const response = await fetch(url);
    if (!response.ok) throw new Error(`HTTP ${response.status}`);
    const bytes = await response.arrayBuffer();
    wasm = (await WebAssembly.instantiate(bytes, {
      env: { emscripten_notify_memory_growth() {} },
    })).instance.exports;
    wasm._initialize?.();
    self.postMessage({ type: "backend", backend: "wasm" });
  } catch (error) {
    wasmError = String(error?.message || error);
    self.postMessage({ type: "backend", backend: "unavailable", error: wasmError });
  }
}

const ready = loadWasm();

const taskScheduler = new MessageChannel();
const scheduledTasks = [];
taskScheduler.port1.addEventListener("message", () => scheduledTasks.shift()?.());
taskScheduler.port1.start();

function nextTask() {
  return new Promise(resolve => {
    scheduledTasks.push(resolve);
    taskScheduler.port2.postMessage(0);
  });
}

async function buildVoronoi(message) {
  await ready;
  if (!wasm) throw new Error(`WASM geometry backend unavailable: ${wasmError}`);
  const seeds = new Float64Array(message.seeds);
  const pointer = wasmFunction("alloc_f64")(seeds.length);
  new Float64Array(wasm.memory.buffer, pointer, seeds.length).set(seeds);
  const rangeStart = Math.max(0, Math.min(seeds.length / 2, message.rangeStart || 0));
  const rangeEnd = Math.max(rangeStart, Math.min(seeds.length / 2,
    message.rangeEnd ?? seeds.length / 2));
  const started = wasmFunction("voronoi_begin_range")(pointer, seeds.length / 2,
    message.area.x, message.area.y, message.area.width, message.area.height,
    message.bucketSize, rangeStart, rangeEnd);
  wasmFunction("free_f64")(pointer);
  if (!started) throw new Error("WASM Voronoi job rejected its input");

  const polygons = [], neighbors = [], neighborEdges = [];
  const absoluteEnd = wasmFunction("voronoi_total")();
  const total = absoluteEnd - rangeStart;
  try {
    let done = 0;
    while (done < total) {
      const absoluteDone = wasmFunction("voronoi_run_batch")(128);
      done = absoluteDone - rangeStart;
      const result = new Float64Array(wasm.memory.buffer,
        wasmFunction("result_pointer")(), wasmFunction("result_length")());
      let cursor = 1;
      for (let cell = 0; cell < result[0]; cell++) {
        const count = result[cursor++];
        const polygon = new Float64Array(count * 2);
        polygon.set(result.subarray(cursor, cursor + count * 2));
        cursor += count * 2;
        polygons.push(polygon);
        const neighborCount = result[cursor++];
        const cellNeighbors = new Uint32Array(neighborCount);
        const cellNeighborEdges = new Float64Array(neighborCount * 4);
        for (let neighbor = 0; neighbor < neighborCount; neighbor++) {
          cellNeighbors[neighbor] = result[cursor++];
          cellNeighborEdges.set(result.subarray(cursor, cursor + 4), neighbor * 4);
          cursor += 4;
        }
        neighbors.push(cellNeighbors);
        neighborEdges.push(cellNeighborEdges);
      }
      self.postMessage({ type: "progress", id: message.id, done, total,
        phase: "grid-scan", sampled: wasmFunction("hex_resample_sampled")(),
        target: message.targetCellCount });
      await nextTask();
    }
  } finally {
    wasmFunction("voronoi_finish")();
  }

  const offsets = new Uint32Array(polygons.length + 1);
  let coordinateCount = 0;
  for (let index = 0; index < polygons.length; index++) {
    offsets[index] = coordinateCount;
    coordinateCount += polygons[index].length;
  }
  offsets[polygons.length] = coordinateCount;
  const coordinates = new Float64Array(coordinateCount);
  let offset = 0;
  for (const polygon of polygons) {
    coordinates.set(polygon, offset);
    offset += polygon.length;
  }
  const neighborOffsets = new Uint32Array(neighbors.length + 1);
  let neighborCount = 0;
  for (let index = 0; index < neighbors.length; index++) {
    neighborOffsets[index] = neighborCount;
    neighborCount += neighbors[index].length;
  }
  neighborOffsets[neighbors.length] = neighborCount;
  const neighborIndices = new Uint32Array(neighborCount);
  const neighborEdgeCoordinates = new Float64Array(neighborCount * 4);
  let neighborOffset = 0;
  for (let cellIndex = 0; cellIndex < neighbors.length; cellIndex++) {
    const cellNeighbors = neighbors[cellIndex];
    neighborIndices.set(cellNeighbors, neighborOffset);
    neighborEdgeCoordinates.set(neighborEdges[cellIndex], neighborOffset * 4);
    neighborOffset += cellNeighbors.length;
  }
  self.postMessage({ type: message.includeAdjacency ? "voronoi-topology-result" : "result",
    id: message.id, offsets, coordinates, neighborOffsets, neighborIndices,
    neighborEdgeCoordinates },
  [offsets.buffer, coordinates.buffer, neighborOffsets.buffer, neighborIndices.buffer,
    neighborEdgeCoordinates.buffer]);
}

function allocateAndCopy(values) {
  const pointer = wasmFunction("alloc_f64")(values.length);
  new Float64Array(wasm.memory.buffer, pointer, values.length).set(values);
  return pointer;
}

async function polygonBoolean(message) {
  await ready;
  if (!wasm) throw new Error(`WASM geometry backend unavailable: ${wasmError}`);
  const subjects = new Float64Array(message.subjects);
  const clips = new Float64Array(message.clips);
  const subjectPointer = allocateAndCopy(subjects);
  const clipPointer = clips.length ? allocateAndCopy(clips) : 0;
  try {
    const succeeded = wasmFunction("polygon_boolean")(
      subjectPointer, subjects.length, clipPointer, clips.length, message.operation);
    if (!succeeded) throw new Error("Clipper2 boolean operation failed");
    const result = new Float64Array(wasm.memory.buffer,
      wasmFunction("result_pointer")(), wasmFunction("result_length")()).slice();
    self.postMessage({ type: "boolean-result", id: message.id, result }, [result.buffer]);
  } finally {
    wasmFunction("free_f64")(subjectPointer);
    if (clipPointer) wasmFunction("free_f64")(clipPointer);
  }
}

async function triangulateAreas(message) {
  await ready;
  if (!wasm) throw new Error(`WASM geometry backend unavailable: ${wasmError}`);
  const input = new Float64Array(message.areas);
  const pointer = allocateAndCopy(input);
  try {
    if (!wasmFunction("triangulate_areas")(pointer, input.length))
      throw new Error("Clipper2 triangulation failed");
    const result = new Float64Array(wasm.memory.buffer,
      wasmFunction("result_pointer")(), wasmFunction("result_length")()).slice();
    self.postMessage({ type: "triangulation-result", id: message.id, result }, [result.buffer]);
  } finally {
    wasmFunction("free_f64")(pointer);
  }
}

async function clipCells(message) {
  await ready;
  if (!wasm) throw new Error(`WASM geometry backend unavailable: ${wasmError}`);
  const domain = new Float64Array(message.domain);
  const cells = new Float64Array(message.cells);
  const domainPointer = allocateAndCopy(domain);
  const cellsPointer = allocateAndCopy(cells);
  try {
    const succeeded = wasmFunction("clip_cells")(
      domainPointer, domain.length, cellsPointer, cells.length);
    if (!succeeded) throw new Error("Clipper2 batch clipping failed");
    const result = new Float64Array(wasm.memory.buffer,
      wasmFunction("result_pointer")(), wasmFunction("result_length")()).slice();
    self.postMessage({ type: "clip-result", id: message.id, result }, [result.buffer]);
  } finally {
    wasmFunction("free_f64")(domainPointer);
    wasmFunction("free_f64")(cellsPointer);
  }
}

async function riverConnections(message) {
  await ready;
  if (!wasm) throw new Error(`WASM geometry backend unavailable: ${wasmError}`);
  const domain = new Float64Array(message.domain);
  const rivers = new Float64Array(message.rivers);
  const targets = new Float64Array(message.targets);
  const domainPointer = allocateAndCopy(domain);
  const riverPointer = allocateAndCopy(rivers);
  const targetPointer = allocateAndCopy(targets);
  try {
    const succeeded = wasmFunction("river_connection_candidates")(
      domainPointer, domain.length, riverPointer, rivers.length,
      targetPointer, targets.length,
      message.snapTolerance, message.maxConnectionLength);
    if (!succeeded) throw new Error("River connection generation failed");
    const result = new Float64Array(wasm.memory.buffer,
      wasmFunction("result_pointer")(), wasmFunction("result_length")()).slice();
    self.postMessage({ type: "river-connections-result", id: message.id, result }, [result.buffer]);
  } finally {
    wasmFunction("free_f64")(domainPointer);
    wasmFunction("free_f64")(riverPointer);
    wasmFunction("free_f64")(targetPointer);
  }
}

async function riverFaces(message) {
  await ready;
  if (!wasm) throw new Error(`WASM geometry backend unavailable: ${wasmError}`);
  const domain = new Float64Array(message.domain);
  const rivers = new Float64Array(message.rivers);
  const domainPointer = allocateAndCopy(domain);
  const riverPointer = allocateAndCopy(rivers);
  try {
    const functionName = message.snapTolerance > 0
      ? "river_constraint_faces_snapped" : "river_constraint_faces";
    const succeeded = wasmFunction(functionName)(
      domainPointer, domain.length, riverPointer, rivers.length,
      message.snapTolerance || 0);
    // An open line network is valid. It simply does not subdivide this domain
    // component, so return no faces and let the caller preserve the component.
    const result = succeeded
      ? new Float64Array(wasm.memory.buffer,
        wasmFunction("result_pointer")(), wasmFunction("result_length")()).slice()
      : new Float64Array([0]);
    self.postMessage({ type: "river-faces-result", id: message.id, result }, [result.buffer]);
  } finally {
    wasmFunction("free_f64")(domainPointer);
    wasmFunction("free_f64")(riverPointer);
  }
}

async function filterFragmentingConnectors(message) {
  await ready;
  if (!wasm) throw new Error(`WASM geometry backend unavailable: ${wasmError}`);
  const domain = new Float64Array(message.domain);
  const rivers = new Float64Array(message.rivers);
  const connectors = new Float64Array(message.connectors);
  const domainPointer = allocateAndCopy(domain);
  const riverPointer = allocateAndCopy(rivers);
  const connectorPointer = allocateAndCopy(connectors);
  try {
    const started = wasmFunction("fragment_filter_begin")(
      domainPointer, domain.length, riverPointer, rivers.length,
      connectorPointer, connectors.length, message.averageCellArea);
    if (!started) throw new Error("Fragmenting connector filter rejected its input");
    const total = wasmFunction("fragment_filter_total")();
    let done = 0;
    while (done < total) {
      done = wasmFunction("fragment_filter_run_batch")(8);
      self.postMessage({ type: "progress", id: message.id, done, total });
      await nextTask();
    }
    wasmFunction("fragment_filter_finish")();
    const result = new Float64Array(wasm.memory.buffer,
      wasmFunction("result_pointer")(), wasmFunction("result_length")()).slice();
    self.postMessage({ type: "filtered-connectors-result", id: message.id, result },
      [result.buffer]);
  } finally {
    wasmFunction("free_f64")(domainPointer);
    wasmFunction("free_f64")(riverPointer);
    wasmFunction("free_f64")(connectorPointer);
  }
}

async function resampleHexGrid(message) {
  await ready;
  if (!wasm) throw new Error(`WASM geometry backend unavailable: ${wasmError}`);
  const sources = new Float64Array(message.sources);
  const pointer = allocateAndCopy(sources);
  try {
    const started = wasmFunction("hex_resample_begin")(pointer, sources.length,
      message.area.x, message.area.y, message.area.width, message.area.height,
      message.targetCellCount);
    if (!started) throw new Error("Hex resampling rejected its input or exceeded its cell limit");
    const total = wasmFunction("hex_resample_total")();
    let done = 0;
    while (done < total) {
      done = wasmFunction("hex_resample_run_batch")(65536);
      self.postMessage({ type: "progress", id: message.id, done, total });
      await nextTask();
    }
    const sampledCount = wasmFunction("hex_resample_sampled")();
    if (!wasmFunction("hex_resample_finish")())
      throw new Error("Hex contour extraction failed");
    const result = new Float64Array(wasm.memory.buffer,
      wasmFunction("result_pointer")(), wasmFunction("result_length")()).slice();
    self.postMessage({ type: "hex-resample-result", id: message.id, result,
      sampledCount, gridSlots: total }, [result.buffer]);
  } finally {
    wasmFunction("free_f64")(pointer);
  }
}

self.addEventListener("message", event => {
  if (!event.data || !["voronoi", "polygon-boolean", "triangulate-areas", "clip-cells", "river-connections", "river-faces", "filter-connectors", "hex-resample"].includes(event.data.type)) return;
  const task = event.data.type === "voronoi" ? buildVoronoi(event.data) :
    event.data.type === "polygon-boolean" ? polygonBoolean(event.data) :
    event.data.type === "triangulate-areas" ? triangulateAreas(event.data) :
    event.data.type === "river-connections" ? riverConnections(event.data) :
      event.data.type === "river-faces" ? riverFaces(event.data) :
        event.data.type === "filter-connectors" ? filterFragmentingConnectors(event.data) :
          event.data.type === "hex-resample" ? resampleHexGrid(event.data) : clipCells(event.data);
  task.catch(error => self.postMessage({
    type: "error", id: event.data.id, error: String(error?.message || error),
  }));
});
