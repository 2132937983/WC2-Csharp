const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const ring=(x0,y0,x1,y1)=>[{x:x0,y:y0},{x:x1,y:y0},{x:x1,y:y1},{x:x0,y:y1}];
function fixture(){
  const nodes={selectionInteraction:{value:'brush'},selectionBrushSize:{value:'4'},selectionBrushAction:{value:'add'}};
  const state={mode:'select',selected:new Set(),transform:{scale:10},project:{source:{width:100,height:10},workArea:{x:0,y:0,width:10,height:10},
    cells:[{id:1,polygons:[[ring(0,0,2,4)]]},{id:2,polygons:[[ring(2,0,4,4)]]},{id:3,polygons:[[ring(6,0,8,4)]]},
      {id:4,polygons:[[ring(10,0,12,4)]]}],regions:[{id:10,cellIds:[1,2]},{id:20,cellIds:[3]},{id:30,cellIds:[4]}]}};
  let refreshes=0;
  const context=vm.createContext({state,document:{getElementById:id=>nodes[id]},addEventListener(){},
    cellPolygons:c=>c.polygons||[],mapToScreen:p=>({x:p.x*state.transform.scale,y:p.y*state.transform.scale}),
    refreshMetrics(){refreshes++;},scheduleDraw(){},requestAnimationFrame:()=>1,cancelAnimationFrame(){},ui:{blockCellCount:{}},
  });
  vm.runInContext(fs.readFileSync(path.join(__dirname,'..','selection-brush.js'),'utf8'),context);
  return {api:context.boardSelectionBrush,state,nodes,refreshes:()=>refreshes};
}
test('brush geometry includes swept crossings and filled polygons but excludes holes',()=>{
  const {api}=fixture(),polygons=[[ring(0,0,10,10),ring(3,3,7,7)]];
  assert.equal(api.capsuleIntersects(polygons,{x:5,y:5},{x:5,y:5},.5),false);
  assert.equal(api.capsuleIntersects(polygons,{x:5,y:5},{x:5,y:5},2.1),true);
  assert.equal(api.capsuleIntersects(polygons,{x:-5,y:1},{x:15,y:1},.1),true);
  assert.equal(api.capsuleIntersects(polygons,{x:-5,y:-5},{x:-3,y:-3},.5),false);
});
test('painting selects whole logical regions, keeps prior selections, and a fast sweep misses no intermediate region',()=>{
  const {api,state}=fixture();
  api.begin({x:1,y:2});api.end({x:1,y:2});assert.deepEqual([...state.selected],[1,2]);
  api.begin({x:1,y:2});api.move({x:11,y:2});api.end({x:11,y:2});
  assert.deepEqual([...state.selected],[1,2,3,4]);
  api.begin({x:7,y:2},{altKey:true});api.end({x:7,y:2});assert.deepEqual([...state.selected],[1,2,4]);
});
test('brush width is interpreted in screen pixels and changing map scale changes its map footprint',()=>{
  const {api,state,nodes}=fixture();
  api.begin({x:5,y:2});api.end({x:5,y:2});assert.equal(state.selected.size,0);
  nodes.selectionBrushSize.value='40';api.begin({x:5,y:2});api.end({x:5,y:2});assert.deepEqual([...state.selected],[1,2,3]);
  state.selected.clear();state.transform.scale=100;api.begin({x:5,y:2});api.end({x:5,y:2});assert.equal(state.selected.size,0);
});
test('cancel stops pending painting and an outside-canvas excursion does not paint across the map',()=>{
  const {api,state}=fixture();api.begin({x:1,y:2});api.move({x:11,y:2},{},false);
  api.move({x:11,y:2},{},true);api.end({x:11,y:2});assert.deepEqual([...state.selected],[1,2,4]);
  state.selected.clear();api.begin({x:1,y:2});api.move({x:11,y:2});api.cancel();
  assert.equal(api.end({x:11,y:2}),false);assert.deepEqual([...state.selected],[1,2]);
});
