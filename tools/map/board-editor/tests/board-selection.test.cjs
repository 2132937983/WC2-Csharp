const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
function setup(){
  const rect=(x0,x1)=>[[[{x:x0,y:0},{x:x1,y:0},{x:x1,y:10},{x:x0,y:10}]]];
  const state={mode:'select',selectionKind:'select',selected:new Set(),selectedBlockIds:new Set(),selectedEdges:new Map(),
    transform:{scale:10},project:{source:{width:100},regions:[{id:10,cellIds:[1]},{id:20,cellIds:[2]}],
      cells:[{id:1,isolationBlockId:0,atomicCellIds:[0],polygons:rect(0,5)},{id:2,isolationBlockId:1,atomicCellIds:[1],polygons:rect(5,10)}],
      atomicTopology:{edges:[{first:0,second:1,rank:0}]}}};
  let command,blocks=0;
  const context=vm.createContext({state,addEventListener(){},cellPolygons:c=>c?.polygons||[],coordinatesToPoints:g=>g.map(p=>p.map(r=>r.map(([x,y])=>({x,y})))),
    refreshMetrics(){},draw(){},ui:{validationText:{},blockCellCount:{value:3}},confirm:()=>true,workspaceAllows:()=>true,
    showTaskComplete(){},runHexPartition:async c=>{command=c;},applyBlockTarget:async()=>blocks++,setMode:m=>{state.mode=m;},
  });
  vm.runInContext(fs.readFileSync(path.join(__dirname,'..','board-selection.js'),'utf8'),context);
  return {api:context.boardSelection,state,command:()=>command,blocks:()=>blocks};
}
test('selection scopes support regions, isolation blocks, and edge endpoints only when requested',()=>{
  const {api,state}=setup();state.selected.add(1);assert.deepEqual([...api.selectedRegionIds()],[10]);
  api.changedMode('block');state.mode='block';state.selectedBlockIds.add(1);
  assert.deepEqual([...api.selectedRegionIds()],[20]);assert.equal(state.selected.size,0);
  api.changedMode('edge');state.mode='edge';state.selectedEdges.set('10|20',{regionIds:[10,20]});
  assert.deepEqual([...api.selectedRegionIds()],[]);assert.deepEqual([...api.selectedRegionIds(true)],[10,20]);
});
test('edge picking uses a screen tolerance and refuses geometry contacts absent from Hex topology',()=>{
  const {api,state}=setup();state.mode='edge';state.selectionKind='edge';
  api.pick({x:5.7,y:5});assert.equal(state.selectedEdges.size,1);
  assert.deepEqual([...([...state.selectedEdges.values()][0].regionIds)],[10,20]);
  api.pick({x:8,y:5});assert.equal(state.selectedEdges.size,0);
  state.project.atomicTopology={edges:[]};api.pick({x:5,y:5});assert.equal(state.selectedEdges.size,0);
});
test('repartition targets the active selection kind and edge redraw submits one atomic two-region cut',async()=>{
  const {api,state,command,blocks}=setup();state.selected=new Set([1,2]);
  await api.repartition();assert.deepEqual([...command().plans[0].regionIds],[10,20]);assert.equal(command().plans[0].count,3);
  state.mode='block';await api.repartition();assert.equal(blocks(),1);
  state.mode='edge';state.selectionKind='edge';api.pick({x:5,y:5});
  const cells=state.project.cells;api.beginAdjust();assert.equal(state.mode,'edge-redraw');
  await api.finishAdjust([{x:-1,y:5},{x:11,y:5}]);
  assert.equal(state.project.cells,cells);assert.equal(command().plans[0].count,2);
  assert.equal(command().path.length,2);assert.deepEqual([...command().plans[0].regionIds],[10,20]);
});
