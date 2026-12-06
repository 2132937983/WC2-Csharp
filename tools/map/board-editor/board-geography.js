"use strict";
(() => {
  const key=(a,b)=>boardLinks.pairKey(a,b);
  function validRiverWidth(value){return value===null||(typeof value==='number'&&Number.isFinite(value)&&value>=.1&&value<=8);}
  function domain(kind){
    kind=String(kind??'').trim().toLowerCase();
    if(['land','island','mainland'].includes(kind))return 'land';
    if(['ocean','sea','water','lake','inland-water','inland water'].includes(kind))return 'sea';
    return null;
  }
  function cellArea(cell){
    if(Number.isFinite(cell.area)&&cell.area>0)return cell.area;
    let area=0;
    for(const polygon of cell.polygons||(cell.polygon?[[cell.polygon]]:[]))for(const [index,ring] of polygon.entries()){
      let twice=0;for(let i=0,j=ring.length-1;i<ring.length;j=i++)twice+=(ring[j].x??ring[j][0])*(ring[i].y??ring[i][1])-(ring[i].x??ring[i][0])*(ring[j].y??ring[j][1]);
      area+=(index?-1:1)*Math.abs(twice)/2;
    }
    return area>0?area:cell.atomicCellIds?.length||1;
  }
  function mapping(basis,file){
    if(!file||file.topologyId!==basis.topologyId||!Array.isArray(file.regions)||file.regions.length!==basis.regions.length)throw Error('地理表与当前地块拓扑不匹配');
    const seen=new Set();for(const r of file.regions){
      if(!Number.isInteger(r.areaId)||seen.has(r.areaId)||basis.regions[r.areaId]?.sourceRegionId!==r.sourceRegionId)throw Error('地理表 ID 对应表不匹配');seen.add(r.areaId);
    }
  }
  function createRegions(project,basis){
    const cells=new Map(project.cells.map(c=>[c.id,c])),regions=new Map(project.regions.map(r=>[r.id,r]));
    return {format:'wc2-region-geography',version:1,topologyId:basis.topologyId,regions:basis.regions.map(r=>({...r})),
      entries:basis.regions.map(r=>{
        const votes={land:0,sea:0};
        for(const id of regions.get(r.sourceRegionId)?.cellIds||[]){const cell=cells.get(id),kind=domain(cell?.domainKind??cell?.kind);if(kind)votes[kind]+=cellArea(cell);}
        return {...r,domain:votes.land||votes.sea?votes.sea>votes.land?'sea':'land':null};
      })};
  }
  function importRegions(basis,file){
    if(file?.format!=='wc2-region-geography'||file.version!==1||!Array.isArray(file.entries))throw Error('不是受支持的地块地理表');
    mapping(basis,file);if(file.entries.length!==basis.regions.length)throw Error('地块地理表记录不完整');
    const entries=new Map();for(const r of file.entries){
      if(!Number.isInteger(r.areaId)||entries.has(r.areaId)||basis.regions[r.areaId]?.sourceRegionId!==r.sourceRegionId||![null,'land','sea'].includes(r.domain))throw Error('地块地理记录无效或重复');
      entries.set(r.areaId,{...basis.regions[r.areaId],domain:r.domain});
    }
    return {format:file.format,version:1,topologyId:basis.topologyId,regions:basis.regions.map(r=>({...r})),entries:basis.regions.map(r=>entries.get(r.areaId))};
  }
  function assignRegions(resource,ids,value){
    if(!['land','sea'].includes(value))throw Error('请选择陆地或水域');
    const selected=new Set(ids),known=new Set(resource.regions.map(r=>r.sourceRegionId));
    for(const id of selected)if(!known.has(id))throw Error('选中地块不属于该地理表');
    return {...resource,entries:resource.entries.map(r=>selected.has(r.sourceRegionId)?{...r,domain:value}:r)};
  }
  function riverIndex(paths,area){
    const size=16,buckets=new Map(),segments=[];
    for(const path of paths)for(let i=1;i<path.length;i++){
      const a=path[i-1],b=path[i];
      if(area&&(Math.max(a.x,b.x)<area.x||Math.min(a.x,b.x)>area.x+area.width||Math.max(a.y,b.y)<area.y||Math.min(a.y,b.y)>area.y+area.height))continue;
      const segment={a,b};segments.push(segment);
      for(let y=Math.floor(Math.min(a.y,b.y)/size);y<=Math.floor(Math.max(a.y,b.y)/size);y++)
        for(let x=Math.floor(Math.min(a.x,b.x)/size);x<=Math.floor(Math.max(a.x,b.x)/size);x++){
          const k=`${x}|${y}`;if(!buckets.has(k))buckets.set(k,[]);buckets.get(k).push(segment);
        }
    }
    return {size,buckets};
  }
  function pointDistance(p,a,b){const dx=b.x-a.x,dy=b.y-a.y,t=Math.max(0,Math.min(1,((p.x-a.x)*dx+(p.y-a.y)*dy)/(dx*dx+dy*dy||1)));return Math.hypot(p.x-a.x-t*dx,p.y-a.y-t*dy);}
  function riverContact(edge,first,second,index){
    const explicit=edge.geography?.river??edge.river??(edge.rankType==='river'?true:undefined);if(typeof explicit==='boolean')return explicit;
    if(!(edge.rank>0)&&edge.rankType!=='geographic')return false;
    const contacts=edge.segments?.length?edge.segments:first?.center&&second?.center?[{a:first.center,b:second.center,legacy:true}]:[];
    const tolerance=.003;
    for(const contact of contacts){
      const {a,b}=contact,candidates=new Set();
      for(let y=Math.floor((Math.min(a.y,b.y)-tolerance)/index.size);y<=Math.floor((Math.max(a.y,b.y)+tolerance)/index.size);y++)
        for(let x=Math.floor((Math.min(a.x,b.x)-tolerance)/index.size);x<=Math.floor((Math.max(a.x,b.x)+tolerance)/index.size);x++)
          for(const segment of index.buckets.get(`${x}|${y}`)||[])candidates.add(segment);
      for(const source of candidates){
        const dx=b.x-a.x,dy=b.y-a.y,sx=source.b.x-source.a.x,sy=source.b.y-source.a.y;
        if(contact.legacy){
          const cross=dx*sy-dy*sx;if(Math.abs(cross)<1e-12)continue;
          const ox=source.a.x-a.x,oy=source.a.y-a.y,t=(ox*sy-oy*sx)/cross,u=(ox*dy-oy*dx)/cross;
          if(t>=0&&t<=1&&u>=0&&u<=1)return true;
        }else{
          // Only classify an existing authoritative contact. A point crossing
          // (e.g. a national border crossing a river) is not a river boundary.
          const length=Math.hypot(dx,dy),other=Math.hypot(sx,sy);
          if(!length||!other||Math.abs(dx*sy-dy*sx)>length*other*.003)continue;
          const mid={x:(a.x+b.x)/2,y:(a.y+b.y)/2};
          if(pointDistance(mid,source.a,source.b)<=tolerance)return true;
          const smid={x:(source.a.x+source.b.x)/2,y:(source.a.y+source.b.y)/2};
          if(pointDistance(smid,a,b)<=tolerance)return true;
        }
      }
    }return false;
  }
  async function sourceContacts(project,riverPaths=[],yieldTask=async()=>{},progress=()=>{}){
    const owner=new Map(),kind=new Map(),result=new Map(),needed=new Set(),atom=new Map();
    for(const region of project.regions)for(const id of region.cellIds)owner.set(id,region.id);
    let maxId=0,count=0;
    for(const cell of project.cells){kind.set(cell.id,domain(cell.domainKind??cell.kind));for(const id of cell.atomicCellIds||[]){maxId=Math.max(maxId,id);count++;}}
    const dense=maxId<Math.max(1024,count*2)&&maxId<30000000?new Uint32Array(maxId+1):null,sparse=dense?null:new Map();
    for(const [index,cell] of project.cells.entries())for(const id of cell.atomicCellIds||[]){if(dense)dense[id]=index+1;else sparse.set(id,index+1);}
    const cellAt=id=>project.cells[(dense?dense[id]:sparse.get(id))-1];
    for(const edge of project.atomicTopology?.edges||[])if(edge.rank>0&&!edge.segments?.length){needed.add(edge.first);needed.add(edge.second);}
    for(const a of project.hexWorkspace?.atoms||[])if(needed.has(a.id))atom.set(a.id,a);
    const rivers=riverIndex(riverPaths,project.workArea);
    const edges=project.atomicTopology?.edges||[];
    for(let i=0;i<edges.length;i++){
      if(i%32768===0){progress(i,edges.length);await yieldTask();}
      const edge=edges[i];if(edge.length===0)continue;
      const a=cellAt(edge.first),b=cellAt(edge.second);if(a===b)continue;
      const first=owner.get(a?.id),second=owner.get(b?.id);
      if(first==null||second==null||first===second)continue;
      const pair=key(first,second),value=result.get(pair)||{coast:false,river:false};
      const firstKind=kind.get(a.id),secondKind=kind.get(b.id);
      value.coast ||= edge.geography?.coast===true||(firstKind!=null&&secondKind!=null&&firstKind!==secondKind);
      value.river ||= riverContact(edge,atom.get(edge.first),atom.get(edge.second),rivers);
      result.set(pair,value);
    }
    return result;
  }
  async function createLinks(project,graph,riverPaths=[],options={}){
    const shape=await boardAttributes.createLinks(graph),contacts=await sourceContacts(project,riverPaths,options.yieldTask,options.progress);
    const entry=(e,physical)=>{
      const flags=physical?contacts.get(key(graph.regions[e.first].sourceRegionId,graph.regions[e.second].sourceRegionId)):null;
      return {first:e.first,second:e.second,coast:!!flags?.coast,river:!!flags?.river};
    };
    return {format:'wc2-link-geography',version:1,topologyId:graph.topologyId,linksId:shape.linksId,regions:shape.regions,
      topologyEdges:shape.topologyEdges.map(e=>entry(e,true)),remoteLinks:shape.remoteLinks.map(e=>entry(e,false))};
  }
  async function importLinks(graph,file){
    if(file?.format!=='wc2-link-geography'||file.version!==1)throw Error('不是受支持的链接地理表');
    mapping(graph,file);const shape=await boardAttributes.createLinks(graph);
    if(file.linksId!==shape.linksId)throw Error('链接地理表不属于当前链接版本，请重置地理属性');
    const result={format:file.format,version:1,topologyId:graph.topologyId,linksId:shape.linksId,regions:shape.regions};
    for(const group of ['topologyEdges','remoteLinks']){
      const allowed=new Set(shape[group].map(e=>key(e.first,e.second))),seen=new Set();
      if(!Array.isArray(file[group])||file[group].length!==allowed.size)throw Error('链接地理记录不完整');
      result[group]=file[group].map(e=>{
        const pair=key(e.first,e.second);
        if(!Number.isInteger(e.first)||!Number.isInteger(e.second)||!allowed.has(pair)||seen.has(pair)||typeof e.coast!=='boolean'||typeof e.river!=='boolean')throw Error('链接地理记录无效或重复');
        if(e.riverWidthScale!==undefined&&!validRiverWidth(e.riverWidthScale))throw Error('河流粗细倍数必须为 0.1～8，或留空使用默认值');
        seen.add(pair);return {first:Math.min(e.first,e.second),second:Math.max(e.first,e.second),coast:e.coast,river:e.river,
          ...(e.riverWidthScale!==undefined?{riverWidthScale:e.riverWidthScale}:{})};
      });
    }return result;
  }
  function assignLinks(resource,pairs,patch){
    for(const [name,value] of Object.entries(patch))if(name==='riverWidthScale'?!validRiverWidth(value):!['coast','river'].includes(name)||typeof value!=='boolean')throw Error('链接地理属性无效；河流粗细倍数范围为 0.1～8');
    const selected=new Set(pairs.map(([a,b])=>key(a,b))),known=new Set([...resource.topologyEdges,...resource.remoteLinks].map(e=>key(e.first,e.second)));
    for(const pair of selected)if(!known.has(pair))throw Error('选择的连接不属于当前链接地理表');
    const edit=edges=>edges.map(e=>selected.has(key(e.first,e.second))?{...e,...patch}:e);
    return {...resource,topologyEdges:edit(resource.topologyEdges),remoteLinks:edit(resource.remoteLinks)};
  }
  globalThis.boardGeography={domain,createRegions,importRegions,assignRegions,sourceContacts,createLinks,importLinks,assignLinks};
})();
