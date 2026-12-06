"use strict";
(() => {
  const el=id=>document.getElementById(id);
  const settings={region:{field:'regionGeography',selection:'regionGeographyExportDocumentId',stages:['hex','merged','inset','smoothed','region-attributes'],label:'地块地理表'},
    link:{field:'linkGeography',selection:'linkGeographyExportDocumentId',stages:['links','link-attributes'],label:'链接地理表'}};
  function riverPaths(){
    const area=state.project.workArea;if(!area)return [];
    const paths=[];
    for(const guide of state.project.guides||[])if(guide.geography==='river'||guide.id==='rivers'||/river|河流/i.test(`${guide.source||''} ${guide.name||''}`))
      paths.push(...guidePathsInArea(guide,area));
    return paths;
  }
  async function inheritLinks(graph){
    return boardGeography.createLinks(state.project,graph,riverPaths(),{yieldTask:nextPaint,progress:(done,total)=>{
      ui.generationProgress.value=.2+.7*done/Math.max(1,total);el('geographyStatus').textContent=`继承边的地理属性 ${done}/${total}`;
    }});
  }
  function ensureRegions(basis){
    if(state.project.regionGeography?.topologyId!==basis.topologyId)state.project.regionGeography=boardGeography.createRegions(state.project,basis);
  }
  async function ensureLinks(graph){
    const shape=await boardAttributes.createLinks(graph),old=state.project.linkGeography;
    if(old?.topologyId===graph.topologyId&&old.linksId===shape.linksId)return;
    if(old?.topologyId===graph.topologyId){
      const oldTopology=new Map(old.topologyEdges.map(e=>[boardLinks.pairKey(e.first,e.second),e]));
      if(shape.topologyEdges.every(e=>oldTopology.has(boardLinks.pairKey(e.first,e.second)))){
        const oldRemote=new Map(old.remoteLinks.map(e=>[boardLinks.pairKey(e.first,e.second),e]));
        const carry=(edges,previous)=>edges.map(e=>{const prior=previous.get(boardLinks.pairKey(e.first,e.second));return {...prior,first:e.first,second:e.second,coast:prior?.coast||false,river:prior?.river||false};});
        state.project.linkGeography={...old,linksId:shape.linksId,topologyEdges:carry(shape.topologyEdges,oldTopology),remoteLinks:carry(shape.remoteLinks,oldRemote)};
        return;
      }
    }
    const fresh=await inheritLinks(graph);
    if(old?.topologyId===fresh.topologyId){
      for(const group of ['topologyEdges','remoteLinks']){
        const previous=new Map((old[group]||[]).map(e=>[boardLinks.pairKey(e.first,e.second),e]));
        fresh[group]=fresh[group].map(e=>{const prior=previous.get(boardLinks.pairKey(e.first,e.second));return prior?{...e,...prior}:e;});
      }
    }
    state.project.linkGeography=fresh;
  }
  function selectedRegions(){return boardSelection.selectedRegionIds();}
  function selectedLinks(resource){
    if(!resource)return [];
    const bySource=new Map(resource.regions.map(r=>[r.sourceRegionId,r.areaId])),pairs=[];
    if(boardSelection.kind()==='edge')for(const edge of state.selectedEdges.values())pairs.push(edge.regionIds);
    else {const ids=boardSelection.selectedRegionIds(true);if(ids.length===2)pairs.push(ids);}
    const known=new Set([...resource.topologyEdges,...resource.remoteLinks].map(e=>boardLinks.pairKey(e.first,e.second)));
    return pairs.map(ids=>ids.map(id=>bySource.get(id))).filter(([a,b])=>a!=null&&b!=null&&known.has(boardLinks.pairKey(a,b)));
  }
  async function resourceForExport(kind){
    const c=settings[kind],workspace=ensureWorkspace();
    const id=workspace[c.selection]===undefined?[...workspace.documents].reverse().find(d=>d.geographyData?.[kind])?.id:workspace[c.selection];
    if(!id)return null;
    const doc=workspace.documents.find(d=>d.id===id);if(!doc)throw Error(`所选${c.label}文件不存在`);
    if(id===workspace.currentDocumentId&&workspaceAllows(...c.stages))return state.project[c.field];
    if(doc.geographyData?.[kind])return doc.geographyData[kind];
    const data=doc.data||await boardWorkspaceArchive.read(doc);return data[c.field];
  }
  async function run(kind,action,file){
    const c=settings[kind];if(state.generating||!workspaceAllows(...c.stages))return;
    state.generating=true;ui.generationProgress.hidden=false;ui.generationProgress.value=0;refresh();
    try{
      await nextPaint();let resource;
      if(kind==='region'){
        const basis=await boardLinkUI.basis();
        resource=action==='reset'?boardGeography.createRegions(state.project,basis):boardGeography.importRegions(basis,
          action==='import'?JSON.parse(await file.text()):state.project.regionGeography);
      }else{
        const graph=state.project.regionLinks;if(!graph)throw Error('请先生成链接');
        const basis=await boardLinkUI.basis();if(graph.topologyId!==basis.topologyId)throw Error('地块组成已改变，请先更新链接');
        resource=action==='reset'?await inheritLinks(graph):await boardGeography.importLinks(graph,
          action==='import'?JSON.parse(await file.text()):state.project.linkGeography);
      }
      if(action==='export')download(`${exportPackageId()}.${kind}-geography.json`,new Blob([JSON.stringify(resource,null,2)],{type:'application/json'}));
      else{snapshot();state.project[c.field]=resource;captureWorkspaceDocument(workspaceStage());}
      el('geographyStatus').textContent=action==='reset'?`已从原始地理信息重置${c.label}；类型、经济和链接关系保留。`
        :action==='import'?`已导入${c.label}。`:`已导出${c.label}。`;
    }catch(error){el('geographyStatus').textContent=`${c.label}处理失败：${error.message}`;}
    finally{state.generating=false;ui.generationProgress.hidden=true;refreshAll();}
  }
  function apply(kind){
    const c=settings[kind];if(state.generating||!workspaceAllows(...c.stages)||!state.project[c.field])return;
    try{
      let resource;
      if(kind==='region'){
        const ids=selectedRegions();if(!ids.length)return;
        resource=boardGeography.assignRegions(state.project.regionGeography,ids,el('regionGeographyDomain').value);
      }else{
        const pairs=selectedLinks(state.project.linkGeography);if(!pairs.length)return;
        const patch={};for(const name of ['coast','river']){const node=el(`linkGeography${name}`);if(!node.indeterminate)patch[name]=node.checked;}
        if(el('applyRiverWidth').checked){const value=el('riverWidthScale').value.trim();patch.riverWidthScale=value===''?null:Number(value);}
        if(!Object.keys(patch).length)throw Error('请先明确需要修改的海岸／河流属性');
        resource=boardGeography.assignLinks(state.project.linkGeography,pairs,patch);
      }
      snapshot();state.project[c.field]=resource;refreshMetrics();draw();el('geographyStatus').textContent='已修改所选对象的地理属性，请保存当前工作区文件或工程。';
    }catch(error){el('geographyStatus').textContent=error.message;}
  }
  function refresh(){
    if(!el('geographyStatus'))return;
    const workspace=ensureWorkspace();
    const current=workspace.documents.find(d=>d.id===workspace.currentDocumentId);
    for(const [kind,c] of Object.entries(settings))if(current&&workspaceAllows(...c.stages)&&!current.geographyData?.[kind]&&state.project[c.field])
      current.geographyData={...current.geographyData,[kind]:state.project[c.field]};
    for(const [kind,c] of Object.entries(settings)){
      const allowed=workspaceAllows(...c.stages),resource=state.project[c.field];
      el(`reset${kind}Geography`).disabled=state.generating||!allowed||!state.project.cells.length||(kind==='link'&&!state.project.regionLinks);
      el(`import${kind}Geography`).disabled=state.generating||!allowed;
      el(`export${kind}Geography`).disabled=state.generating||!allowed||!resource;
      const docs=workspace.documents.filter(d=>d.geographyData?.[kind]);
      const selected=workspace[c.selection]===undefined?docs.at(-1)?.id:workspace[c.selection];
      const selector=el(`export${kind}GeographyDocument`),options=[['',`不引用${c.label}`],...docs.map(d=>[d.id,d.name])],version=JSON.stringify(options);
      if(selector.dataset.version!==version){selector.replaceChildren(...options.map(([value,label])=>{const option=document.createElement('option');option.value=value;option.textContent=label;return option;}));selector.dataset.version=version;}
      selector.value=selected||'';selector.disabled=state.generating;
    }
    const region=state.project.regionGeography,ids=new Set(selectedRegions());
    el('applyRegionGeography').disabled=state.generating||!workspaceAllows(...settings.region.stages)||!region||!ids.size;
    if(region){
      const values=new Set(region.entries.filter(e=>ids.has(e.sourceRegionId)).map(e=>e.domain));
      el('regionGeographyDomain').value=values.size===1?[...values][0]||'':'';
      el('regionGeographySummary').textContent=`陆地 ${region.entries.filter(e=>e.domain==='land').length}；水域 ${region.entries.filter(e=>e.domain==='sea').length}；未识别 ${region.entries.filter(e=>e.domain==null).length}。`;
    }else el('regionGeographySummary').textContent='旧工程尚无地理表，可一键从原始海陆属性重置。';
    const link=state.project.linkGeography,pairs=selectedLinks(link),selected=new Set(pairs.map(([a,b])=>boardLinks.pairKey(a,b)));
    el('applyLinkGeography').disabled=state.generating||!workspaceAllows(...settings.link.stages)||!link||!pairs.length;
    if(link){
      const all=[...link.topologyEdges,...link.remoteLinks],entries=all.filter(e=>selected.has(boardLinks.pairKey(e.first,e.second)));
      for(const name of ['coast','river']){const node=el(`linkGeography${name}`),values=new Set(entries.map(e=>e[name]));node.checked=values.size===1&&values.has(true);node.indeterminate=values.size>1;}
      const widths=new Set(entries.map(e=>e.riverWidthScale??null));
      el('riverWidthScale').value=widths.size===1?([...widths][0]??''):'';
      el('riverWidthScale').placeholder=widths.size>1?'多个值':'游戏默认';
      el('linkGeographySummary').textContent=`海岸连接 ${all.filter(e=>e.coast).length}；河流连接 ${all.filter(e=>e.river).length}；已选 ${entries.length} 条。`;
    }else el('linkGeographySummary').textContent='旧链接尚无地理表，可一键从原始海岸／河流信息重置。';
  }
  async function resourcesForExport(basis,graph){
    const result={},region=await resourceForExport('region'),link=await resourceForExport('link');
    if(region){if(!basis)throw Error('地块地理表缺少拓扑依据');result.regionGeography=boardGeography.importRegions(basis,region);}
    if(link){if(!graph)throw Error('引用链接地理表时需同时选择对应链接');result.linkGeography=await boardGeography.importLinks(graph,link);}
    return result;
  }
  addEventListener('DOMContentLoaded',()=>{
    for(const [kind,c] of Object.entries(settings)){
      el(`reset${kind}Geography`).addEventListener('click',()=>run(kind,'reset'));
      el(`export${kind}Geography`).addEventListener('click',()=>run(kind,'export'));
      el(`import${kind}Geography`).addEventListener('change',e=>{const file=e.target.files[0];if(file)void run(kind,'import',file);e.target.value='';});
      el(`export${kind}GeographyDocument`).addEventListener('change',e=>{ensureWorkspace()[c.selection]=e.target.value||null;refresh();});
    }
    el('applyRegionGeography').addEventListener('click',()=>apply('region'));
    el('applyLinkGeography').addEventListener('click',()=>apply('link'));refresh();
  });
  globalThis.boardGeographyUI={ensureRegions,ensureLinks,resourceForExport,resourcesForExport,run,apply,refresh};
})();
