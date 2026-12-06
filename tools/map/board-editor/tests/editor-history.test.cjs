const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {Worker:Thread}=require('node:worker_threads');
const context=vm.createContext({structuredClone,Blob,TextDecoder,console:{warn(){}}});
for(const file of ['project-save.js','editor-history.js'])vm.runInContext(fs.readFileSync(path.join(__dirname,'..',file),'utf8'),context);
const {cloneEditable,estimateEditableBytes,pushUndo,createArchive}=context.boardEditorHistory;
const encode=context.boardProjectSaver.jsonChunks;
function cacheStore() {
  const blobs=new Map();
  return {blobs,put:async(key,blob)=>blobs.set(key,blob),get:async key=>blobs.get(key),
    remove:async keys=>keys.forEach(key=>blobs.delete(key)),clear:async()=>blobs.clear(),
    list:async()=>[...blobs].map(([key,blob])=>({key,bytes:blob.size}))};
}
test('cache cleanup counts orphan bytes and keeps current and undo snapshot references',async()=>{
  const storage=cacheStore(),archive=createArchive(storage,encode);
  const documents=['current','undo','orphan'].map(id=>({id,data:{value:id}}));
  documents.forEach(document=>archive.archive(document));
  const references=documents.slice(0,2),stats=await archive.stats(references);
  assert.equal(stats.count,3);assert.equal(stats.unusedCount,1);assert(stats.unusedBytes>0);
  const cleaned=await archive.cleanup(references);
  assert.equal(cleaned.count,1);assert.equal(storage.blobs.size,2);
  assert.equal((await archive.read(documents[0])).value,'current');
  assert.equal((await archive.read(documents[1])).value,'undo');
});
test('clearing all disk history keeps one exportable immutable snapshot only in memory',async()=>{
  const storage=cacheStore(),archive=createArchive(storage,encode);
  const old={id:'old',data:{value:'old'}};archive.archive(old);
  const live={value:'current'},current={id:'current',stage:'hex',data:live};
  await archive.clearKeeping(current);live.value='modified';
  assert.equal(storage.blobs.size,0);
  assert.equal((await archive.read(current)).value,'current');
  assert.equal(current.data,undefined);
  archive.archive(current);assert.equal(storage.blobs.size,0,'refresh repopulated disk history');
  const stats=await archive.stats([current]);assert.equal(stats.count,0);assert(stats.memoryBytes>0);
  const chunks=[];for await(const chunk of archive.projectChunks({workspace:{documents:[current]}}))chunks.push(chunk);
  assert.equal(JSON.parse(chunks.join('')).workspace.documents[0].data.value,'current');
});
test('failed cache deletion does not discard the retained current snapshot',async()=>{
  const storage=cacheStore(),archive=createArchive(storage,encode);
  const current={id:'current',data:{value:1}};archive.archive(current);await archive.read(current);
  storage.clear=async()=>{throw Error('storage unavailable');};
  await assert.rejects(archive.clearKeeping({id:'new',data:{value:2}}),/storage unavailable/);
  assert.equal((await archive.read(current)).value,1);
});
test('cache UI clears the latest workspace metadata while retaining live cells',async()=>{
  const storage=cacheStore(),archive=createArchive(storage,encode);
  const old={id:'old',stage:'hex',data:{value:1}};archive.archive(old);
  const cells=[{id:7}],state={generating:false,history:[],future:[],project:{cells,
    workspace:{stage:'hex',currentDocumentId:'old',documents:[old],stageSources:{hex:'old'}}}};
  const ctx=vm.createContext({state,confirm:()=>true,boardWorkspaceArchive:archive,
    WORKSPACE_STAGES:['base','hex','merged','inset','smoothed'],WORKSPACE_LABELS:{hex:'Hex'},
    workspaceDocumentId:()=> 'retained',captureWorkspaceData:()=>({cells}),
    ensureWorkspace:()=>state.project.workspace={...state.project.workspace,documents:[...state.project.workspace.documents]},
    refreshWorkspaceDocuments(){state.project.workspace={...state.project.workspace};},refreshAll(){},
    ui:{validationText:{},workspaceCacheUsage:{}}});
  const app=fs.readFileSync(path.join(__dirname,'..','app.js'),'utf8');
  vm.runInContext(app.slice(app.indexOf('function workspaceArchiveReferences('),app.indexOf('function refreshWorkspaceDocuments(')),ctx);
  await ctx.manageWorkspaceCache('clear');
  assert.equal(state.project.cells,cells);assert.equal(state.project.workspace.documents.length,1);
  assert.equal(state.project.workspace.currentDocumentId,'retained');assert.equal(storage.blobs.size,0);
  assert.equal((await archive.read(state.project.workspace.documents[0])).cells[0].id,7);
});
test('discard waits for in-flight encoding and removes all referenced snapshot revisions',async()=>{
  const blobs=new Map();let finish;
  const archive=createArchive({put:async(key,blob)=>blobs.set(key,blob),get:async key=>blobs.get(key),
    remove:async keys=>keys.forEach(key=>blobs.delete(key))},encode,
    ()=>new Promise(resolve=>{finish=resolve;}));
  const document={id:'discard',data:{value:1}};
  archive.archive(document);
  const discarding=archive.discard([document,document]);
  finish(new Blob(['{"value":1}']));
  await discarding;
  assert.equal(blobs.size,0);
  await assert.rejects(archive.read(document),/快照不存在/);
});

test('discard releases failed-write fallback blobs too',async()=>{
  const archive=createArchive({put:async()=>{throw Error('quota');},get:async()=>undefined,remove:async()=>{}},encode);
  const document={id:'fallback-discard',data:{value:1}};archive.archive(document);
  assert.equal((await archive.read(document)).value,1);
  await archive.discard([document]);
  await assert.rejects(archive.read(document),/快照不存在/);
});

test('discard preserves current geometry and descendants while removing undo references',async()=>{
  const root={id:'base',stage:'base'},old={id:'old',stage:'hex',parentId:'base',name:'old'},
    current={id:'current',stage:'inset',parentId:'old'};
  const cells=[{id:1}],workspace={documents:[root,old,current],currentDocumentId:'current',
    stageSources:{base:'base',hex:'old',inset:'current'}};
  const state={generating:false,project:{cells,workspace},history:[{project:{workspace:{documents:[old]}}}],future:[]};
  let discarded=[];
  const ctx=vm.createContext({state,ensureWorkspace:()=>state.project.workspace,confirm:()=>true,
    boardWorkspaceArchive:{discard:async documents=>{discarded=documents;}},
    refreshAll(){},refreshWorkspaceDocuments(){state.project.workspace={...state.project.workspace};},ui:{validationText:{}}});
  const app=fs.readFileSync(path.join(__dirname,'..','app.js'),'utf8');
  vm.runInContext(app.slice(app.indexOf('async function discardWorkspaceDocument('),app.indexOf('function refreshWorkspaceDocuments(')),ctx);
  await ctx.discardWorkspaceDocument('current');assert.equal(discarded.length,0);
  await ctx.discardWorkspaceDocument('old');
  assert.equal(state.project.workspace.documents.length,2);assert.equal(current.parentId,'base');
  assert.equal(state.project.workspace.stageSources.hex,null);assert.equal(state.history.length,0);
  assert.equal(state.project.workspace.currentDocumentId,'current');assert.equal(state.project.cells,cells);
  assert.equal(discarded.length,2);assert.equal(state.generating,false);
});

function store() {const blobs=new Map();return {put:async(key,blob)=>{blobs.set(key,blob);},get:async key=>blobs.get(key)};}
test('undo clones live geometry but shares immutable snapshot bodies, with a bounded cache',()=>{
  const payload={cells:Array.from({length:20000},(_,id)=>({id}))};
  const project={cells:[{id:1,x:2}],workspace:{stage:'hex',documents:[{id:'a',data:payload}],stageSources:{hex:'a'}}};
  const copied=cloneEditable(project);
  assert.notEqual(copied.cells,project.cells);assert.equal(copied.workspace.documents[0].data,payload);
  project.cells[0].x=99;project.workspace.documents[0].name='new';
  assert.equal(copied.cells[0].x,2);assert.equal(copied.workspace.documents[0].name,undefined);
  assert(estimateEditableBytes(project)<4096,'archived data was included in every undo entry');
  const state={project,history:[],future:[]};
  for(let i=0;i<40;i++)pushUndo(state,state.history,project,4096);
  assert(state.history.length<=12);
  assert(state.history.reduce((sum,entry)=>sum+entry.bytes,0)<=4096);
});
test('archiving captures immutable data and releases the expanded snapshot immediately',async()=>{
  const storage=store(),archive=createArchive(storage,encode);
  const live={cells:[{id:1,label:'海洋'}]},document={id:'one',data:live};
  archive.archive(document);
  assert.equal(document.data,undefined);assert(document.archiveKey);
  live.cells[0].label='陆地';
  assert.equal((await archive.read(document)).cells[0].label,'海洋');
  const reloaded=createArchive(storage,encode);
  assert.equal((await reloaded.read(document)).cells[0].label,'海洋');
});
test('replacing a snapshot payload does not overwrite the revision referenced by undo',async()=>{
  const archive=createArchive(store(),encode),document={id:'base',data:{value:1}};
  archive.archive(document);const previous={...document};
  document.data={value:2};archive.archive(document);
  assert.notEqual(document.archiveKey,previous.archiveKey);
  assert.equal((await archive.read(previous)).value,1);assert.equal((await archive.read(document)).value,2);
});
test('a failed database write keeps a recoverable blob and exports complete JSON',async()=>{
  const archive=createArchive({put:async()=>{throw Error('quota');},get:async()=>undefined},encode);
  const document={id:'fallback',stage:'hex',data:{cells:[{id:8}]}};archive.archive(document);
  assert.equal((await archive.read(document)).cells[0].id,8);assert.match(document.archiveError,/quota/);
  const chunks=[];for await(const chunk of archive.projectChunks({workspace:{documents:[document]}}))chunks.push(chunk);
  const saved=JSON.parse(chunks.join(''));
  assert.equal(saved.workspace.documents[0].data.cells[0].id,8);
  assert.equal(saved.workspace.documents[0].archiveKey,undefined);
});
test('streaming a saved project includes all archived snapshots without loading their objects',async()=>{
  const archive=createArchive(store(),encode);
  const documents=[1,2,3].map(id=>({id:String(id),data:{label:'岛屿'.repeat(40000),cells:[{id}]}}));
  documents.forEach(document=>archive.archive(document));
  const project={cells:[{id:9}],workspace:{stage:'hex',documents}};
  const chunks=[];for await(const chunk of archive.projectChunks(project))chunks.push(chunk);
  const saved=JSON.parse(chunks.join(''));
  assert.deepEqual(saved.cells,[{id:9}]);assert.equal(saved.workspace.documents.length,3);
  for(let i=0;i<3;i++)assert.equal(saved.workspace.documents[i].data.cells[0].id,i+1);
  assert(documents.every(document=>!document.data));
});

test('switching to an archived workspace loads one snapshot and preserves its immutable stored body',async()=>{
  const archive=createArchive(store(),encode),document={id:'archived',stage:'hex',data:{
    cells:[{id:2,x:5}],regions:[{id:2,cellIds:[2]}],parameters:{},runtimeVectorDomainComponents:[{id:7}],inputs:{}}};
  archive.archive(document);
  const state={generating:false,project:{cells:[{id:1}],workspace:{documents:[document],stageSources:{}}},
    selected:new Set(),selectedBlockIds:new Set(),selectedAuxiliaryPathIds:new Set()};
  const app=fs.readFileSync(path.join(__dirname,'..','app.js'),'utf8');
  const ctx=vm.createContext({state,structuredClone,boardWorkspaceArchive:archive,WORKSPACE_DOCUMENT_FIELDS:['cells','regions'],
    WORKSPACE_PARAMETER_IDS:[],ui:{validationText:{}},ensureWorkspace:()=>state.project.workspace,
    prepareWorkspaceInputs:async(inputs,clone)=>{assert.equal(clone,false);return inputs;},snapshot(){},installWorkspaceInputs(){},
    refreshAll(){},focusWorkArea(){}});
  vm.runInContext(app.slice(app.indexOf('async function switchWorkspaceDocument('),app.indexOf('function workspaceDocumentLabel(')),ctx);
  await ctx.switchWorkspaceDocument(document.id);
  assert.equal(state.project.cells[0].id,2);assert.equal(state.vectorDomainComponents[0].id,7);
  state.project.cells[0].x=99;
  assert.equal((await archive.read(document)).cells[0].x,5);
});

test('history encoding runs in a Worker and snapshots the data before later edits',async t=>{
  const threads=[];let sourceTransfers=0;
  class Worker {
    constructor(name) {
      this.thread=new Thread(`
        const {parentPort,workerData}=require('node:worker_threads');
        const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
        global.self={postMessage:data=>parentPort.postMessage(data),
          addEventListener:(type,listener)=>parentPort.on(type,data=>listener({data}))};
        global.importScripts=name=>vm.runInThisContext(fs.readFileSync(path.join(workerData.base,name.split('?')[0]),'utf8'));
        vm.runInThisContext(fs.readFileSync(path.join(workerData.base,workerData.name.split('?')[0]),'utf8'));
      `,{eval:true,workerData:{base:path.join(__dirname,'..'),name}});
      threads.push(this.thread);
    }
    addEventListener(type,callback){this.thread.on(type,data=>type==='message'?callback({data}):callback(data));}
    postMessage(data){if(data.sources)sourceTransfers++;this.thread.postMessage(data);}
    terminate(){return this.thread.terminate();}
  }
  t.after(()=>Promise.all(threads.map(thread=>thread.terminate())));
  const ctx=vm.createContext({structuredClone,Blob,TextDecoder,Worker,console});
  vm.runInContext(fs.readFileSync(path.join(__dirname,'..','editor-history.js'),'utf8'),ctx);
  const archive=ctx.boardEditorHistory.createArchive(store(),()=>{throw Error('main-thread encoding');},ctx.boardEditorHistory.workerEncoder());
  const sources={domainPolygons:[{id:'domain',points:[[1,2],[3,4]]}],isolationPaths:[],
    guidePaths:[['river',[[1,2],[3,4]]]],guideConstraintPolygons:[],unifiedConstraintPolygons:[]};
  const data={cells:Array.from({length:25600},(_,id)=>({id,x:id/3,label:'海洋'})),inputs:{...sources,activeConstraintGuideId:'river'}};
  const document={id:'worker-snapshot',data};archive.archive(document);
  data.cells[0].label='陆地';
  const snapshot=await archive.read(document);
  assert.equal(snapshot.cells[0].label,'海洋');assert.equal(snapshot.cells.length,25600);
  assert.equal(document.data,undefined);assert.equal(document.archiveError,undefined);
  const next={id:'second-frame',data:{cells:[{id:9}],inputs:{...sources,guidePaths:[...sources.guidePaths],activeConstraintGuideId:'national'}}};
  archive.archive(next);
  const nextSnapshot=await archive.read(next);
  assert.equal(nextSnapshot.inputs.domainPolygons[0].id,'domain');
  assert.equal(snapshot.inputs.activeConstraintGuideId,'river');
  assert.equal(nextSnapshot.inputs.activeConstraintGuideId,'national');
  assert.equal(sourceTransfers,1,'unchanged world/source geometry was cloned into the Worker again');
});

test('an asynchronous encoder error retains a readable and exportable snapshot',async()=>{
  const archive=createArchive(store(),encode,data=>{
    const error=Error('encoding failed');error.snapshot=structuredClone(data);return Promise.reject(error);
  });
  const document={id:'encoder-failure',data:{cells:[{id:7}]}};archive.archive(document);
  const restored=await archive.read(document);assert.equal(restored.cells[0].id,7);
  const chunks=[];for await(const chunk of archive.projectChunks({workspace:{documents:[document]}}))chunks.push(chunk);
  assert.equal(JSON.parse(chunks.join('')).workspace.documents[0].data.cells[0].id,7);
});
