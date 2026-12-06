"use strict";

// Runs in the geometry Worker. Geometry operations are supplied by Clipper2;
// all membership, eligibility and connectivity decisions use persistent atoms.
class HexMergeSession {
  constructor(input, booleanGeometry, report = () => {}) {
    this.boolean = booleanGeometry; this.report = report;
    this.grid = input.grid; this.area = input.area;
    this.cells = new Map(input.cells.map(cell => [cell.id, cell]));
    this.regions = new Map(input.regions.map(region => [region.id, region]));
    this.atoms = new Map(input.atoms.map(atom => [atom.id, atom]));
    this.edges = input.edges;
    this.geoCache = new Map(); this.changed = new Set();
    this.nextCell = input.cells.reduce((max,cell)=>Math.max(max,cell.id),-1) + 1;
    this.nextAtom = input.atoms.reduce((max, atom) => Math.max(max, atom.id), -1) + 1;
    this.atomOwners = new Map();
    for (const region of this.regions.values()) {
      region.area = region.cellIds.reduce((sum, id) => sum + HexMergeSession.geometryArea(this.cellGeometry(this.cells.get(id))), 0);
      region.template = this.cells.get(region.mergeTemplateCellId) || this.cells.get(region.cellIds[0]);
      region.attribute = region.attribute ?? region.mergeAttribute ?? `domain:${region.template.domainKind}`;
      region.kind = region.template.domainKind;
      const firstAtom = this.atoms.get(this.cells.get(region.cellIds[0]).atomicCellIds?.[0]);
      region.hardDomain = firstAtom?.hardDomain ?? region.template.isolationBlockId;
      for (const id of region.cellIds) for (const atom of this.cells.get(id).atomicCellIds || [])
        this.atomOwners.set(atom, region.id);
    }
    for (const atom of this.atoms.values()) atom.owner = this.atomOwners.get(atom.id);
    this.reindex();
  }
  static geometryArea(geometry) {
    return geometry.reduce((sum, polygon) => sum + polygon.reduce((sum, ring, index) => {
      let twice = 0;
      for (let i = 0; i < ring.length; i++) {
        const a = ring[i], b = ring[(i + 1) % ring.length];
        twice += a[0] * b[1] - a[1] * b[0];
      }
      return sum + (index ? -1 : 1) * Math.abs(twice) / 2;
    }, 0), 0);
  }
  cellGeometry(cell) {
    return (cell.polygons || [[cell.polygon]]).map(polygon => polygon.map(ring =>
      ring.map(point => [point.x ?? point[0], point.y ?? point[1]])));
  }
  async geometry(id) {
    if (!this.geoCache.has(id)) {
      const region = this.regions.get(id);
      const geometry = await this.atomGeometry(this.byRegion.get(id));
      if (geometry) this.geoCache.set(id,geometry);
      else {
        const input = region.cellIds.flatMap(id => this.cellGeometry(this.cells.get(id)));
        this.geoCache.set(id, input.length <= 1 ? input : await this.boolean(3, input));
      }
    }
    return this.geoCache.get(id);
  }
  async atomGeometry(ids, nodes = this.atoms) {
    // Old polygon outlines can contain seams from subtracting a restoration
    // mask. Derive the new outline from the actual owned Hex pieces instead.
    if (!this.grid.columns || !this.grid.rows) return null;
    const members = [...ids].map(id=>nodes.get(id)), full = new Map(), paths = [];
    for (const atom of members) {
      if (atom.partial) paths.push(await this.ensureShape(atom));
      else full.set(this.slot(atom),atom);
    }
    const segments = [], outgoing = new Map();
    const key = point=>`${point[0]},${point[1]}`;
    for (const atom of full.values()) {
      const hex = this.hex(atom);
      for (let side=0;side<6;side++) {
        if (full.has(this.neighbor(atom.column,atom.row,side).join(','))) continue;
        const a=hex[side],b=hex[(side+1)%6],index=segments.length;
        segments.push({a,b,used:false});
        const start=key(a);
        if (!outgoing.has(start)) outgoing.set(start,[]);
        outgoing.get(start).push(index);
      }
    }
    // Cancel full-Hex internal sides before union, so large merged regions
    // only send their perimeter and clipped boundary pieces to Clipper2.
    const contours=[];
    for (const start of segments) {
      if (start.used) continue;
      let current=start;const ring=[];
      while (!current.used) {
        current.used=true;ring.push(current.a);
        if (key(current.b)===key(start.a)) break;
        const next=(outgoing.get(key(current.b))||[]).find(index=>!segments[index].used);
        if (next==null) throw Error('Hex 外轮廓没有闭合，未提交合并');
        current=segments[next];
      }
      if (ring.length>=3) contours.push(ring);
    }
    if (contours.length) paths.push(contours);
    return paths.length ? this.boolean(3,paths) : [];
  }
  slot(atom) { return `${atom.column},${atom.row}`; }
  neighbor(column, row, side) {
    const odd = column & 1;
    const offsets = [[1,odd],[0,1],[-1,odd],[-1,odd-1],[0,-1],[1,odd-1]];
    return [column + offsets[side][0], row + offsets[side][1]];
  }
  hex(atom) {
    const {radius, columnStep, rowStep, x, y} = this.grid;
    const cx = x - 2 * radius + atom.column * columnStep;
    const cy = y - rowStep + atom.row * rowStep + (atom.column & 1 ? rowStep * .5 : 0);
    return Array.from({length:6}, (_, side) => [
      Math.round((cx + Math.cos(side * Math.PI / 3) * radius) * 1048576) / 1048576,
      Math.round((cy + Math.sin(side * Math.PI / 3) * radius) * 1048576) / 1048576]);
  }
  spans(atom, geometry) {
    if (!atom.partial) return Array.from({length:6}, () => [[0,1]]);
    const hex = this.hex(atom), result = Array.from({length:6}, () => []);
    for (const ring of geometry) for (let i = 0; i < ring.length; i++) {
      const a = ring[i], b = ring[(i + 1) % ring.length];
      for (let side = 0; side < 6; side++) {
        const start = hex[side], end = hex[(side + 1) % 6];
        const dx = end[0] - start[0], dy = end[1] - start[1], length = Math.hypot(dx, dy);
        const cross = p => dx * (p[1] - start[1]) - dy * (p[0] - start[0]);
        if (Math.abs(cross(a)) > length * 2 / 1048576 || Math.abs(cross(b)) > length * 2 / 1048576) continue;
        const t = p => ((p[0] - start[0]) * dx + (p[1] - start[1]) * dy) / length ** 2;
        const lo = Math.max(0, Math.min(t(a), t(b))), hi = Math.min(1, Math.max(t(a), t(b)));
        if (hi - lo > .25 / (1048576 * length)) result[side].push([lo,hi]);
      }
    }
    return result;
  }
  type(edge) { return edge.rankType || (edge.rank ? "geographic" : "ordinary"); }
  cost(type, first, second) {
    if (type === "terrain") return this.regions.get(first)?.kind === this.regions.get(second)?.kind ? 0 : 3;
    return type === "geographic" ? 3 : type === "national" ? 1 : 0;
  }
  addAdj(first, second, item) {
    if (first == null || second == null || first === second) return;
    if (!this.adj.has(first)) this.adj.set(first, new Map());
    if (!this.adj.has(second)) this.adj.set(second, new Map());
    let entry = this.adj.get(first).get(second);
    if (!entry) {
      entry = new Map(); this.adj.get(first).set(second, entry); this.adj.get(second).set(first, entry);
    }
    for (const [type, length] of item) entry.set(type, (entry.get(type) || 0) + length);
  }
  reindex() {
    this.byRegion = new Map(); this.bySlot = new Map(); this.nodeEdges = new Map(); this.nodeRecords = new Map(); this.adj = new Map();
    for (const atom of this.atoms.values()) {
      if (!this.byRegion.has(atom.owner)) this.byRegion.set(atom.owner, new Set());
      this.byRegion.get(atom.owner).add(atom.id);
      const slot = this.slot(atom);
      if (!this.bySlot.has(slot)) this.bySlot.set(slot, []);
      this.bySlot.get(slot).push(atom.id); this.nodeEdges.set(atom.id, []); this.nodeRecords.set(atom.id, []);
    }
    for (const edge of this.edges) {
      const first = this.atoms.get(edge.first), second = this.atoms.get(edge.second);
      if (!first || !second) throw Error("Hex 邻接引用了不存在的碎片");
      this.nodeEdges.get(first.id).push(second.id); this.nodeEdges.get(second.id).push(first.id);
      this.nodeRecords.get(first.id).push(edge); this.nodeRecords.get(second.id).push(edge);
      this.addAdj(first.owner, second.owner, new Map([[this.type(edge), edge.length || this.grid.radius]]));
    }
  }
  winner(ids) {
    const votes = new Map(), kinds = new Map();
    for (const id of ids) {
      const region = this.regions.get(id), key=JSON.stringify([region.kind,region.attribute]);
      const vote = votes.get(key) || {area:0,atoms:0,region};
      kinds.set(region.kind, (kinds.get(region.kind) || 0) + region.area);
      vote.area += region.area; vote.atoms += this.byRegion.get(id)?.size || 0;
      if (region.area > vote.region.area) vote.region = region;
      votes.set(key, vote);
    }
    const kind = [...kinds].sort((a,b)=>b[1]-a[1])[0][0];
    return [...votes.values()].filter(vote=>vote.region.kind===kind)
      .sort((a,b) => b.area - a.area || b.atoms - a.atoms)[0].region;
  }
  setAttribute(region, winner, ids = region.cellIds) {
    const metadata = Object.fromEntries(["properties","attributes","terrain"].map(name=>[name,winner.template[name]]));
    region.attribute = winner.attribute; region.mergeAttribute = winner.attribute;
    region.kind = winner.kind; region.template = winner.template; region.hardDomain = winner.hardDomain;
    for (const id of ids) {
      const cell = this.cells.get(id);
      for (const name of ["properties","attributes","terrain"]) {
        delete cell[name];
        if (metadata[name] != null) cell[name] = metadata[name];
      }
      cell.domainKind = winner.kind;
      cell.geographicDomainId = winner.template.geographicDomainId;
    }
  }
  async mergeInto(sourceId, targetIds) {
    const source = this.regions.get(sourceId), targets = [...new Set(targetIds)];
    if (!source || !targets.length || targets.includes(sourceId)) throw Error("请选择一个源地块和至少一个接收地块");
    for (const id of targets)
      if (!this.regions.has(id) || !this.adj.get(sourceId)?.has(id)) throw Error(`接收地块 ${id} 与源地块没有有效 Hex 共边`);
    if (!source.cellIds.every(id => this.cells.get(id)?.atomicCellIds?.length))
      throw Error("源地块包含旧版无基础碎片的组件，请先用新版重新生成 Hex");
    if (targets.length > 1) return this.redistribute(sourceId, targets);
    const target = this.regions.get(targets[0]), winner = this.winner([sourceId,target.id]);
    const sourceCells = [...source.cellIds];
    const sourceAtoms = this.byRegion.get(sourceId), targetAtoms = this.byRegion.get(target.id);
    for (const id of sourceAtoms) {
      this.atoms.get(id).owner = target.id; targetAtoms.add(id);
    }
    this.byRegion.delete(sourceId);
    target.cellIds.push(...sourceCells); target.area += source.area;
    this.setAttribute(target, winner);
    for (const [other, entry] of this.adj.get(sourceId) || []) {
      this.adj.get(other)?.delete(sourceId);
      if (other !== target.id) this.addAdj(target.id, other, entry);
    }
    this.adj.get(target.id)?.delete(sourceId); this.adj.delete(sourceId);
    this.regions.delete(sourceId); this.geoCache.delete(sourceId); this.geoCache.delete(target.id);
    delete target.outline; this.changed.add(target.id);
    return {sourceId, targetIds:targets, restoredSlots:0};
  }
  async ensureShape(atom) {
    if (!atom.partial) return [this.hex(atom)];
    if (atom.geometry) return atom.geometry;
    // Migrate old workspaces only when the piece can be identified uniquely.
    const cell = this.cells.get(atom.currentCellId);
    const peers = (this.bySlot.get(this.slot(atom)) || []).map(id => this.atoms.get(id))
      .filter(other => other.currentCellId === atom.currentCellId);
    const polygons = await this.boolean(0, this.cellGeometry(cell), [[this.hex(atom)]]);
    if (polygons.length !== peers.length) throw Error("旧版裁剪碎片轮廓无法对应，请先重新生成 Hex 再执行多地块分摊");
    const options = peers.map(peer => {
      const expected = Array(6).fill(0);
      for (const edge of this.nodeRecords.get(peer.id) || []) {
        const neighbor = edge.first === peer.id ? edge.second : edge.first;
        const other = this.atoms.get(neighbor);
        for (let side = 0; side < 6; side++) {
          const [column,row] = this.neighbor(peer.column,peer.row,side);
          if (other.column === column && other.row === row) expected[side] += edge.length;
        }
      }
      return polygons.map((polygon,index) => ({index,error:this.spans(peer,polygon).reduce((sum,spans,side) =>
        sum + Math.abs(spans.reduce((s,[a,b])=>s+(b-a)*this.grid.radius,0)-expected[side]),0)}))
        .filter(option => option.error < this.grid.radius * 1e-4).sort((a,b)=>a.error-b.error);
    });
    const assigned = new Set();
    for (let i = 0; i < peers.length; i++) {
      const available = options[i].filter(option=>!assigned.has(option.index));
      if (peers.length === 1) available.splice(0,available.length,{index:0});
      if (available.length !== 1) throw Error("旧版碎片存在歧义，请先重新生成 Hex；单接收方合并仍可使用");
      assigned.add(available[0].index); peers[i].geometry = polygons[available[0].index];
      peers[i].area = HexMergeSession.geometryArea([peers[i].geometry]);
    }
    return atom.geometry;
  }
  removable(ids, removed, targetId) {
    const deleting = new Set(ids.filter(id => this.atoms.get(id).owner === targetId));
    if (!deleting.size) return true;
    const total = [...this.byRegion.get(targetId)].filter(id=>!removed.has(id)).length;
    if (deleting.size >= total) return false;
    const frontier = new Set();
    for (const id of deleting) for (const next of this.nodeEdges.get(id) || [])
      if (!removed.has(next) && !deleting.has(next) && this.atoms.get(next).owner === targetId) frontier.add(next);
    if (frontier.size <= 1) return true;
    const queue = [frontier.values().next().value], reached = new Set();
    while (queue.length && frontier.size) {
      const id = queue.pop();
      if (reached.has(id)) continue;
      reached.add(id); frontier.delete(id);
      for (const next of this.nodeEdges.get(id) || [])
        if (!removed.has(next) && !deleting.has(next) && !reached.has(next) &&
            this.atoms.get(next).owner === targetId) queue.push(next);
    }
    return !frontier.size;
  }
  async redistribute(sourceId, targetIds) {
    const source = this.regions.get(sourceId), participants = new Set([sourceId,...targetIds]);
    const sourceAtoms = [...this.byRegion.get(sourceId)];
    const candidateSlots = new Set();
    for (const id of sourceAtoms) {
      const atom = this.atoms.get(id); candidateSlots.add(this.slot(atom));
      for (let side = 0; side < 6; side++) candidateSlots.add(this.neighbor(atom.column,atom.row,side).join(','));
    }
    const removed = new Set(), slots = [];
    for (const slot of candidateSlots) {
      const ids = this.bySlot.get(slot);
      if (!ids?.length || ids.some(id=>!participants.has(this.atoms.get(id).owner))) continue;
      if (targetIds.some(id=>!this.removable(ids,removed,id))) continue;
      slots.push(slot); ids.forEach(id=>removed.add(id));
    }
    const oldGeometry = new Map();
    for (const id of participants) oldGeometry.set(id,await this.geometry(id));
    const oldRegions = new Map([...participants].map(id=>[id,{...this.regions.get(id)}]));
    const originalEdges = this.edges;
    const replacementBySlot = new Map(), newAtoms = [];
    const rectangle = [[[[this.area.x,this.area.y],[this.area.x+this.area.width,this.area.y],
      [this.area.x+this.area.width,this.area.y+this.area.height],[this.area.x,this.area.y+this.area.height]]]];
    for (const slot of slots) {
      const [column,row] = slot.split(',').map(Number), atom = {id:this.nextAtom++,column,row,partial:false,owner:null};
      const hex = this.hex(atom);
      if (hex.some(([x,y])=>x<this.area.x || y<this.area.y || x>this.area.x+this.area.width || y>this.area.y+this.area.height)) {
        const clipped = await this.boolean(0,[[hex]],rectangle);
        if (!clipped.length) continue;
        atom.partial = true; atom.geometry = clipped[0];
      }
      atom.center = {x:this.grid.x-2*this.grid.radius+column*this.grid.columnStep,
        y:this.grid.y-this.grid.rowStep+row*this.grid.rowStep+(column&1?this.grid.rowStep*.5:0)};
      atom.area = HexMergeSession.geometryArea([atom.geometry || [hex]]);
      replacementBySlot.set(slot,atom.id); newAtoms.push(atom);
    }
    const hints = new Map();
    const pair = (a,b)=>a<b?`${a}|${b}`:`${b}|${a}`;
    for (const edge of originalEdges) if (removed.has(edge.first)||removed.has(edge.second)) {
      const first = removed.has(edge.first) ? replacementBySlot.get(this.slot(this.atoms.get(edge.first))) : edge.first;
      const second = removed.has(edge.second) ? replacementBySlot.get(this.slot(this.atoms.get(edge.second))) : edge.second;
      if (first == null || second == null || first === second) continue;
      const key = pair(first,second);
      if (!hints.has(key)) hints.set(key,[]);
      hints.get(key).push(this.type(edge));
    }
    const retainedSource = sourceAtoms.filter(id=>!removed.has(id));
    for (const id of retainedSource) await this.ensureShape(this.atoms.get(id));
    // Save only the frontier geometry needed to attach restored Hex sides.
    const frontier = new Set();
    for (const atom of newAtoms) for (let side=0;side<6;side++) {
      const slot=this.neighbor(atom.column,atom.row,side).join(',');
      for (const id of this.bySlot.get(slot)||[]) if (!removed.has(id)) frontier.add(id);
    }
    for (const id of frontier) await this.ensureShape(this.atoms.get(id));
    const nodes = new Map([...this.atoms].filter(([id])=>!removed.has(id)));
    for (const atom of newAtoms) nodes.set(atom.id,atom);
    const edges = originalEdges.filter(edge=>!removed.has(edge.first)&&!removed.has(edge.second));
    const bySlot = new Map();
    for (const atom of nodes.values()) {
      const slot=this.slot(atom);if(!bySlot.has(slot))bySlot.set(slot,[]);bySlot.get(slot).push(atom);
    }
    const spans = new Map();
    const getSpans = atom => {
      if(!spans.has(atom.id))spans.set(atom.id,this.spans(atom,atom.geometry));
      return spans.get(atom.id);
    };
    const emitted = new Set();
    for (const atom of newAtoms) for (let side=0;side<6;side++)
      for (const other of bySlot.get(this.neighbor(atom.column,atom.row,side).join(','))||[]) {
        const key=pair(atom.id,other.id);if(emitted.has(key))continue;
        let length=0;
        for(const [a,b] of getSpans(atom)[side]) for(const [c,d] of getSpans(other)[(side+3)%6])
          length+=Math.max(0,Math.min(b,1-c)-Math.max(a,1-d))*this.grid.radius;
        if(length<=.25/1048576)continue;
        emitted.add(key);edges.push({first:atom.id,second:other.id,length,rank:0,
          rankType:'ordinary',mergeTypes:hints.get(key)||['ordinary'],segments:[]});
      }
    const graph = new Map([...nodes.keys()].map(id=>[id,[]]));
    for(const edge of edges){graph.get(edge.first).push(edge.second);graph.get(edge.second).push(edge.first);}
    const unknown = new Set([...retainedSource,...newAtoms.map(atom=>atom.id)]);
    const allocation = new Map(), queue=[];
    for(const id of unknown) for(const neighbor of graph.get(id)||[]) {
      const owner=nodes.get(neighbor).owner;
      if(!unknown.has(neighbor)&&targetIds.includes(owner)&&!allocation.has(id)) {
        allocation.set(id,owner);queue.push(id);
      }
    }
    for(let head=0;head<queue.length;head++) for(const next of graph.get(queue[head])||[])
      if(unknown.has(next)&&!allocation.has(next)){allocation.set(next,allocation.get(queue[head]));queue.push(next);}
    if(allocation.size!==unknown.size)throw Error('源碎片无法沿 Hex 邻接连到指定接收方，未提交合并');
    for(const [id,owner] of allocation) nodes.get(id).owner=owner;
    const targetAtoms = new Map(targetIds.map(id=>[id,[]]));
    for (const atom of nodes.values()) if (targetAtoms.has(atom.owner)) targetAtoms.get(atom.owner).push(atom.id);
    const updates=[];
    for(const targetId of targetIds) {
      const geometry=await this.atomGeometry(targetAtoms.get(targetId),nodes);
      if(!geometry.length)throw Error('接收地块会变空，未提交合并');
      const votes=new Map(), kinds=new Map();
      for(const [id,old] of oldRegions) {
        const overlap=await this.boolean(0,geometry,oldGeometry.get(id));
        const area=HexMergeSession.geometryArea(overlap);
        kinds.set(old.kind,(kinds.get(old.kind)||0)+area);
        const key=JSON.stringify([old.kind,old.attribute]);
        const vote=votes.get(key)||{area:0,atoms:0,region:old,largest:0};
        vote.area+=area;vote.atoms+=area>0?(this.byRegion.get(id)?.size||0)*area/Math.max(old.area,1e-12):0;
        if(area>vote.largest){vote.region=old;vote.largest=area;}
        votes.set(key,vote);
      }
      const kind=[...kinds].sort((a,b)=>b[1]-a[1])[0][0];
      const winner=[...votes.values()].filter(vote=>vote.region.kind===kind)
        .sort((a,b)=>b.area-a.area||b.atoms-a.atoms)[0].region;
      updates.push({id:targetId,geometry,winner});
    }
    for(const regionId of participants) for(const id of this.regions.get(regionId).cellIds)this.cells.delete(id);
    this.regions.delete(sourceId);this.geoCache.delete(sourceId);
    for(const {id,geometry,winner} of updates) {
      const region=this.regions.get(id),cell={...winner.template,id:this.nextCell++,
        atomicCellIds:[],polygons:geometry.map(polygon=>polygon.map(ring=>ring.map(([x,y])=>({x,y}))))};
      delete cell.polygon;delete cell.hexOwnerComponent;
      this.cells.set(cell.id,cell);region.cellIds=[cell.id];region.area=HexMergeSession.geometryArea(geometry);
      this.setAttribute(region,winner);region.outline=geometry;this.geoCache.set(id,geometry);this.changed.add(id);
      for(const atom of nodes.values())if(atom.owner===id)atom.currentCellId=cell.id;
    }
    this.atoms=nodes;this.edges=edges;
    for(const edge of this.edges) if(edge.mergeTypes) {
      edge.rankType=edge.mergeTypes.sort((a,b)=>this.cost(a,nodes.get(edge.first).owner,nodes.get(edge.second).owner)-
        this.cost(b,nodes.get(edge.first).owner,nodes.get(edge.second).owner))[0];delete edge.mergeTypes;
    }
    for(const cell of this.cells.values())cell.atomicCellIds=[];
    for(const atom of nodes.values())this.cells.get(atom.currentCellId).atomicCellIds.push(atom.id);
    this.reindex();
    return {sourceId,targetIds,restoredSlots:newAtoms.length};
  }
  async run(command) {
    let merges=0,restoredSlots=0;
    if(command.mode==='selected') {
      const ids=[...new Set(command.regionIds)],base=this.winner(ids),winner={...base,template:{...base.template}};
      const target=ids.reduce((a,b)=>this.regions.get(a).area>=this.regions.get(b).area?a:b);
      const pending=new Set(ids.filter(id=>id!==target));
      while(pending.size){const source=[...pending].find(id=>this.adj.get(target)?.has(id));
        if(source==null)throw Error('所选地块不能沿 Hex 邻接组成一个整体');
        await this.mergeInto(source,[target]);pending.delete(source);merges++;
      }
      this.setAttribute(this.regions.get(target),winner);
    } else if(command.mode==='into') {
      const result=await this.mergeInto(command.sourceId,command.targetIds);merges=1;restoredSlots=result.restoredSlots;
    } else {
      const scope=new Set(command.regionIds||this.regions.keys());
      // Fix the reference before merging; shrinking the live scope must not
      // change the threshold halfway through this operation.
      const referenceArea=command.areaBasis==='selection'
        ? [...scope].reduce((sum,id)=>sum+(this.regions.get(id)?.area||0),0)
        : this.area.width*this.area.height;
      const threshold=referenceArea*command.areaPercent/100;
      const initial=this.regions.size;
      // A heap is rebuilt only after a multi-target restoration changes areas.
      const less=(a,b)=>a.area<b.area||a.area===b.area&&a.id<b.id;
      const heap=[];
      const push=item=>{heap.push(item);let i=heap.length-1;while(i){const p=(i-1)>>1;if(!less(heap[i],heap[p]))break;[heap[i],heap[p]]=[heap[p],heap[i]];i=p;}};
      const pop=()=>{const top=heap[0],last=heap.pop();if(heap.length){heap[0]=last;let i=0;while(true){let l=i*2+1,r=l+1,b=i;if(l<heap.length&&less(heap[l],heap[b]))b=l;if(r<heap.length&&less(heap[r],heap[b]))b=r;if(b===i)break;[heap[i],heap[b]]=[heap[b],heap[i]];i=b;}}return top;};
      for(const region of this.regions.values())if(scope.has(region.id))push({id:region.id,area:region.area});
      while(heap.length) {
        const item=pop(),source=this.regions.get(item.id);
        if(!source||Math.abs(source.area-item.area)>1e-9||source.area>=threshold)continue;
        const candidates=[...(this.adj.get(source.id)||[])].filter(([id])=>scope.has(id)&&this.regions.has(id));
        if(!candidates.length)continue;
        const rank=([id,categories])=>Math.min(...[...categories.keys()].map(type=>this.cost(type,source.id,id)));
        const best=Math.min(...candidates.map(rank));
        const targets=candidates.filter(candidate=>rank(candidate)===best).map(([id])=>id);
        const result=await this.mergeInto(source.id,targets);merges++;restoredSlots+=result.restoredSlots;
        for(const id of targets)push({id,area:this.regions.get(id).area});
        this.report('合并小地块',initial-this.regions.size,initial-1);
      }
    }
    const changed=[...this.changed].filter(id=>this.regions.has(id));let completed=0;
    for(const id of changed){
      const region=this.regions.get(id);region.outline=await this.geometry(id);
      if (this.grid.columns && this.grid.rows) {
        // Keep hit testing and subsequent inset/smoothing inputs identical to
        // the new outline; don't retain old component polygons underneath it.
        const ids=region.cellIds,cell=this.cells.get(ids[0]);
        cell.polygons=region.outline.map(polygon=>polygon.map(ring=>ring.map(([x,y])=>({x,y}))));
        delete cell.polygon;delete cell.hexOwnerComponent;
        cell.atomicCellIds=[...this.byRegion.get(id)];
        for (const atomId of cell.atomicCellIds) this.atoms.get(atomId).currentCellId=cell.id;
        for (const other of ids.slice(1)) this.cells.delete(other);
        region.cellIds=[cell.id];
      }
      this.report('重建合并轮廓',++completed,changed.length);
    }
    for(const edge of this.edges)edge.rank=this.cost(this.type(edge),this.atoms.get(edge.first).owner,this.atoms.get(edge.second).owner);
    for(const atom of this.atoms.values()) {
      const region=this.regions.get(atom.owner);
      atom.logicalOwner=atom.owner;atom.domainKind=region.kind;atom.mergeAttribute=region.attribute;
      atom.geographicDomainId=region.template.geographicDomainId;atom.hardDomain=region.hardDomain;
    }
    for(const region of this.regions.values()) {delete region.template;delete region.kind;delete region.attribute;delete region.area;}
    return {cells:[...this.cells.values()],regions:[...this.regions.values()],
      atoms:[...this.atoms.values()],edges:this.edges,merges,restoredSlots};
  }
}
globalThis.HexMergeSession = HexMergeSession;
