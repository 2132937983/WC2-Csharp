"use strict";
importScripts('project-loader.js?v=1');
let serial=0;const waiting=new Map();
const emit=message=>new Promise((resolve,reject)=>{
  const id=++serial;waiting.set(id,{resolve,reject});self.postMessage({...message,id});
});
const put=(object,key,value)=>Object.defineProperty(object,key,{value,writable:true,enumerable:true,configurable:true});
self.addEventListener('message',event=>{
  const message=event.data;
  if(message.type==='ack') {
    const request=waiting.get(message.id);if(!request)return;waiting.delete(message.id);
    message.error?request.reject(Error(message.error)):request.resolve(message.document);return;
  }
  if(message.type!=='load')return;
  load(message.file).catch(error=>self.postMessage({type:'error',error:String(error?.message||error)}));
});
async function load(file) {
  let last=0;
  const progress=(phase,done,total)=>{
    if(Date.now()-last<120&&done<total)return;last=Date.now();self.postMessage({type:'progress',phase,done,total});
  };
  const records=await boardProjectLoader.scan(file,(done,total)=>progress('扫描工程结构',done,total));
  const root=records.filter(record=>record.path.length===1&&record.path[0]!=='workspace');
  const format=root.find(record=>record.path[0]==='format');
  if(!format||await boardProjectLoader.value(file,format)!=='map-board-project')throw Error('Unsupported project format');
  const workspace={},documents=new Map(),bodies=new Map();
  const live=[];
  for(const record of records) {
    const path=record.path;
    if(path[0]!=='workspace')continue;
    if(path.length===2) {
      if(path[1]==='liveInputs'||path[1]==='liveRuntime'){live.push(record);continue;}
      put(workspace,path[1],await boardProjectLoader.value(file,record));
    } else if(path.length===4&&path[1]==='documents') {
      if(!documents.has(path[2]))documents.set(path[2],{});
      if(path[3]==='data')bodies.set(path[2],record);
      else if(path[3]!=='archiveKey'&&path[3]!=='archiveError')
        put(documents.get(path[2]),path[3],await boardProjectLoader.value(file,record));
    }
  }
  workspace.documents=[];
  let currentBody=null,completed=0;
  for(const [index,metadata] of documents) {
    const body=bodies.get(index);
    if(!body||!metadata.id)continue;
    const blob=file.slice(body.start,body.end,'application/json');
    if((await blob.slice(0,16).text()).trimStart()[0]!=='{')continue;
    if(metadata.id===workspace.currentDocumentId)currentBody=blob;
    const document=await emit({type:'snapshot',document:metadata,blob});
    workspace.documents.push(document);
    progress('导入历史快照',++completed,documents.size);
  }
  await emit({type:'field',path:['workspace'],value:workspace});
  const fields=[...root,...live];
  for(let i=0;i<fields.length;i++) {
    const record=fields[i];
    // Only one live field is decoded at a time. It is released in this Worker
    // after the main thread acknowledges ownership of its clone.
    let value=await boardProjectLoader.value(file,record);
    await emit({type:'field',path:record.path,value});value=null;
    progress('读取当前工作区',i+1,fields.length);
  }
  if(currentBody) {
    const currentRecords=await boardProjectLoader.scan(currentBody);
    // Compact per-workspace exports hold the only geometry copy in their
    // snapshot. Stream its fields into the live project one at a time.
    if(workspace.compactSnapshot===true) {
      const excluded=new Set(['inputs','parameters','runtimeVectorDomainComponents','runtimeRawVoronoiCells']);
      for(const record of currentRecords.filter(r=>r.path.length===1&&!excluded.has(r.path[0])))
        await emit({type:'field',path:record.path,value:await boardProjectLoader.value(currentBody,record)});
    }
    const read=async key=>{const range=currentRecords.find(record=>record.path.length===1&&record.path[0]===key);
      return range?boardProjectLoader.value(currentBody,range):null;};
    const parameters=await read('parameters');
    if(parameters)await emit({type:'field',path:['workspace','liveParameters'],value:parameters});
    if(!live.some(record=>record.path[1]==='liveInputs')) {
      const inputs=await read('inputs');if(inputs)await emit({type:'field',path:['workspace','liveInputs'],value:inputs});
    }
    if(!live.some(record=>record.path[1]==='liveRuntime'))
      await emit({type:'field',path:['workspace','liveRuntime'],value:{
        vectorDomainComponents:await read('runtimeVectorDomainComponents')||[],rawVoronoiCells:await read('runtimeRawVoronoiCells')||[]}});
  }
  self.postMessage({type:'complete',snapshots:completed,bytes:file.size});
}
