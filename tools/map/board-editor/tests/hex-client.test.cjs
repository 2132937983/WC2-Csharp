const { test } = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const { Worker: Thread } = require('node:worker_threads');
const historyContext=vm.createContext({structuredClone,Blob,TextDecoder});
for(const file of ['project-save.js','editor-history.js'])vm.runInContext(fs.readFileSync(path.join(__dirname,'..',file),'utf8'),historyContext);

test('frontend binds clipped atoms using backend component IDs even when centers lie outside every piece', async () => {
  const source = fs.readFileSync(path.join(__dirname, '..', 'app.js'), 'utf8');
  const start = source.indexOf('async function generateDirectHexCells(');
  const end = source.indexOf('async function generateCells(', start);
  const geometry = [
    [[[[0,0],[1,0],[1,1],[0,1]]], [[[4,0],[6,0],[6,2],[4,2]]]],
  ];
  geometry.hexWorkspace = { version: 3, grid: { radius: 1 }, atoms: [
    { id: 0, owner: 0, hardDomain: 0, center: {x:2,y:3}, componentIndex: 0 },
    { id: 1, owner: 0, hardDomain: 0, center: {x:2,y:3}, componentIndex: 1 },
  ], edges: [] };
  geometry.insetCandidates = [];
  const state = {project:{blockTargets:{}}},shapeOptions=[];
  const shapeControl={value:'0'};
  const context = vm.createContext({ state, wasmGeometryAvailable:()=>true,
    geometryBackend:{resampleHexGrid:async(...args)=>{shapeOptions.push(args[5]);return geometry;}},
    ui:{smoothingOversample:{value:'64'},hexShapeRandomness:shapeControl,generationProgress:{},validationText:{}},
    clippedDomainComponents:async()=>[{kind:'land',seedCount:1,area:5,polygon:[]}],
    allocateVectorComponentSeeds(){}, nextPaint:async()=>{},
    vectorCellFromGeometry:(polygons,props)=>({...props,polygons:polygons.map(polygon=>
      polygon.map(ring=>ring.map(([x,y])=>({x,y}))))}),
    vectorCellArea:cell=>(cell.polygons[0][0][1].x-cell.polygons[0][0][0].x)**2,
    pointInCell(){throw Error('component assignment guessed from coordinates');},
    rebuildTopologyGeometry:async()=>{},setWorkspaceStage(){},captureWorkspaceDocument(){},
  });
  vm.runInContext(source.slice(source.indexOf('function hashText('),source.indexOf('\n}',source.indexOf('function hashText('))+2),context);
  vm.runInContext(source.slice(start,end),context);
  await context.generateDirectHexCells({x:0,y:0,width:10,height:10},1);
  const byComponent = new Map(state.project.cells.map(cell=>[cell.hexOwnerComponent,cell]));
  assert.equal(byComponent.get(0).atomicCellIds.join(','),'0');
  assert.equal(byComponent.get(1).atomicCellIds.join(','),'1');
  shapeControl.value='5';
  await context.generateDirectHexCells({x:0,y:0,width:10,height:10},1);
  assert.equal(shapeOptions[0].seed,shapeOptions[1].seed,'moving only intensity rerolled the seed');
  assert.equal(shapeOptions[0].variation,0);assert.equal(shapeOptions[1].variation,.05);
});

test('client/Worker/WASM decode clipped component identities and actual side lengths', async t => {
  const threads = [];
  class Worker {
    constructor() {
      this.thread = new Thread(`
        const {parentPort, workerData} = require('node:worker_threads');
        const fs = require('node:fs'), vm = require('node:vm'), path = require('node:path');
        global.self = { location: {href:'http://localhost/geometry-worker.js'},
          postMessage:(message, transfer)=>parentPort.postMessage(message,transfer),
          addEventListener:(type,listener)=>parentPort.on(type,data=>listener({data})) };
        global.importScripts = name => vm.runInThisContext(fs.readFileSync(
          path.join(workerData, name.split('?')[0]),'utf8'));
        global.fetch = async () => {
          const bytes=fs.readFileSync(path.join(workerData,'wasm','board_geometry.wasm'));
          return {ok:true,arrayBuffer:async()=>bytes.buffer.slice(bytes.byteOffset,bytes.byteOffset+bytes.byteLength)};
        };
        vm.runInThisContext(fs.readFileSync(path.join(workerData,'geometry-worker.js'),'utf8'));
      `, { eval: true, workerData: path.join(__dirname, '..') });
      threads.push(this.thread);
    }
    postMessage(message, transfer) { this.thread.postMessage(message, transfer); }
    addEventListener(type, listener) { this.thread.on(type, data => listener({ data })); }
    terminate() { this.thread.terminate(); }
  }
  t.after(async () => { await Promise.all(threads.map(thread => thread.terminate())); });
  const context = vm.createContext({ navigator: {hardwareConcurrency: 2}, Worker, console });
  vm.runInContext(fs.readFileSync(path.join(__dirname, '..', 'geometry-client.js'), 'utf8'), context);
  vm.runInContext(fs.readFileSync(path.join(__dirname, '..', 'board-links.js'), 'utf8'), context);
  const sources = [
    { owner: 0, hardDomain: 0, polygons: [[[[0, 0], [25, 0], [23, 40], [0, 40]]]] },
    { owner: 1, hardDomain: 1, polygons: [[[[25, 0], [50, 0], [50, 40], [23, 40]]]] },
  ];
  const result = await context.geometryBackend.resampleHexGrid(sources,
    {x:0,y:0,width:50,height:40}, 256, null, [4,4]);
  assert.equal(result.hexWorkspace.version, 4);
  const randomized=await context.geometryBackend.resampleHexGrid(sources,
    {x:0,y:0,width:50,height:40},256,null,[4,4],{variation:.8,seed:12345});
  assert.equal(randomized.length,result.length);
  assert.deepEqual(JSON.parse(JSON.stringify(randomized.hexWorkspace.grid)),JSON.parse(JSON.stringify(result.hexWorkspace.grid)));
  assert.equal(JSON.stringify(randomized.hexWorkspace.edges),JSON.stringify(result.hexWorkspace.edges),
    'shape variation changed persistent adjacency or hard boundaries');
  const atomShape=atom=>({id:atom.id,column:atom.column,row:atom.row,hardDomain:atom.hardDomain,
    area:atom.area,geometry:atom.geometry,partial:atom.partial});
  assert.equal(JSON.stringify(randomized.hexWorkspace.atoms.map(atomShape)),JSON.stringify(result.hexWorkspace.atoms.map(atomShape)),
    'shape variation deformed the underlying regular Hex pieces');
  assert(randomized.hexWorkspace.atoms.some((atom,i)=>atom.owner!==result.hexWorkspace.atoms[i].owner),
    'initial generation ignored the shape parameter');
  const atoms = result.hexWorkspace.atoms;
  assert(atoms.some(atom => atom.partial));
  for (const atom of atoms) {
    assert(Number.isInteger(atom.componentIndex));
    assert(result[atom.owner][atom.componentIndex]);
  }
  for (const edge of result.hexWorkspace.edges) {
    assert(atoms[edge.first] && atoms[edge.second]);
    assert(edge.length > 0 && Number.isFinite(edge.length));
    if (atoms[edge.first].hardDomain !== atoms[edge.second].hardDomain) assert.equal(edge.rank, 3);
  }
  const cells = result.map((polygons,id)=>({id,domainKind:atoms.find(atom=>atom.owner===id).hardDomain?'ocean':'land',
    polygons:polygons.map(p=>p.map(r=>r.map(([x,y])=>({x,y})))),
    atomicCellIds:atoms.filter(atom=>atom.owner===id).map(atom=>atom.id)}));
  atoms.forEach(atom=>{atom.currentCellId=atom.owner;atom.logicalOwner=atom.owner;});
  const progress=[];
  const merged = await context.geometryBackend.mergeHexRegions({cells,
    regions:cells.map(cell=>({id:cell.id,cellIds:[cell.id]})),atoms,edges:result.hexWorkspace.edges,
    grid:result.hexWorkspace.grid,area:{x:0,y:0,width:50,height:40}},
    {mode:'selected',regionIds:cells.map(cell=>cell.id)},(done,total,event)=>progress.push(event.phase));
  assert.equal(merged.regions.length,1);
  assert(progress.includes('重建合并轮廓'));
  const outline = merged.regions[0].outline;
  const area=outline.reduce((sum,p)=>sum+p.reduce((sum,r,index)=>sum+(index?-1:1)*Math.abs(r.reduce((s,a,i)=>{
    const b=r[(i+1)%r.length];return s+a[0]*b[1]-a[1]*b[0];},0))/2,0),0);
  assert(Math.abs(area-2000)<.001,`native merge changed area: ${area}`);
  assert(merged.cells.every(cell=>cell.domainKind==='ocean'),'the larger total ocean area should win');
  const partitionInput={cells:merged.cells,regions:merged.regions,atoms:merged.atoms,edges:merged.edges,
    grid:result.hexWorkspace.grid,area:{x:0,y:0,width:50,height:40}};
  const repartitioned=await context.geometryBackend.partitionHexRegions(partitionInput,
    {plans:[{regionIds:[merged.regions[0].id],count:7}]});
  assert.equal(repartitioned.actualCount,7);assert.equal(repartitioned.regions.length,7);
  assert.equal(repartitioned.atoms.length,merged.atoms.length);
  assert.equal(JSON.stringify(repartitioned.edges),JSON.stringify(merged.edges),'partition changed base adjacency');
  assert.equal(new Set(repartitioned.atoms.map(atom=>atom.id)).size,merged.atoms.length);
  const graph=new Map(repartitioned.atoms.map(atom=>[atom.id,[]]));
  for(const edge of repartitioned.edges){graph.get(edge.first).push(edge.second);graph.get(edge.second).push(edge.first);}
  const byId=new Map(repartitioned.atoms.map(atom=>[atom.id,atom]));
  for(const region of repartitioned.regions) {
    const members=repartitioned.atoms.filter(atom=>atom.logicalOwner===region.id),seen=new Set(),queue=[members[0].id];
    while(queue.length){const id=queue.pop();if(seen.has(id))continue;seen.add(id);
      queue.push(...graph.get(id).filter(next=>byId.get(next).logicalOwner===region.id&&!seen.has(next)));}
    assert.equal(seen.size,members.length,'a split logical region is disconnected');
  }
  const manuallySplit=await context.geometryBackend.partitionHexRegions(partitionInput,
    {plans:[{regionIds:[merged.regions[0].id],count:2}],path:[{x:25,y:-1},{x:25,y:41}]});
  assert.equal(manuallySplit.actualCount,2);
  await assert.rejects(context.geometryBackend.partitionHexRegions(partitionInput,
    {plans:[{regionIds:[merged.regions[0].id],count:merged.atoms.length+1}]}),/超过/);
  const local=await context.geometryBackend.partitionHexRegions({cells,regions:cells.map(cell=>({id:cell.id,cellIds:[cell.id]})),
    atoms,edges:result.hexWorkspace.edges,grid:result.hexWorkspace.grid,area:{x:0,y:0,width:50,height:40}},
    {plans:[{regionIds:[0],count:3}]});
  assert.equal(local.regions.length,cells.length+2);
  for(const cell of cells.filter(cell=>cell.id!==0))
    assert.equal(JSON.stringify(local.cells.find(other=>other.id===cell.id)),JSON.stringify(cell),'changed an unselected cell');
  for(const atom of atoms.filter(atom=>atom.owner!==0))
    assert.equal(JSON.stringify(local.atoms.find(other=>other.id===atom.id)),JSON.stringify(atom),'changed an unselected Hex');

  const islandDomains = [
    [[[[4.8,4.8],[5.2,4.8],[5.2,5.2],[4.8,5.2]]]],
    [[[[0,0],[5,0],[5,4.8],[4.8,4.8],[4.8,5.2],[5,5.2],[5,10],[0,10]]]],
    [[[[5,0],[10,0],[10,10],[5,10],[5,5.2],[5.2,5.2],[5.2,4.8],[5,4.8]]]],
  ].map((polygons,owner)=>({polygons,owner,hardDomain:owner}));
  const island = await context.geometryBackend.resampleHexGrid(islandDomains,
    {x:0,y:0,width:10,height:10},128,null,[1,1,1]);
  const islandAtoms=island.hexWorkspace.atoms;
  const islandCells=island.map((polygons,id)=>({id,domainKind:id?'ocean':'land',
    polygons:polygons.map(p=>p.map(r=>r.map(([x,y])=>({x,y})))),
    atomicCellIds:islandAtoms.filter(atom=>atom.owner===id).map(atom=>atom.id)}));
  islandAtoms.forEach(atom=>{atom.currentCellId=atom.owner;atom.logicalOwner=atom.owner;});
  const distributed=await context.geometryBackend.mergeHexRegions({cells:islandCells,
    regions:islandCells.map(cell=>({id:cell.id,cellIds:[cell.id]})),atoms:islandAtoms,
    edges:island.hexWorkspace.edges,grid:island.hexWorkspace.grid,area:{x:0,y:0,width:10,height:10}},
    {mode:'into',sourceId:0,targetIds:[1,2]});
  assert.equal(distributed.regions.length,2);
  assert(distributed.restoredSlots>0);
  assert(distributed.cells.every(cell=>cell.domainKind==='ocean'));
  assert(distributed.cells.every(cell=>cell.polygons.length===1 && cell.polygons[0].length===1),
    'restoring a Hex left an internal crack or satellite polygon');
  const distributedArea=distributed.cells.flatMap(cell=>cell.polygons).reduce((sum,p)=>sum+p.reduce((sum,r,index)=>
    sum+(index?-1:1)*Math.abs(r.reduce((s,a,i)=>{const b=r[(i+1)%r.length];return s+a.x*b.y-a.y*b.x;},0))/2,0),0);
  assert(Math.abs(distributedArea-100)<.001,`native redistribution changed coverage: ${distributedArea}`);
  const cellIds=new Set(distributed.cells.map(cell=>cell.id));
  assert(distributed.atoms.every(atom=>cellIds.has(atom.currentCellId)));

  await t.test('400 × 64 coastal generation, automatic merge, manual merge, balanced split and bounded undo',async t=>{
    const fixture=require('./fixtures/evidence59-domains.json');
    const sources=fixture.domains.map((domain,id)=>({owner:id,hardDomain:id,polygons:domain.polygons}));
    const generated=await context.geometryBackend.resampleHexGrid(sources,fixture.area,
      fixture.targetCellCount,null,fixture.domains.map(domain=>domain.target),{variation:.35,seed:0x12345678});
    const exportMesh=await context.geometryBackend.triangulateAreas(generated);
    assert.equal(exportMesh[0],generated.length,'coastal export lost a logical region');
    let workspace=generated.hexWorkspace;
    const cells=generated.map((polygons,id)=>({id,
      domainKind:fixture.domains[workspace.atoms.find(atom=>atom.owner===id).hardDomain].kind,
      polygons:polygons.map(p=>p.map(r=>r.map(([x,y])=>({x,y})))),
      atomicCellIds:[]}));
    for(const atom of workspace.atoms){atom.currentCellId=atom.owner;atom.logicalOwner=atom.owner;cells[atom.owner].atomicCellIds.push(atom.id);}
    const state={history:[],future:[],project:{cells,regions:cells.map(cell=>({id:cell.id,cellIds:[cell.id]})),
      workArea:fixture.area,hexWorkspace:workspace,atomicTopology:{edges:workspace.edges},workspace:{documents:[]}}};
    state.project.atomicTopology.source='hex-resample';
    const linkProgress=[];
    const links=await context.geometryBackend.buildRegionLinks(await context.boardLinks.pack(state.project),
      (done,total,event)=>linkProgress.push(event.phase));
    assert.equal(links.regions.length,cells.length);
    assert(links.autoEdges.length>0);
    assert(links.autoEdges.some(edge=>edge.boundaryRanks[3]>0),'coastal contacts were dropped from the link graph');
    assert(linkProgress.includes('归并地块链接'));
    const {pushUndo,createArchive}=historyContext.boardEditorHistory,blobs=new Map();
    const archive=createArchive({put:async(key,blob)=>{blobs.set(key,blob);},get:async key=>blobs.get(key)},historyContext.boardProjectSaver.jsonChunks);
    const record=()=>{
      const document={id:'stage-'+state.project.workspace.documents.length,data:{cells:state.project.cells,
        regions:state.project.regions,hexWorkspace:state.project.hexWorkspace}};
      archive.archive(document);state.project.workspace.documents.push(document);
      pushUndo(state,state.history);
    };
    const input=()=>({cells:state.project.cells,regions:state.project.regions,atoms:workspace.atoms,
      edges:workspace.edges,grid:workspace.grid,area:fixture.area});
    const install=result=>{state.project.cells=result.cells;state.project.regions=result.regions;
      workspace={...workspace,atoms:result.atoms,edges:result.edges};state.project.hexWorkspace=workspace;
      state.project.atomicTopology={edges:workspace.edges};};
    await t.test('evidence61: repartition the large coastal sea domain into compact connected regions',async t=>{
      const oceanDomains=new Map();
      for(const atom of workspace.atoms)if(fixture.domains[atom.hardDomain].kind==='ocean') {
        if(!oceanDomains.has(atom.hardDomain))oceanDomains.set(atom.hardDomain,[]);
        oceanDomains.get(atom.hardDomain).push(atom);
      }
      const domain=[...oceanDomains.values()].sort((a,b)=>b.length-a.length)[0];assert(domain?.length);
      const ids=[...new Set(domain.map(atom=>atom.owner))];
      let baseline;
      for(const intensity of [0,.05,.35]) {
      const result=await context.geometryBackend.partitionHexRegions(input(),
        {plans:[{regionIds:ids,count:30}],randomSeed:0x12345678,shapeRandomness:intensity});
      assert.equal(result.actualCount,30);
      let compact=0;
      for(const id of result.affectedRegionIds){const region=result.regions.find(region=>region.id===id);
        const points=region.outline.flat(2);
        const width=Math.max(...points.map(p=>p[0]))-Math.min(...points.map(p=>p[0]));
        const height=Math.max(...points.map(p=>p[1]))-Math.min(...points.map(p=>p[1]));
        if(Math.max(width/height,height/width)<5)compact++;
      }
      assert(compact>=24,`coastal repartition still contains many long strips: ${compact}/30 compact`);
      assert.equal(JSON.stringify(result.edges),JSON.stringify(workspace.edges));
      const affected=new Set(result.affectedRegionIds),owners=new Map(result.atoms.map(atom=>[atom.id,atom.logicalOwner]));
      const cuts=result.edges.filter(edge=>affected.has(owners.get(edge.first))&&affected.has(owners.get(edge.second))&&
        owners.get(edge.first)!==owners.get(edge.second)).length;
      const complexity=cuts/Math.sqrt(domain.length*30);
      assert(complexity<3,'evidence62: coastal boundaries have become interdigitated');
      if(!baseline)baseline=owners;
      if(intensity===.05)assert(domain.filter(atom=>owners.get(atom.id)!==baseline.get(atom.id)).length/domain.length<.1);
      t.diagnostic(`intensity ${intensity}: ${compact}/30 compact, normalized boundary ${complexity.toFixed(3)}`);
      }
    });
    record();
    const automated=await context.geometryBackend.mergeHexRegions(input(),{mode:'auto',areaPercent:.01});
    install(automated);record();
    const edge=workspace.edges.find(edge=>workspace.atoms.find(atom=>atom.id===edge.first).owner!==
      workspace.atoms.find(atom=>atom.id===edge.second).owner);
    assert(edge);
    const owners=[edge.first,edge.second].map(id=>workspace.atoms.find(atom=>atom.id===id).owner);
    const manuallyMerged=await context.geometryBackend.mergeHexRegions(input(),{mode:'selected',regionIds:owners});
    install(manuallyMerged);record();
    const region=state.project.regions.find(region=>owners.includes(region.id));
    const countBefore=state.project.regions.length;
    const split=await context.geometryBackend.partitionHexRegions(input(),
      {plans:[{regionIds:[region.id],count:2}],randomSeed:0x12345678});
    install(split);record();
    assert.equal(state.project.regions.length,countBefore+1);
    assert.equal(split.actualCount,2);
    assert.equal(state.project.workspace.documents.filter(document=>document.data).length,0);
    assert(state.history.reduce((sum,entry)=>sum+entry.bytes,0)<=128*1048576);
    for(const document of state.project.workspace.documents)assert((await archive.read(document)).cells.length>0);
    t.diagnostic(JSON.stringify({atoms:workspace.atoms.length,automaticMerges:automated.merges,
      splitPieces:split.fragmentCounts,undoMiB:state.history.reduce((sum,entry)=>sum+entry.bytes,0)/1048576}));
  });

  const clipping=require('../vendor/polygon-clipping-0.15.7.min.js');
  for (let trial=0;trial<4;trial++) {
    const x=8236.59698477014+trial*.1327,y=2032.7510366862566;
    const upper=Array.from({length:21},(_,i)=>[x+30+i*2,y+49+Math.sin(i*.44)*2]);
    const ribbon=[[...upper,...upper.slice().reverse().map(([x,y])=>[x,y+.4])]];
    const left=[[[x,y],[x+50,y],[x+50,y+100],[x,y+100]]];
    const right=[[[x+50,y],[x+100,y],[x+100,y+100],[x+50,y+100]]];
    const sources=[ [ribbon],clipping.difference([left],[ribbon]),clipping.difference([right],[ribbon]) ]
      .map((polygons,owner)=>({polygons,owner,hardDomain:owner}));
    const area={x,y,width:100,height:100};
    const generated=await context.geometryBackend.resampleHexGrid(sources,area,2048,null,[1,4,4]);
    const atoms=generated.hexWorkspace.atoms;
    const cells=generated.map((polygons,id)=>({id,domainKind:atoms.find(atom=>atom.owner===id).hardDomain?'ocean':'land',
      polygons:polygons.map(p=>p.map(r=>r.map(([x,y])=>({x,y})))),atomicCellIds:atoms.filter(atom=>atom.owner===id).map(atom=>atom.id)}));
    atoms.forEach(atom=>{atom.currentCellId=atom.owner;atom.logicalOwner=atom.owner;});
    const output=await context.geometryBackend.mergeHexRegions({cells,regions:cells.map(cell=>({id:cell.id,cellIds:[cell.id]})),
      atoms,edges:generated.hexWorkspace.edges,grid:generated.hexWorkspace.grid,area},{mode:'auto',areaPercent:.5});
    assert(output.merges>0);
    assert(output.cells.every(cell=>cell.polygons.length===1 && cell.polygons[0].length===1),
      `coastal redistribution left needle holes or satellites in trial ${trial}`);
    for (const cell of output.cells) for (const polygon of cell.polygons) for (const input of polygon) {
      const ring=input.slice();
      if(ring.length>1&&ring[0].x===ring.at(-1).x&&ring[0].y===ring.at(-1).y)ring.pop();
      for(let i=0;i<ring.length;i++) {
        const p=ring[i],a=ring[(i+ring.length-1)%ring.length],b=ring[(i+1)%ring.length];
        const ax=a.x-p.x,ay=a.y-p.y,bx=b.x-p.x,by=b.y-p.y;
        const dot=ax*bx+ay*by,cross=Math.abs(ax*by-ay*bx);
        assert(!(dot>0 && cross<dot*1e-4),`needle spike after merge: ${JSON.stringify([a,p,b])}`);
      }
    }
  }
});
