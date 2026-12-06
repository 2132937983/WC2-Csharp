const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');

test('selected blocks and selected cells form a deduplicated logical-region area scope',()=>{
  const source=fs.readFileSync(path.join(__dirname,'..','app.js'),'utf8');
  const state={project:{workArea:{width:100,height:10},cells:[
    {id:0,area:2,isolationBlockId:4},{id:1,area:3,isolationBlockId:4},{id:2,area:7,isolationBlockId:5}],
    regions:[{id:0,cellIds:[0,1]},{id:1,cellIds:[2]}]},selected:new Set(),selectedBlockIds:new Set()};
  const context=vm.createContext({state,vectorCellArea:cell=>cell.area});
  vm.runInContext(source.slice(source.indexOf('function smallRegionMergeScope('),source.indexOf('function refreshMergeControls(')),context);
  assert.equal(context.smallRegionMergeScope().referenceArea,1000);
  state.selected.add(0);
  assert.equal(context.smallRegionMergeScope().referenceArea,5,'selecting a fragment selects the complete logical region');
  state.selectedBlockIds.add(4);
  assert.equal(context.smallRegionMergeScope().referenceArea,5,'block and cell selection must not count a region twice');
  state.selected.add(2);
  assert.equal(context.smallRegionMergeScope().referenceArea,12);
  assert.equal(context.smallRegionMergeScope().regions.length,2);
});

test('manual merge asks once for national and land/sea crossings and cancellation changes nothing',async()=>{
  const source=fs.readFileSync(path.join(__dirname,'..','app.js'),'utf8');
  const cells=[0,1,2].map(id=>({id,atomicCellIds:[id],domainKind:id===2?'ocean':'land'}));
  const regions=cells.map(cell=>({id:cell.id,cellIds:[cell.id]}));
  const state={generating:false,project:{cells,regions,hexWorkspace:{atoms:[{id:0}]},atomicTopology:{edges:[
    {first:0,second:1,rank:3,segments:[{a:{x:0,y:0},b:{x:1,y:0}}]},
    {first:1,second:2,rank:3},
  ]}}};
  const prompts=[];
  const context=vm.createContext({state,performance,Set,Map,
    ui:{generationProgress:{},validationText:{}},workspaceAllows:()=>true,
    geometryBackend:{mergeHexRegions(){assert.fail('cancelled merge reached Worker');}},
    buildMergeBoundaryClassifier:()=>()=>1,nextPaint:async()=>{},refreshAll(){},
    showTaskComplete(message){assert.fail(message);},confirm(message){prompts.push(message);return false;},
  });
  vm.runInContext(source.slice(source.indexOf('async function runHexMerge('),
    source.indexOf('async function mergeHexRegionIntoNeighbors(')),context);
  await context.runHexMerge({mode:'selected',regionIds:[0,1,2]},true);
  assert.equal(prompts.length,1);
  assert.match(prompts[0],/国家边界/);
  assert.match(prompts[0],/地理／海陆边界/);
  assert.equal(state.project.cells,cells);
  assert.equal(state.project.regions,regions);
  assert.equal(state.generating,false);
});
