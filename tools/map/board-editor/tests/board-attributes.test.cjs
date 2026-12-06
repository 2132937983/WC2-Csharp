const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {webcrypto}=require('node:crypto');
function fixture(){
  const context=vm.createContext({crypto:webcrypto,TextEncoder,structuredClone});
  for(const file of ['board-links.js','board-attributes.js'])vm.runInContext(fs.readFileSync(path.join(__dirname,'..',file),'utf8'),context);
  const graph={topologyId:'topology-1',regions:[{areaId:0,sourceRegionId:10},{areaId:1,sourceRegionId:30},{areaId:2,sourceRegionId:90}],
    autoEdges:[{first:10,second:30,contactCount:4}],overrides:{'30|90':'add'}};
  return {api:context.boardAttributes,links:context.boardLinks,graph};
}
test('type and economy tables are independent immutable resources with the same sparse source mapping',()=>{
  const {api,graph}=fixture(),types=api.createRegions(graph),economy=api.createEconomy(graph);
  const port=api.assign(types,[30],'port');
  assert.equal(types.entries[1].type,'normal');assert.equal(port.entries[1].type,'port');
  const rich=api.assignEconomy(economy,[30],{baseTax:12,baseIndustry:7});
  assert.equal(economy.entries[1].baseIndustry,0);assert.equal(rich.entries[1].baseIndustry,7);
  assert.equal(port.entries[1].baseIndustry,undefined);assert.equal(rich.entries[1].type,undefined);
  assert.equal(api.importRegions(graph,JSON.parse(JSON.stringify(port))).entries[1].sourceRegionId,30);
  assert.equal(api.importEconomy(graph,JSON.parse(JSON.stringify(rich))).entries[1].baseTax,12);
});
test('configured defaults initialize new tables and survive independent table round trips',()=>{
  const {api,graph}=fixture(),defaults={type:'normal city',baseTax:5,baseIndustry:2};
  const types=api.createRegions(graph,defaults),economy=api.createEconomy(graph,defaults);
  assert(types.entries.every(e=>e.type==='normal city'));assert(economy.entries.every(e=>e.baseTax===5&&e.baseIndustry===2));
  assert.equal(api.importRegions(graph,types).defaults.type,'normal city');assert.equal(api.importEconomy(graph,economy).defaults.baseTax,5);
  const edited=api.assign(types,[10],'capital');assert.equal(types.entries[0].type,'normal city');assert.equal(edited.entries[0].type,'capital');
  assert.throws(()=>api.createEconomy(graph,{baseTax:-1,baseIndustry:0}),/默认经济值/);
});
test('optional region names survive export/import and type edits without affecting other regions',()=>{
  const {api,graph}=fixture(),original=api.createRegions(graph);
  const named=api.assignName(original,[30],'  Loire 河口  ');
  assert.equal(named.entries[1].name,'Loire 河口');
  assert.equal(original.entries[1].name,undefined);
  const restored=api.importRegions(graph,JSON.parse(JSON.stringify(api.assign(named,[30],'port'))));
  assert.equal(restored.entries[1].name,'Loire 河口');assert.equal(restored.entries[1].type,'port');
  assert.equal(restored.entries[0].name,undefined);
  assert.equal(api.assignName(restored,[30],'').entries[1].name,'');
  assert.throws(()=>api.assignName(named,[999],'name'),/以外/);
  for(const value of ['x'.repeat(121),'two\nlines',42]){
    assert.throws(()=>api.assignName(named,[30],value),/名称/);
    const bad=structuredClone(named);bad.entries[1].name=value;
    assert.throws(()=>api.importRegions(graph,bad),/名称/);
  }
});
test('italic name style can be applied without replacing names and survives independent exports',()=>{
  const {api,graph}=fixture();
  const names=api.assignName(api.assignName(api.createRegions(graph),[10],'Paris'),[30],'Tours');
  const styled=api.assignNameItalic(names,[10,30],true);
  const restored=api.importRegions(graph,JSON.parse(JSON.stringify(api.assign(styled,[10],'capital'))));
  assert.equal(restored.entries[0].name,'Paris');assert.equal(restored.entries[1].name,'Tours');
  assert.equal(restored.entries[0].nameItalic,true);assert.equal(restored.entries[1].nameItalic,true);
  assert.equal(restored.entries[2].nameItalic,undefined);assert.equal(names.entries[0].nameItalic,undefined);
  assert.equal(api.assignNameItalic(restored,[10],false).entries[0].nameItalic,false);
  assert.throws(()=>api.assignNameItalic(restored,[10],'yes'),/布尔/);
  const bad=structuredClone(restored);bad.entries[0].nameItalic='true';
  assert.throws(()=>api.importRegions(graph,bad),/布尔/);
});
test('applying one economic default preserves the other economic field and the separate type table',()=>{
  const {api,graph}=fixture(),types=api.assign(api.createRegions(graph),[10],'capital');
  const original=api.assignEconomy(api.createEconomy(graph),[10],{baseTax:12,baseIndustry:7});
  const taxOnly=api.assignEconomy(original,[10],{baseTax:3});
  assert.equal(taxOnly.entries[0].baseTax,3);assert.equal(taxOnly.entries[0].baseIndustry,7);
  const industryOnly=api.assignEconomy(taxOnly,[10],{baseIndustry:9});
  assert.equal(industryOnly.entries[0].baseTax,3);assert.equal(industryOnly.entries[0].baseIndustry,9);
  assert.equal(industryOnly.entries[1].baseIndustry,0);assert.equal(types.entries[0].type,'capital');
  assert.equal(original.entries[0].baseTax,12);
});
test('tables reject stale topology, duplicate IDs, missing records and invalid economy values',()=>{
  const {api,graph}=fixture(),type=api.createRegions(graph),economy=api.createEconomy(graph);
  assert.throws(()=>api.importRegions({...graph,topologyId:'changed'},type),/拓扑/);
  assert.throws(()=>api.importRegions(graph,{...type,entries:[type.entries[0],type.entries[0],type.entries[2]]}),/无效|重复/);
  assert.throws(()=>api.importEconomy(graph,{...economy,entries:[]}),/不完整/);
  assert.throws(()=>api.assignEconomy(economy,[10],{baseTax:-1,baseIndustry:0}),/整数/);
  assert.throws(()=>api.assignEconomy(economy,[10],{baseTax:0,baseIndustry:1.5}),/整数/);
  assert.throws(()=>api.assign(type,[999],'capital'),/以外/);
});
test('link attribute shell distinguishes true topology contacts from manually authored remote links',async()=>{
  const {api,graph}=fixture(),resource=await api.createLinks(graph);
  assert.equal(resource.topologyEdges.length,1);assert.equal(resource.remoteLinks.length,1);
  assert.equal(resource.topologyEdges[0].first,0);assert.equal(resource.remoteLinks[0].first,1);
  assert.equal(Object.keys(resource.remoteLinks[0].attributes).length,0);
  const restored=await api.importLinks(graph,JSON.parse(JSON.stringify(resource)));
  assert.equal(restored.linksId,resource.linksId);
  const changed={...graph,overrides:{}};
  await assert.rejects(api.importLinks(changed,resource),/链接版本/);
  const swapped={...resource,topologyEdges:resource.remoteLinks,remoteLinks:resource.topologyEdges};
  await assert.rejects(api.importLinks(graph,swapped),/无效|重复/);
});
test('reordering link records leaves the link revision stable, and a changed contact class does not',async()=>{
  const {api,graph}=fixture(),a=await api.createLinks(graph);
  const reversed={...graph,autoEdges:graph.autoEdges.map(e=>({...e,first:e.second,second:e.first}))};
  assert.equal((await api.createLinks(reversed)).linksId,a.linksId);
  const remote={...graph,autoEdges:[],overrides:{'10|30':'add','30|90':'add'}};
  assert.notEqual((await api.createLinks(remote)).linksId,a.linksId);
});
