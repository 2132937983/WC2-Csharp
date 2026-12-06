"use strict";
(() => {
  async function exportAll() {
    if(state.generating||state.saving)return;
    let root;
    try {root=await showDirectoryPicker({mode:'readwrite'});}catch(error){if(error.name!=='AbortError')ui.validationText.textContent=error.message;return;}
    state.generating=true;ui.generationProgress.hidden=false;ui.generationProgress.value=0;
    let live;
    try {
      const workspace=ensureWorkspace(),latest=new Map();
      for(const doc of workspace.documents)latest.set(doc.stage,doc);
      // Include edits made after the last named snapshot without changing history.
      live={id:workspaceDocumentId(),stage:workspace.stage,name:`${WORKSPACE_LABELS[workspace.stage]}（当前）`,
        createdAt:new Date().toISOString(),parentId:null,data:captureWorkspaceData(),linkData:state.project.regionLinks,
        attributeResources:{region:state.project.regionTypes,economy:state.project.regionEconomy,link:state.project.linkAttributes}};
      live.geographyData={region:state.project.regionGeography,link:state.project.linkGeography};
      live.presentationData=state.project.regionPresentation;
      const stages=[...new Set([...latest.keys(),live.stage])],entries=[];
      const directory=await root.getDirectoryHandle(`${exportPackageId()}.workspaces`,{create:true});
      async function write(name,blob){
        const handle=await directory.getFileHandle(name,{create:true}),stream=await handle.createWritable();
        try {await stream.write(blob);await stream.close();}catch(error){await stream.abort().catch(()=>{});throw error;}
      }
      for(const [index,stage] of stages.entries()) {
        const doc=stage===live.stage?live:latest.get(stage);
        ui.validationText.textContent=`导出 ${WORKSPACE_LABELS[stage]} ${index+1}/${stages.length}`;await nextPaint();
        const metadata={id:doc.id,stage,name:doc.name,createdAt:doc.createdAt,parentId:null};
        // Blob composition writes the archived body directly; no full JSON parse,
        // cloned world geometry or duplicate live geometry is needed.
        if(doc===live)boardWorkspaceArchive.archive(doc);
        const body=await boardWorkspaceArchive.blob(doc);
        const prefix={format:'map-board-project',version:4,name:state.project.name,workspace:{version:3,stage,compactSnapshot:true,
          currentDocumentId:doc.id,stageSources:{[stage]:doc.id},documents:[]}};
        // Build the envelope explicitly instead of relying on object key order.
        const header=JSON.stringify({format:prefix.format,version:4,name:prefix.name}).slice(0,-1)+
          ',"workspace":'+JSON.stringify({...prefix.workspace,documents:undefined}).slice(0,-1)+',"documents":['+
          JSON.stringify(metadata).slice(0,-1)+',"data":';
        const name=`${exportPackageId()}.${stage}.board.json`;
        await write(name,new Blob([header,body,'}]}}'],{type:'application/json'}));
        const resources={};
        const tables=stage==='region-attributes'?['region','economy']:stage==='link-attributes'?['link']:[];
        for(const kind of tables) {
          const value=doc.attributeResources?.[kind];if(!value)continue;
          const tableName=`${exportPackageId()}.${kind==='region'?'region-types':kind==='economy'?'region-economy':'link-attributes'}.json`;
          await write(tableName,new Blob([JSON.stringify(value,null,2)],{type:'application/json'}));resources[kind]=tableName;
        }
        if(stage==='links'&&doc.linkData) {
          const graphName=`${exportPackageId()}.links.json`;
          await write(graphName,new Blob([JSON.stringify(boardLinks.serialize(doc.linkData),null,2)],{type:'application/json'}));resources.links=graphName;
        }
        if(stage==='presentation'&&doc.presentationData){
          const pointName=`${exportPackageId()}.region-presentation.json`;
          await write(pointName,new Blob([JSON.stringify(doc.presentationData,null,2)],{type:'application/json'}));resources.presentation=pointName;
        }
        for(const [kind,value] of Object.entries(doc.geographyData||{}))if(value){
          const geoName=`${exportPackageId()}.${stage}.${kind}-geography.json`;
          await write(geoName,new Blob([JSON.stringify(value,null,2)],{type:'application/json'}));resources[`${kind}Geography`]=geoName;
        }
        entries.push({stage,name:doc.name,file:name,sourceDocumentId:doc.id,resources});
        ui.generationProgress.value=(index+1)/stages.length;
      }
      await write('workspace.index.json',new Blob([JSON.stringify({format:'wc2-workspace-index',version:1,
        name:state.project.name,createdAt:new Date().toISOString(),workspaces:entries},null,2)],{type:'application/json'}));
      showTaskComplete(`已导出 ${entries.length} 个工作区的最新文件。\n每份 .board.json 均可独立打开继续加工；未导出旧历史。\n运行时地块地图包请在修饰／内缩／润滑工作区导出。`,'全部工作区导出完成');
    }catch(error){showTaskComplete(`导出失败：${error.message}`,'工作区导出失败');}
    finally{
      try{if(live?.archiveKey)await boardWorkspaceArchive.discard([live]);}
      catch(error){console.warn('临时导出快照可通过缓存清理回收',error);}
      state.generating=false;ui.generationProgress.hidden=true;refreshAll();
    }
  }
  globalThis.boardWorkspaceExport={exportAll};
  addEventListener('DOMContentLoaded',()=>document.getElementById('exportAllWorkspacesButton').addEventListener('click',exportAll));
})();
