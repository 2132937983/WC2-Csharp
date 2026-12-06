"use strict";

(() => {
  function cloneEditable(project) {
    const {workspace,...live}=project;
    const copy=structuredClone(live);
    if(workspace)copy.workspace={...workspace,stageSources:{...workspace.stageSources},
      // Snapshot payloads are immutable; copy their metadata, not their bodies.
      documents:(workspace.documents||[]).map(document=>({...document}))};
    return copy;
  }
  function estimateEditableBytes(project) {
    if(project.hexWorkspace?.atoms?.length) {
      // Native Hex data has a known structure. Avoid walking every numeric
      // property on the UI thread just to estimate an undo budget.
      const atoms=project.hexWorkspace.atoms,edges=project.atomicTopology?.edges||project.hexWorkspace.edges||[];
      let points=0;
      for(const cell of project.cells||[])for(const polygon of cell.polygons||[])for(const ring of polygon)points+=ring.length;
      for(const atom of atoms)if(atom.geometry)for(const ring of atom.geometry)points+=ring.length;
      for(const component of project.undoVectorDomains||[])for(const ring of component.polygon||[])points+=ring.length;
      return atoms.length*640+edges.length*384+points*112+(project.cells?.length||0)*512+
        (project.workspace?.documents?.length||0)*512;
    }
    const {workspace,...live}=project,seen=new Set(),stack=[live];let bytes=0;
    while(stack.length) {
      const item=stack.pop();
      if(typeof item==='string'){bytes+=item.length*2;continue;}
      if(!item||typeof item!=='object'){bytes+=8;continue;}
      if(seen.has(item))continue;seen.add(item);
      if(ArrayBuffer.isView(item)){bytes+=item.byteLength;continue;}
      bytes+=Array.isArray(item)?32:64;
      for(const key of Object.keys(item)){bytes+=key.length*2+8;stack.push(item[key]);}
    }
    return bytes+(workspace?.documents?.length||0)*512;
  }
  function pushUndo(state,list,project=state.project,budget=128*1048576) {
    const bytes=estimateEditableBytes({...project,undoVectorDomains:state.vectorDomainComponents||[]});
    if(bytes>budget){state.history.length=0;state.future.length=0;return false;}
    list.push({project:cloneEditable(project),vectorDomainComponents:structuredClone(state.vectorDomainComponents||[]),bytes});
    let total=[...state.history,...state.future].reduce((sum,entry)=>sum+(entry.bytes||0),0);
    while(total>budget||state.history.length+state.future.length>12) {
      const discard=state.history.length>1?state.history:state.future.length>1?state.future:
        list===state.history?state.future:state.history;
      if(!discard.length)break;
      total-=discard.shift().bytes||0;
    }
    return true;
  }
  function indexedStorage(indexedDB) {
    let opening;
    const open=()=>opening??=new Promise((resolve,reject)=>{
      const request=indexedDB.open('wc2-board-workspaces',1);
      request.onupgradeneeded=()=>request.result.createObjectStore('snapshots');
      request.onsuccess=()=>resolve(request.result);
      request.onerror=()=>reject(request.error);
      request.onblocked=()=>reject(Error('本地历史数据库被其他窗口占用'));
    });
    return {
      async put(key,blob) {
        const db=await open();
        await new Promise((resolve,reject)=>{
          const tx=db.transaction('snapshots','readwrite');tx.objectStore('snapshots').put(blob,key);
          tx.oncomplete=resolve;tx.onerror=tx.onabort=()=>reject(tx.error||Error('本地历史写入失败'));
        });
      },
      async get(key) {
        const db=await open();
        return new Promise((resolve,reject)=>{
          const request=db.transaction('snapshots','readonly').objectStore('snapshots').get(key);
          request.onsuccess=()=>resolve(request.result);request.onerror=()=>reject(request.error);
        });
      },
      async remove(keys) {
        const db=await open();
        await new Promise((resolve,reject)=>{
          const tx=db.transaction('snapshots','readwrite');
          for(const key of keys)tx.objectStore('snapshots').delete(key);
          tx.oncomplete=resolve;tx.onerror=tx.onabort=()=>reject(tx.error||Error('本地历史删除失败'));
        });
      },
      async list() {
        const db=await open();
        return new Promise((resolve,reject)=>{
          const entries=[],tx=db.transaction('snapshots','readonly');
          const request=tx.objectStore('snapshots').openCursor();
          request.onsuccess=()=>{const cursor=request.result;if(!cursor)return;
            entries.push({key:cursor.key,bytes:cursor.value?.size||0});cursor.continue();};
          tx.oncomplete=()=>resolve(entries);tx.onerror=tx.onabort=()=>reject(tx.error||Error('缓存统计失败'));
        });
      },
      async clear() {
        const db=await open();
        await new Promise((resolve,reject)=>{
          const tx=db.transaction('snapshots','readwrite');tx.objectStore('snapshots').clear();
          tx.oncomplete=resolve;tx.onerror=tx.onabort=()=>reject(tx.error||Error('缓存清空失败'));
        });
      },
    };
  }
  function createArchive(storage,encode,encodeAsync=null) {
    const pending=new Map(),fallback=new Map();let revision=0;
    const archive={
      async adopt(document,blob) {
        // Import an already-encoded snapshot without parsing or cloning it.
        const key=`${document.id}:${Date.now()}:${++revision}`;
        document.archiveKey=key;delete document.data;delete document.archiveError;
        const task=storage.put(key,blob).catch(error=>{fallback.set(key,blob);document.archiveError=String(error?.message||error);});
        pending.set(key,task);
        try {await task;}finally{pending.delete(key);}
        return document;
      },
      archive(document) {
        if(!document.data||document.archiveError)return;
        const original=document.data;
        // Worker.postMessage copies synchronously, before live data can change;
        // the expensive JSON token walk and Blob construction happen off-thread.
        let encoding;
        try {encoding=encodeAsync?encodeAsync(original):Promise.resolve(new Blob([...encode(original)],{type:'application/json'}));}
        catch(error){document.archiveError=String(error?.message||error);return;}
        const key=`${document.id}:${Date.now()}:${++revision}`;
        document.archiveKey=key;delete document.data;delete document.archiveError;
        let encoded;
        const task=encoding.then(blob=>{encoded=blob;return storage.put(key,blob);}).catch(error=>{
          if(encoded)fallback.set(key,encoded);
          else document.data=error.snapshot||structuredClone(original);
          document.archiveError=String(error?.message||error);
          console.warn('Workspace history remains in memory; save the project.',error);
        }).finally(()=>pending.delete(key));
        pending.set(key,task);
      },
      async blob(document) {
        await pending.get(document.archiveKey);
        if(document.data)return new Blob([...encode(document.data)],{type:'application/json'});
        const blob=fallback.get(document.archiveKey)||await storage.get(document.archiveKey);
        if(!blob)throw Error('本地历史快照不存在，请从已保存工程恢复');
        return blob;
      },
      async read(document) {
        return document.data||JSON.parse(await (await archive.blob(document)).text());
      },
      async discard(documents) {
        const keys=new Set(documents.map(document=>document.archiveKey).filter(Boolean));
        // An encoder/write already in flight must finish before deletion;
        // otherwise its late completion would recreate the discarded snapshot.
        if(!keys.size)return;
        await Promise.all([...keys].map(key=>pending.get(key)));
        await storage.remove([...keys]);
        for(const key of keys)fallback.delete(key);
      },
      async stats(documents) {
        await Promise.all([...pending.values()]);
        const references=new Set(documents.map(document=>document.archiveKey).filter(Boolean));
        const entries=await storage.list(),unused=entries.filter(entry=>!references.has(entry.key));
        return {count:entries.length,bytes:entries.reduce((sum,entry)=>sum+entry.bytes,0),
          unusedCount:unused.length,unusedBytes:unused.reduce((sum,entry)=>sum+entry.bytes,0),
          memoryBytes:[...fallback.values()].reduce((sum,blob)=>sum+blob.size,0)};
      },
      async cleanup(documents) {
        await Promise.all([...pending.values()]);
        const references=new Set(documents.map(document=>document.archiveKey).filter(Boolean));
        const entries=await storage.list(),unused=entries.filter(entry=>!references.has(entry.key));
        await storage.remove(unused.map(entry=>entry.key));
        for(const key of fallback.keys())if(!references.has(key))fallback.delete(key);
        return {count:unused.length,bytes:unused.reduce((sum,entry)=>sum+entry.bytes,0)};
      },
      async clearKeeping(document) {
        // Prepare the sole retained snapshot in memory BEFORE deleting anything.
        // It can still be switched to/exported, without repopulating IndexedDB.
        const blob=encodeAsync?await encodeAsync(document.data):new Blob([...encode(document.data)],{type:'application/json'});
        await Promise.all([...pending.values()]);
        await storage.clear();
        fallback.clear();
        document.archiveKey=`${document.id}:memory:${++revision}`;
        fallback.set(document.archiveKey,blob);delete document.data;
      },
      async *projectChunks(project) {
        // Export one archived blob at a time. The saved JSON remains portable,
        // with complete snapshot data rather than machine-local database keys.
        yield '{';let first=true;
        for(const [key,value] of Object.entries(project)) {
          if(value===undefined)continue;
          if(!first)yield ',';first=false;yield JSON.stringify(key)+':';
          if(key!=='workspace'||!value){yield* encode(value);continue;}
          yield '{';let fieldFirst=true;
          for(const [field,item] of Object.entries(value)) {
            if(item===undefined||field==='documents')continue;
            if(!fieldFirst)yield ',';fieldFirst=false;
            yield JSON.stringify(field)+':';yield* encode(item);
          }
          if(!fieldFirst)yield ',';yield '"documents":[';
          let docFirst=true;
          for(const document of value.documents||[]) {
            if(!docFirst)yield ',';docFirst=false;
            const {data,archiveKey,archiveError,...metadata}=document;
            const head=JSON.stringify(metadata);
            yield head.slice(0,-1)+(head.length>2?',':'')+'"data":';
            if(data)yield* encode(data);
            else if(archiveKey) {
              const reader=(await archive.blob(document)).stream().getReader(),decoder=new TextDecoder();
              try {
                while(true){const {done,value}=await reader.read();if(done)break;yield decoder.decode(value,{stream:true});}
                const tail=decoder.decode();if(tail)yield tail;
              } finally {reader.releaseLock();}
            } else yield 'null';
            yield '}';
          }
          yield ']}';
        }
        yield '}';
      },
    };
    return archive;
  }
  function workerEncoder() {
    let worker,next=0,objectId=0;const pending=new Map(),identities=new WeakMap(),cachedSources=new Map();
    const identity=value=>{
      if(!value||typeof value!=='object')return String(value);
      if(!identities.has(value))identities.set(value,++objectId);return identities.get(value);
    };
    const heavyFields=['domainPolygons','isolationPaths','guidePaths','guideConstraintPolygons','unifiedConstraintPolygons'];
    return data=>new Promise((resolve,reject)=>{
      if(!worker){
        worker=new Worker('editor-history-worker.js?v=2');
        worker.addEventListener('message',event=>{
          const request=pending.get(event.data.id);if(!request)return;pending.delete(event.data.id);
          if(event.data.error){const error=Error(event.data.error);error.snapshot=event.data.snapshot;request.reject(error);}
          else request.resolve(event.data.blob);
        });
        worker.addEventListener('error',()=>{
          for(const request of pending.values())request.reject(Error('历史编码 Worker 运行失败'));
          pending.clear();cachedSources.clear();worker.terminate();worker=null;
        });
      }
      const id=next++;pending.set(id,{resolve,reject});
      try{
        if(data.inputs){
          const sources={},small={...data.inputs};
          for(const field of heavyFields){sources[field]=small[field];delete small[field];}
          const sourceKey=JSON.stringify(heavyFields.map(field=>field==='guidePaths'||field==='guideConstraintPolygons'
            ? (sources[field]||[]).map(([name,value])=>[name,identity(value)]) : identity(sources[field])));
          const sendSources=!cachedSources.has(sourceKey);
          worker.postMessage({id,data:{...data,inputs:small},sourceKey,sources:sendSources?sources:undefined});
          cachedSources.delete(sourceKey);cachedSources.set(sourceKey,true);
          if(cachedSources.size>2)cachedSources.delete(cachedSources.keys().next().value);
        } else worker.postMessage({id,data});
      }catch(error){pending.delete(id);reject(error);}
    });
  }
  globalThis.boardEditorHistory={cloneEditable,estimateEditableBytes,pushUndo,createArchive,workerEncoder};
  if(globalThis.indexedDB)globalThis.boardWorkspaceArchive=createArchive(indexedStorage(indexedDB),
    value=>globalThis.boardProjectSaver.jsonChunks(value),globalThis.Worker?workerEncoder():null);
})();
