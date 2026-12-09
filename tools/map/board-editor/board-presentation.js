"use strict";
(() => {
  function create(areas,topologyId,triangulation){
    if(triangulation[0]!==areas.length)throw Error('渲染点地块数量不匹配');
    let cursor=1;
    const entries=areas.map(area=>{
      const triangles=triangulation[cursor++];let largest=-1,total=0,fallback;
      for(let t=0;t<triangles;t++){
        const [ax,ay,bx,by,cx,cy]=triangulation.slice(cursor,cursor+6);cursor+=6;
        const size=Math.abs((bx-ax)*(cy-ay)-(by-ay)*(cx-ax))/2;total+=size;
        if(size>largest){largest=size;fallback=[(ax+bx+cx)/3,(ay+by+cy)/3];}
      }
      const rings=area.geometry.flat(),points=rings.flat();
      let minX=Infinity,minY=Infinity,maxX=-Infinity,maxY=-Infinity;
      for(const p of points){minX=Math.min(minX,p[0]);minY=Math.min(minY,p[1]);maxX=Math.max(maxX,p[0]);maxY=Math.max(maxY,p[1]);}
      const width=maxX-minX,height=maxY-minY,span=Math.sqrt(total),candidates=[];
      function contains(p){return area.geometry.some(polygon=>{
        let inside=false;for(const ring of polygon)for(let i=0,j=ring.length-1;i<ring.length;j=i++){
          const a=ring[j],b=ring[i];if((a[1]>p[1])!==(b[1]>p[1])&&p[0]<(b[0]-a[0])*(p[1]-a[1])/(b[1]-a[1])+a[0])inside=!inside;
        }return inside;
      });}
      function add(p){if(!contains(p))return;let clearance=Infinity;
        for(const ring of rings)for(let i=0;i<ring.length;i++){
          const a=ring[i],b=ring[(i+1)%ring.length],dx=b[0]-a[0],dy=b[1]-a[1],t=Math.max(0,Math.min(1,((p[0]-a[0])*dx+(p[1]-a[1])*dy)/(dx*dx+dy*dy||1e-20)));
          clearance=Math.min(clearance,Math.hypot(p[0]-a[0]-t*dx,p[1]-a[1]-t*dy));
        }candidates.push({point:p,clearance});
      }
      add(fallback);for(let y=1;y<10;y++)for(let x=1;x<10;x++)add([minX+width*x/10,minY+height*y/10]);
      if(!candidates.length)throw Error(`地块 ${area.id} 无法放置内部渲染点`);
      const center=candidates.reduce((a,b)=>a.clearance>=b.clearance?a:b),clearance=center.clearance;
      const army=center.point;
      const near=target=>candidates.filter(p=>p.clearance>=clearance*.2).reduce((a,b)=>{
        const distance=p=>(p.point[0]-target[0])**2+(p.point[1]-target[1])**2;return distance(a)<=distance(b)?a:b;
      }).point;
      const building=near([army[0]-span*.32,army[1]-span*.25]);
      const marker=near([army[0]-span*.28,army[1]+span*.28]);
      return {areaId:area.id,sourceRegionId:area.sourceRegionId,
        army:[...army],flag:[...building],
        marker,label:[marker[0]+span*.18,marker[1]+span*.085],building,
        installation:near([army[0]+span*.3,army[1]+span*.28])};
    });
    if(cursor!==triangulation.length)throw Error('渲染点三角网格记录不匹配');
    return {format:'wc2-region-presentation',version:1,coordinateSpace:'map-local',topologyId,entries};
  }
  function contains(geometry,p){return geometry.some(polygon=>{
    let inside=false;for(const ring of polygon)for(let i=0,j=ring.length-1;i<ring.length;j=i++){
      const a=ring[j],b=ring[i];if((a[1]>p[1])!==(b[1]>p[1])&&p[0]<(b[0]-a[0])*(p[1]-a[1])/(b[1]-a[1])+a[0])inside=!inside;
    }return inside;
  });}
  function importTable(areas,topologyId,geometryRevision,file){
    if(file?.format!=='wc2-region-presentation'||file.version!==1||file.coordinateSpace!=='map-local'||file.topologyId!==topologyId||
      (file.geometryRevision&&file.geometryRevision!==geometryRevision)||!Array.isArray(file.entries)||file.entries.length!==areas.length)
      throw Error('渲染点表与当前最终边界或地块拓扑不匹配');
    const byId=new Map(areas.map(a=>[a.id,a])),seen=new Set();
    const entries=file.entries.map(e=>{
      const area=byId.get(e.areaId);if(!area||area.sourceRegionId!==e.sourceRegionId||seen.has(e.areaId))throw Error('渲染点地块 ID 对应表无效或重复');
      seen.add(e.areaId);const entry={areaId:e.areaId,sourceRegionId:e.sourceRegionId};
      for(const name of ['army','marker','flag','label','building','installation']){
        const p=name==='installation'?(e.installation??e.building):e[name];if(!Array.isArray(p)||p.length!==2||!p.every(Number.isFinite))throw Error('渲染点坐标无效');
        if(name!=='label'&&!contains(area.geometry,p))throw Error(`地块 ${e.areaId} 的 ${name} 点在区域外或孔洞中`);
        entry[name]=[...p];
      }return entry;
    }).sort((a,b)=>a.areaId-b.areaId);
    return {...file,geometryRevision,entries};
  }
  function move(resource,area,role,point){
    if(!['army','marker','flag','installation'].includes(role)||point.length!==2||!point.every(Number.isFinite)||!contains(area.geometry,point))throw Error('请把点放在所属地块内部');
    return {...resource,entries:resource.entries.map(e=>{
      if(e.areaId!==area.id||e.sourceRegionId!==area.sourceRegionId)return e;
      if(role!=='marker')return {...e,[role]:[...point]};
      const delta=[point[0]-e.marker[0],point[1]-e.marker[1]],shift=p=>[p[0]+delta[0],p[1]+delta[1]];
      return {...e,marker:[...point],label:shift(e.label)};
    })};
  }
  globalThis.boardPresentation={create,contains,importTable,move};
})();
