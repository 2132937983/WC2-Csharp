// node export-workspace-package.cjs <workspace.index.json> <output-directory>
// Uses the editor's exporter and WASM triangulator; never edits source snapshots.
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {webcrypto}=require('node:crypto');
async function main(){
  const indexFile=path.resolve(process.argv[2]||''),output=path.resolve(process.argv[3]||'');
  if(!process.argv[2]||!process.argv[3])throw Error('Specify workspace.index.json and output directory');
  const directory=path.dirname(indexFile),index=JSON.parse(fs.readFileSync(indexFile,'utf8'));
  if(index.format!=='wc2-workspace-index'||index.version!==1)throw Error('Unsupported workspace index');
  const geometryStage=['presentation','smoothed','inset','merged','hex'].map(stage=>index.workspaces.find(w=>w.stage===stage)).find(Boolean);
  if(!geometryStage)throw Error('No geometry workspace');
  function read(relative){const full=path.resolve(directory,relative);if(!full.startsWith(directory+path.sep))throw Error('Resource outside workspace directory');return JSON.parse(fs.readFileSync(full,'utf8'));}
  console.log('Reading',geometryStage.file);
  const compact=read(geometryStage.file),snapshot=compact.workspace.documents.find(d=>d.id===compact.workspace.currentDocumentId)?.data;
  if(!compact.workspace.compactSnapshot||!snapshot)throw Error('Expected compact workspace snapshot');
  const resources={};
  const names={region:'regionTypes',economy:'regionEconomy',link:'linkAttributes',regionGeography:'regionGeography',linkGeography:'linkGeography'};
  let linksFile,presentation;
  for(const stage of index.workspaces)for(const [kind,file] of Object.entries(stage.resources||{})){
    if(kind==='links')linksFile=read(file);else if(kind==='presentation')presentation=read(file);else if(names[kind])resources[names[kind]]=read(file);
  }
  let graph;
  if(linksFile){
    graph={...linksFile,autoEdges:[],overrides:{}};
    for(const e of linksFile.links){const first=linksFile.regions[e.first].sourceRegionId,second=linksFile.regions[e.second].sourceRegionId;
      if(e.kind==='automatic')graph.autoEdges.push({...e,first,second});else graph.overrides[[first,second].sort((a,b)=>a-b).join('|')]='add';}
  }
  const basis={topologyId:linksFile?.topologyId||Object.values(resources)[0]?.topologyId,regions:linksFile?.regions||Object.values(resources)[0]?.regions};
  if(!basis.regions)throw Error('Export requires a topology ID mapping');
  const {instance}=await WebAssembly.instantiate(fs.readFileSync(path.join(__dirname,'wasm/board_geometry.wasm')),{env:{emscripten_notify_memory_growth(){}}});
  const native=instance.exports;native._initialize?.();
  function pack(rings){const values=[rings.length];for(const ring of rings){values.push(ring.length);for(const p of ring)values.push(p[0],p[1]);}return values;}
  function alloc(values){const pointer=native.alloc_f64(values.length);new Float64Array(native.memory.buffer,pointer,values.length).set(values);return pointer;}
  function union(polygons){
    const values=pack(polygons.flat()),empty=[0],p=alloc(values),q=alloc(empty);
    try{
      if(!native.polygon_boolean(p,values.length,q,1,4))throw Error('Union failed');
      const v=new Float64Array(native.memory.buffer,native.result_pointer(),native.result_length());let n=1;const output=[];
      for(let i=0;i<v[0];i++){const polygon=[],rings=v[n++];for(let j=0;j<rings;j++){const ring=[],count=v[n++];for(let k=0;k<count;k++)ring.push([v[n++],v[n++]]);polygon.push(ring);}output.push(polygon);}return output;
    }finally{native.free_f64(p);native.free_f64(q);}
  }
  const generatedRoot=path.join(output,'generated');
  function handle(dir){return {
    getDirectoryHandle:async name=>handle(path.join(dir,name)),
    getFileHandle:async(name,options)=>{
      const file=path.join(dir,name);if(!options?.create&&!fs.existsSync(file))throw Object.assign(Error('missing'),{name:'NotFoundError'});
      return {getFile:async()=>new Blob([fs.readFileSync(file)]),createWritable:async()=>({
        write:async blob=>{fs.mkdirSync(dir,{recursive:true});fs.writeFileSync(file,Buffer.from(await blob.arrayBuffer()));},close:async()=>{}})};
    }};}
  const app=fs.readFileSync(path.join(__dirname,'app.js'),'utf8');
  const helpers=app.slice(app.indexOf('function localizeExportGeometry('),app.indexOf('\ncanvas.addEventListener("pointerdown"',app.indexOf('function buildMeshBinary(')));
  const sourceRoot=path.resolve(__dirname,'../../..','WC2/assets/maps');
  const neutral=path.join(sourceRoot,'world-gameplay-background-dynamic.svg');
  // The standard neutral source must correspond to the selected versioned SVG.
  if(snapshot.source.image!=='world-gameplay-background-rivers-v24.svg')throw Error('Prepare a neutral SVG for this source version first');
  const button={checked:true},messages=[];
  const context=vm.createContext({Blob,ArrayBuffer,DataView,Uint8Array,TextEncoder,Map,structuredClone,crypto:webcrypto,
    state:{project:{...snapshot,name:compact.name},background:{src:neutral}},ui:{validationText:{},generationProgress:{}},
    document:{querySelector:()=>button},exportPackageId:()=>index.name.toLowerCase().replace(/[^a-z0-9]+/g,'-').replace(/^-|-$/g,''),
    showDirectoryPicker:async()=>handle(output),fetch:async()=>({ok:true,blob:async()=>new Blob([fs.readFileSync(neutral)],{type:'image/svg+xml'})}),
    boardBaseAppearance:{neutralize:async blob=>blob},waitForPaint:async()=>{},nextPaint:async()=>{},
    cellPolygons:cell=>cell.polygons,closedRingCoordinates:ring=>ring.map(p=>[p.x??p[0],p.y??p[1]]),
    vectorCellArea:cell=>cell.polygons.reduce((sum,polygon)=>sum+polygon.reduce((a,ring,i)=>{
      let twice=0;for(let n=0,j=ring.length-1;n<ring.length;j=n++)twice+=(ring[j].x??ring[j][0])*(ring[n].y??ring[n][1])-(ring[n].x??ring[n][0])*(ring[j].y??ring[j][1]);return a+(i?-1:1)*Math.abs(twice)/2;},0),0),
    polygonBoolean:async(_,polygons)=>union(polygons),
    boardLinkUI:{basis:async()=>basis,graphForExport:async()=>graph},
    geometryBackend:{triangulateAreas:async areas=>{
      const values=[areas.length];for(const area of areas)for(const value of pack(area.flat()))values.push(value);const p=alloc(values);
      try{if(!native.triangulate_areas(p,values.length))throw Error('Triangulation failed: '+Array.from(new Float64Array(native.memory.buffer,native.result_pointer(),native.result_length())));
        return new Float64Array(native.memory.buffer,native.result_pointer(),native.result_length()).slice();}finally{native.free_f64(p);}
    }},
    escapeXml:value=>String(value).replaceAll('&','&amp;').replaceAll('"','&quot;'),
    showTaskComplete:(text,title)=>messages.push({text,title}),
  });
  for(const file of ['board-links.js','board-attributes.js','board-geography.js','board-presentation.js'])vm.runInContext(fs.readFileSync(path.join(__dirname,file),'utf8'),context);
  context.boardAttributeUI={resourcesForExport:async()=>{
    const result={};
    if(resources.regionTypes)result.regionTypes=context.boardAttributes.importRegions(basis,resources.regionTypes);
    if(resources.regionEconomy)result.regionEconomy=context.boardAttributes.importEconomy(basis,resources.regionEconomy);
    if(resources.linkAttributes)result.linkAttributes=await context.boardAttributes.importLinks(graph,resources.linkAttributes);
    return result;
  }};
  context.boardGeographyUI={resourcesForExport:async()=>{
    const result={};
    if(resources.regionGeography)result.regionGeography=context.boardGeography.importRegions(basis,resources.regionGeography);
    if(resources.linkGeography)result.linkGeography=await context.boardGeography.importLinks(graph,resources.linkGeography);
    return result;
  }};
  context.boardPresentationUI={resourceForExport:async()=>presentation||snapshot.regionPresentation||null};
  vm.runInContext(helpers,context);await context.exportBoard();
  const file=path.join(generatedRoot,context.exportPackageId(),'map.document.json');
  if(!fs.existsSync(file)||messages.at(-1)?.title.includes('失败'))throw Error(context.ui.validationText.textContent);
  console.log('Exported',file, `(${snapshot.regions.length} regions)`);
}
main().catch(error=>{console.error(error);process.exitCode=1;});
