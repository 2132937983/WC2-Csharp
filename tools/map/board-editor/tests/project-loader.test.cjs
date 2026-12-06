const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const ctx=vm.createContext({TextDecoder,Uint8Array});
vm.runInContext(fs.readFileSync(path.join(__dirname,'..','project-loader.js'),'utf8'),ctx);
const {RangeScanner,scan,value}=ctx.boardProjectLoader;
test('UTF-8 JSON ranges survive every byte boundary without expanding historical bodies',async()=>{
  const project={format:'map-board-project',title:'岛屿😀 " \\ } ]',cells:[{id:1}],
    workspace:{currentDocumentId:'one',liveInputs:{background:'image'},documents:[
      {id:'one',stage:'smoothed',data:{cells:[{label:'河流'}],nested:{array:[true,false,null,2.5,-1e5]},text:'escaped " } \\'}},
      {id:'two',stage:'hex',data:{cells:[]}}]},tail:7};
  const bytes=new TextEncoder().encode(JSON.stringify(project));
  for(const step of [1,2,7,31,4096]) {
    const scanner=new RangeScanner();for(let i=0;i<bytes.length;i+=step)scanner.feed(bytes.slice(i,i+step));
    const records=scanner.finish(),file=new Blob([bytes]);
    assert.equal(await value(file,records.find(r=>r.path.join('.')==='title')),project.title);
    assert.equal(JSON.stringify(await value(file,records.find(r=>r.path.join('.')==='workspace.documents.0.data'))),JSON.stringify(project.workspace.documents[0].data));
    assert(!records.some(r=>r.path.length>4),'scanner expanded a historical payload');
    assert.equal(await value(file,records.find(r=>r.path.join('.')==='tail')),7);
  }
});
test('range scan supports legacy projects without a workspace and optional UTF-8 BOM',async()=>{
  const file=new Blob([new Uint8Array([239,187,191]),'{"format":"map-board-project","cells":[],"extra":false}']);
  const records=await scan(file);assert.equal(records.length,3);
  assert.equal(await value(file,records[2]),false);
});
test('truncated or structurally malformed JSON is rejected with a byte position',async()=>{
  for(const text of ['{"a":[1,2','{"workspace":{"documents":[{"data":{]}}]}}','{"a":1,}','{"a":1} extra'])
    await assert.rejects(scan(new Blob([text])),/字节/);
});
