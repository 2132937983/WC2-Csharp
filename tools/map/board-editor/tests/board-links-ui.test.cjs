const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const {webcrypto}=require('node:crypto');

function setup() {
  const graphFields={workArea:{x:0,y:0,width:10,height:10},
    regions:[{id:7,cellIds:[70]},{id:9,cellIds:[90]}],
    cells:[{id:70,atomicCellIds:[0]},{id:90,atomicCellIds:[1]}],
    hexWorkspace:{atoms:[{id:0},{id:1}],grid:{radius:1}},
    atomicTopology:{source:'hex-resample',edges:[{first:0,second:1,rank:3,length:1}]}};
  const documents=[{id:'submitted',stage:'merged'}, {id:'inset',stage:'inset',parentId:'submitted'},
    {id:'smooth',stage:'smoothed',parentId:'inset'}];
  const state={generating:false,selected:new Set(),selectedBlockIds:new Set(),project:{...graphFields,
    workspace:{stage:'smoothed',currentDocumentId:'smooth',stageSources:{},documents}}};
  const node=()=>({dataset:{},replaceChildren(){},value:'',checked:false});
  const ui=Object.fromEntries(['generationProgress','linkStatus','generateLinksButton','importLinksInput','exportLinksButton',
    'captureLinksButton','exportLinkDocument','addRegionLinkButton','removeRegionLinkButton','restoreRegionLinkButton',
    'linkSelection','linkCount','workspaceDocumentList'].map(name=>[name,node()]));
  const ctx=vm.createContext({crypto:webcrypto,TextEncoder,structuredClone,Uint32Array,Uint8Array,Float64Array,BigUint64Array,
    state,ui,document:{createElement:()=>node()},snapshot(){},nextPaint:async()=>{},confirm:()=>true,
    refreshWorkspaceDocuments(){},refreshAll(){},setMode(){},showTaskComplete(){},
    ensureWorkspace:()=>state.project.workspace,workspaceStage:()=>state.project.workspace.stage,
    workspaceAllows:(...stages)=>stages.includes(state.project.workspace.stage),
    captureWorkspaceDocument:stage=>{
      const doc={id:'links',stage,linkData:state.project.regionLinks};
      state.project.workspace.documents.push(doc);state.project.workspace.stage=stage;
      state.project.workspace.currentDocumentId=doc.id;state.project.workspace.linkExportDocumentId=doc.id;return doc;
    },vectorCellArea:()=>1,cellPolygons:()=>[],polygonCentroid(){},
  });
  for(const file of ['board-links.js','board-links-ui.js'])vm.runInContext(fs.readFileSync(path.join(__dirname,'..',file),'utf8'),ctx);
  ctx.geometryBackend={buildRegionLinks:input=>ctx.boardLinks.build(input)};
  return {ctx,state,ui};
}
test('links generated from smoothed display branch remain a sibling of inset under the submitted partition',async()=>{
  const {ctx,state}=setup();await ctx.boardLinkUI.run('generate');
  assert.equal(state.project.workspace.stage,'links');assert(state.project.regionLinks);
  const document=state.project.workspace.documents.at(-1);
  assert.equal(document.parentId,'submitted');
  assert.equal(state.project.regionLinks.geometrySourceDocumentId,'smooth');
  assert.equal(state.generating,false);
});
test('map export can reference a link resource from its independent sibling branch without loading geometry',async()=>{
  const {ctx,state}=setup();await ctx.boardLinkUI.run('generate');
  const graph=state.project.regionLinks;
  state.project.workspace.stage='smoothed';state.project.workspace.currentDocumentId='smooth';
  state.project.regionLinks=null;
  assert.equal(await ctx.boardLinkUI.graphForExport(),graph);
  state.project.workspace.linkExportDocumentId=null;
  assert.equal(await ctx.boardLinkUI.graphForExport(),null);
});
