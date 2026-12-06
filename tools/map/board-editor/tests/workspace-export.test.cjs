const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const code=fs.readFileSync(path.join(__dirname,'..','workspace-export.js'),'utf8');
test('unified export writes one latest compact snapshot per workspace and captures current unsaved edits',async()=>{
  const files=new Map(),events=[];
  const docs=[{id:'old',stage:'hex',name:'old',data:{cells:[1]}},{id:'new',stage:'hex',name:'new',data:{cells:[2]}},
    {id:'link',stage:'links',name:'links',data:{regionLinks:{topologyId:'t'}}}];
  const directory={getDirectoryHandle:async()=>directory,getFileHandle:async name=>({createWritable:async()=>({
    write:async blob=>files.set(name,blob),close:async()=>{},abort:async()=>{}})})};
  const state={project:{name:'fixture'},generating:false};
  const context=vm.createContext({Blob,document:{},addEventListener(){},showDirectoryPicker:async()=>directory,state,
    ui:{generationProgress:{},validationText:{}},ensureWorkspace:()=>({stage:'hex',documents:docs}),workspaceDocumentId:()=> 'live',
    WORKSPACE_LABELS:{hex:'Hex',links:'Links'},captureWorkspaceData:()=>({source:{width:10},cells:[3],inputs:{},parameters:{}}),
    nextPaint:async()=>{},refreshAll(){},showTaskComplete:(message)=>events.push(message),exportPackageId:()=> 'fixture',
    boardWorkspaceArchive:{archive:d=>{d.archiveKey='temp';},blob:async d=>new Blob([JSON.stringify(d.data)]),discard:async()=>{}},
  });
  vm.runInContext(code,context);await context.boardWorkspaceExport.exportAll();
  const index=JSON.parse(await files.get('workspace.index.json').text());
  assert.equal(index.workspaces.length,2);assert.equal(files.size,3);
  const hex=JSON.parse(await files.get('fixture.hex.board.json').text());
  assert.equal(hex.format,'map-board-project');assert.equal(hex.workspace.compactSnapshot,true);
  assert.equal(hex.workspace.documents.length,1);assert.deepEqual(hex.workspace.documents[0].data.cells,[3]);
  assert.equal(hex.cells,undefined);assert.equal(docs.length,3);assert.equal(state.generating,false);
  assert.match(events[0],/2/);
});
test('placement workspace export keeps the latest unsaved points in both standalone project and independent resource',async()=>{
  const files=new Map(),points={format:'wc2-region-presentation',entries:[{areaId:0,army:[2,3],marker:[1,1]}]},docs=[];
  const directory={getDirectoryHandle:async()=>directory,getFileHandle:async name=>({createWritable:async()=>({write:async blob=>files.set(name,blob),close:async()=>{},abort:async()=>{}})})};
  const context=vm.createContext({Blob,document:{},addEventListener(){},showDirectoryPicker:async()=>directory,
    state:{project:{name:'fixture',regionPresentation:points},generating:false},ui:{generationProgress:{},validationText:{}},
    ensureWorkspace:()=>({stage:'presentation',documents:docs}),workspaceDocumentId:()=> 'live',WORKSPACE_LABELS:{presentation:'Placement'},
    captureWorkspaceData:()=>({cells:[1],regionPresentation:points}),nextPaint:async()=>{},refreshAll(){},showTaskComplete(){},exportPackageId:()=> 'fixture',
    boardWorkspaceArchive:{archive:d=>{d.archiveKey='temp';},blob:async d=>new Blob([JSON.stringify(d.data)]),discard:async()=>{}}});
  vm.runInContext(code,context);await context.boardWorkspaceExport.exportAll();
  const index=JSON.parse(await files.get('workspace.index.json').text()),resource=index.workspaces[0].resources.presentation;
  assert.equal(resource,'fixture.region-presentation.json');
  assert.deepEqual(JSON.parse(await files.get(resource).text()),points);
  const project=JSON.parse(await files.get('fixture.presentation.board.json').text());
  assert.deepEqual(project.workspace.documents[0].data.regionPresentation,points);
});
