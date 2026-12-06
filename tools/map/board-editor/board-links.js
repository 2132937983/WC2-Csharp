"use strict";

(() => {
  const effectiveCache=new WeakMap();
  const pairKey = (first, second) => first < second ? `${first}|${second}` : `${second}|${first}`;
  const validId = id => Number.isSafeInteger(id) && id >= 0 && id < 0xffffffff;
  async function pack(project, progress = () => {}, yieldTask = async () => {}) {
    const atoms = project.hexWorkspace?.atoms, edges = project.atomicTopology?.edges;
    if (!atoms?.length || !edges || project.atomicTopology.source !== 'hex-resample')
      throw Error('需要保留完整 Hex 邻接表的工作区，不能从显示多边形猜测链接');
    const regions = [...project.regions].sort((a,b) => a.id-b.id);
    const regionByCell = new Map(), ids = new Set();
    for (const [areaId, region] of regions.entries()) {
      if (!validId(region.id) || ids.has(region.id)) throw Error('地块 ID 无效或重复');
      ids.add(region.id);
      for (const cellId of region.cellIds) {
        if (regionByCell.has(cellId)) throw Error(`基础单元 ${cellId} 重复归属`);
        regionByCell.set(cellId, areaId);
      }
    }
    const owners = new Uint32Array(atoms.length*2), membership = new Map();
    let cursor = 0;
    for (const cell of project.cells) {
      const owner = regionByCell.get(cell.id);
      if (owner == null || !cell.atomicCellIds?.length) throw Error(`基础单元 ${cell.id} 缺少 Hex 归属`);
      regionByCell.delete(cell.id);
      for (const atomId of cell.atomicCellIds) {
        if (!validId(atomId) || membership.has(atomId)) throw Error(`Hex 碎片 ${atomId} 无效或重复归属`);
        if (cursor >= owners.length) throw Error('Hex 归属数量超过底层碎片数');
        owners[cursor++] = atomId; owners[cursor++] = owner; membership.set(atomId, owner);
        if ((cursor & 65535) === 0) { progress('整理碎片归属', cursor/2, atoms.length); await yieldTask(); }
      }
    }
    if (cursor !== owners.length || regionByCell.size) throw Error('Hex 归属不完整');
    for(const atom of atoms) if(!membership.delete(atom.id))throw Error('底层 Hex ID 重复或归属不完整');
    const contacts = new Uint32Array(edges.length*3), lengths = new Float64Array(edges.length);
    for (let i=0; i<edges.length; i++) {
      const edge=edges[i], rank=edge.rank ?? 0;
      if (!validId(edge.first) || !validId(edge.second) || !Number.isInteger(rank) || rank<0 || rank>3)
        throw Error(`底层邻接记录 ${i} 无效`);
      contacts[i*3]=edge.first; contacts[i*3+1]=edge.second; contacts[i*3+2]=rank;
      lengths[i]=edge.length ?? project.hexWorkspace.grid?.radius ?? 1;
      if ((i & 32767) === 0) { progress('整理底层邻接',i,edges.length); await yieldTask(); }
    }
    return { regions:regions.map((region,areaId)=>({areaId,sourceRegionId:region.id})),
      scope:project.workArea && {x:project.workArea.x,y:project.workArea.y,width:project.workArea.width,height:project.workArea.height},
      owners:owners.buffer,contacts:contacts.buffer,lengths:lengths.buffer };
  }
  async function digest(value) {
    if (!globalThis.crypto?.subtle) throw Error('链接校验需要通过 localhost 打开编辑器');
    const data=typeof value==='string'?new TextEncoder().encode(value):value;
    return [...new Uint8Array(await crypto.subtle.digest('SHA-256',data))].map(v=>v.toString(16).padStart(2,'0')).join('');
  }
  async function build(input, progress=()=>{}) {
    const owners=new Uint32Array(input.owners), contacts=new Uint32Array(input.contacts), lengths=new Float64Array(input.lengths);
    if (!input.regions.length || owners.length%2 || contacts.length!==lengths.length*3) throw Error('链接任务数据损坏');
    const ownerByAtom=new Map(), canonical=new BigUint64Array(owners.length/2), counts=new Uint32Array(input.regions.length);
    for(let i=0;i<owners.length;i+=2) {
      if(ownerByAtom.has(owners[i]) || owners[i+1]>=counts.length) throw Error('链接任务包含重复或越界碎片');
      ownerByAtom.set(owners[i],owners[i+1]); counts[owners[i+1]]++;
      canonical[i/2]=(BigInt(owners[i])<<32n)|BigInt(owners[i+1]);
    }
    if(counts.some(count=>!count)) throw Error('存在没有基础碎片的逻辑地块');
    const pairs=new Map(), n=input.regions.length;
    for(let i=0;i<lengths.length;i++) {
      if((i&32767)===0) progress('归并地块链接',i,lengths.length);
      const a=ownerByAtom.get(contacts[i*3]),b=ownerByAtom.get(contacts[i*3+1]),rank=contacts[i*3+2],length=lengths[i];
      if(a==null || b==null) throw Error(`邻接记录 ${i} 指向不存在的 Hex 碎片`);
      if(!Number.isFinite(length) || length<0) throw Error(`邻接记录 ${i} 长度无效`);
      if(a===b || length===0) continue;
      const first=Math.min(a,b),second=Math.max(a,b),key=first*n+second;
      let pair=pairs.get(key);
      if(!pair) pairs.set(key,pair={first,second,contactCount:0,sharedLength:0,boundaryRanks:[0,0,0,0]});
      pair.contactCount++; pair.sharedLength+=length; pair.boundaryRanks[rank]++;
    }
    const autoEdges=[...pairs.values()].sort((a,b)=>a.first-b.first||a.second-b.second);
    canonical.sort();
    const membership=await digest(canonical.buffer);
    const topologyId=await digest(JSON.stringify({version:1,scope:input.scope,regions:input.regions,membership,
      contacts:autoEdges.map(edge=>[edge.first,edge.second,edge.boundaryRanks.map(count=>Boolean(count))])}));
    progress('链接提取完成',lengths.length,lengths.length);
    return {format:'wc2-region-links-workspace',version:1,topologyId,regions:input.regions,scope:input.scope,
      autoEdges:autoEdges.map(edge=>({...edge,first:input.regions[edge.first].sourceRegionId,second:input.regions[edge.second].sourceRegionId})),overrides:{}};
  }
  function effective(graph) {
    if(effectiveCache.has(graph))return effectiveCache.get(graph);
    const edges=new Map(graph.autoEdges.map(edge=>[pairKey(edge.first,edge.second),{...edge,kind:'automatic'}]));
    for(const [key,action] of Object.entries(graph.overrides||{})) {
      if(action==='remove') edges.delete(key);
      else if(action==='add' && !edges.has(key)) { const [first,second]=key.split('|').map(Number);
        edges.set(key,{first,second,kind:'manual',contactCount:0,sharedLength:0,boundaryRanks:[0,0,0,0]}); }
    }
    const result=[...edges.values()].sort((a,b)=>a.first-b.first||a.second-b.second);
    effectiveCache.set(graph,result);return result;
  }
  function edit(graph,first,second,action) {
    const ids=new Set(graph.regions.map(region=>region.sourceRegionId));
    if(first===second || !ids.has(first) || !ids.has(second)) throw Error('请选择两个不同且存在的地块');
    const overrides={...graph.overrides},key=pairKey(first,second);
    if(action==='restore') delete overrides[key];
    else if(action==='add'||action==='remove') overrides[key]=action;
    else throw Error('未知链接操作');
    return {...graph,overrides};
  }
  function serialize(graph) {
    const bySource=new Map(graph.regions.map(region=>[region.sourceRegionId,region.areaId]));
    if(bySource.size!==graph.regions.length||graph.regions.some((region,id)=>region.areaId!==id))
      throw Error('链接资源的 ID 对应表损坏');
    const edges=effective(graph).map(edge=>{
      const first=bySource.get(edge.first),second=bySource.get(edge.second);
      if(first==null||second==null||first===second)throw Error('链接资源包含无效端点');
      return {...edge,first,second};
    });
    return {format:'wc2-region-links',version:1,topologyId:graph.topologyId,directed:false,regions:graph.regions,
      links:edges,scope:graph.scope};
  }
  function applyFile(basis,file) {
    if(file?.format!=='wc2-region-links'||file.version!==1||file.directed!==false||file.topologyId!==basis.topologyId||
      !Array.isArray(file.regions)||file.regions.length!==basis.regions.length||!Array.isArray(file.links))
      throw Error('链接文件与当前地块拓扑或 ID 对应表不匹配');
    const ids=new Set();
    for(const region of file.regions) {
      if(!Number.isInteger(region.areaId)||ids.has(region.areaId)||
        basis.regions[region.areaId]?.sourceRegionId!==region.sourceRegionId)throw Error('链接文件 ID 对应表不匹配');
      ids.add(region.areaId);
    }
    const desired=new Set(),overrides={},automatic=new Set(basis.autoEdges.map(edge=>pairKey(edge.first,edge.second)));
    for(const edge of file.links) {
      if(!Number.isInteger(edge.first)||!Number.isInteger(edge.second))throw Error('链接端点必须是整数 ID');
      const first=basis.regions[edge.first]?.sourceRegionId,second=basis.regions[edge.second]?.sourceRegionId;
      if(first==null||second==null||first===second) throw Error('链接文件包含无效端点');
      const key=pairKey(first,second); if(desired.has(key))throw Error('链接文件包含重复链接');
      desired.add(key);if(!automatic.has(key))overrides[key]='add';
    }
    for(const edge of basis.autoEdges)if(!desired.has(pairKey(edge.first,edge.second)))overrides[pairKey(edge.first,edge.second)]='remove';
    return {...basis,overrides};
  }
  globalThis.boardLinks={pack,build,effective,edit,serialize,applyFile,pairKey};
})();
