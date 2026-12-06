"use strict";
(() => {
  const storageKey='wc2-board-selection-brush:v1';
  let index,stroke,cursor,frame;
  const el=id=>document.getElementById(id);
  const enabled=()=>state.mode==='select'&&el('selectionInteraction')?.value==='brush';
  const diameter=()=>Math.max(4,Math.min(240,Number(el('selectionBrushSize')?.value)||40));
  const erase=event=>el('selectionBrushAction')?.value==='erase'||!!(event?.altKey||event?.ctrlKey||event?.metaKey);
  function pointSegmentSquared(p,a,b){
    const dx=b.x-a.x,dy=b.y-a.y,t=Math.max(0,Math.min(1,((p.x-a.x)*dx+(p.y-a.y)*dy)/(dx*dx+dy*dy||1)));
    return (p.x-a.x-t*dx)**2+(p.y-a.y-t*dy)**2;
  }
  function intersects(a,b,c,d){
    const cross=(p,q,r)=>(q.x-p.x)*(r.y-p.y)-(q.y-p.y)*(r.x-p.x);
    const abC=cross(a,b,c),abD=cross(a,b,d),cdA=cross(c,d,a),cdB=cross(c,d,b);
    // Collinear disjoint segments must reach the endpoint-distance test below.
    return ((abC>0&&abD<0)||(abC<0&&abD>0))&&((cdA>0&&cdB<0)||(cdA<0&&cdB>0));
  }
  function inside(point,polygons){
    for(const polygon of polygons){let filled=false;
      for(const ring of polygon)for(let i=0,j=ring.length-1;i<ring.length;j=i++){
        const a=ring[j],b=ring[i];
        if((a.y>point.y)!==(b.y>point.y)&&point.x<(b.x-a.x)*(point.y-a.y)/(b.y-a.y)+a.x)filled=!filled;
      }if(filled)return true;
    }return false;
  }
  function capsuleIntersects(polygons,from,to,radius){
    if(inside(from,polygons)||inside(to,polygons))return true;
    const minX=Math.min(from.x,to.x)-radius,maxX=Math.max(from.x,to.x)+radius;
    const minY=Math.min(from.y,to.y)-radius,maxY=Math.max(from.y,to.y)+radius,r2=radius*radius;
    for(const polygon of polygons)for(const ring of polygon)for(let i=0;i<ring.length;i++){
      const a=ring[i],b=ring[(i+1)%ring.length];
      if(Math.max(a.x,b.x)<minX||Math.min(a.x,b.x)>maxX||Math.max(a.y,b.y)<minY||Math.min(a.y,b.y)>maxY)continue;
      if(intersects(from,to,a,b)||Math.min(pointSegmentSquared(from,a,b),pointSegmentSquared(to,a,b),
          pointSegmentSquared(a,from,to),pointSegmentSquared(b,from,to))<=r2)return true;
    }return false;
  }
  function prepare(){
    const p=state.project;
    if(index?.cells===p.cells&&index.regions===p.regions)return index;
    const owner=new Map(),members=new Map();
    for(const region of p.regions){members.set(region.id,region.cellIds);for(const id of region.cellIds)owner.set(id,region.id);}
    const area=p.workArea||{x:0,y:0,width:p.source.width,height:p.source.height};
    const span=Math.max(.001,Math.sqrt(area.width*area.height/Math.max(1,p.cells.length))),buckets=new Map(),large=[];
    let minBucketX=Infinity,minBucketY=Infinity,maxBucketX=-Infinity,maxBucketY=-Infinity;
    for(const cell of p.cells){
      const polygons=cellPolygons(cell);if(!polygons.length)continue;
      let minX=Infinity,minY=Infinity,maxX=-Infinity,maxY=-Infinity;
      for(const polygon of polygons)for(const ring of polygon)for(const v of ring){minX=Math.min(minX,v.x);maxX=Math.max(maxX,v.x);minY=Math.min(minY,v.y);maxY=Math.max(maxY,v.y);}
      const regionId=owner.get(cell.id)??cell.id; if(!members.has(regionId))members.set(regionId,[cell.id]);
      const record={regionId,polygons,minX,minY,maxX,maxY};
      const x0=Math.floor(minX/span),x1=Math.floor(maxX/span),y0=Math.floor(minY/span),y1=Math.floor(maxY/span);
      minBucketX=Math.min(minBucketX,x0);minBucketY=Math.min(minBucketY,y0);maxBucketX=Math.max(maxBucketX,x1);maxBucketY=Math.max(maxBucketY,y1);
      if((x1-x0+1)*(y1-y0+1)>256){large.push(record);continue;}
      for(let y=y0;y<=y1;y++)for(let x=x0;x<=x1;x++){const key=`${x}|${y}`;if(!buckets.has(key))buckets.set(key,[]);buckets.get(key).push(record);}
    }
    return index={cells:p.cells,regions:p.regions,span,buckets,large,members,minBucketX,minBucketY,maxBucketX,maxBucketY,centerX:area.x+area.width/2};
  }
  function stamp(from,to){
    if(!stroke||state.generating)return false;
    const data=prepare(),radius=diameter()/2/state.transform.scale,world=state.project.source.width;
    const copy=world?Math.round(((from.x+to.x)/2-data.centerX)/world):0;
    let changed=false;
    for(const shift of world?[(copy-1)*world,copy*world,(copy+1)*world]:[0]){
      const a={x:from.x-shift,y:from.y},b={x:to.x-shift,y:to.y};
      const x0=Math.max(data.minBucketX,Math.floor((Math.min(a.x,b.x)-radius)/data.span)),x1=Math.min(data.maxBucketX,Math.floor((Math.max(a.x,b.x)+radius)/data.span));
      const y0=Math.max(data.minBucketY,Math.floor((Math.min(a.y,b.y)-radius)/data.span)),y1=Math.min(data.maxBucketY,Math.floor((Math.max(a.y,b.y)+radius)/data.span));
      const candidates=new Set(data.large);
      for(let y=y0;y<=y1;y++)for(let x=x0;x<=x1;x++)for(const record of data.buckets.get(`${x}|${y}`)||[])candidates.add(record);
      for(const record of candidates){
        if(stroke.visited.has(record.regionId)||record.minX>Math.max(a.x,b.x)+radius||record.maxX<Math.min(a.x,b.x)-radius||
          record.minY>Math.max(a.y,b.y)+radius||record.maxY<Math.min(a.y,b.y)-radius)continue;
        const ids=data.members.get(record.regionId);
        if(stroke.erase?!ids.some(id=>state.selected.has(id)):ids.every(id=>state.selected.has(id)))continue;
        if(!capsuleIntersects(record.polygons,a,b,radius))continue;
        stroke.visited.add(record.regionId);
        for(const id of ids){if(stroke.erase)state.selected.delete(id);else state.selected.add(id);}
        changed=true;
      }
    }
    return changed;
  }
  function flush(){
    if(!stroke)return;
    let changed=false;
    for(const point of stroke.queue){changed=stamp(stroke.last,point)||changed;stroke.last=point;}
    stroke.queue.length=0;
    if(changed){
      const count=globalThis.boardSelection?boardSelection.selectedRegionIds().length:0;
      if(count)ui.blockCellCount.value=count;
      refreshMetrics();scheduleDraw();
    }
  }
  function begin(point,event={}){
    if(!enabled())return false;
    if(state.generating)return true;
    stroke={last:point,queue:[point],visited:new Set(),erase:erase(event)};cursor={screen:mapToScreen(point),erase:stroke.erase};
    flush();preview();return true;
  }
  function move(point,event={},within=true){
    cursor=enabled()&&within?{screen:mapToScreen(point),erase:stroke?.erase??erase(event)}:null;
    if(stroke&&within){stroke.last??=point;stroke.queue.push(point);if(!frame)frame=requestAnimationFrame(()=>{frame=null;flush();});}
    else if(stroke){flush();stroke.last=null;}
    preview();
  }
  function end(point,event={},within=true){
    if(!stroke)return false;
    if(frame){cancelAnimationFrame(frame);frame=null;}
    if(within){stroke.last??=point;stroke.queue.push(point);}flush();stroke=null;cursor=enabled()&&within?{screen:mapToScreen(point),erase:erase(event)}:null;preview();
    return true;
  }
  function cancel(){if(frame)cancelAnimationFrame(frame);frame=null;stroke=null;cursor=null;preview();}
  function preview(){
    const node=el('selectionBrushPreview');if(!node)return;
    node.hidden=!enabled()||!cursor;if(node.hidden)return;
    node.style.width=node.style.height=`${diameter()}px`;node.style.left=`${cursor.screen.x}px`;node.style.top=`${cursor.screen.y}px`;
    node.classList.toggle('erase',cursor.erase);
  }
  function refresh(){
    if(!el('selectionInteraction'))return;
    el('selectionInteraction').disabled=(state.selectionKind||'select')!=='select';
    el('selectionBrushControls').hidden=el('selectionInteraction').value!=='brush'||(state.selectionKind||'select')!=='select';
    el('selectionBrushSizeValue').textContent=`${diameter()} px`;
    if(state.mode==='select')canvas.style.cursor=enabled()?'crosshair':'default';preview();
  }
  addEventListener('DOMContentLoaded',()=>{
    let saved;try{saved=JSON.parse(localStorage.getItem(storageKey));}catch{}
    if(saved){if(['click','brush'].includes(saved.interaction))el('selectionInteraction').value=saved.interaction;
      if(Number.isFinite(saved.size))el('selectionBrushSize').value=Math.max(4,Math.min(240,saved.size));}
    el('selectionBrushSizeNumber').value=diameter();
    const save=()=>{try{localStorage.setItem(storageKey,JSON.stringify({interaction:el('selectionInteraction').value,size:diameter()}));}catch{}};
    el('selectionInteraction').addEventListener('change',()=>{cancel();setMode('select');refresh();save();drawSelection();});
    function drawSelection(){refreshMetrics();scheduleDraw();}
    for(const id of ['selectionBrushSize','selectionBrushSizeNumber'])el(id).addEventListener('input',()=>{
      const raw=Number(el(id).value);if(id==='selectionBrushSizeNumber'&&(!el(id).value.trim()||!Number.isFinite(raw)||raw<4||raw>240))return;
      const value=Math.round(Math.max(4,Math.min(240,raw||4)));el('selectionBrushSize').value=value;el('selectionBrushSizeNumber').value=value;
      refresh();save();
    });
    el('selectionBrushSizeNumber').addEventListener('change',()=>{
      const value=Math.round(Math.max(4,Math.min(240,Number(el('selectionBrushSizeNumber').value)||diameter())));
      el('selectionBrushSize').value=value;el('selectionBrushSizeNumber').value=value;refresh();save();
    });
    el('selectionBrushAction').addEventListener('change',cancel);
    canvas.addEventListener('pointerleave',()=>{cursor=null;preview();});
    canvas.addEventListener('pointercancel',()=>{cancel();state.pointer=null;state.dragStart=state.dragCurrent=null;scheduleDraw();});
    addEventListener('blur',cancel);refresh();
  });
  globalThis.boardSelectionBrush={enabled,begin,move,end,cancel,refresh,capsuleIntersects,invalidate:()=>{index=null;}};
})();
