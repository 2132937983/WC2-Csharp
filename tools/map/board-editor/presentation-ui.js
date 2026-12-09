"use strict";
(() => {
  const el=id=>document.getElementById(id);
  const pointRoles=['army','marker','flag','installation'];
  const pointNames={army:'兵模点',marker:'城市属性点',flag:'旗帜点',installation:'工事点'};
  const pointColors={army:'#75d5ff',marker:'#f4c85b',flag:'#f47e91',installation:'#78db9b'};
  const pointOf=(entry,role)=>role==='installation'?(entry.installation??entry.building):entry[role];
  let selected=null,drag=null,preview=null,previewId,previewRoot,geometryCache=null,markerImages;
  const status=text=>{el('presentationStatus').textContent=text;};
  async function context(){
    const p=state.project,area=p.workArea;
    const areas=await buildExportAreas(area),basis=await boardLinkUI.basis(.6);
    if(areas.some((a,i)=>a.sourceRegionId!==basis.regions[i]?.sourceRegionId))throw Error('渲染点 ID 与当前地块不一致');
    const revision=await sha256(buildExportGeometry(areas,area,basis.topologyId));
    return geometryCache={cells:p.cells,regions:p.regions,area,areas,basis,revision};
  }
  async function perform(request){
    const worker=new Worker('presentation-worker.js?v=6');
    try{return await new Promise((resolve,reject)=>{
      worker.onmessage=e=>e.data.error?reject(Error(e.data.error)):resolve(e.data.result);
      worker.onerror=()=>reject(Error('点位生成 Worker 失败'));
      worker.postMessage(request);
    });}finally{worker.terminate();}
  }
  const generate=(areas,topologyId,triangulation)=>perform({areas,topologyId,triangulation});
  const validate=(areas,topologyId,geometryRevision,resource)=>perform({action:'import',areas,topologyId,geometryRevision,resource});
  async function run(action,file){
    if(state.generating||!workspaceAllows('smoothed','presentation'))return;
    state.generating=true;ui.generationProgress.hidden=false;ui.generationProgress.value=0;refresh();
    try{
      await nextPaint();status('读取最终边界并准备点位…');
      const data=await context();let resource;
      if(action==='create'){
        const triangles=await geometryBackend.triangulateAreas(data.areas.map(a=>a.geometry));
        ui.generationProgress.value=.6;status('后台生成内部点位…');
        resource=await generate(data.areas,data.basis.topologyId,triangles);
        resource.geometryRevision=data.revision;
      }else resource=await validate(data.areas,data.basis.topologyId,data.revision,
        action==='import'?JSON.parse(await file.text()):state.project.regionPresentation);
      if(action==='export'){
        download(`${exportPackageId()}.region-presentation.json`,new Blob([JSON.stringify(resource,null,2)],{type:'application/json'}));
        status('已导出独立渲染点表。');
      }else{
        snapshot();state.project.regionPresentation=resource;selected=null;
        const doc=captureWorkspaceDocument('presentation');doc.presentationData=resource;
        setMode('placement');status(`已${action==='create'?'生成':'导入'} ${resource.entries.length} 个地块的点位。兵模、城市属性、旗帜、工事可独立拖动；地名随属性点移动。`);
      }
    }catch(error){status(`点位处理失败：${error.message}`);}
    finally{state.generating=false;ui.generationProgress.hidden=true;refreshAll();}
  }
  async function resourceForExport(){
    const workspace=ensureWorkspace(),id=workspace.presentationExportDocumentId===undefined?workspace.stageSources.presentation:workspace.presentationExportDocumentId;
    if(!id)return null;
    const doc=workspace.documents.find(d=>d.id===id&&d.stage==='presentation');if(!doc)throw Error('所选点位文件不存在');
    if(id===workspace.currentDocumentId&&workspaceAllows('presentation'))return state.project.regionPresentation;
    if(doc.presentationData)return doc.presentationData;
    const data=doc.data||await boardWorkspaceArchive.read(doc);return doc.presentationData=data.regionPresentation;
  }
  function selector(id,options,value){
    const node=el(id),version=JSON.stringify(options);
    if(node.dataset.version!==version){node.replaceChildren(...options.map(([value,label])=>{const option=document.createElement('option');option.value=value;option.textContent=label;return option;}));node.dataset.version=version;}
    node.value=value||'';node.disabled=state.generating;
  }
  async function loadPreview(id){
    const root=state.project.presentationPreviewTypes||state.project.regionTypes;
    if(previewId===id&&(id||previewRoot===root))return;
    previewId=id;previewRoot=root;
    try{
      let value=root;
      if(id){const doc=ensureWorkspace().documents.find(d=>d.id===id);value=doc?.attributeResources?.region;
        if(!value&&doc){const data=doc.data||await boardWorkspaceArchive.read(doc);value=data.regionTypes;}}
      if(previewId!==id)return;preview=value||null;
      if(value&&value.topologyId===state.project.regionPresentation?.topologyId)state.project.presentationPreviewTypes=value;
      draw();
    }catch(error){status(`预览属性读取失败：${error.message}`);}
  }
  function refresh(){
    if(!el('presentationStatus'))return;
    const p=state.project,w=ensureWorkspace(),resource=p.regionPresentation,allowed=workspaceAllows('presentation');
    el('createPresentation').disabled=state.generating||!workspaceAllows('smoothed','presentation')||!p.regions.length;
    for(const id of ['savePresentation','exportPresentation','placementMode'])el(id).disabled=state.generating||!allowed||!resource;
    el('importPresentation').disabled=state.generating||!workspaceAllows('smoothed','presentation');
    el('importPresentationTypes').disabled=state.generating||!allowed;
    const docs=w.documents.filter(d=>d.stage==='presentation');
    selector('exportPresentationDocument',[['','自动生成默认点位'],...docs.map(d=>[d.id,d.name])],w.presentationExportDocumentId===undefined?w.stageSources.presentation:w.presentationExportDocumentId);
    const types=w.documents.filter(d=>d.stage==='region-attributes'),id=w.presentationTypeDocumentId===undefined?types.at(-1)?.id:w.presentationTypeDocumentId;
    selector('presentationTypeDocument',[['','当前文件携带的预览／属性表'],...types.map(d=>[d.id,d.name])],id);
    if(allowed)void loadPreview(id||'');
    if(allowed&&!markerImages){markerImages={};
      for(const [type,name] of [['large city','large-city'],['normal city','normal-city'],['capital','capital']]){
        const image=new Image();image.onload=draw;image.src=`../../../WC2/assets/map-icons/${name}.png`;markerImages[type]=image;
      }
    }
    const current=w.documents.find(d=>d.id===w.currentDocumentId);
    if(allowed&&current&&resource&&!current.presentationData)current.presentationData=resource;
    el('presentationCount').textContent=resource?`${resource.entries.length} 个地块 · 四类可编辑点位`:'尚未生成点位';
    const entry=resource?.entries.find(e=>e.areaId===selected?.id);
    el('presentationSelection').textContent=entry?`地块 #${entry.areaId} · ${pointNames[selected.role]}`:'点击或拖动地图上的点；重叠时可先筛选点位类型。支持撤销。';
  }
  function offset(point){
    const width=state.project.source.width||0;
    const center=(canvas.clientWidth/2-state.transform.x)/state.transform.scale;
    return width?Math.round((center-point[0]-state.project.workArea.x)/width)*width:0;
  }
  function drawPoints(ctx){
    if(!workspaceAllows('presentation')||!state.project.regionPresentation)return;
    const area=state.project.workArea,scale=state.transform.scale,resource=state.project.regionPresentation;
    const showAll=el('showPresentationPoints').checked,roleFilter=el('presentationPointKind').value;
    const entries=showAll?resource.entries:resource.entries.filter(e=>e.areaId===selected?.id);
    const typeMap=new Map((preview?.topologyId===resource.topologyId?preview.entries:[]).map(e=>[e.areaId,e])),occupied=new Set();
    ctx.save();ctx.lineWidth=1.5/scale;ctx.font=`${12/scale}px "Times New Roman", serif`;
    for(const e of entries){
      const wrap=offset(e.army),baseX=area.x+wrap,baseY=area.y;
      const roles=roleFilter==='all'?pointRoles:[roleFilter];
      for(const role of roles){
        const p=pointOf(e,role),x=p[0]+baseX,y=p[1]+baseY;
        const sx=x*scale+state.transform.x,sy=y*scale+state.transform.y;if(sx< -20||sy< -30||sx>canvas.clientWidth+20||sy>canvas.clientHeight+20)continue;
        const active=selected?.id===e.areaId&&selected.role===role,r=(active?7:5)/scale;
        const bucket=`${role}:${Math.floor(sx/14)}:${Math.floor(sy/14)}`;if(!active&&occupied.has(bucket))continue;occupied.add(bucket);
        ctx.beginPath();if(role==='army'){ctx.moveTo(x,y-r);ctx.lineTo(x+r,y+r);ctx.lineTo(x-r,y+r);ctx.closePath();}
        else if(role==='flag'){ctx.moveTo(x,y-r);ctx.lineTo(x+r,y);ctx.lineTo(x,y+r);ctx.lineTo(x-r,y);ctx.closePath();}
        else if(role==='installation')ctx.rect(x-r,y-r,r*2,r*2);
        else ctx.arc(x,y,r,0,Math.PI*2);
        ctx.fillStyle=pointColors[role];ctx.strokeStyle=active?'#fff':'#18252d';ctx.fill();ctx.stroke();
      }
      const type=typeMap.get(e.areaId),image=markerImages?.[type?.type];
      if(image?.complete&&image.naturalWidth)ctx.drawImage(image,baseX+e.marker[0]-8/scale,baseY+e.marker[1]-8/scale,16/scale,16/scale);
      const nameX=(baseX+e.label[0])*scale+state.transform.x,nameY=(baseY+e.label[1])*scale+state.transform.y;
      if(type?.name&&nameX>-200&&nameX<canvas.clientWidth+20&&nameY>-20&&nameY<canvas.clientHeight+30){ctx.font=`${type.nameItalic?'italic ':''}${11.9/scale}px "Times New Roman", serif`;
        ctx.strokeStyle='#f4ebcf';ctx.lineWidth=3/scale;ctx.fillStyle='#322a20';
        ctx.strokeText(type.name,baseX+e.label[0],baseY+e.label[1]);ctx.fillText(type.name,baseX+e.label[0],baseY+e.label[1]);}
    }ctx.restore();
  }
  function sourceArea(entry){
    const p=state.project;
    if(!geometryCache||geometryCache.cells!==p.cells||geometryCache.regions!==p.regions){
      const byCell=new Map(p.cells.map(c=>[c.id,c]));
      const areas=p.regions.map((r,id)=>({id,sourceRegionId:r.id,geometry:localizeExportGeometry(r.outline?.length?r.outline:
        r.cellIds.flatMap(id=>cellPolygons(byCell.get(id))),p.workArea)}));
      geometryCache={cells:p.cells,regions:p.regions,area:p.workArea,areas};
    }
    return geometryCache.areas.find(a=>a.id===entry.areaId&&a.sourceRegionId===entry.sourceRegionId);
  }
  function begin(point){
    if(state.generating||!workspaceAllows('presentation')||!state.project.regionPresentation)return;
    const kind=el('presentationPointKind').value,radius=12/state.transform.scale,area=state.project.workArea;
    let best;
    for(const entry of state.project.regionPresentation.entries){const wrap=offset(entry.army);
      for(const role of kind==='all'?pointRoles:[kind]){const p=pointOf(entry,role),distance=Math.hypot(point.x-area.x-wrap-p[0],point.y-area.y-p[1]);
        if(distance<=radius&&(!best||distance<best.distance))best={entry,role,wrap,distance};}}
    if(!best)return;
    selected={id:best.entry.areaId,role:best.role};drag={...best,original:state.project.regionPresentation,snapshotted:false};
    globalThis.boardSelection?.changedMode('select');
    const region=state.project.regions.find(r=>r.id===best.entry.sourceRegionId);state.selected=new Set(region?.cellIds||[]);
    refreshMetrics();draw();
  }
  function move(point){
    if(!drag)return;
    const p=[point.x-state.project.workArea.x-drag.wrap,point.y-state.project.workArea.y],area=sourceArea(drag.entry);
    try{const next=boardPresentation.move(drag.original,area,drag.role,p);
      if(!drag.snapshotted){snapshot();drag.snapshotted=true;}state.project.regionPresentation=next;
      status(drag.role==='marker'?'城市属性点与地名一起移动；旗帜、建筑和工事点保持独立。':`已移动${pointNames[drag.role]}，其他点位保持独立。`);
    }catch(error){status(error.message);}
  }
  function end(cancel=false){if(cancel&&drag?.snapshotted)state.project.regionPresentation=drag.original;drag=null;refresh();}
  addEventListener('DOMContentLoaded',()=>{
    el('createPresentation').addEventListener('click',()=>run('create'));
    el('savePresentation').addEventListener('click',()=>{if(state.generating)return;snapshot();captureWorkspaceDocument('presentation');refreshAll();status('已保存点位工作区为新文件。');});
    el('exportPresentation').addEventListener('click',()=>run('export'));
    el('importPresentation').addEventListener('change',e=>{const file=e.target.files[0];if(file)void run('import',file);e.target.value='';});
    el('placementMode').addEventListener('click',()=>{setMode('placement');refresh();draw();});
    for(const id of ['presentationPointKind','showPresentationPoints'])el(id).addEventListener('change',draw);
    el('exportPresentationDocument').addEventListener('change',e=>{ensureWorkspace().presentationExportDocumentId=e.target.value||null;refresh();});
    el('presentationTypeDocument').addEventListener('change',e=>{ensureWorkspace().presentationTypeDocumentId=e.target.value||null;previewId=undefined;void loadPreview(e.target.value);});
    el('importPresentationTypes').addEventListener('change',async event=>{
      const file=event.target.files[0];event.target.value='';if(!file||state.generating||!workspaceAllows('presentation'))return;
      state.generating=true;refresh();
      try{const data=await context(),value=boardAttributes.importRegions(data.basis,JSON.parse(await file.text()));
        snapshot();state.project.presentationPreviewTypes=value;ensureWorkspace().presentationTypeDocumentId=null;previewId=undefined;
        await loadPreview('');status('已载入类型／名称预览表；实际属性表保持独立。');
      }catch(error){status(error.message);}finally{state.generating=false;refreshMetrics();draw();}
    });
    canvas.addEventListener('pointercancel',()=>{if(drag){end(true);state.pointer=null;state.dragStart=null;state.dragCurrent=null;draw();}});
  });
  globalThis.boardPresentationUI={run,refresh,draw:drawPoints,begin,move,end,resourceForExport,validate,invalidateGeometry:()=>{geometryCache=null;}};
})();
