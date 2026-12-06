const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const clip=require('../vendor/polygon-clipping-0.15.7.min.js');
const context=vm.createContext({structuredClone});
vm.runInContext(fs.readFileSync(path.join(__dirname,'..','hex-merge.js'),'utf8'),context);
const {HexMergeSession}=context;
const bool=(operation,subjects,clips=[])=>operation===0?clip.intersection(subjects,clips):
  operation===2?clip.difference(subjects,clips):subjects.length?clip.union(...subjects.map(p=>[p])):[];
const points=geometry=>geometry.map(p=>p.map(r=>r.map(([x,y])=>({x,y}))));
function line(areas,kinds) {
  let x=0;
  const cells=areas.map((area,id)=>{const polygon=[[[x,0],[x+area,0],[x+area,1],[x,1]]];x+=area;
    return {id,polygons:points([polygon]),domainKind:kinds[id],atomicCellIds:[id]};});
  return {area:{x:0,y:0,width:100,height:1},grid:{x:0,y:0,radius:1,columnStep:1.5,rowStep:Math.sqrt(3)},cells,
    regions:cells.map(c=>({id:c.id,cellIds:[c.id]})),atoms:cells.map(c=>({id:c.id,currentCellId:c.id,column:c.id,row:0,partial:false})),
    edges:cells.slice(1).map(c=>({first:c.id-1,second:c.id,length:1,rank:0,rankType:'ordinary'}))};
}
function flower() {
  const grid={x:0,y:0,radius:1,columnStep:1.5,rowStep:Math.sqrt(3),columns:10,rows:10};
  const helper=Object.create(HexMergeSession.prototype);helper.grid=grid;
  const center={column:4,row:4},hex=helper.hex(center),cx=4,cy=3*Math.sqrt(3);
  const island=[[[cx-.2,cy-.2],[cx+.2,cy-.2],[cx+.2,cy+.2],[cx-.2,cy+.2]]];
  const left=bool(2,bool(0,[[hex]],[[[[0,0],[cx,0],[cx,10],[0,10]]]]),[island]);
  const right=bool(2,bool(0,[[hex]],[[[[cx,0],[10,0],[10,10],[cx,10]]]]),[island]);
  const atoms=[{id:0,...center,owner:0,partial:true,geometry:island},
    {id:1,...center,owner:1,partial:true,geometry:left[0]},
    {id:2,...center,owner:2,partial:true,geometry:right[0]}];
  for(let side=0;side<6;side++){const [column,row]=helper.neighbor(4,4,side);
    atoms.push({id:side+3,column,row,owner:[2,2,1,1,1,2][side],partial:false});}
  const geometry=new Map([0,1,2].map(id=>[id,[]]));
  for(const atom of atoms){atom.currentCellId=atom.owner;atom.area=HexMergeSession.geometryArea([atom.geometry||[helper.hex(atom)]]);
    geometry.get(atom.owner).push(atom.geometry||[helper.hex(atom)]);}
  const cells=[0,1,2].map(id=>({id,domainKind:id?'ocean':'land',atomicCellIds:atoms.filter(a=>a.owner===id).map(a=>a.id),
    polygons:points(bool(3,geometry.get(id)))}));
  const edges=[{first:0,second:1,length:.8,rank:3,rankType:'terrain'},
    {first:0,second:2,length:.8,rank:3,rankType:'terrain'},
    {first:1,second:2,length:1.3,rank:0,rankType:'ordinary'}];
  for(const a of atoms)for(let side=0;side<6;side++){
    const [column,row]=helper.neighbor(a.column,a.row,side);
    for(const b of atoms.filter(b=>b.id>a.id&&b.column===column&&b.row===row)){
      let length=0;for(const [lo,hi]of helper.spans(a,a.geometry)[side])for(const [c,d]of helper.spans(b,b.geometry)[(side+3)%6])
        length+=Math.max(0,Math.min(hi,1-c)-Math.max(lo,1-d));
      if(length>1e-6)edges.push({first:a.id,second:b.id,length,rank:a.owner===0||b.owner===0?3:0,
        rankType:a.owner===0||b.owner===0?'terrain':'ordinary'});
    }
  }
  return {cells,atoms,edges,grid,area:{x:0,y:0,width:10,height:10},regions:cells.map(c=>({id:c.id,cellIds:[c.id]}))};
}
test('generic merge rejects a nonadjacent receiver',async()=>{
  const session=new HexMergeSession(line([1,2,3],['land','land','land']),bool);
  await assert.rejects(session.run({mode:'into',sourceId:0,targetIds:[2]}),/共边/);
  assert.equal(session.regions.size,3);
});
test('manual selected merge uses total attribute area, not count or intermediate majority',async()=>{
  const input=line([3,.1,.1,2,2],['land','land','land','ocean','ocean']);
  const output=await new HexMergeSession(input,bool).run({mode:'selected',regionIds:[0,1,2,3,4]});
  assert.equal(output.regions.length,1);
  assert(output.cells.every(cell=>cell.domainKind==='ocean'));
  assert(output.atoms.every(atom=>atom.domainKind==='ocean'));
  assert(Math.abs(HexMergeSession.geometryArea(output.regions[0].outline)-7.2)<1e-8);
});
test('automatic merge ranks ordinary below national and geographical regardless of attribute',async()=>{
  const input=line([10,.1,10],['ocean','land','land']);
  input.edges[1].rankType='national';input.edges[1].rank=1;
  const output=await new HexMergeSession(input,bool).run({mode:'auto',areaPercent:1});
  assert.equal(output.merges,1);
  assert(output.regions.find(r=>r.id===0).cellIds.includes(1));
  assert.equal(output.regions.find(r=>r.id===2).cellIds.length,1);
});
test('land/sea totals take precedence over separate custom property groups',async()=>{
  const input=line([2,2,2,2.5,2.5],['land','land','land','ocean','ocean']);
  input.regions.forEach((region,id)=>{region.attribute=id<3?`land-${id}`:'sea';});
  const output=await new HexMergeSession(input,bool).run({mode:'selected',regionIds:[0,1,2,3,4]});
  assert(output.cells.every(cell=>cell.domainKind==='land'));
});

test('automatic merge still happens across the highest safety level',async()=>{
  const input=line([.1,10],['land','ocean']);input.edges[0].rankType='terrain';input.edges[0].rank=3;
  const output=await new HexMergeSession(input,bool).run({mode:'auto',areaPercent:1});
  assert.equal(output.merges,1);assert.equal(output.regions.length,1);
});
test('area threshold is based on the frame and automatic scope is respected',async()=>{
  const input=line([.9,10,10],['land','land','land']);
  const output=await new HexMergeSession(input,bool).run({mode:'auto',areaPercent:1,regionIds:[1,2]});
  assert.equal(output.merges,0);assert.equal(output.regions.length,3);
});

test('selected scope uses its total logical region area instead of the full map',async()=>{
  const selected=await new HexMergeSession(line([.9,10,10],['land','land','land']),bool)
    .run({mode:'auto',areaPercent:1,regionIds:[0,1],areaBasis:'selection'});
  assert.equal(selected.merges,0,'the threshold must be 0.109 rather than the full-map value 1');
  const full=await new HexMergeSession(line([.9,10,10],['land','land','land']),bool)
    .run({mode:'auto',areaPercent:1,areaBasis:'map'});
  assert.equal(full.merges,1);
  const higher=await new HexMergeSession(line([.9,10,10],['land','land','land']),bool)
    .run({mode:'auto',areaPercent:10,regionIds:[0,1,1],areaBasis:'selection'});
  assert.equal(higher.merges,1);
  assert.equal(higher.regions.find(region=>region.id===2).cellIds.join(','),'2');
});
test('an island can be redistributed into two seas by restoring regular Hex slots',async()=>{
  const input=flower();const before=input.cells.reduce((sum,c)=>sum+HexMergeSession.geometryArea(c.polygons.map(p=>p.map(r=>r.map(v=>[v.x,v.y])))),0);
  const output=await new HexMergeSession(input,bool).run({mode:'into',sourceId:0,targetIds:[1,2]});
  assert.equal(output.regions.length,2);assert(output.restoredSlots>0);
  const center=output.atoms.filter(atom=>atom.column===4&&atom.row===4);
  assert.equal(center.length,1);assert.equal(center[0].partial,false);
  assert(output.cells.every(cell=>cell.domainKind==='ocean'));
  const after=output.cells.reduce((sum,c)=>sum+HexMergeSession.geometryArea(c.polygons.map(p=>p.map(r=>r.map(v=>[v.x,v.y])))),0);
  assert(Math.abs(before-after)<1e-7,`coverage changed ${before}/${after}`);
  const byId=new Map(output.atoms.map(atom=>[atom.id,atom])),neighbors=new Map(output.atoms.map(atom=>[atom.id,[]]));
  for(const edge of output.edges){if(byId.get(edge.first).owner!==byId.get(edge.second).owner)continue;
    neighbors.get(edge.first).push(edge.second);neighbors.get(edge.second).push(edge.first);}
  for(const region of output.regions){const members=output.atoms.filter(atom=>atom.owner===region.id),seen=new Set(),queue=[members[0].id];
    while(queue.length){const id=queue.pop();if(seen.has(id))continue;seen.add(id);queue.push(...neighbors.get(id).filter(id=>!seen.has(id)));}
    assert.equal(seen.size,members.length,'restoration cut a receiver apart');}
});

test('merge contours discard old needle cracks unsupported by the owned Hex pieces',async()=>{
  const input=flower(),helper=Object.create(HexMergeSession.prototype);helper.grid=input.grid;
  // A previous mask subtraction left a hairline triangle in the cached shape,
  // although all underlying Hex pieces are complete and owned correctly.
  for(const atom of input.atoms.filter(atom=>!atom.partial)) {
    const hex=helper.hex(atom),cx=hex.reduce((sum,p)=>sum+p[0],0)/6,cy=hex.reduce((sum,p)=>sum+p[1],0)/6;
    const hole=[[cx,cy],[cx+.3,cy+.15],[cx+.00001,cy+.00002]];
    const cell=input.cells.find(cell=>cell.id===atom.owner);
    const polygon=cell.polygons.find(p=>clip.intersection([p.map(r=>r.map(p=>[p.x,p.y]))],[[hole]]).length);
    polygon.push(hole.map(([x,y])=>({x,y})));
  }
  const output=await new HexMergeSession(input,bool).run({mode:'into',sourceId:0,targetIds:[1,2]});
  assert(output.cells.every(cell=>cell.polygons.every(polygon=>polygon.length===1)),
    'a stale needle crack was inherited instead of rebuilding from Hex ownership');
  assert(output.regions.every(region=>region.outline.every(polygon=>polygon.length===1)));
});

test('atom-based contours keep the genuine hole occupied by an unmerged island',async()=>{
  const input=flower();
  const output=await new HexMergeSession(input,bool).run({mode:'selected',regionIds:[1,2]});
  const sea=output.regions.find(region=>region.id!==0);
  assert.equal(output.regions.length,2);
  assert.equal(sea.outline.length,1);
  assert.equal(sea.outline[0].length,2,'a genuine unmerged island must stay excluded from the sea');
  assert.equal(sea.cellIds.length,1);
  const cell=output.cells.find(cell=>cell.id===sea.cellIds[0]);
  assert.equal(cell.polygons[0].length,2);
  assert(output.atoms.filter(atom=>atom.logicalOwner===sea.id).every(atom=>atom.currentCellId===cell.id));
});
