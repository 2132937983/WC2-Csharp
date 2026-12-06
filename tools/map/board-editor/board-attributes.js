"use strict";

(() => {
  const types = Object.freeze(['normal', 'port', 'large city', 'normal city', 'capital']);
  const labels = Object.freeze({normal:'普通地块', port:'港口', 'large city':'大城市', 'normal city':'普通城市', capital:'首都'});
  const key = (a,b) => boardLinks.pairKey(a,b);
  function checkedName(value) {
    if(typeof value!=='string'||value.length>120||/[\x00-\x1f\x7f]/.test(value))throw Error('地块名称须为最多 120 字的单行文字');
    return value.trim();
  }
  function regionTable(basis, file) {
    if (!basis?.topologyId || file.topologyId !== basis.topologyId || !Array.isArray(file.regions) ||
        file.regions.length !== basis.regions.length) throw Error('属性资源与地块拓扑不匹配');
    const seen = new Set();
    for (const entry of file.regions) {
      if (!Number.isInteger(entry.areaId) || seen.has(entry.areaId) ||
          basis.regions[entry.areaId]?.sourceRegionId !== entry.sourceRegionId) throw Error('属性资源的地块 ID 对应表不匹配');
      seen.add(entry.areaId);
    }
  }
  function createRegions(basis, defaults={type:'normal'}) {
    if(!types.includes(defaults.type))throw Error('默认地块类型无效');
    return {format:'wc2-region-types', version:1, topologyId:basis.topologyId,
      defaults:{type:defaults.type},regions:basis.regions.map(r=>({...r})), entries:basis.regions.map(r=>({...r,type:defaults.type}))};
  }
  function importRegions(basis, file) {
    if (file?.format !== 'wc2-region-types' || file.version !== 1 || !Array.isArray(file.entries))
      throw Error('不是受支持的地块属性文件');
    regionTable(basis,file);
    if (file.entries.length !== basis.regions.length) throw Error('地块属性记录不完整');
    const entries = new Map();
    for (const entry of file.entries) {
      if (!Number.isInteger(entry.areaId) || entries.has(entry.areaId) || !types.includes(entry.type) ||
          basis.regions[entry.areaId]?.sourceRegionId !== entry.sourceRegionId) throw Error('地块属性记录无效或重复');
      if(entry.nameItalic!==undefined&&typeof entry.nameItalic!=='boolean')throw Error('名称斜体属性须为布尔值');
      entries.set(entry.areaId,{...basis.regions[entry.areaId],type:entry.type,
        ...(entry.nameItalic!==undefined?{nameItalic:entry.nameItalic}:{}),
        ...(entry.name!==undefined?{name:checkedName(entry.name)}:{})});
    }
    return {...createRegions(basis,file.defaults||{type:'normal'}),entries:basis.regions.map(r=>entries.get(r.areaId))};
  }
  function assign(resource, sourceIds, type) {
    if (!types.includes(type)) throw Error('未知地块类型');
    const ids = new Set(sourceIds), valid = new Set(resource.regions.map(r=>r.sourceRegionId));
    for (const id of ids) if (!valid.has(id)) throw Error('选中了属性资源以外的地块');
    return {...resource,entries:resource.entries.map(entry=>ids.has(entry.sourceRegionId)?{...entry,type}:entry)};
  }
  function assignName(resource,sourceIds,value) {
    const name=checkedName(value),ids=new Set(sourceIds),valid=new Set(resource.regions.map(r=>r.sourceRegionId));
    for(const id of ids)if(!valid.has(id))throw Error('选中了属性资源以外的地块');
    return {...resource,entries:resource.entries.map(entry=>ids.has(entry.sourceRegionId)?{...entry,name}:entry)};
  }
  function assignNameItalic(resource,sourceIds,italic) {
    if(typeof italic!=='boolean')throw Error('名称斜体属性须为布尔值');
    const ids=new Set(sourceIds),valid=new Set(resource.regions.map(r=>r.sourceRegionId));
    for(const id of ids)if(!valid.has(id))throw Error('选中了属性资源以外的地块');
    return {...resource,entries:resource.entries.map(entry=>ids.has(entry.sourceRegionId)?{...entry,nameItalic:italic}:entry)};
  }
  const economyValue = value => Number.isSafeInteger(value) && value >= 0 && value <= 1000000000;
  function createEconomy(basis,defaults={baseTax:0,baseIndustry:0}) {
    if(!economyValue(defaults.baseTax)||!economyValue(defaults.baseIndustry))throw Error('默认经济值无效');
    return {format:'wc2-region-economy',version:1,topologyId:basis.topologyId,
      defaults:{baseTax:defaults.baseTax,baseIndustry:defaults.baseIndustry},
      regions:basis.regions.map(r=>({...r})),entries:basis.regions.map(r=>({...r,baseTax:defaults.baseTax,baseIndustry:defaults.baseIndustry}))};
  }
  function importEconomy(basis,file) {
    if(file?.format!=='wc2-region-economy'||file.version!==1||!Array.isArray(file.entries))throw Error('不是受支持的经济表');
    regionTable(basis,file);
    if(file.entries.length!==basis.regions.length)throw Error('经济表记录不完整');
    const entries=new Map();
    for(const entry of file.entries){
      if(!Number.isInteger(entry.areaId)||entries.has(entry.areaId)||basis.regions[entry.areaId]?.sourceRegionId!==entry.sourceRegionId||
          !economyValue(entry.baseTax)||!economyValue(entry.baseIndustry))throw Error('经济值须为 0～1000000000 的整数，且地块记录不可重复');
      entries.set(entry.areaId,{...basis.regions[entry.areaId],baseTax:entry.baseTax,baseIndustry:entry.baseIndustry});
    }
    return {...createEconomy(basis,file.defaults||{baseTax:0,baseIndustry:0}),entries:basis.regions.map(r=>entries.get(r.areaId))};
  }
  function assignEconomy(resource,sourceIds,values) {
    const patch=Object.fromEntries(['baseTax','baseIndustry'].filter(key=>Object.hasOwn(values,key)).map(key=>[key,values[key]]));
    if(!Object.keys(patch).length||Object.values(patch).some(value=>!economyValue(value)))throw Error('经济值须为 0～1000000000 的整数');
    const ids=new Set(sourceIds),valid=new Set(resource.regions.map(r=>r.sourceRegionId));
    for(const id of ids)if(!valid.has(id))throw Error('选中了经济表以外的地块');
    return {...resource,entries:resource.entries.map(entry=>ids.has(entry.sourceRegionId)?
      {...entry,...patch}:entry)};
  }
  async function linksId(topologyId, topologyEdges, remoteLinks) {
    const canonical = [topologyId, ...[['topology',topologyEdges],['remote',remoteLinks]].map(([kind,edges])=>
      [kind,edges.map(e=>[Math.min(e.first,e.second),Math.max(e.first,e.second)]).sort((a,b)=>a[0]-b[0]||a[1]-b[1])])];
    const bytes = new TextEncoder().encode(JSON.stringify(canonical));
    return [...new Uint8Array(await crypto.subtle.digest('SHA-256',bytes))].map(b=>b.toString(16).padStart(2,'0')).join('');
  }
  async function createLinks(graph) {
    // Authored remote links and actual topology contacts are different axes
    // from automatic/manual editing. A restored contact remains a topology edge.
    const contacts = new Set(graph.autoEdges.map(e=>key(e.first,e.second)));
    const bySource = new Map(graph.regions.map(r=>[r.sourceRegionId,r.areaId]));
    const topologyEdges=[], remoteLinks=[];
    for (const edge of boardLinks.effective(graph)) {
      const entry={first:bySource.get(edge.first),second:bySource.get(edge.second),attributes:{}};
      (contacts.has(key(edge.first,edge.second))?topologyEdges:remoteLinks).push(entry);
    }
    return {format:'wc2-link-attributes',version:1,topologyId:graph.topologyId,
      linksId:await linksId(graph.topologyId,topologyEdges,remoteLinks),
      regions:graph.regions.map(r=>({...r})),topologyEdges,remoteLinks};
  }
  async function importLinks(graph, file) {
    if (file?.format !== 'wc2-link-attributes' || file.version !== 1 ||
        !Array.isArray(file.topologyEdges) || !Array.isArray(file.remoteLinks)) throw Error('不是受支持的链接属性文件');
    regionTable(graph,file);
    const basis=await createLinks(graph), result={...basis};
    if (file.linksId !== basis.linksId) throw Error('链接属性不属于当前链接版本');
    const seen=new Set();
    for (const group of ['topologyEdges','remoteLinks']) {
      const allowed=new Set(basis[group].map(e=>key(e.first,e.second)));
      if (file[group].length!==allowed.size) throw Error('链接属性记录不完整');
      result[group]=file[group].map(entry=>{
        const pair=key(entry.first,entry.second);
        if (!Number.isInteger(entry.first)||!Number.isInteger(entry.second)||!allowed.has(pair)||seen.has(pair)||
            !entry.attributes||typeof entry.attributes!=='object'||Array.isArray(entry.attributes)) throw Error('链接属性记录无效或重复');
        seen.add(pair);return {first:Math.min(entry.first,entry.second),second:Math.max(entry.first,entry.second),attributes:structuredClone(entry.attributes)};
      });
    }
    return result;
  }
  globalThis.boardAttributes={types,labels,createRegions,importRegions,assign,assignName,assignNameItalic,createEconomy,importEconomy,assignEconomy,createLinks,importLinks};
})();
