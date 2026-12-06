(() => {
  const maximumWorkerCount = Math.max(1, navigator.hardwareConcurrency || 2);
  let desiredWorkerCount = Math.max(1, Math.min(4, maximumWorkerCount - 1));
  const slots = [];
  const queue = [];
  const requests = new Map();
  let nextId = 1;
  let backend = "loading";

  const pump = () => {
    for (const slot of slots) {
      if (slot.busy || slot.retire || !queue.length) continue;
      const task = queue.shift();
      slot.busy = true;
      task.request.slot = slot;
      requests.set(task.message.id, task.request);
      slot.worker.postMessage(task.message, task.transfer);
    }
  };

  const submit = (message, transfer, progress) => new Promise((resolve, reject) => {
    queue.push({ message, transfer, request: { resolve, reject, progress, slot: null } });
    pump();
  });

  const handleMessage = (slot, event) => {
    const message = event.data;
    if (message.type === "backend") {
      backend = message.backend;
      return;
    }
    const request = requests.get(message.id);
    if (!request) return;
    if (message.type === "progress") {
      request.progress?.(message.done, message.total, message);
      return;
    }
    requests.delete(message.id);
    slot.busy = false;
    if (slot.retire) {
      slot.worker.terminate();
      const index = slots.indexOf(slot);
      if (index >= 0) slots.splice(index, 1);
    }
    pump();
    if (message.type === "error") {
      request.reject(new Error(message.error));
      return;
    }
    if (message.type === "region-links-result" || message.type === "hex-smoothing-result" || message.type === "hex-merge-result" || message.type === "hex-partition-result") {
      request.resolve(message.result);
      return;
    }
    if (message.type === "river-connections-result") {
      const values = message.result;
      const pathCount = values[0], originalCount = values[1];
      let cursor = 2;
      const paths = [];
      for (let pathIndex = 0; pathIndex < pathCount; pathIndex++) {
        const pointCount = values[cursor++], path = [];
        for (let pointIndex = 0; pointIndex < pointCount; pointIndex++)
          path.push({ x: values[cursor++], y: values[cursor++] });
        paths.push(path);
      }
      request.resolve({ rivers: paths.slice(0, originalCount), connectors: paths.slice(originalCount) });
      return;
    }
    if (message.type === "filtered-connectors-result") {
      const values = message.result;
      let cursor = 2;
      const paths = [];
      for (let pathIndex = 0; pathIndex < values[0]; pathIndex++) {
        const pointCount = values[cursor++], path = [];
        for (let pointIndex = 0; pointIndex < pointCount; pointIndex++)
          path.push({ x: values[cursor++], y: values[cursor++] });
        paths.push(path);
      }
      request.resolve(paths);
      return;
    }
    if (message.type === "boolean-result" || message.type === "clip-result" || message.type === "river-faces-result") {
      const values = message.result;
      let cursor = 1;
      const readMultiPolygon = () => {
        const polygons = [], polygonCount = values[cursor++];
        for (let polygonIndex = 0; polygonIndex < polygonCount; polygonIndex++) {
        const rings = [], ringCount = values[cursor++];
        for (let ringIndex = 0; ringIndex < ringCount; ringIndex++) {
          const ring = [], pointCount = values[cursor++];
          for (let pointIndex = 0; pointIndex < pointCount; pointIndex++)
            ring.push([values[cursor++], values[cursor++]]);
          if (ring.length) ring.push([...ring[0]]);
          rings.push(ring);
        }
        polygons.push(rings);
      }
        return polygons;
      };
      if (message.type === "boolean-result" || message.type === "river-faces-result") {
        cursor = 0;
        request.resolve(readMultiPolygon());
      } else {
        const groups = [], groupCount = values[0];
        for (let groupIndex = 0; groupIndex < groupCount; groupIndex++) groups.push(readMultiPolygon());
        request.resolve(groups);
      }
      return;
    }
    if (message.type === "triangulation-result") {
      request.resolve(message.result);
      return;
    }
    if (message.type === "hex-resample-result") {
      const values = message.result;
      let cursor = 1;
      const owners = [];
      for (let owner = 0; owner < values[0]; owner++) {
        const polygons = [], polygonCount = values[cursor++];
        for (let polygonIndex = 0; polygonIndex < polygonCount; polygonIndex++) {
          const rings = [], ringCount = values[cursor++];
          for (let ringIndex = 0; ringIndex < ringCount; ringIndex++) {
            const ring = [], pointCount = values[cursor++];
            for (let pointIndex = 0; pointIndex < pointCount; pointIndex++)
              ring.push([values[cursor++], values[cursor++]]);
            if (ring.length) ring.push([...ring[0]]);
            rings.push(ring);
          }
          polygons.push(rings);
        }
        owners.push(polygons);
      }
      const adjacencyCount = values[cursor++] || 0;
      owners.adjacency = [];
      for (let index = 0; index < adjacencyCount; index++) owners.adjacency.push({
        first: values[cursor++], second: values[cursor++],
        length: values[cursor++], rank: values[cursor++],
      });
      const insetCandidateCount = values[cursor++] || 0;
      owners.insetCandidates = [];
      for (let index = 0; index < insetCandidateCount; index++)
        owners.insetCandidates.push({
          owner: values[cursor++], firstNeighbor: values[cursor++],
          secondNeighbor: values[cursor++],
          point: { x: values[cursor++], y: values[cursor++] },
          center: { x: values[cursor++], y: values[cursor++] },
        });
      const workspaceVersion = values[cursor++] || 0;
      if (workspaceVersion) {
        owners.hexWorkspace = {
          version: workspaceVersion,
          grid: {
            x: values[cursor++], y: values[cursor++],
            width: values[cursor++], height: values[cursor++],
            radius: values[cursor++], columnStep: values[cursor++],
            rowStep: values[cursor++], columns: values[cursor++], rows: values[cursor++],
          },
          atoms: [], edges: [],
        };
        const atomCount = values[cursor++] || 0;
        for (let index = 0; index < atomCount; index++) {
          const atom = {
            id: values[cursor++], column: values[cursor++], row: values[cursor++],
            owner: values[cursor++], hardDomain: values[cursor++],
            center: { x: values[cursor++], y: values[cursor++] },
          };
          atom.partial = workspaceVersion >= 2 ? Boolean(values[cursor++]) : false;
          if (workspaceVersion >= 3) atom.componentIndex = values[cursor++];
          if (workspaceVersion >= 4) {
            atom.area = values[cursor++];
            const ringCount = values[cursor++];
            if (ringCount) {
              atom.geometry = [];
              for (let ring = 0; ring < ringCount; ring++) {
                const count = values[cursor++], points = [];
                for (let point = 0; point < count; point++) points.push([values[cursor++], values[cursor++]]);
                atom.geometry.push(points);
              }
            }
          }
          owners.hexWorkspace.atoms.push(atom);
        }
        const atomEdgeCount = values[cursor++] || 0;
        for (let index = 0; index < atomEdgeCount; index++) {
          const edge = { first: values[cursor++], second: values[cursor++], rank: values[cursor++] };
          if (workspaceVersion >= 3) edge.length = values[cursor++];
          if (workspaceVersion >= 4) {
            const count = values[cursor++];
            edge.segments = [];
            for (let segment = 0; segment < count; segment++) edge.segments.push({
              a: {x:values[cursor++],y:values[cursor++]}, b: {x:values[cursor++],y:values[cursor++]},
            });
          }
          owners.hexWorkspace.edges.push(edge);
        }
      }
      owners.sampledCount = message.sampledCount;
      owners.gridSlots = message.gridSlots;
      request.resolve(owners);
      return;
    }
    const polygons = [];
    for (let index = 0; index + 1 < message.offsets.length; index++) {
      const polygon = [];
      for (let offset = message.offsets[index]; offset < message.offsets[index + 1]; offset += 2)
        polygon.push({ x: message.coordinates[offset], y: message.coordinates[offset + 1] });
      polygons.push(polygon);
    }
    if (message.type === "voronoi-topology-result") {
      const neighbors = [], neighborEdges = [];
      for (let index = 0; index + 1 < message.neighborOffsets.length; index++) {
        neighbors.push([...message.neighborIndices.slice(
          message.neighborOffsets[index], message.neighborOffsets[index + 1])]);
        const edges = [];
        for (let neighbor = message.neighborOffsets[index];
          neighbor < message.neighborOffsets[index + 1]; neighbor++) edges.push({
            neighbor: message.neighborIndices[neighbor],
            a: { x: message.neighborEdgeCoordinates[neighbor * 4],
              y: message.neighborEdgeCoordinates[neighbor * 4 + 1] },
            b: { x: message.neighborEdgeCoordinates[neighbor * 4 + 2],
              y: message.neighborEdgeCoordinates[neighbor * 4 + 3] },
          });
        neighborEdges.push(edges);
      }
      request.resolve({ cells: polygons, neighbors, neighborEdges });
    } else request.resolve(polygons);
  };
  const addWorker = () => {
    const slot = {
      worker: new Worker("geometry-worker.js?v=49"), busy: false, retire: false,
    };
    slot.worker.addEventListener("message", event => handleMessage(slot, event));
    slots.push(slot);
  };
  const setWorkerCount = value => {
    desiredWorkerCount = Math.max(1, Math.min(maximumWorkerCount,
      Math.floor(Number(value) || 1)));
    for (const slot of slots) slot.retire = false;
    while (slots.length < desiredWorkerCount) addWorker();
    let excess = slots.length - desiredWorkerCount;
    for (let index = slots.length - 1; index >= 0 && excess > 0; index--) {
      const slot = slots[index];
      if (slot.busy) slot.retire = true;
      else {
        slot.worker.terminate();
        slots.splice(index, 1);
      }
      excess--;
    }
    pump();
    return desiredWorkerCount;
  };
  setWorkerCount(desiredWorkerCount);

  globalThis.geometryBackend = {
    buildRegionLinks(input, progress) {
      const id=nextId++;
      return submit({type:'region-links',id,input},[input.owners,input.contacts,input.lengths],progress);
    },
    get name() { return backend; },
    get workerCount() { return desiredWorkerCount; },
    get maximumWorkerCount() { return maximumWorkerCount; },
    setWorkerCount,
    buildVoronoi(seeds, area, bucketSize, progress) {
      const id = nextId++;
      const packedSeeds = new Float64Array(seeds.length * 2);
      seeds.forEach((seed, index) => {
        packedSeeds[index * 2] = seed.x;
        packedSeeds[index * 2 + 1] = seed.y;
      });
      return submit({ type: "voronoi", id, seeds: packedSeeds.buffer, area, bucketSize },
        [packedSeeds.buffer], progress);
    },
    buildVoronoiTopology(seeds, area, bucketSize, progress) {
      const id = nextId++;
      const packedSeeds = new Float64Array(seeds.length * 2);
      seeds.forEach((seed, index) => {
        packedSeeds[index * 2] = seed.x;
        packedSeeds[index * 2 + 1] = seed.y;
      });
      return submit({ type: "voronoi", id, seeds: packedSeeds.buffer, area, bucketSize,
        includeAdjacency: true }, [packedSeeds.buffer], progress);
    },
    buildVoronoiRange(seeds, area, bucketSize, rangeStart, rangeEnd, progress) {
      const id = nextId++;
      const packedSeeds = new Float64Array(seeds.length * 2);
      seeds.forEach((seed, index) => {
        packedSeeds[index * 2] = seed.x;
        packedSeeds[index * 2 + 1] = seed.y;
      });
      return submit({ type: "voronoi", id, seeds: packedSeeds.buffer, area, bucketSize,
        rangeStart, rangeEnd }, [packedSeeds.buffer], progress);
    },
    polygonBoolean(operation, subjects, clips = []) {
      const pack = multiPolygon => {
        const rings = multiPolygon.flat();
        const values = [rings.length];
        for (const ring of rings) {
          const points = ring.length > 1 && ring[0][0] === ring[ring.length - 1][0] &&
            ring[0][1] === ring[ring.length - 1][1] ? ring.slice(0, -1) : ring;
          values.push(points.length);
          for (const point of points) values.push(point[0], point[1]);
        }
        return new Float64Array(values);
      };
      const id = nextId++;
      const packedSubjects = pack(subjects), packedClips = pack(clips);
      return submit({ type: "polygon-boolean", id, operation,
        subjects: packedSubjects.buffer, clips: packedClips.buffer },
      [packedSubjects.buffer, packedClips.buffer]);
    },
    triangulateAreas(areas) {
      const values = [areas.length];
      for (const polygons of areas) {
        const rings = polygons.flat();
        values.push(rings.length);
        for (const ring of rings) {
          const points = ring.length > 1 && ring[0][0] === ring.at(-1)[0] &&
            ring[0][1] === ring.at(-1)[1] ? ring.slice(0, -1) : ring;
          values.push(points.length);
          for (const point of points) values.push(point[0], point[1]);
        }
      }
      const packed = new Float64Array(values);
      const id = nextId++;
      return submit({ type: "triangulate-areas", id, areas: packed.buffer }, [packed.buffer]);
    },
    clipCells(domain, cells) {
      const packPolygon = polygon => {
        const values = [polygon.length];
        for (const ring of polygon) {
          const points = ring.length > 1 && ring[0][0] === ring[ring.length - 1][0] &&
            ring[0][1] === ring[ring.length - 1][1] ? ring.slice(0, -1) : ring;
          values.push(points.length);
          for (const point of points) values.push(point[0], point[1]);
        }
        return new Float64Array(values);
      };
      const domainValues = packPolygon(domain);
      const packedCells = [cells.length];
      for (const cell of cells) {
        packedCells.push(cell.length);
        for (const point of cell) packedCells.push(point.x, point.y);
      }
      const cellValues = new Float64Array(packedCells);
      const id = nextId++;
      return submit({ type: "clip-cells", id,
        domain: domainValues.buffer, cells: cellValues.buffer },
      [domainValues.buffer, cellValues.buffer]);
    },
    smoothHexBoundaries(input, progress) {
      return submit({ type: "hex-smoothing", id: nextId++, input }, [], progress);
    },
    mergeHexRegions(input, command, progress) {
      return submit({type:"hex-merge",id:nextId++,input,command},[],progress);
    },
    partitionHexRegions(input, command, progress) {
      return submit({type:"hex-partition",id:nextId++,input,command},[],progress);
    },
    resampleHexGrid(sources, area, targetCellCount, progress, domainTargets = null, shapeOptions = null) {
      const policies = new Map();
      let domainCount = 0;
      for (const source of sources) {
        domainCount = Math.max(domainCount, source.hardDomain + 1);
        policies.set(source.hardDomain,
          (policies.get(source.hardDomain) ?? true) && source.discardableDomain === true);
      }
      const domainPolicies = new Float64Array(domainCount);
      for (const [domain, discardable] of policies) domainPolicies[domain] = Number(discardable);
      const values = [sources.length];
      for (const source of sources) {
        const rings = source.polygons.flatMap(polygon => polygon);
        values.push(source.owner, source.hardDomain, rings.length);
        for (const ring of rings) {
          const points = ring.length > 1 && ring[0][0] === ring.at(-1)[0] &&
            ring[0][1] === ring.at(-1)[1] ? ring.slice(0, -1) : ring;
          values.push(points.length);
          for (const point of points) values.push(point[0], point[1]);
        }
      }
      const packed = new Float64Array(values);
      const targets = domainTargets ? new Float64Array(domainTargets) : null;
      const id = nextId++;
      return submit({ type: "hex-resample", id, sources: packed.buffer,
        area, targetCellCount, shapeOptions, domainTargets: targets?.buffer || null,
        domainPolicies: domainPolicies.buffer },
      targets ? [packed.buffer, targets.buffer, domainPolicies.buffer] :
        [packed.buffer, domainPolicies.buffer], progress);
    },
    riverConnectionCandidates(domain, rivers, targets, snapTolerance, maxConnectionLength) {
      const pack = paths => {
        const values = [paths.length];
        for (const path of paths) {
          values.push(path.length);
          for (const point of path) values.push(point.x ?? point[0], point.y ?? point[1]);
        }
        return new Float64Array(values);
      };
      const packedDomain = pack(domain), packedRivers = pack(rivers), packedTargets = pack(targets);
      const id = nextId++;
      return submit({ type: "river-connections", id,
        domain: packedDomain.buffer, rivers: packedRivers.buffer,
        targets: packedTargets.buffer, snapTolerance, maxConnectionLength },
      [packedDomain.buffer, packedRivers.buffer, packedTargets.buffer]);
    },
    riverConstraintFaces(domain, rivers, snapTolerance = 0) {
      const pack = paths => {
        const values = [paths.length];
        for (const path of paths) {
          const points = path.length > 1 && (path[0].x ?? path[0][0]) === (path.at(-1).x ?? path.at(-1)[0]) &&
            (path[0].y ?? path[0][1]) === (path.at(-1).y ?? path.at(-1)[1]) ? path.slice(0, -1) : path;
          values.push(points.length);
          for (const point of points) values.push(point.x ?? point[0], point.y ?? point[1]);
        }
        return new Float64Array(values);
      };
      const packedDomain = pack(domain), packedRivers = pack(rivers);
      const id = nextId++;
      return submit({ type: "river-faces", id, snapTolerance,
        domain: packedDomain.buffer, rivers: packedRivers.buffer },
      [packedDomain.buffer, packedRivers.buffer]);
    },
    filterFragmentingConnectors(domain, rivers, connectors, averageCellArea, progress) {
      const pack = paths => {
        const values = [paths.length];
        for (const path of paths) {
          values.push(path.length);
          for (const point of path) values.push(point.x ?? point[0], point.y ?? point[1]);
        }
        return new Float64Array(values);
      };
      const packedDomain = pack(domain), packedRivers = pack(rivers);
      const packedConnectors = pack(connectors);
      const id = nextId++;
      return submit({ type: "filter-connectors", id, averageCellArea,
        domain: packedDomain.buffer, rivers: packedRivers.buffer,
        connectors: packedConnectors.buffer },
      [packedDomain.buffer, packedRivers.buffer, packedConnectors.buffer], progress);
    },
  };
})();
