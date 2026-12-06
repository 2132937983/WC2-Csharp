const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const source=fs.readFileSync(path.join(__dirname,'..','app.js'),'utf8');
test('block count allocation respects the total and the available fragments',()=>{
  const context=vm.createContext({});
  vm.runInContext(source.slice(source.indexOf('function allocateHexBlockCounts('),source.indexOf('async function repartitionSelectedHexBlocks(')),context);
  const blocks=[{id:0,area:500,capacity:40},{id:1,area:300,capacity:40},{id:2,area:200,capacity:1}];
  for(const total of [3,12,30,81]) {
    const output=context.allocateHexBlockCounts(blocks,total);
    assert.equal(output.reduce((sum,block)=>sum+block.count,0),total);
    assert(output.every(block=>block.count>=1&&block.count<=block.capacity));
    assert.equal(output.find(block=>block.id===2).count,1);
  }
  assert.throws(()=>context.allocateHexBlockCounts(blocks,2),/每个隔离区块至少一个/);
  assert.throws(()=>context.allocateHexBlockCounts(blocks,82),/超过/);
});
test('Hex editing stays editable until explicit submission; inset cannot run before submission',async()=>{
  let stage='hex',captures=0,snapshots=0;
  const context=vm.createContext({state:{generating:false,project:{regions:[{id:1}]},selected:new Set(),selectedBlockIds:new Set()},
    workspaceAllows:value=>value===stage,snapshot(){snapshots++;},rebuildHexInsetCandidatesFromAtoms(){},
    setWorkspaceStage:value=>{stage=value;},captureWorkspaceDocument:value=>{assert.equal(value,'merged');captures++;},
    setMode(){},refreshAll(){},ui:{},});
  vm.runInContext(source.slice(source.indexOf('function submitHexEdits('),source.indexOf('async function splitSelectedRegion(')),context);
  const start=source.indexOf('async function insetResampledOuterPoints(');
  const end=source.indexOf('\nasync function ',start+1);
  vm.runInContext(source.slice(start,end),context);
  await context.insetResampledOuterPoints();
  assert.equal(stage,'hex');assert.equal(snapshots,0);
  context.submitHexEdits();
  assert.equal(stage,'merged');assert.equal(captures,1);assert.equal(snapshots,1);
  context.submitHexEdits();assert.equal(captures,1,'submission is not repeatable in the next stage');
});

test('legacy merged files migrate into the editable stage rather than bypassing submission',()=>{
  const stages=['base','hex','merged','inset','smoothed'];
  const project={workspace:{version:2,stage:'merged',currentDocumentId:'old',
    documents:[{id:'old',stage:'merged',name:'MERGED 工作区 1',data:{}}],stageSources:{merged:'old'}}};
  const context=vm.createContext({WORKSPACE_STAGES:stages,WORKSPACE_LABELS:{hex:'区块修饰'},inferWorkspaceStage:()=> 'hex'});
  vm.runInContext(source.slice(source.indexOf('function ensureWorkspace('),source.indexOf('function workspaceStage(')),context);
  const workspace=context.ensureWorkspace(project);
  assert.equal(workspace.stage,'hex');assert.equal(workspace.documents[0].stage,'hex');
  assert.equal(workspace.version,3);assert.equal(workspace.stageSources.hex,'old');
  workspace.stage='merged';context.ensureWorkspace(project);
  assert.equal(project.workspace.stage,'merged','new submitted stages must not be migrated again');
});

test('a failure rebuilding isolation blocks restores the original editing data',async()=>{
  const cells=[{id:1}],regions=[{id:1,cellIds:[1]}],hexWorkspace={atoms:[],grid:{}},atomicTopology={edges:[]};
  const state={generating:false,project:{cells,regions,hexWorkspace,atomicTopology},selected:new Set([1]),selectedBlockIds:new Set([0])};
  const context=vm.createContext({state,workspaceAllows:()=>true,
    ui:{generationProgress:{},validationText:{}},refreshMergeControls(){},snapshot(){},refreshAll(){},hashText:()=>1,
    geometryBackend:{partitionHexRegions:async()=>({cells:[{id:2}],regions:[{id:2}],atoms:[],edges:[],actualCount:2})},
    rebuildIsolationBlocksFromRegions:async()=>{state.project.vectorBlocks=[{id:99}];throw Error('test failure');},
    showTaskComplete(message){assert.match(message,/test failure/);},
  });
  vm.runInContext(source.slice(source.indexOf('async function runHexPartition('),source.indexOf('function allocateHexBlockCounts(')),context);
  await context.runHexPartition({plans:[{regionIds:[1],count:2}]});
  assert.equal(state.project.cells,cells);assert.equal(state.project.regions,regions);
  assert.equal(state.project.hexWorkspace,hexWorkspace);assert.equal(state.project.atomicTopology,atomicTopology);
  assert.equal(state.project.vectorBlocks,undefined);
  assert.equal(state.generating,false);
});
