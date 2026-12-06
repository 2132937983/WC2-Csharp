"use strict";

(() => {
  let displayCache;
  function selectedRegions() {
    if(globalThis.boardSelection)return boardSelection.selectedRegionIds(true);
    return state.project.regions.filter(region=>region.cellIds.some(id=>state.selected.has(id))).map(region=>region.id);
  }
  async function basis(scale=1) {
    const packed=await boardLinks.pack(state.project,(phase,done,total)=>{
      ui.generationProgress.value=scale*.25*done/Math.max(1,total);
      ui.linkStatus.textContent=`${phase}：${done}/${total}`;
    },nextPaint);
    return geometryBackend.buildRegionLinks(packed,(done,total,event)=>{
      ui.generationProgress.value=scale*(.25+.7*done/Math.max(1,total));
      ui.linkStatus.textContent=`${event.phase}：${done}/${total}`;
    });
  }
  function logicalSource() {
    const workspace=ensureWorkspace(); let cursor=workspace.documents.find(item=>item.id===workspace.currentDocumentId);
    const visited=new Set();
    while(cursor&&!visited.has(cursor.id)) {
      if(cursor.stage==='merged')return cursor.id;
      visited.add(cursor.id);cursor=workspace.documents.find(item=>item.id===cursor.parentId);
    }
    return workspace.currentDocumentId;
  }
  async function graphForExport() {
    const workspace=ensureWorkspace();
    const id=workspace.linkExportDocumentId === undefined ? workspace.stageSources.links : workspace.linkExportDocumentId;
    if(!id)return null;
    const document=workspace.documents.find(item=>item.id===id&&item.stage==='links');
    if(!document)throw Error('所选链接资源已不存在，请重新选择');
    if(id===workspace.currentDocumentId&&workspace.stage==='links')return state.project.regionLinks;
    if(document.linkData)return document.linkData;
    const data=document.data||await boardWorkspaceArchive.read(document);
    return document.linkData=data.regionLinks;
  }
  async function run(action,file=null) {
    if(state.generating || !state.project.regions.length) return;
    if(!workspaceAllows('merged','inset','smoothed','links','region-attributes','link-attributes')) {
      ui.linkStatus.textContent='请先提交区块修饰，再生成或导入链接';return;
    }
    state.generating=true;ui.generationProgress.hidden=false;ui.generationProgress.value=0;refreshWorkspaceDocuments();refresh();
    try {
      await nextPaint();
      const fresh=await basis(),previous=action==='export'&&workspaceAllows('links')?state.project.regionLinks:action==='export'?await graphForExport():state.project.regionLinks;
      if(action==='export') {
        if(!previous || previous.topologyId!==fresh.topologyId)throw Error('地块组成已改变，请重新生成或导入对应链接');
        download(`${exportPackageId()}.links.json`,new Blob([JSON.stringify(boardLinks.serialize(previous),null,2)],{type:'application/json'}));
        ui.linkStatus.textContent='已独立导出链接文件；没有复制底图或显示几何';
        showTaskComplete(ui.linkStatus.textContent,'地块链接导出完成');return;
      }
      let graph;
      if(action==='import')graph=boardLinks.applyFile(fresh,JSON.parse(await file.text()));
      else {
        if(previous?.topologyId===fresh.topologyId)graph={...fresh,overrides:{...previous.overrides}};
        else {
          if(previous&&Object.keys(previous.overrides||{}).length&&!confirm('地块组成已改变，重新提取会清除旧拓扑的手动链接修改，是否继续？'))return;
          graph=fresh;
        }
      }
      snapshot();
      const geometrySourceDocumentId=ensureWorkspace().currentDocumentId,sourceDocumentId=logicalSource();
      state.project.regionLinks={...graph,sourceDocumentId,geometrySourceDocumentId};
      if(globalThis.boardGeographyUI)await boardGeographyUI.ensureLinks(state.project.regionLinks);
      const document=captureWorkspaceDocument('links');
      // Links and inset are siblings of the same submitted logical partition.
      document.parentId=sourceDocumentId;
      state.selected.clear();state.selectedBlockIds.clear();setMode('select');
      refreshAll();
      ui.workspaceDocumentList.value=document.id;refreshWorkspaceDocuments();
      ui.linkStatus.textContent=`已${action==='import'?'导入':'提取'} ${boardLinks.effective(graph).length} 条双向链接。Shift 点击可选两个地块。`;
      showTaskComplete(ui.linkStatus.textContent,'地块链接工作区已建立');
    } catch(error) {
      ui.linkStatus.textContent=`链接处理失败：${error.message||error}`;
      showTaskComplete(ui.linkStatus.textContent,'地块链接处理失败');
    } finally {state.generating=false;ui.generationProgress.hidden=true;refreshAll();}
  }
  async function edit(action) {
    if(state.generating||!workspaceAllows('links')||!state.project.regionLinks)return;
    const selected=selectedRegions();if(selected.length!==2)return;
    const previous=state.project.regionLinks,geography=state.project.linkGeography;
    snapshot();state.project.regionLinks=boardLinks.edit(previous,...selected,action);
    if(globalThis.boardGeographyUI){
      state.generating=true;ui.generationProgress.hidden=false;refresh();
      try {await boardGeographyUI.ensureLinks(state.project.regionLinks);}
      catch(error){state.project.regionLinks=previous;state.project.linkGeography=geography;ui.linkStatus.textContent=`连接未修改：${error.message}`;}
      finally {state.generating=false;ui.generationProgress.hidden=true;refreshMetrics();}
    }
    refresh();draw();
  }
  function display() {
    const graph=state.project.regionLinks;
    if(!graph)return null;
    if(displayCache?.graph===graph&&displayCache.cells===state.project.cells&&displayCache.regions===state.project.regions)return displayCache;
    const cells=new Map(state.project.cells.map(cell=>[cell.id,cell])),anchors=new Map();
    for(const region of state.project.regions) {
      let biggest=null,biggestArea=-1;
      for(const id of region.cellIds) {
        const cell=cells.get(id);if(!cell)continue;const area=vectorCellArea(cell);
        if(area>biggestArea){biggest=cell;biggestArea=area;}
      }
      const ring=biggest&&cellPolygons(biggest)[0]?.[0];
      if(ring?.length) anchors.set(region.id,polygonCentroid(ring));
    }
    const edges=boardLinks.effective(graph),neighbors=new Map(graph.regions.map(region=>[region.sourceRegionId,[]]));
    for(const edge of edges){neighbors.get(edge.first)?.push(edge.second);neighbors.get(edge.second)?.push(edge.first);}
    displayCache={graph,cells:state.project.cells,regions:state.project.regions,anchors,edges,neighbors};return displayCache;
  }
  function refresh() {
    if(!ui.linkStatus)return;
    const allowed=workspaceAllows('merged','inset','smoothed','links','region-attributes','link-attributes'),graph=state.project.regionLinks;
    ui.generateLinksButton.disabled=state.generating||!allowed||!state.project.regions.length;
    ui.importLinksInput.disabled=state.generating||!allowed;
    ui.exportLinksButton.disabled=state.generating||!graph;
    ui.captureLinksButton.disabled=state.generating||!workspaceAllows('links')||!graph;
    const workspace=ensureWorkspace(),selector=ui.exportLinkDocument;
    const resources=workspace.documents.filter(document=>document.stage==='links');
    const selection=workspace.linkExportDocumentId===undefined?workspace.stageSources.links:workspace.linkExportDocumentId;
    const options=[['','不引用链接资源'],...resources.map(document=>[document.id,document.name])];
    const version=JSON.stringify(options);
    if(selector.dataset.version!==version) {
      selector.replaceChildren(...options.map(([value,label])=>{const option=document.createElement('option');option.value=value;option.textContent=label;return option;}));
      selector.dataset.version=version;
    }
    selector.value=selection||'';selector.disabled=state.generating;
    ui.exportLinksButton.disabled=state.generating||!workspaceAllows('links')||!graph;
    const selected=selectedRegions(),editing=workspaceAllows('links')&&!!graph;
    for(const button of [ui.addRegionLinkButton,ui.removeRegionLinkButton,ui.restoreRegionLinkButton])
      button.disabled=state.generating||!editing||selected.length!==2;
    if(!graph){ui.linkCount.textContent='尚未生成链接';ui.linkSelection.textContent='尚未生成链接。链接从提交后的 Hex 邻接表提取。';return;}
    const data=display(),isolated=[...data.neighbors.values()].filter(ids=>!ids.length).length;
    const bySource=new Map(graph.regions.map(region=>[region.sourceRegionId,region.areaId]));
    ui.linkCount.textContent=`${graph.regions.length} 个地块／${data.edges.length} 条链接／${isolated} 个孤立地块`;
    if(selected.length===1) {
      const id=selected[0],neighbors=data.neighbors.get(id)||[];
      ui.linkSelection.textContent=`选中 ID ${bySource.get(id)}（编辑器 ID ${id}），${neighbors.length} 个邻居：`+
        neighbors.map(other=>bySource.get(other)).join('、');
    } else if(selected.length===2) {
      const connected=data.neighbors.get(selected[0])?.includes(selected[1]);
      ui.linkSelection.textContent=`选中 ID ${selected.map(id=>bySource.get(id)).join('、')}：${connected?'已连接':'未连接'}。`;
    } else ui.linkSelection.textContent=`已选 ${selected.length} 个地块。单选查看邻居，Shift 多选两个编辑链接。`;
  }
  function drawLinks(context) {
    if(!workspaceAllows('links','link-attributes')||!ui.showRegionLinks.checked)return;
    const data=display();if(!data)return;
    const selected=new Set(selectedRegions());
    if(!selected.size&&!ui.showAllRegionLinks.checked)return;
    context.save();context.lineWidth=1.5/state.transform.scale;
    for(const kind of ['automatic','manual']) {
      context.beginPath();context.strokeStyle=kind==='manual'?'#fa83e4':'#4ee2d5';
      for(const edge of data.edges) {
        if(edge.kind!==kind||(!ui.showAllRegionLinks.checked&&!selected.has(edge.first)&&!selected.has(edge.second)))continue;
        const a=data.anchors.get(edge.first),b=data.anchors.get(edge.second);if(!a||!b)continue;
        context.moveTo(a.x,a.y);context.lineTo(b.x,b.y);
      }
      context.stroke();
    }
    context.font=`${12/state.transform.scale}px Consolas`;context.textAlign='center';
    for(const region of data.graph.regions) {
      if(!selected.has(region.sourceRegionId))continue;
      const point=data.anchors.get(region.sourceRegionId);if(!point)continue;
      context.fillStyle='#fff';context.strokeStyle='#17222a';context.lineWidth=3/state.transform.scale;
      context.strokeText(String(region.areaId),point.x,point.y);context.fillText(String(region.areaId),point.x,point.y);
    }
    context.restore();
  }
  globalThis.boardLinkUI={basis,graphForExport,logicalSource,run,edit,refresh,draw:drawLinks};
})();
