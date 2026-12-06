"use strict";
(() => {
  let cache;
  const pairKey=(a,b)=>a<b?`${a}|${b}`:`${b}|${a}`;
  const kind=()=>['select','edge','block'].includes(state.mode)?state.mode:state.selectionKind||'select';
  function selectedRegionIds(includeEdges=false) {
    if(kind()==='edge')return includeEdges?[...new Set([...(state.selectedEdges?.values()||[])].flatMap(e=>e.regionIds))]:[];
    if(kind()==='block'){
      const byId=new Map(state.project.cells.map(c=>[c.id,c]));
      return state.project.regions.filter(r=>r.cellIds.some(id=>state.selectedBlockIds.has(byId.get(id)?.isolationBlockId))).map(r=>r.id);
    }
    return state.project.regions.filter(r=>r.cellIds.some(id=>state.selected.has(id))).map(r=>r.id);
  }
  function changedMode(mode) {
    if(!['select','edge','block'].includes(mode))return;
    if(state.selectionKind!==mode){
      if(mode!=='select')state.selected.clear();
      if(mode!=='block')state.selectedBlockIds.clear();
      if(mode!=='edge')state.selectedEdges?.clear();
    }
    state.selectionKind=mode;
  }
  function topology() {
    const project=state.project;
    if(cache?.cells===project.cells&&cache.regions===project.regions&&cache.topology===project.atomicTopology)return cache;
    state.selectedEdges?.clear();
    const cellOwner=new Map(),byCell=new Map(project.cells.map(c=>[c.id,c])),atomOwner=new Map(),records=new Map(),pairs=new Set(),neighbors=new Map(),ranks=new Map();
    for(const r of project.regions)for(const id of r.cellIds)cellOwner.set(id,r.id);
    for(const c of project.cells)for(const id of c.atomicCellIds||[])atomOwner.set(id,cellOwner.get(c.id));
    for(const e of project.atomicTopology?.edges||[]){
      const a=atomOwner.get(e.first),b=atomOwner.get(e.second);if(a!=null&&b!=null&&a!==b){
        const key=pairKey(a,b);pairs.add(key);ranks.set(key,Math.max(ranks.get(key)||0,e.rank||0));
        if(!neighbors.has(a))neighbors.set(a,new Set());if(!neighbors.has(b))neighbors.set(b,new Set());
        neighbors.get(a).add(b);neighbors.get(b).add(a);
      }
    }
    // Geometry supplies the hit shape only. It never adds pairs to this graph.
    for(const region of project.regions){
      let minX=Infinity,minY=Infinity,maxX=-Infinity,maxY=-Infinity;
      const raw=region.outline?.length?region.outline:null;
      if(raw)for(const polygon of raw)for(const ring of polygon)for(const p of ring){minX=Math.min(minX,p[0]);minY=Math.min(minY,p[1]);maxX=Math.max(maxX,p[0]);maxY=Math.max(maxY,p[1]);}
      else for(const id of region.cellIds)for(const polygon of cellPolygons(byCell.get(id)))for(const ring of polygon)for(const p of ring){minX=Math.min(minX,p.x);minY=Math.min(minY,p.y);maxX=Math.max(maxX,p.x);maxY=Math.max(maxY,p.y);}
      records.set(region.id,{region,minX,minY,maxX,maxY,segments:null});
    }
    cache={cells:project.cells,regions:project.regions,topology:project.atomicTopology,records,byCell,pairs,neighbors,ranks,shared:new Map(),segmentOrder:new Map()};
    return cache;
  }
  const pointKey=p=>`${p.x.toFixed(5)},${p.y.toFixed(5)}`;
  function segments(record,data){
    if(record.segments)return record.segments;
    const polygons=record.region.outline?.length?coordinatesToPoints(record.region.outline)
      :record.region.cellIds.flatMap(id=>cellPolygons(data.byCell.get(id)));
    const segments=new Map();
    for(const polygon of polygons)for(const ring of polygon)for(let i=0;i<ring.length;i++){
      const a=ring[i],b=ring[(i+1)%ring.length],ka=pointKey(a),kb=pointKey(b);if(ka===kb)continue;
      const key=ka<kb?`${ka}|${kb}`:`${kb}|${ka}`;
      if(segments.has(key))segments.delete(key);else segments.set(key,{a,b});
    }
    data.segmentOrder.set(record.region.id,true);
    if(data.segmentOrder.size>64){const oldest=data.segmentOrder.keys().next().value;data.segmentOrder.delete(oldest);data.records.get(oldest).segments=null;}
    return record.segments=segments;
  }
  function shared(data,a,b){
    const key=pairKey(a,b);if(data.shared.has(key))return data.shared.get(key);
    const first=segments(data.records.get(a),data),second=segments(data.records.get(b),data);
    const result=[...first].filter(([key])=>second.has(key)).map(([,edge])=>edge);
    data.shared.set(key,result);if(data.shared.size>128)data.shared.delete(data.shared.keys().next().value);return result;
  }
  function distance(point,edge,offset){
    const x=point.x-offset,y=point.y,dx=edge.b.x-edge.a.x,dy=edge.b.y-edge.a.y;
    const t=Math.max(0,Math.min(1,((x-edge.a.x)*dx+(y-edge.a.y)*dy)/(dx*dx+dy*dy||1)));
    return Math.hypot(x-edge.a.x-t*dx,y-edge.a.y-t*dy);
  }
  function pick(point,additive=false){
    if(state.generating)return;
    const data=topology(),radius=10/state.transform.scale,width=state.project.source.width,near=[];
    for(const [id,r] of data.records){
      const offset=width?Math.round((point.x-(r.minX+r.maxX)/2)/width)*width:0;
      if(point.x>=r.minX+offset-radius&&point.x<=r.maxX+offset+radius&&point.y>=r.minY-radius&&point.y<=r.maxY+radius)near.push({id,offset});
    }
    let best;
    const nearby=new Map(near.map(r=>[r.id,r]));
    for(const a of near)for(const id of data.neighbors.get(a.id)||[]){
      const b=nearby.get(id);if(!b||a.id>=b.id)continue;
      const key=pairKey(a.id,b.id);
      for(const edge of shared(data,a.id,b.id)){
        const d=distance(point,edge,a.offset);
        if(d<=radius&&(!best||d<best.distance))best={key,regionIds:[a.id,b.id],segments:shared(data,a.id,b.id),offset:a.offset,distance:d,rank:data.ranks.get(key)||0};
      }
    }
    state.selectedEdges??=new Map();if(!additive)state.selectedEdges.clear();
    if(best){if(additive&&state.selectedEdges.has(best.key))state.selectedEdges.delete(best.key);else state.selectedEdges.set(best.key,best);}
    refreshMetrics();draw();
    if(!best)ui.validationText.textContent='请靠近地块间的共享边点击（容差 10 像素）；仅选择底层拓扑中存在的边。';
  }
  function refresh(){
    const selector=document.getElementById('selectionMode');if(!selector)return;
    if(state.selectedEdges?.size&&(cache?.cells!==state.project.cells||cache?.regions!==state.project.regions))state.selectedEdges.clear();
    selector.value=state.selectionKind||'select';selector.classList.toggle('active',['select','edge','block'].includes(state.mode));
    const ids=selectedRegionIds(),edgeCount=state.selectedEdges?.size||0;
    document.getElementById('selectionSummary').textContent=kind()==='edge'?`已选 ${edgeCount} 条边；${selectedRegionIds(true).length} 个端侧地块。选边不支持重新划分。`
      :kind()==='block'?`已选 ${state.selectedBlockIds.size} 个隔离分区，包含 ${ids.length} 个逻辑地块。属性操作作用于这些地块。`
      :`已选 ${ids.length} 个逻辑地块。Shift 可多选；属性操作与当前选择同步。`;
    const editable=workspaceAllows('hex')&&!state.generating;
    document.getElementById('applyBlockCountButton').disabled=kind()==='edge'||!editable||!ids.length;
    document.getElementById('applyBlockCountButton').textContent=kind()==='block'?'按面积重划分所选隔离分区':'重划分所选地块的范围';
    document.getElementById('adjustSelectedEdge').disabled=!editable||kind()!=='edge'||edgeCount!==1;
  }
  function drawEdges(context){
    if(!state.selectedEdges?.size)return;
    if(cache?.cells!==state.project.cells||cache?.regions!==state.project.regions){state.selectedEdges.clear();return;}
    context.save();context.lineCap=context.lineJoin='round';
    for(const [width,color] of [[7,'rgba(255,216,122,.22)'],[3,'#ffe293']]){
      context.lineWidth=width/state.transform.scale;context.strokeStyle=color;context.beginPath();
      for(const edge of state.selectedEdges.values())for(const segment of edge.segments){context.moveTo(segment.a.x+edge.offset,segment.a.y);context.lineTo(segment.b.x+edge.offset,segment.b.y);}
      context.stroke();
    }context.restore();
  }
  async function repartition(){
    if(kind()==='edge'||state.generating)return;
    if(kind()==='block')return applyBlockTarget();
    const ids=selectedRegionIds(),count=Number(ui.blockCellCount.value);
    if(!workspaceAllows('hex')||!ids.length)return;
    if(!Number.isInteger(count)||count<1||count>60000){showTaskComplete('总地块数须为 1～60000 的整数','不能重新划分');return;}
    return runHexPartition({plans:[{regionIds:ids,count}]});
  }
  function beginAdjust(){
    if(state.generating||!workspaceAllows('hex')||state.selectedEdges?.size!==1)return;
    const edge=state.selectedEdges.values().next().value;
    if(edge.rank>=2&&!confirm('这次重画将改变国家或地理／海陆边界两侧的地块划分。是否继续？'))return;
    state.edgeAdjustment={regionIds:[...edge.regionIds],offset:edge.offset};setMode('edge-redraw');
    ui.validationText.textContent='在这两个地块的合并范围上拖画一条完整切线，从范围外开始、到范围外结束；成功后一次性替换原边。';
  }
  async function finishAdjust(path){
    const edit=state.edgeAdjustment;state.edgeAdjustment=null;if(!edit)return;
    setMode('select');await runHexPartition({plans:[{regionIds:edit.regionIds,count:2}],path:path.map(p=>({...p,x:p.x-(edit.offset||0)}))});
  }
  addEventListener('DOMContentLoaded',()=>{
    const selector=document.getElementById('selectionMode');
    document.getElementById('adjustSelectedEdge').addEventListener('click',beginAdjust);
    selector.addEventListener('pointerdown',()=>{setMode(selector.value);refreshMetrics();draw();});
    selector.addEventListener('change',()=>{setMode(selector.value);refreshMetrics();draw();});
    document.getElementById('clearCurrentSelection').addEventListener('click',()=>{
      state.selected.clear();state.selectedBlockIds.clear();state.selectedEdges?.clear();state.selectedAuxiliaryPathIds.clear();refreshMetrics();draw();
    });
  });
  globalThis.boardSelection={kind,selectedRegionIds,changedMode,pick,refresh,draw:drawEdges,repartition,beginAdjust,finishAdjust};
})();
