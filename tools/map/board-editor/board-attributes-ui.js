"use strict";

(() => {
  const config={
    region:{stage:'region-attributes',field:'regionTypes',selection:'regionAttributeExportDocumentId',label:'地块类型表'},
    economy:{stage:'region-attributes',field:'regionEconomy',selection:'economyExportDocumentId',label:'经济表'},
    link:{stage:'link-attributes',field:'linkAttributes',selection:'linkAttributeExportDocumentId',label:'链接属性'},
  };
  const el=id=>document.getElementById(id);
  const selected=()=>globalThis.boardSelection?boardSelection.selectedRegionIds():state.project.regions.filter(r=>r.cellIds.some(id=>state.selected.has(id))).map(r=>r.id);
  const defaults=()=>({type:'normal',baseTax:5,baseIndustry:0,...state.project.regionTypes?.defaults,...state.project.regionEconomy?.defaults,...state.project.attributeDefaults});
  let initialized=false, markerCache;
  async function resourceForExport(kind) {
    const c=config[kind], workspace=ensureWorkspace();
    const id=workspace[c.selection]===undefined?workspace.stageSources[c.stage]:workspace[c.selection];
    if(!id)return null;
    const doc=workspace.documents.find(d=>d.id===id&&d.stage===c.stage);
    if(!doc)throw Error(`所选${c.label}文件已丢弃，请重新选择`);
    if(id===workspace.currentDocumentId&&workspace.stage===c.stage)return state.project[c.field];
    if(doc.attributeResources?.[kind])return doc.attributeResources[kind];
    const data=doc.data||await boardWorkspaceArchive.read(doc);
    doc.attributeResources={...doc.attributeResources,[kind]:data[c.field]};
    return data[c.field];
  }
  async function run(kind, action='create', file=null) {
    const c=config[kind];
    if(state.generating||!state.project.regions.length)return;
    if(action==='export') {
      state.generating=true;ui.generationProgress.hidden=false;ui.generationProgress.value=0;refresh();
      try {
        const resource=workspaceAllows(c.stage)?state.project[c.field]:await resourceForExport(kind);if(!resource)throw Error('请先选择属性文件');
        const basis=await boardLinkUI.basis();
        if(kind==='region')boardAttributes.importRegions(basis,resource);
        else if(kind==='economy')boardAttributes.importEconomy(basis,resource);
        else {const graph=state.project.regionLinks;if(!graph||graph.topologyId!==basis.topologyId)throw Error('当前链接与地块拓扑不匹配');await boardAttributes.importLinks(graph,resource);}
        download(`${exportPackageId()}.${kind}-attributes.json`,new Blob([JSON.stringify(resource,null,2)],{type:'application/json'}));
        el('attributeStatus').textContent=`已独立导出${c.label}文件。`;
      } catch(error) {el('attributeStatus').textContent=`导出失败：${error.message}`;}
      finally {state.generating=false;ui.generationProgress.hidden=true;refresh();}
      return;
    }
    const allowed=kind!=='link'?workspaceAllows('merged','inset','smoothed','links','region-attributes','link-attributes')
      :workspaceAllows('links','link-attributes');
    if(!allowed)return;
    state.generating=true;ui.generationProgress.hidden=false;ui.generationProgress.value=0;refresh();
    try {
      await nextPaint();
      const basis=kind!=='link'?await boardLinkUI.basis():state.project.regionLinks;
      if(!basis)throw Error('请先切换到地块链接文件');
      const input=file?JSON.parse(await file.text()):state.project[c.field]?.topologyId===basis.topologyId?state.project[c.field]:null;
      let resource;
      if(kind==='region')resource=input?boardAttributes.importRegions(basis,input):boardAttributes.createRegions(basis,defaults());
      else if(kind==='economy')resource=input?boardAttributes.importEconomy(basis,input):boardAttributes.createEconomy(basis,defaults());
      else resource=input?await boardAttributes.importLinks(basis,input):await boardAttributes.createLinks(basis);
      snapshot();
      const workspace=ensureWorkspace();
      resource.sourceDocumentId=kind!=='link'?boardLinkUI.logicalSource()
        :workspace.stage==='links'?workspace.currentDocumentId:state.project.linkAttributes?.sourceDocumentId;
      state.project[c.field]=resource;
      if(action==='import'&&kind!=='link')state.project.attributeDefaults={...defaults(),...resource.defaults};
      if(kind!=='link') {
        for(const [field,create] of [['regionTypes',boardAttributes.createRegions],['regionEconomy',boardAttributes.createEconomy]])
          if(state.project[field]?.topologyId!==basis.topologyId)state.project[field]={...create(basis,defaults()),sourceDocumentId:resource.sourceDocumentId};
      }
      if(globalThis.boardGeographyUI){
        if(kind==='link')await boardGeographyUI.ensureLinks(state.project.regionLinks);
        else boardGeographyUI.ensureRegions(basis);
      }
      const doc=captureWorkspaceDocument(c.stage);doc.parentId=resource.sourceDocumentId;
      setMode('select');state.selected.clear();state.selectedBlockIds.clear();
      el('attributeStatus').textContent=`已建立${c.label}工作区。`;
    } catch(error) {el('attributeStatus').textContent=`${c.label}处理失败：${error.message}`;}
    finally {state.generating=false;ui.generationProgress.hidden=true;refreshAll();}
  }
  function save(kind) {
    const c=config[kind];if(state.generating||!workspaceAllows(c.stage))return;
    snapshot();captureWorkspaceDocument(c.stage);refreshAll();
    el('attributeStatus').textContent=`已保存${c.label}为新文件。`;
  }
  function apply() {
    if(state.generating||!workspaceAllows('region-attributes')||!state.project.regionTypes)return;
    const ids=selected();if(!ids.length)return;
    snapshot();state.project.regionTypes=boardAttributes.assign(state.project.regionTypes,ids,el('regionAttributeType').value);
    refreshMetrics();draw();el('attributeStatus').textContent=`已为 ${ids.length} 个地块设置类型。请保存为新文件或保存工程。`;
  }
  function init() {
    if(initialized)return;initialized=true;
    for(const [kind,c] of Object.entries(config)) {
      el(`create${kind}Attributes`)?.addEventListener('click',()=>run(kind));
      el(`save${kind}Attributes`)?.addEventListener('click',()=>save(kind));
      el(`export${kind}Attributes`).addEventListener('click',()=>run(kind,'export'));
      el(`import${kind}Attributes`).addEventListener('change',event=>{
        const file=event.target.files[0];if(file)void run(kind,'import',file);event.target.value='';
      });
      el(`export${kind}AttributeDocument`).addEventListener('change',event=>{
        ensureWorkspace()[c.selection]=event.target.value||null;refresh();
      });
    }
    el('applyRegionAttribute').addEventListener('click',apply);
    el('applyRegionName').addEventListener('click',()=>{
      if(state.generating||!workspaceAllows('region-attributes')||!state.project.regionTypes||!selected().length)return;
      try {
        let resource=boardAttributes.assignName(state.project.regionTypes,selected(),el('regionAttributeName').value);
        if(!el('regionNameItalic').indeterminate)resource=boardAttributes.assignNameItalic(resource,selected(),el('regionNameItalic').checked);
        snapshot();state.project.regionTypes=resource;refreshMetrics();
        el('attributeStatus').textContent='已更新所选地块名称；请保存工作区文件或工程。';
      }catch(error){el('attributeStatus').textContent=error.message;}
    });
    const previewNameStyle=()=>{el('regionAttributeName').style.fontStyle=el('regionNameItalic').checked?'italic':'normal';};
    el('regionNameItalic').addEventListener('change',previewNameStyle);
    el('regionAttributeName').addEventListener('keydown',event=>{
      if((event.ctrlKey||event.metaKey)&&event.key.toLowerCase()==='i'){
        event.preventDefault();const box=el('regionNameItalic');box.indeterminate=false;box.checked=!box.checked;previewNameStyle();
      }
    });
    el('applyRegionNameStyle').addEventListener('click',()=>{
      if(state.generating||!workspaceAllows('region-attributes')||!state.project.regionTypes||!selected().length)return;
      const box=el('regionNameItalic');if(box.indeterminate){el('attributeStatus').textContent='请先选择斜体或正体。';return;}
      const resource=boardAttributes.assignNameItalic(state.project.regionTypes,selected(),box.checked);
      snapshot();state.project.regionTypes=resource;refreshMetrics();el('attributeStatus').textContent='已更新名称样式，保留各地块原名称；请保存工作区文件或工程。';
    });
    const saveDefaults=()=>{
      const value={type:el('defaultRegionType').value,baseTax:Number(el('defaultBaseTax').value),baseIndustry:Number(el('defaultBaseIndustry').value)};
      try {
        if(!el('defaultBaseTax').value.trim()||!el('defaultBaseIndustry').value.trim())throw Error('默认值不能为空');
        const basis={topologyId:'defaults',regions:[]};boardAttributes.createRegions(basis,value);boardAttributes.createEconomy(basis,value);
        snapshot();state.project.attributeDefaults=value;
        if(state.project.regionTypes)state.project.regionTypes={...state.project.regionTypes,defaults:{type:value.type}};
        if(state.project.regionEconomy)state.project.regionEconomy={...state.project.regionEconomy,defaults:{baseTax:value.baseTax,baseIndustry:value.baseIndustry}};
        el('attributeStatus').textContent='默认值已保存；已有地块的类型和经济值未改动。';
      }catch(error){el('attributeStatus').textContent=error.message;}
      refresh();
    };
    for(const id of ['defaultRegionType','defaultBaseTax','defaultBaseIndustry'])el(id).addEventListener('change',saveDefaults);
    el('applyAttributeDefaults').addEventListener('click',()=>{
      if(state.generating||!workspaceAllows('region-attributes')||!selected().length)return;
      const ids=selected(),value=defaults();
      const applyType=el('applyDefaultType').checked,patch={};
      if(el('applyDefaultTax').checked)patch.baseTax=value.baseTax;
      if(el('applyDefaultIndustry').checked)patch.baseIndustry=value.baseIndustry;
      if(!applyType&&!Object.keys(patch).length){el('attributeStatus').textContent='请至少勾选一项需要应用的默认值。';return;}
      const types=applyType?boardAttributes.assign(state.project.regionTypes,ids,value.type):state.project.regionTypes;
      const economy=Object.keys(patch).length?boardAttributes.assignEconomy(state.project.regionEconomy,ids,patch):state.project.regionEconomy;
      snapshot();state.project.regionTypes=types;state.project.regionEconomy=economy;refreshMetrics();draw();
      el('attributeStatus').textContent=`已向 ${ids.length} 个地块应用勾选项的默认值。`;
    });
    el('applyRegionEconomy').addEventListener('click',()=>{
      if(state.generating||!workspaceAllows('region-attributes')||!state.project.regionEconomy||!selected().length)return;
      try {
        if(!el('regionBaseTax').value.trim()||!el('regionBaseIndustry').value.trim())throw Error('请填写基础税收和基础工业');
        const resource=boardAttributes.assignEconomy(state.project.regionEconomy,selected(),{
          baseTax:Number(el('regionBaseTax').value),baseIndustry:Number(el('regionBaseIndustry').value)});
        snapshot();state.project.regionEconomy=resource;refreshMetrics();
        el('attributeStatus').textContent='已更新选中地块的经济表；地块类型表保持独立。请保存文件或工程。';
      } catch(error){el('attributeStatus').textContent=error.message;}
    });
    el('selectAttributeRegions').addEventListener('click',()=>setMode('select'));
    el('showRegionAttributeMarkers').addEventListener('change',draw);
  }
  function refresh() {
    if(!el('attributeStatus'))return;init();
    const workspace=ensureWorkspace(), ids=selected();
    const value=defaults();el('defaultRegionType').value=value.type;el('defaultBaseTax').value=value.baseTax;el('defaultBaseIndustry').value=value.baseIndustry;
    for(const id of ['defaultRegionType','defaultBaseTax','defaultBaseIndustry'])el(id).disabled=state.generating;
    el('applyAttributeDefaults').disabled=state.generating||!workspaceAllows('region-attributes')||!ids.length||!state.project.regionTypes||!state.project.regionEconomy;
    const regionAllowed=workspaceAllows('merged','inset','smoothed','links','region-attributes','link-attributes');
    for(const [kind,c] of Object.entries(config)) {
      const allowed=kind!=='link'?regionAllowed:workspaceAllows('links','link-attributes');
      if(el(`create${kind}Attributes`))el(`create${kind}Attributes`).disabled=state.generating||!allowed||!state.project.regions.length;
      el(`import${kind}Attributes`).disabled=state.generating||!allowed;
      if(el(`save${kind}Attributes`))el(`save${kind}Attributes`).disabled=state.generating||!workspaceAllows(c.stage)||!state.project[c.field];
      const selector=el(`export${kind}AttributeDocument`), resources=workspace.documents.filter(d=>d.stage===c.stage);
      const selection=workspace[c.selection]===undefined?workspace.stageSources[c.stage]:workspace[c.selection];
      const options=[['',`不引用${c.label}`],...resources.map(d=>[d.id,d.name])];
      const version=JSON.stringify(options);
      if(selector.dataset.version!==version){selector.replaceChildren(...options.map(([value,label])=>{
        const option=document.createElement('option');option.value=value;option.textContent=label;return option;
      }));selector.dataset.version=version;}
      selector.value=selection||'';selector.disabled=state.generating;
      el(`export${kind}Attributes`).disabled=state.generating||!workspaceAllows(c.stage)||!state.project[c.field];
    }
    el('applyRegionAttribute').disabled=state.generating||!workspaceAllows('region-attributes')||!ids.length;
    el('applyRegionName').disabled=state.generating||!workspaceAllows('region-attributes')||!ids.length||!state.project.regionTypes;
    el('applyRegionNameStyle').disabled=el('applyRegionName').disabled;
    el('applyRegionEconomy').disabled=state.generating||!workspaceAllows('region-attributes')||!ids.length||!state.project.regionEconomy;
    const resource=state.project.regionTypes;
    if(resource&&workspaceAllows('region-attributes')) {
      const selectedIds=new Set(ids),entries=resource.entries.filter(e=>selectedIds.has(e.sourceRegionId)),types=new Set(entries.map(e=>e.type));
      const names=new Set(entries.map(e=>e.name||''));
      const italics=new Set(entries.map(e=>e.nameItalic===true));
      el('regionNameItalic').checked=italics.size===1&&italics.has(true);el('regionNameItalic').indeterminate=italics.size>1;
      el('regionAttributeName').style.fontStyle=el('regionNameItalic').checked?'italic':'normal';
      if(document.activeElement!==el('regionAttributeName'))el('regionAttributeName').value=names.size===1?[...names][0]:'';
      el('regionAttributeName').placeholder=names.size>1?'多个名称；应用会统一修改':'留空表示无名称';
      el('regionAttributeSelection').textContent=`已选 ${ids.length} 个地块；${types.size===1?boardAttributes.labels[[...types][0]]:types.size?'混合类型':'点击地块选择，Shift 多选'}。`;
      if(types.size===1)el('regionAttributeType').value=[...types][0];
      const counts=new Map();for(const e of resource.entries)counts.set(e.type,(counts.get(e.type)||0)+1);
      el('regionAttributeSummary').textContent=[...counts].map(([type,n])=>`${boardAttributes.labels[type]} ${n}`).join(' · ');
      const economy=state.project.regionEconomy?.entries.filter(e=>selectedIds.has(e.sourceRegionId))||[];
      for(const [key,input] of [['baseTax','regionBaseTax'],['baseIndustry','regionBaseIndustry']]) {
        const values=new Set(economy.map(e=>e[key]));
        el(input).placeholder=values.size>1?'混合':'';
        if(values.size===1)el(input).value=[...values][0];
        else if(values.size>1)el(input).value='';
      }
      el('regionEconomySelection').textContent=economy.length?`已选 ${economy.length} 个地块；基础税收合计 ${economy.reduce((n,e)=>n+e.baseTax,0)}，基础工业合计 ${economy.reduce((n,e)=>n+e.baseIndustry,0)}。`:'经济表尚未建立或未选地块。';
    }
    const links=state.project.linkAttributes;
    if(links&&workspaceAllows('link-attributes')) {
      el('linkAttributeSummary').textContent=`拓扑边连接 ${links.topologyEdges.length} 条；远程连接 ${links.remoteLinks.length} 条。属性字段暂留空。`;
      const sourceToArea=new Map(links.regions.map(r=>[r.sourceRegionId,r.areaId]));
      const linkedIds=globalThis.boardSelection?boardSelection.selectedRegionIds(true):ids;
      const pair=linkedIds.length===2?boardLinks.pairKey(...linkedIds.map(id=>sourceToArea.get(id))):null;
      const kind=pair&&(['topologyEdges','remoteLinks'].find(group=>links[group].some(e=>boardLinks.pairKey(e.first,e.second)===pair)));
      el('linkAttributeSelection').textContent=kind?`所选两块：${kind==='topologyEdges'?'拓扑边连接':'远程连接'}；属性 {}。`:'选择两个地块查看连接类别。';
    }
  }
  function drawMarkers(context) {
    if(!workspaceAllows('region-attributes')||!el('showRegionAttributeMarkers').checked||!state.project.regionTypes)return;
    if(markerCache?.regions!==state.project.regions||markerCache?.cells!==state.project.cells) {
      const cells=new Map(state.project.cells.map(c=>[c.id,c]));const anchors=new Map();
      for(const region of state.project.regions){let biggest,area=-1;
        for(const id of region.cellIds){const cell=cells.get(id);if(cell&&vectorCellArea(cell)>area){biggest=cell;area=vectorCellArea(cell);}}
        const ring=biggest&&cellPolygons(biggest)[0]?.[0];if(ring?.length)anchors.set(region.id,polygonCentroid(ring));
      }
      markerCache={regions:state.project.regions,cells:state.project.cells,anchors};
    }
    const symbols={port:'P','large city':'○','normal city':'●',capital:'★'};
    context.save();context.font=`bold ${14/state.transform.scale}px sans-serif`;context.textAlign='center';context.textBaseline='middle';
    context.lineWidth=3/state.transform.scale;context.strokeStyle='#17222a';context.fillStyle='#ffe293';
    for(const entry of state.project.regionTypes.entries){const p=markerCache.anchors.get(entry.sourceRegionId),symbol=symbols[entry.type];
      if(!p||!symbol)continue;context.strokeText(symbol,p.x,p.y);context.fillText(symbol,p.x,p.y);}
    context.restore();
  }
  async function resourcesForExport(basis,graph) {
    const resources={};
    for(const [kind,c] of Object.entries(config)) {
      const resource=await resourceForExport(kind);if(!resource)continue;
      if(!basis)throw Error('属性资源需要地块拓扑 ID');
      if(kind==='region')resources.regionTypes=boardAttributes.importRegions(basis,resource);
      else if(kind==='economy')resources.regionEconomy=boardAttributes.importEconomy(basis,resource);
      else {
        if(!graph)throw Error('引用链接属性时，必须同时选择对应链接文件');
        resources.linkAttributes=await boardAttributes.importLinks(graph,resource);
      }
    }
    return resources;
  }
  globalThis.boardAttributeUI={refresh,run,save,apply,resourceForExport,resourcesForExport,draw:drawMarkers};
})();
