let wasm = null;
let wasmError = null;
importScripts("hex-smoothing.js?v=2");
importScripts("hex-merge.js?v=3");
importScripts("hex-partition.js?v=3");
importScripts("board-links.js?v=1");

function partitionHexGraph(atoms,edges,count,path,randomSeed=1,variation=0) {
  const values=[atoms.length,edges.length,count,path.length];
  for(const atom of atoms)values.push(atom.center.x,atom.center.y,atom.area||1);
  for(const edge of edges)values.push(...edge);
  for(const point of path)values.push(point.x,point.y);
  values.push(randomSeed,variation);
  const packed=new Float64Array(values),pointer=allocateAndCopy(packed);
  try {
    const status=wasmFunction('hex_partition_graph')(pointer,packed.length);
    const errors={
      '-2':'目标数量小于选区的独立连通分量数，无法在不连接孤岛的情况下完成',
      '-3':'目标数量超过可用 Hex 基础碎片数，请提高生成密度后再拆分',
      '-4':'切线未将所选地块恰好分成两部分，请从边界外画到另一侧边界外',
    };
    if(status!==1)throw Error(errors[status]||'Hex 邻接分组失败');
    const result=new Float64Array(wasm.memory.buffer,wasmFunction('result_pointer')(),wasmFunction('result_length')());
    return Array.from(result.subarray(2));
  } finally {wasmFunction('free_f64')(pointer);}
}

async function partitionHexRegions(message) {
  await ready;
  if(!wasm)throw Error(`WASM geometry backend unavailable: ${wasmError}`);
  const result=await partitionHexWorkspace(message.input,message.command,partitionHexGraph,mergeBoolean,
    (phase,done,total)=>self.postMessage({type:'progress',id:message.id,phase,done,total}));
  self.postMessage({type:'hex-partition-result',id:message.id,result});
}

function mergeBoolean(operation, subjects, clips = []) {
  const pack = polygons => {
    const rings = polygons.flat(), values = [rings.length];
    for (const ring of rings) {
      const points = ring.length > 1 && ring[0][0] === ring.at(-1)[0] && ring[0][1] === ring.at(-1)[1]
        ? ring.slice(0,-1) : ring;
      values.push(points.length);
      for (const point of points) values.push(point[0],point[1]);
    }
    return new Float64Array(values);
  };
  const subjectValues = pack(subjects), clipValues = pack(clips);
  const subjectPointer = allocateAndCopy(subjectValues), clipPointer = allocateAndCopy(clipValues);
  try {
    const nativeOperation = operation === 0 ? 4 : operation === 2 ? 5 : operation;
    if (!wasmFunction("polygon_boolean")(subjectPointer,subjectValues.length,clipPointer,clipValues.length,nativeOperation))
      throw Error("Hex 合并几何运算失败");
    const values = new Float64Array(wasm.memory.buffer,wasmFunction("result_pointer")(),wasmFunction("result_length")());
    let cursor=1;const polygons=[];
    for(let polygon=0;polygon<values[0];polygon++){
      const count=values[cursor++],rings=[];
      for(let ring=0;ring<count;ring++){
        const length=values[cursor++],points=[];
        for(let point=0;point<length;point++)points.push([values[cursor++],values[cursor++]]);
        rings.push(points);
      }
      polygons.push(rings);
    }
    return polygons;
  } finally {
    wasmFunction("free_f64")(subjectPointer);wasmFunction("free_f64")(clipPointer);
  }
}

async function mergeHexRegions(message) {
  await ready;
  if (!wasm) throw Error(`WASM geometry backend unavailable: ${wasmError}`);
  const session = new HexMergeSession(message.input,mergeBoolean,(phase,done,total)=>
    self.postMessage({type:"progress",id:message.id,phase,done,total}));
  const result = await session.run(message.command);
  self.postMessage({type:"hex-merge-result",id:message.id,result});
}

async function smoothHexEdges(message) {
  const result = smoothHexBoundaries(message.input, (phase, done, total) =>
    self.postMessage({ type: "progress", id: message.id, phase, done, total }));
  self.postMessage({ type: "hex-smoothing-result", id: message.id, result });
}

function wasmFunction(name) {
  return wasm?.[name] || wasm?.[`_${name}`];
}

async function loadWasm() {
  try {
    const url = new URL("wasm/board_geometry.wasm?v=46", self.location.href);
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
    if (!wasmFunction("triangulate_areas")(pointer, input.length)) {
      const diagnostic = new Float64Array(wasm.memory.buffer,
        wasmFunction("result_pointer")(), wasmFunction("result_length")());
      throw new Error(diagnostic[0] === -1
        ? `地块 ${diagnostic[1]} 三角化失败（状态 ${diagnostic[2]}），请保存工程以便检查该地块`
        : "三角化输入损坏或轮廓规范化失败");
    }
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
  const targets = message.domainTargets ? new Float64Array(message.domainTargets) : null;
  const targetsPointer = targets ? allocateAndCopy(targets) : 0;
  const domainPolicies = message.domainPolicies ? new Float64Array(message.domainPolicies) : null;
  const policiesPointer = domainPolicies ? allocateAndCopy(domainPolicies) : 0;
  try {
    const started = wasmFunction("hex_resample_begin")(pointer, sources.length,
      message.area.x, message.area.y, message.area.width, message.area.height,
      message.targetCellCount);
    if (!started) throw new Error("Hex resampling rejected its input or exceeded its cell limit");
    wasmFunction('hex_resample_set_shape_options')(message.shapeOptions?.variation||0,message.shapeOptions?.seed||1);
    if (domainPolicies && !wasmFunction("hex_resample_set_domain_policy")(
        policiesPointer, domainPolicies.length)) throw new Error("Hex hard-domain policy rejected its input");
    const total = wasmFunction("hex_resample_total")();
    let done = 0;
    while (done < total) {
      done = wasmFunction("hex_resample_run_batch")(65536);
      self.postMessage({ type: "progress", id: message.id, done, total });
      await nextTask();
    }
    if (targets && !wasmFunction("hex_partition_domains")(targetsPointer, targets.length))
      throw new Error("Hex graph partitioning failed");
    const sampledCount = wasmFunction("hex_resample_sampled")();
    if (!wasmFunction("hex_resample_finish")())
      throw new Error("Hex contour extraction failed");
    const result = new Float64Array(wasm.memory.buffer,
      wasmFunction("result_pointer")(), wasmFunction("result_length")()).slice();
    self.postMessage({ type: "hex-resample-result", id: message.id, result,
      sampledCount, gridSlots: total }, [result.buffer]);
  } finally {
    wasmFunction("free_f64")(pointer);
    if (targetsPointer) wasmFunction("free_f64")(targetsPointer);
    if (policiesPointer) wasmFunction("free_f64")(policiesPointer);
  }
}

self.addEventListener("message", event => {
  if(event.data?.type==='region-links') {
    boardLinks.build(event.data.input,(phase,done,total)=>self.postMessage({type:'progress',id:event.data.id,phase,done,total}))
      .then(result=>self.postMessage({type:'region-links-result',id:event.data.id,result}))
      .catch(error=>self.postMessage({type:'error',id:event.data.id,error:String(error?.message||error)}));
    return;
  }
  if (!event.data || !["hex-partition", "hex-merge", "hex-smoothing", "voronoi", "polygon-boolean", "triangulate-areas", "clip-cells", "river-connections", "river-faces", "filter-connectors", "hex-resample"].includes(event.data.type)) return;
  const task = event.data.type === "hex-partition" ? partitionHexRegions(event.data) :
    event.data.type === "hex-merge" ? mergeHexRegions(event.data) :
    event.data.type === "hex-smoothing" ? smoothHexEdges(event.data) :
    event.data.type === "voronoi" ? buildVoronoi(event.data) :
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
