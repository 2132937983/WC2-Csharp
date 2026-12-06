"use strict";
(() => {
  async function load(file,{archive=globalThis.boardWorkspaceArchive,progress=()=>{},signal}={}) {
    if(!archive?.adopt)throw Error('大工程读取器需要本地工作区存储支持');
    const worker=new Worker('project-load-worker.js?v=2'),project={},imported=[],writes=new Set();
    const assign=(path,value)=>{
      let object=project;
      for(const key of path.slice(0,-1))object=object[key]??=Object.create(null);
      Object.defineProperty(object,path.at(-1),{value,writable:true,enumerable:true,configurable:true});
    };
    let rejectLoad,settled=false;
    const abort=()=>{worker.terminate();rejectLoad?.(new DOMException('已取消打开工程','AbortError'));};
    if(signal?.aborted){worker.terminate();throw new DOMException('已取消打开工程','AbortError');}
    signal?.addEventListener('abort',abort,{once:true});
    try {
      await new Promise((resolve,reject)=>{
        rejectLoad=reject;
        worker.addEventListener('error',()=>reject(Error('工程读取 Worker 失败；当前工程未替换')));
        worker.addEventListener('message',async event=>{
          const message=event.data;
          try {
            if(message.type==='progress'){progress(message);return;}
            if(message.type==='error'){reject(Error(message.error));return;}
            if(message.type==='snapshot') {
              const write=archive.adopt(message.document,message.blob);writes.add(write);
              let document;
              try {document=await write;}finally{writes.delete(write);}
              imported.push(document);
              if(signal?.aborted){await archive.discard([document]);return;}
              worker.postMessage({type:'ack',id:message.id,document});
            } else if(message.type==='field') {
              assign(message.path,message.value);worker.postMessage({type:'ack',id:message.id});
            } else if(message.type==='complete')resolve();
          }catch(error){reject(error);}
        });
        worker.postMessage({type:'load',file});
      });
      settled=true;return project;
    } finally {
      worker.terminate();signal?.removeEventListener('abort',abort);
      await Promise.allSettled([...writes]);
      if(!settled)await archive.discard(imported);
    }
  }
  globalThis.boardProjectOpener={load};
})();
