"use strict";
importScripts('board-presentation.js?v=6');
self.onmessage=event=>{
  try{const {areas,topologyId,triangulation,action,geometryRevision,resource}=event.data;
    const result=action==='import'?boardPresentation.importTable(areas,topologyId,geometryRevision,resource):boardPresentation.create(areas,topologyId,triangulation);
    self.postMessage({result});}
  catch(error){self.postMessage({error:error.message});}
};
