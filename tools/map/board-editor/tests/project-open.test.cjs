const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {Worker:Thread}=require('node:worker_threads');
const base=path.join(__dirname,'..');
function setup(t,storageOverride={}) {
  const threads=[],blobs=new Map();
  class Worker {
    constructor(name) {
      this.thread=new Thread(`
        const {parentPort,workerData}=require('node:worker_threads');
        const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
        const parse=JSON.parse;JSON.parse=function(text){if(text.includes('__HISTORY_PAYLOAD__'))throw Error('historical body was parsed');return parse(text);};
        global.self={postMessage:message=>parentPort.postMessage(message),
          addEventListener:(type,listener)=>parentPort.on(type,data=>listener({data}))};
        global.importScripts=name=>vm.runInThisContext(fs.readFileSync(path.join(workerData.base,name.split('?')[0]),'utf8'));
        vm.runInThisContext(fs.readFileSync(path.join(workerData.base,workerData.name.split('?')[0]),'utf8'));
      `,{eval:true,workerData:{name,base}});threads.push(this.thread);
    }
    postMessage(message){this.thread.postMessage(message);}
    addEventListener(type,listener){this.thread.on(type,data=>listener({data}));}
    terminate(){this.thread.terminate();}
  }
  t.after(async()=>{await Promise.all(threads.map(thread=>thread.terminate()));});
  const ctx=vm.createContext({Worker,Blob,TextDecoder,structuredClone,DOMException,console:{warn(){}}});
  for(const file of ['project-save.js','editor-history.js','project-open.js'])vm.runInContext(fs.readFileSync(path.join(base,file),'utf8'),ctx);
  const storage={put:async(key,blob)=>blobs.set(key,blob),get:async key=>blobs.get(key),
    remove:async keys=>keys.forEach(key=>blobs.delete(key)),...storageOverride};
  const archive=ctx.boardEditorHistory.createArchive(storage,ctx.boardProjectSaver.jsonChunks);
  return {archive,blobs,load:(file,options={})=>ctx.boardProjectOpener.load(file,{archive,...options})};
}
function fixture() {
  return {format:'map-board-project',version:4,cells:[{id:7}],regions:[{id:9,cellIds:[7]}],
    hexWorkspace:{atoms:[{id:0,currentCellId:7}]},workspace:{stage:'smoothed',currentDocumentId:'current',documents:[
      {id:'old',stage:'hex',data:{mustStayEncoded:'__HISTORY_PAYLOAD__',cells:[{id:1}]}},
      {id:'current',stage:'smoothed',parentId:'old',data:{mustStayEncoded:'__HISTORY_PAYLOAD__',
        parameters:{smoothingOversample:'64'},inputs:{background:'test.svg'},runtimeVectorDomainComponents:[{id:8}]}}]}};
}
test('Worker imports current data while historical snapshots stay encoded and portable',async t=>{
  const {archive,blobs,load}=setup(t),source=fixture(),phases=[];
  const project=await load(new Blob([JSON.stringify(source)]),{progress:message=>phases.push(message.phase)});
  assert.equal(project.cells[0].id,7);assert.equal(project.hexWorkspace.atoms.length,1);
  assert.equal(blobs.size,2);assert(project.workspace.documents.every(document=>document.archiveKey&&!document.data));
  assert.equal(project.workspace.liveInputs.background,'test.svg');
  assert.equal(project.workspace.liveRuntime.vectorDomainComponents[0].id,8);
  assert.equal(project.workspace.liveParameters.smoothingOversample,'64');
  assert.equal((await archive.read(project.workspace.documents[0])).mustStayEncoded,'__HISTORY_PAYLOAD__');
  const chunks=[];for await(const chunk of archive.projectChunks(project))chunks.push(chunk);
  const saved=JSON.parse(chunks.join(''));assert.equal(saved.workspace.documents[1].data.mustStayEncoded,'__HISTORY_PAYLOAD__');
  assert(phases.includes('扫描工程结构'));
});
test('read failure removes imported archive records instead of leaving partial history',async t=>{
  const {load,blobs}=setup(t),text=JSON.stringify(fixture()).replace('"cells":[{"id":7}]','"cells":INVALID');
  await assert.rejects(load(new Blob([text])));
  assert.equal(blobs.size,0);
});
test('cancelling an in-flight archive write cleans it up after it finishes',async t=>{
  let entered,release;const starting=new Promise(resolve=>{entered=resolve;}),finishing=new Promise(resolve=>{release=resolve;});
  const {load,blobs}=setup(t,{put:async(key,blob)=>{entered();await finishing;blobs.set(key,blob);}});
  const controller=new AbortController(),loading=load(new Blob([JSON.stringify(fixture())]),{signal:controller.signal});
  await starting;controller.abort();release();
  await assert.rejects(loading,error=>error.name==='AbortError');assert.equal(blobs.size,0);
});
test('compact workspace export restores geometry, independent tables, runtime inputs and parameters',async t=>{
  const {load,blobs}=setup(t);
  const data={source:{width:10,height:20},cells:[{id:1}],regions:[{id:20,cellIds:[1]}],
    regionTypes:{format:'wc2-region-types',entries:[{sourceRegionId:20,type:'port'}]},
    regionEconomy:{format:'wc2-region-economy',entries:[{sourceRegionId:20,baseTax:3,baseIndustry:9}]},
    inputs:{background:'base.svg'},parameters:{smoothingCornerInset:'55'},runtimeVectorDomainComponents:[{id:0}]};
  const file={format:'map-board-project',version:4,name:'compact',workspace:{version:3,compactSnapshot:true,
    stage:'region-attributes',currentDocumentId:'only',documents:[{id:'only',stage:'region-attributes',data}]}};
  const restored=await load(new Blob([JSON.stringify(file)]));
  assert.equal(restored.cells[0].id,1);assert.equal(restored.regions[0].id,20);
  assert.equal(restored.regionTypes.entries[0].type,'port');assert.equal(restored.regionEconomy.entries[0].baseIndustry,9);
  assert.equal(restored.workspace.liveInputs.background,'base.svg');
  assert.equal(restored.workspace.liveParameters.smoothingCornerInset,'55');
  assert.equal(blobs.size,1);
});
