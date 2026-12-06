const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path');
const native=WebAssembly.instantiate(fs.readFileSync(path.join(__dirname,'..','wasm','board_geometry.wasm')),
  {env:{emscripten_notify_memory_growth(){}}}).then(({instance})=>{instance.exports._initialize?.();return instance.exports;});
function rectangle(width,height) {
  const nodes=Array.from({length:width*height},(_,id)=>[id%width,Math.floor(id/width),1]);
  const edges=[];
  nodes.forEach((node,id)=>{if(node[0])edges.push([id-1,id]);if(node[1])edges.push([id-width,id]);});
  return {nodes,edges};
}
async function partition(graph,count,cut=[],seed=1,variation=0) {
  const w=await native,values=[graph.nodes.length,graph.edges.length,count,cut.length,...graph.nodes.flat(),...graph.edges.flat(),...cut.flat(),seed,variation];
  const pointer=w.alloc_f64(values.length);new Float64Array(w.memory.buffer,pointer,values.length).set(values);
  try {
    const status=w.hex_partition_graph(pointer,values.length);
    return {status,labels:status===1?Array.from(new Float64Array(w.memory.buffer,w.result_pointer(),w.result_length()).subarray(2)):[]};
  } finally {w.free_f64(pointer);}
}
function checkConnected(graph,labels,count) {
  assert.equal(new Set(labels).size,count);
  const neighbors=graph.nodes.map(()=>[]);
  graph.edges.forEach(([a,b])=>{neighbors[a].push(b);neighbors[b].push(a);});
  for(let label=0;label<count;label++) {
    const members=labels.flatMap((value,id)=>value===label?[id]:[]),seen=new Set(),queue=[members[0]];
    while(queue.length){const id=queue.pop();if(seen.has(id))continue;seen.add(id);
      queue.push(...neighbors[id].filter(next=>labels[next]===label&&!seen.has(next)));}
    assert.equal(seen.size,members.length,`group ${label} is disconnected`);
  }
}
test('C++ returns exactly the requested number of nonempty connected groups',async()=>{
  const graph=rectangle(40,20);
  for(const count of [1,2,7,31,800]) {
    const output=await partition(graph,count);assert.equal(output.status,1);
    checkConnected(graph,output.labels,count);
  }
});
test('C++ preserves separate islands and rejects impossible exact counts',async()=>{
  const graph={nodes:[[0,0,1],[1,0,1],[2,0,1],[100,0,1]],edges:[[0,1],[1,2]]};
  assert.equal((await partition(graph,1)).status,-2);
  assert.equal((await partition(graph,5)).status,-3);
  const output=await partition(graph,2);assert.equal(output.status,1);checkConnected(graph,output.labels,2);
  assert.notEqual(output.labels[0],output.labels[3]);
});

test('automatic bisection targets a random 40:60 to 60:40 Hex count ratio and stays connected',async()=>{
  const graph=rectangle(40,20),ratios=new Set();
  for(const seed of [1,17,834253,3218763,0xabcdef,0x87654321,0x12345678]) {
    const output=await partition(graph,2,[],seed);assert.equal(output.status,1);
    checkConnected(graph,output.labels,2);
    const first=output.labels.filter(label=>label===0).length;
    assert(first>=graph.nodes.length*.38 && first<=graph.nodes.length*.62,`unbalanced split: ${first}/${graph.nodes.length}`);
    ratios.add(first);
  }
  assert(ratios.size>1,'the balance ratio never varies');
});
test('a complete user cut produces two connected groups; a short cut does not silently split elsewhere',async()=>{
  const graph=rectangle(20,20);
  const output=await partition(graph,2,[[9.5,-1],[9.5,21]]);
  assert.equal(output.status,1);checkConnected(graph,output.labels,2);
  assert(graph.nodes.every(([x,y],id)=>output.labels[id]===output.labels[x<10?0:19]));
  assert.equal((await partition(graph,2,[[9.5,5],[9.5,10]])).status,-4);
});

test('evidence61: repartition produces compact regions instead of parallel tree branches',async()=>{
  const graph=rectangle(100,50);
  for(const variation of [0,1]) {
    const output=await partition(graph,40,[],0x12345678,variation);
    assert.equal(output.status,1);checkConnected(graph,output.labels,40);
    for(let owner=0;owner<40;owner++) {
      const points=graph.nodes.filter((node,id)=>output.labels[id]===owner);
      const width=Math.max(...points.map(p=>p[0]))-Math.min(...points.map(p=>p[0]))+1;
      const height=Math.max(...points.map(p=>p[1]))-Math.min(...points.map(p=>p[1]))+1;
      assert(Math.max(width/height,height/width)<5,`strip-shaped owner ${owner}: ${width} x ${height}`);
    }
  }
  const plain=await partition(graph,40,[],123,0),randomized=await partition(graph,40,[],123,1);
  assert.notDeepEqual(plain.labels,randomized.labels,'shape randomization had no effect');
});

test('shape intensity changes boundaries gradually without relocating the seed layout',async t=>{
  const graph=rectangle(80,50),seed=0x12345678;
  const baseline=await partition(graph,25,[],seed,0);
  const differences=[];
  for(const intensity of [.01,.05,.1,.35,.7,1]) {
    const result=await partition(graph,25,[],seed,intensity);
    const difference=result.labels.filter((label,i)=>label!==baseline.labels[i]).length/graph.nodes.length;
    differences.push({intensity,difference});checkConnected(graph,result.labels,25);
  }
  t.diagnostic(JSON.stringify(differences));
  assert(differences[1].difference<.1,'5% intensity replaced too much of the baseline layout');
  assert(differences.at(-1).difference>differences[1].difference,'high intensity must have more effect than 5%');
});

test('evidence62: count balancing does not create labyrinthine borders when noise is disabled',async t=>{
  const graph=rectangle(100,50),count=40;
  for(const intensity of [0,.05,.35,1]) {
    const output=await partition(graph,count,[],0x12345678,intensity);checkConnected(graph,output.labels,count);
    const cuts=graph.edges.filter(([a,b])=>output.labels[a]!==output.labels[b]).length;
    const complexity=cuts/Math.sqrt(graph.nodes.length*count);
    t.diagnostic(`intensity ${intensity}: ${cuts} cut edges, normalized boundary ${complexity.toFixed(3)}`);
    assert(complexity<3,`interdigitating boundaries at intensity ${intensity}: ${complexity}`);
  }
});
