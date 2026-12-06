const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {webcrypto}=require('node:crypto');
const ctx=vm.createContext({crypto:webcrypto,TextEncoder,structuredClone,Uint32Array,Uint8Array,Float64Array,BigUint64Array});
vm.runInContext(fs.readFileSync(path.join(__dirname,'..','board-links.js'),'utf8'),ctx);
const api=ctx.boardLinks,plain=value=>JSON.parse(JSON.stringify(value));
function project() {
  return {workArea:{x:10,y:20,width:100,height:50},
    regions:[{id:40,cellIds:[103]},{id:10,cellIds:[100]},{id:30,cellIds:[102]},{id:20,cellIds:[101]}],
    cells:[{id:100,atomicCellIds:[0,1]},{id:101,atomicCellIds:[2]},{id:102,atomicCellIds:[3]},{id:103,atomicCellIds:[4]}],
    hexWorkspace:{atoms:Array.from({length:5},(_,id)=>({id,logicalOwner:999,currentCellId:999})),grid:{radius:1}},
    atomicTopology:{source:'hex-resample',edges:[{first:0,second:1,rank:0,length:1},
      {first:1,second:2,rank:3,length:5},{first:0,second:2,rank:2,length:2},
      {first:2,second:3,rank:0,length:4},{first:0,second:3,rank:0,length:0}]}};
}
const build=async p=>api.build(await api.pack(p));
test('logical links use owned Hex fragments and every hard-boundary contact, not shape or stale owners',async()=>{
  const graph=await build(project());
  assert.deepEqual(plain(graph.regions),[10,20,30,40].map((sourceRegionId,areaId)=>({areaId,sourceRegionId})));
  assert.deepEqual(plain(graph.autoEdges.map(edge=>[edge.first,edge.second])),[[10,20],[20,30]]);
  assert.equal(graph.autoEdges[0].sharedLength,7);
  assert.deepEqual(plain(graph.autoEdges[0].boundaryRanks),[0,0,1,1]);
  assert(!graph.autoEdges.some(edge=>edge.first===edge.second));
  assert(!graph.autoEdges.some(edge=>edge.first===40||edge.second===40),'isolated owners must not get invented links');
});
test('inset, smoothing and record ordering preserve the independent topology identity',async()=>{
  const p=project(),before=await build(p);
  for(const cell of p.cells)cell.polygons=[[[{x:Math.random(),y:200},{x:400,y:0},{x:0,y:0}]]];
  p.cells.reverse();p.regions.reverse();p.hexWorkspace.atoms.reverse();p.atomicTopology.edges.reverse();
  assert.equal((await build(p)).topologyId,before.topologyId);
});
test('changing logical composition invalidates a link file even with unchanged runtime count',async()=>{
  const p=project(),graph=await build(p),file=api.serialize(graph);
  p.cells[0].atomicCellIds=[0];p.cells[1].atomicCellIds=[1,2];
  const changed=await build(p);assert.notEqual(changed.topologyId,graph.topologyId);
  assert.throws(()=>api.applyFile(changed,file),/不匹配/);
});
test('manual add/remove/restore is symmetric and independent of physical contact',async()=>{
  const base=await build(project());
  let graph=api.edit(base,30,10,'add');
  assert.equal(api.effective(graph).length,3);
  assert.equal(api.effective(graph).find(edge=>edge.first===10&&edge.second===30).kind,'manual');
  graph=api.edit(graph,20,10,'remove');assert.equal(api.effective(graph).length,2);
  graph=api.edit(graph,10,20,'restore');assert.equal(api.effective(graph).length,3);
  graph=api.edit(graph,10,30,'restore');assert.equal(api.effective(graph).length,2);
  assert.equal(api.effective(base).length,2,'editing changed the immutable source graph');
  assert.throws(()=>api.edit(base,10,10,'add'),/两个不同/);
});
test('independent graph export/import keeps sparse editor IDs mapped to contiguous runtime IDs',async()=>{
  const base=await build(project());
  const graph=api.edit(api.edit(base,10,40,'add'),10,20,'remove'),file=plain(api.serialize(graph));
  assert.equal(file.format,'wc2-region-links');assert.equal(file.directed,false);
  assert.deepEqual(file.links.map(edge=>[edge.first,edge.second]),[[0,3],[1,2]]);
  const imported=api.applyFile(base,file);
  assert.deepEqual(plain(api.serialize(imported)),file);
  file.links.push(file.links[0]);assert.throws(()=>api.applyFile(base,file),/重复/);
});
test('corrupt or incomplete authoritative topology is rejected without a geometric fallback',async()=>{
  let p=project();p.cells[1].atomicCellIds.push(0);await assert.rejects(build(p),/重复/);
  p=project();p.hexWorkspace.atoms[4]={id:0};await assert.rejects(build(p),/重复/);
  p=project();p.regions[0].cellIds.push(999);await assert.rejects(build(p),/不完整/);
  p=project();p.atomicTopology.edges.push({first:0,second:999,length:1});await assert.rejects(build(p),/不存在/);
  p=project();delete p.hexWorkspace;await assert.rejects(build(p),/不能从显示多边形/);
});
