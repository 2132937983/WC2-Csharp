const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {webcrypto}=require('node:crypto');
function setup(){
  const ctx=vm.createContext({crypto:webcrypto,TextEncoder,structuredClone});
  for(const name of ['board-links.js','board-attributes.js','board-geography.js'])vm.runInContext(fs.readFileSync(path.join(__dirname,'..',name),'utf8'),ctx);
  const project={workArea:{x:0,y:0,width:20,height:20},regions:[10,20,30,40].map((id,i)=>({id,cellIds:[i]})),
    cells:['land','land','water','land'].map((domainKind,id)=>({id,domainKind,area:id+1,atomicCellIds:[id]})),
    hexWorkspace:{atoms:[{id:0,center:{x:2,y:5}},{id:1,center:{x:8,y:5}},{id:2,center:{x:12,y:5}},{id:3,center:{x:18,y:5}}]},
    atomicTopology:{edges:[{first:0,second:1,rank:3,length:10,segments:[{a:{x:5,y:0},b:{x:5,y:10}}]},
      {first:1,second:2,rank:3,length:10,segments:[{a:{x:10,y:0},b:{x:10,y:10}}]}]}};
  const graph={topologyId:'geo',regions:project.regions.map((r,areaId)=>({areaId,sourceRegionId:r.id})),
    autoEdges:[{first:10,second:20},{first:20,second:30}],overrides:{'10|40':'add'}};
  return {api:ctx.boardGeography,project,graph};
}
test('region geography inherits sea and lake domains by area and remains separate from the source',()=>{
  const {api,project,graph}=setup();
  project.cells.push({id:4,domainKind:'water',area:10,atomicCellIds:[4]});project.regions[0].cellIds.push(4);
  const table=api.createRegions(project,graph);assert.equal(table.entries[0].domain,'sea');assert.equal(table.entries[2].domain,'sea');
  const edited=api.assignRegions(table,[10],'land');assert.equal(edited.entries[0].domain,'land');assert.equal(table.entries[0].domain,'sea');
  assert.equal(api.createRegions(project,graph).entries[0].domain,'sea');
  assert.equal(api.importRegions(graph,edited).entries[0].domain,'land');
  delete project.cells[3].domainKind;assert.equal(api.createRegions(project,graph).entries[3].domain,null);
});
test('inherit coast from actual domains and rivers from existing contact segments, never from hard rank alone',async()=>{
  const {api,project,graph}=setup(),paths=[[{x:5,y:0},{x:5,y:10}]];
  const table=await api.createLinks(project,graph,paths);
  assert.equal(table.topologyEdges[0].river,true);assert.equal(table.topologyEdges[0].coast,false);
  assert.equal(table.topologyEdges[1].coast,true);assert.equal(table.topologyEdges[1].river,false);
  assert.equal(table.remoteLinks[0].coast,false);assert.equal(table.remoteLinks[0].river,false);
  const none=await api.createLinks(project,graph,[]);assert.equal(none.topologyEdges[0].river,false);
  assert.equal((await api.createLinks(project,graph,[[{x:0,y:5},{x:15,y:5}]] )).topologyEdges[0].river,false);
});
test('legacy center contacts and explicit river tags can be restored without adding graph links',async()=>{
  const {api,project,graph}=setup();delete project.atomicTopology.edges[0].segments;
  const table=await api.createLinks(project,graph,[[{x:5,y:0},{x:5,y:10}]]);
  assert.equal(table.topologyEdges[0].river,true);assert.equal(table.topologyEdges.length,2);assert.equal(table.remoteLinks.length,1);
  project.atomicTopology.edges[0].geography={river:true};
  assert.equal((await api.createLinks(project,graph)).topologyEdges[0].river,true);
});
test('link geography edits and reset do not change adjacency and reject stale or malformed imports',async()=>{
  const {api,project,graph}=setup(),table=await api.createLinks(project,graph);
  const edited=api.assignLinks(table,[[0,1]],{river:true});assert.equal(edited.topologyEdges[0].river,true);assert.equal(table.topologyEdges[0].river,false);
  assert.equal((await api.createLinks(project,graph)).topologyEdges[0].river,false);
  assert.equal((await api.importLinks(graph,edited)).topologyEdges[0].river,true);
  const wide=api.assignLinks(edited,[[0,1]],{riverWidthScale:2});
  assert.equal((await api.importLinks(graph,wide)).topologyEdges[0].riverWidthScale,2);
  assert.equal(api.assignLinks(wide,[[0,1]],{coast:true}).topologyEdges[0].riverWidthScale,2);
  assert.equal(api.assignLinks(wide,[[0,1]],{riverWidthScale:null}).topologyEdges[0].riverWidthScale,null);
  assert.equal(edited.topologyEdges[0].riverWidthScale,undefined);
  for(const value of [0,9,NaN,'2']){
    assert.throws(()=>api.assignLinks(wide,[[0,1]],{riverWidthScale:value}),/无效/);
    const bad=structuredClone(wide);bad.topologyEdges[0].riverWidthScale=value;
    await assert.rejects(api.importLinks(graph,bad),/粗细/);
  }
  await assert.rejects(api.importLinks({...graph,overrides:{}},edited),/链接版本/);
  const malformed=structuredClone(edited);malformed.topologyEdges[0].coast='yes';
  await assert.rejects(api.importLinks(graph,malformed),/无效/);
  assert.throws(()=>api.importRegions({...graph,topologyId:'wrong'},api.createRegions(project,graph)),/拓扑/);
});
