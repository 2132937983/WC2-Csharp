"use strict";

async function partitionHexWorkspace(input, command, nativePartition, booleanGeometry, report=()=>{}) {
  const session=new HexMergeSession(input,booleanGeometry,report);
  const plans=command.plans || [],claimed=new Set();
  if(!plans.length)throw Error('请选择要拆分的地块或要重划分的隔离区块');
  for(const plan of plans) {
    if(!Number.isInteger(plan.count)||plan.count<1||plan.count>60000)throw Error('目标地块数必须是 1～60000 的整数');
    if(!plan.regionIds?.length)throw Error('选区没有逻辑地块');
    for(const id of plan.regionIds) {
      if(claimed.has(id)||!session.regions.has(id))throw Error('重划分范围重叠或地块不存在');
      claimed.add(id);
    }
  }
  let nextRegion=input.regions.reduce((max,region)=>Math.max(max,region.id),-1)+1;
  const affectedRegionIds=[],fragmentCounts=[];
  let requestedCount=0,completed=0;
  for(const plan of plans) {
    const atomIds=plan.regionIds.flatMap(id=>[...session.byRegion.get(id)]);
    const index=new Map(atomIds.map((id,index)=>[id,index]));
    const atoms=atomIds.map(id=>session.atoms.get(id));
    const edges=session.edges.filter(edge=>index.has(edge.first)&&index.has(edge.second))
      .map(edge=>[index.get(edge.first),index.get(edge.second)]);
    report('按 Hex 邻接重新分组',completed,plans.length);
    const labels=await nativePartition(atoms,edges,plan.count,command.path||[],((command.randomSeed||1)+completed)>>>0,
      command.shapeRandomness||0);
    if(labels.length!==atoms.length||new Set(labels).size!==plan.count)throw Error('后端分组数量与指定数量不一致，未提交');
    const groups=Array.from({length:plan.count},()=>[]);
    labels.forEach((label,index)=>{
      if(!Number.isInteger(label)||label<0||label>=plan.count)throw Error('后端返回无效分组');
      groups[label].push(atoms[index]);
    });
    const replacements=[];
    for(const group of groups) {
      const votes=new Map(),kinds=new Map();
      for(const atom of group) {
        const old=session.regions.get(atom.owner),area=atom.area||HexMergeSession.geometryArea([await session.ensureShape(atom)]);
        kinds.set(old.kind,(kinds.get(old.kind)||0)+area);
        const key=JSON.stringify([old.kind,old.attribute]);
        const vote=votes.get(key)||{area:0,region:old};vote.area+=area;votes.set(key,vote);
      }
      const kind=[...kinds].sort((a,b)=>b[1]-a[1])[0][0];
      const winner=[...votes.values()].filter(vote=>vote.region.kind===kind).sort((a,b)=>b.area-a.area)[0].region;
      const geometry=await session.atomGeometry(group.map(atom=>atom.id));
      if(!geometry?.length)throw Error('基础 Hex 轮廓不可用，请用新版生成 Hex 地块');
      const cell={...winner.template,id:session.nextCell++,atomicCellIds:group.map(atom=>atom.id),
        polygons:geometry.map(p=>p.map(r=>r.map(([x,y])=>({x,y}))))};
      delete cell.polygon;delete cell.hexOwnerComponent;
      const region={id:nextRegion++,cellIds:[cell.id],outline:geometry,mergeAttribute:winner.attribute};
      replacements.push({cell,region,winner,group});
      report('重建拆分轮廓',affectedRegionIds.length+replacements.length,
        plans.reduce((sum,plan)=>sum+plan.count,0));
    }
    // Finish all shapes before replacing the original owner membership.
    for(const id of plan.regionIds) {
      for(const cellId of session.regions.get(id).cellIds)session.cells.delete(cellId);
      session.regions.delete(id);
    }
    for(const {cell,region,winner,group} of replacements) {
      session.cells.set(cell.id,cell);session.regions.set(region.id,region);session.setAttribute(region,winner);
      for(const atom of group) {
        atom.owner=region.id;atom.logicalOwner=region.id;atom.currentCellId=cell.id;
        atom.domainKind=winner.kind;atom.mergeAttribute=winner.attribute;
        atom.hardDomain=winner.hardDomain;atom.geographicDomainId=winner.template.geographicDomainId;
      }
      affectedRegionIds.push(region.id);
      fragmentCounts.push(group.length);
    }
    requestedCount+=plan.count;completed++;
    report('重新分组完成',completed,plans.length);
  }
  for(const region of session.regions.values()) {
    delete region.template;delete region.kind;delete region.attribute;delete region.area;
  }
  return {cells:[...session.cells.values()],regions:[...session.regions.values()],atoms:[...session.atoms.values()],
    edges:session.edges,affectedRegionIds,fragmentCounts,requestedCount,actualCount:affectedRegionIds.length};
}
globalThis.partitionHexWorkspace=partitionHexWorkspace;
