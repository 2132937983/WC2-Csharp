const {test}=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const context=vm.createContext({});vm.runInContext(fs.readFileSync(path.join(__dirname,'../board-presentation.js'),'utf8'),context);
test('render points keep independent IDs, center troops and separate northwest flags from southwest city markers',()=>{
  const ring=[[0,0],[10,0],[10,10],[0,10],[0,0]],areas=[{id:0,sourceRegionId:42,geometry:[[ring]]}];
  const triangles=[1,2,0,0,10,0,10,10,0,0,10,10,0,10];
  const table=context.boardPresentation.create(areas,'topology',triangles),entry=table.entries[0];
  assert.equal(table.coordinateSpace,'map-local');assert.equal(table.topologyId,'topology');assert.equal(entry.sourceRegionId,42);
  for(const name of ['army','flag','marker','building'])assert(entry[name].every(v=>v>0&&v<10));
  assert(entry.flag[0]<entry.army[0]&&entry.flag[1]<entry.army[1]);
  assert.deepEqual([...entry.army],[5,5]);
  assert(entry.marker[0]<entry.army[0]&&entry.marker[1]>entry.army[1]);
  assert(Math.hypot(entry.flag[0]-entry.army[0],entry.flag[1]-entry.army[1])>=3);
  assert.notDeepEqual(entry.flag,entry.army);assert(entry.label[0]>entry.marker[0]&&entry.label[1]>entry.marker[1]);
  assert.deepEqual(entry.flag,entry.building);assert.notDeepEqual(entry.flag,entry.marker);
  assert.deepEqual(areas[0].geometry[0][0],ring);
});
test('disconnected islands never receive an anchor in the gap between components',()=>{
  const square=x=>[[x,0],[x+2,0],[x+2,2],[x,2],[x,0]],areas=[{id:0,sourceRegionId:99,geometry:[[square(0)],[square(20)]]}];
  const triangles=[1,4,0,0,2,0,2,2,0,0,2,2,0,2,20,0,22,0,22,2,20,0,22,2,20,2];
  const e=context.boardPresentation.create(areas,'islands',triangles).entries[0];
  for(const key of ['army','flag','marker','building'])assert(e[key][0]<=2||e[key][0]>=20);
});
test('manual property edits move only the property and its name, never buildings or flags',()=>{
  const areas=[{id:0,sourceRegionId:42,geometry:[[[[0,0],[10,0],[10,10],[0,10],[0,0]]]]}];
  const table=context.boardPresentation.create(areas,'topology',[1,2,0,0,10,0,10,10,0,0,10,10,0,10]);
  const edited=context.boardPresentation.move(table,areas[0],'marker',[4,4]),a=table.entries[0],b=edited.entries[0];
  assert.deepEqual([...b.marker],[4,4]);assert.deepEqual(b.flag,a.flag);assert.deepEqual(b.building,a.building);assert.deepEqual(b.army,a.army);
  for(let i=0;i<2;i++)assert(Math.abs((b.label[i]-b.marker[i])-(a.label[i]-a.marker[i]))<1e-12);
  assert.notDeepEqual(table.entries[0].marker,b.marker);
  assert.throws(()=>context.boardPresentation.move(table,areas[0],'army',[12,2]),/内部/);
  const imported=context.boardPresentation.importTable(areas,'topology','geometry',JSON.parse(JSON.stringify(edited)));
  assert.equal(imported.geometryRevision,'geometry');assert.deepEqual([...imported.entries[0].marker],[4,4]);
  assert.throws(()=>context.boardPresentation.importTable(areas,'stale','geometry',imported),/不匹配/);
  assert.throws(()=>context.boardPresentation.importTable(areas,'topology','changed',imported),/不匹配/);
});
