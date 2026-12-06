"use strict";
importScripts('project-save.js?v=3');
const sourceCache=new Map();
const encode=data=>new Blob([...boardProjectSaver.jsonChunks(data)],{type:'application/json'});
self.addEventListener('message',event=>{
  const {id,data,sourceKey,sources}=event.data;
  try {
    let blob;
    if(sourceKey){
      const source=sources?encode(sources):sourceCache.get(sourceKey);
      if(!source)throw Error('历史数据源缓存缺失');
      sourceCache.delete(sourceKey);sourceCache.set(sourceKey,source);
      if(sourceCache.size>2)sourceCache.delete(sourceCache.keys().next().value);
      const {inputs,...body}=data,small=encode(inputs),record=encode(body);
      const inputBlob=new Blob([source.slice(0,source.size-1),source.size>2&&small.size>2?',':'',small.slice(1)]);
      blob=new Blob([record.slice(0,record.size-1),record.size>2?',':'','"inputs":',inputBlob,'}'],{type:'application/json'});
    } else blob=encode(data);
    self.postMessage({id,blob});
  } catch(error) {
    self.postMessage({id,error:String(error?.message||error)});
  }
});
