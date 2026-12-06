// Optional real-browser check. Requires the editor server and Microsoft Edge.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {spawn}=require('node:child_process');
const review=path.resolve(__dirname,'../../review'),port=9347;
fs.mkdirSync(review,{recursive:true});
const browser=spawn('C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',[
  '--headless=new','--disable-gpu','--no-first-run','--no-default-browser-check',
  `--remote-debugging-port=${port}`,`--user-data-dir=${path.join(review,'links-browser-profile')}`,'about:blank',
],{windowsHide:true,stdio:'ignore'});
const delay=ms=>new Promise(resolve=>setTimeout(resolve,ms));
let ws,next=0;const pending=new Map(),errors=[];
function call(method,params={}) {return new Promise((resolve,reject)=>{
  const id=++next,timeout=setTimeout(()=>{pending.delete(id);reject(Error(`CDP timeout: ${method}`));},30000);
  pending.set(id,{resolve,reject,timeout});ws.send(JSON.stringify({id,method,params}));
});}
async function evaluate(expression) {
  const response=await call('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});
  if(response.exceptionDetails)throw Error(response.exceptionDetails.exception?.description||response.exceptionDetails.text);
  return response.result.value;
}
(async()=>{
  let targets;
  for(let i=0;i<100;i++) {try{targets=await(await fetch(`http://127.0.0.1:${port}/json/list`)).json();break;}catch{await delay(100);}}
  if(!targets)throw Error('Edge debugging endpoint unavailable');
  ws=new WebSocket(targets.find(target=>target.type==='page').webSocketDebuggerUrl);
  await new Promise((resolve,reject)=>{ws.addEventListener('open',resolve,{once:true});ws.addEventListener('error',reject,{once:true});});
  ws.addEventListener('message',event=>{
    const message=JSON.parse(event.data);
    if(message.method==='Runtime.exceptionThrown')errors.push(message.params.exceptionDetails.exception?.description||message.params.exceptionDetails.text);
    const request=pending.get(message.id);if(!request)return;pending.delete(message.id);clearTimeout(request.timeout);
    message.error?request.reject(Error(message.error.message)):request.resolve(message.result);
  });
  await call('Runtime.enable');await call('Page.enable');
  await call('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
  await call('Page.navigate',{url:process.env.BOARD_EDITOR_URL||'http://127.0.0.1:8765/tools/map/board-editor/'});
  let ready=false;
  for(let i=0;i<200;i++) {
    if(await evaluate("typeof state !== 'undefined' && typeof boardLinkUI === 'object' && !!state.background && !!document.querySelector('main').style.getPropertyValue('--left-panel-width')")){ready=true;break;}
    await delay(100);
  }
  assert(ready,'editor failed to initialize: '+errors.join('\n'));
  await evaluate(`(()=>{for(const handle of document.querySelectorAll('.panel-resizer'))handle.dispatchEvent(new MouseEvent('dblclick'));return new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)));})()`);
  const panelWidths=await evaluate(`({left:document.querySelector('.left-panel').getBoundingClientRect().width,
    right:document.querySelector('.right-panel').getBoundingClientRect().width})`);
  for(const [side,delta] of [['left',60],['right',-45]]) {
    const point=await evaluate(`(()=>{const r=document.querySelector('.panel-resizer[data-panel="${side}"]').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+80};})()`);
    await call('Input.dispatchMouseEvent',{type:'mousePressed',...point,button:'left',buttons:1,clickCount:1});
    await call('Input.dispatchMouseEvent',{type:'mouseMoved',x:point.x+delta,y:point.y,buttons:1});
    await call('Input.dispatchMouseEvent',{type:'mouseReleased',x:point.x+delta,y:point.y,button:'left',buttons:0,clickCount:1});
  }
  await evaluate('new Promise(resolve=>requestAnimationFrame(()=>requestAnimationFrame(resolve)))');
  const resized=await evaluate(`({left:document.querySelector('.left-panel').getBoundingClientRect().width,
    right:document.querySelector('.right-panel').getBoundingClientRect().width,
    stage:document.querySelector('#stage').getBoundingClientRect().width,canvas:canvas.width,
    saved:JSON.parse(localStorage.getItem('wc2-board-panel-widths:v1'))})`);
  assert.equal(resized.left,panelWidths.left+60);assert.equal(resized.right,panelWidths.right+45);
  assert.equal(resized.canvas,Math.round(resized.stage));
  assert.equal(resized.saved.left,resized.left);assert.equal(resized.saved.right,resized.right);
  await call('Page.reload');
  for(let i=0;i<200;i++) {
    if(await evaluate("typeof state!=='undefined'&&typeof boardLinkUI==='object'&&!!state.background&&!!document.querySelector('main').style.getPropertyValue('--left-panel-width')"))break;
    await delay(100);
  }
  const restored=await evaluate(`({left:document.querySelector('.left-panel').getBoundingClientRect().width,
    right:document.querySelector('.right-panel').getBoundingClientRect().width})`);
  assert.equal(restored.left,resized.left);assert.equal(restored.right,resized.right);
  console.log('PASS draggable sidebars, canvas resize and width persistence',restored);
  const result=await evaluate(`(async()=>{
    const cells=[vectorCellFromGeometry([[[[0,0],[5,0],[5,10],[0,10]]]],{id:0,domainKind:'land'}),
      vectorCellFromGeometry([[[[5,0],[10,0],[10,10],[5,10]]]],{id:1,domainKind:'ocean'})];
    cells[0].atomicCellIds=[0];cells[1].atomicCellIds=[1];
    const regions=cells.map((cell,i)=>({id:10+i*10,cellIds:[cell.id],
      outline:cell.polygons.map(p=>p.map(r=>r.map(point=>[point.x,point.y])))}));
    Object.assign(state.project,{workArea:{x:0,y:0,width:10,height:10},cells,regions,regionLinks:null,
      hexWorkspace:{atoms:[{id:0},{id:1}],grid:{radius:1}},atomicTopology:{source:'hex-resample',edges:[{first:0,second:1,rank:3,length:10}]}});
    const data=captureWorkspaceData();
    state.project.workspace={version:3,stage:'merged',currentDocumentId:'submitted',stageSources:{merged:'submitted'},
      documents:[{id:'submitted',stage:'merged',name:'Submitted fixture',createdAt:new Date().toISOString(),data}]};
    state.project.guides=[];state.selected.clear();state.selectedBlockIds.clear();refreshAll();focusWorkArea();
    await boardLinkUI.run('generate');
    if(ui.taskCompleteDialog.open)ui.taskCompleteDialog.close();
    if(state.project.workspace.stage!=='links')throw Error(ui.linkStatus.textContent);
    state.selected=new Set([0,1]);await boardLinkUI.edit('remove');
    if(boardLinks.effective(state.project.regionLinks).length!==0)throw Error('remove failed');
    await boardLinkUI.edit('restore');ui.captureLinksButton.click();
    const linkDocument=ensureWorkspace().documents.find(document=>document.id===ensureWorkspace().currentDocumentId);
    if(linkDocument.parentId!=='submitted')throw Error('links are not parallel to inset');
    const graph=state.project.regionLinks;boardLinkUI.refresh();draw();
    return {links:boardLinks.effective(graph).length,parent:linkDocument.parentId,resource:linkDocument.id,
      selectedDocument:ui.workspaceDocumentList.value,selection:ui.linkSelection.textContent,
      stage:document.body.dataset.workspaceStage};
  })()`);
  assert.equal(result.links,1);assert.equal(result.stage,'links');
  assert.equal(result.selectedDocument,result.resource);
  const shot=await call('Page.captureScreenshot',{format:'png'});
  fs.writeFileSync(path.join(review,'links-workspace.png'),Buffer.from(shot.data,'base64'));
  const sibling=await evaluate(`(async()=>{
    const graph=state.project.regionLinks;
    await switchWorkspaceDocument('submitted');
    setWorkspaceStage('smoothed');captureWorkspaceDocument('smoothed');refreshAll();
    const selected=await boardLinkUI.graphForExport(),fresh=await boardLinkUI.basis();
    return {same:selected.topologyId===graph.topologyId&&fresh.topologyId===graph.topologyId,
      selected:ui.exportLinkDocument.value,stage:workspaceStage()};
  })()`);
  assert.equal(sibling.same,true);assert.equal(sibling.stage,'smoothed');assert(sibling.selected);
  const attributes=await evaluate(`(async()=>{
    const smooth=ensureWorkspace().currentDocumentId;
    await boardAttributeUI.run('region');
    if(workspaceStage()!=='region-attributes')throw Error(document.getElementById('attributeStatus').textContent);
    if(ensureWorkspace().documents.at(-1).parentId!=='submitted')throw Error('type workspace is not parallel');
    state.selected=new Set([0]);refreshMetrics();
    document.getElementById('regionAttributeType').value='port';boardAttributeUI.apply();
    document.getElementById('regionBaseTax').value='12';document.getElementById('regionBaseIndustry').value='7';
    document.getElementById('applyRegionEconomy').click();boardAttributeUI.save('region');
    const types=state.project.regionTypes,economy=state.project.regionEconomy;
    if(types.entries[0].type!=='port'||economy.entries[0].baseIndustry!==7)throw Error('independent table edit failed');
    const attributeDoc=ensureWorkspace().currentDocumentId;
    if(!document.getElementById('exportregionAttributes').checkVisibility())throw Error('type export hidden');
    if(document.getElementById('exportButton').checkVisibility())throw Error('map output belongs to geometry workspaces');
    await switchWorkspaceDocument(smooth);
    const basis=await boardLinkUI.basis(),graph=await boardLinkUI.graphForExport();
    const refs=await boardAttributeUI.resourcesForExport(basis,graph);
    if(refs.regionTypes.entries[0].type!=='port'||refs.regionEconomy.entries[0].baseIndustry!==7)throw Error('sibling table references lost');
    if(state.project.regionTypes)throw Error('old geometry snapshot inherited types');
    await switchWorkspaceDocument(ui.exportLinkDocument.value);
    const linkSource=ensureWorkspace().currentDocumentId;await boardAttributeUI.run('link');
    if(workspaceStage()!=='link-attributes'||ensureWorkspace().documents.at(-1).parentId!==linkSource)throw Error('link attributes parent mismatch');
    if(state.project.linkAttributes.topologyEdges.length!==1||state.project.linkAttributes.remoteLinks.length!==0)throw Error('contact classification failed');
    await switchWorkspaceDocument(attributeDoc);
    if(state.project.regionEconomy.entries[0].baseIndustry!==7)throw Error('history did not restore economy');
    draw();return {stage:workspaceStage(),type:state.project.regionTypes.entries[0].type,
      baseIndustry:state.project.regionEconomy.entries[0].baseIndustry,documents:ensureWorkspace().documents.length};
  })()`);
  assert.equal(attributes.type,'port');assert.equal(attributes.baseIndustry,7);
  console.log('PASS attribute workspace branches, separate type/economy edits, archived restore and link classification',attributes);
  const totalExport=await evaluate(`(async()=>{
    const files=new Map(),directory={getDirectoryHandle:async()=>directory,getFileHandle:async name=>({createWritable:async()=>({
      write:async blob=>files.set(name,blob),close:async()=>{},abort:async()=>{}})})};
    const original=globalThis.showDirectoryPicker;globalThis.showDirectoryPicker=async()=>directory;
    try{await boardWorkspaceExport.exportAll();}finally{globalThis.showDirectoryPicker=original;}
    if(ui.taskCompleteDialog.open)ui.taskCompleteDialog.close();
    const index=JSON.parse(await files.get('workspace.index.json').text());
    const file=index.workspaces.find(entry=>entry.stage==='region-attributes');
    const restored=await boardProjectOpener.load(new File([files.get(file.file)],file.file,{type:'application/json'}));
    if(restored.regionTypes.entries[0].type!=='port'||restored.regionEconomy.entries[0].baseIndustry!==7)throw Error('compact exported project could not be reopened');
    await boardWorkspaceArchive.discard(restored.workspace.documents);
    return {workspaces:index.workspaces.length,files:files.size,restoredStage:restored.workspace.stage};
  })()`);
  console.log('PASS unified latest-workspace export and real Worker reimport',totalExport);
  const selection=await evaluate(`(()=>{
    state.project.cells[0].isolationBlockId=7;state.project.cells[1].isolationBlockId=7;
    const selector=document.getElementById('selectionMode');selector.value='block';selector.dispatchEvent(new Event('change'));
    state.selectedBlockIds.add(7);refreshMetrics();
    if(boardSelection.selectedRegionIds().length!==2)throw Error('block attribute scope not synchronized');
    const before=state.project.regionEconomy.entries.map(e=>e.baseTax);
    document.getElementById('defaultRegionType').value='capital';document.getElementById('defaultRegionType').dispatchEvent(new Event('change'));
    document.getElementById('defaultBaseTax').value='9';document.getElementById('defaultBaseTax').dispatchEvent(new Event('change'));
    if(state.project.regionEconomy.entries.some((e,i)=>e.baseTax!==before[i]))throw Error('changing defaults overwrote existing economy');
    document.getElementById('applyAttributeDefaults').click();
    if(!state.project.regionTypes.entries.every(e=>e.type==='capital')||!state.project.regionEconomy.entries.every(e=>e.baseTax===9))throw Error('block-scoped default application failed');
    document.getElementById('defaultBaseTax').value='11';document.getElementById('defaultBaseTax').dispatchEvent(new Event('change'));
    document.getElementById('defaultBaseIndustry').value='4';document.getElementById('defaultBaseIndustry').dispatchEvent(new Event('change'));
    document.getElementById('applyDefaultType').checked=false;document.getElementById('applyDefaultIndustry').checked=false;
    document.getElementById('applyAttributeDefaults').click();
    if(!state.project.regionTypes.entries.every(e=>e.type==='capital')||!state.project.regionEconomy.entries.every(e=>e.baseTax===11&&e.baseIndustry===0))throw Error('tax-only defaults changed unrelated fields');
    document.getElementById('applyDefaultTax').checked=false;document.getElementById('applyDefaultIndustry').checked=true;
    document.getElementById('applyAttributeDefaults').click();
    if(!state.project.regionEconomy.entries.every(e=>e.baseTax===11&&e.baseIndustry===4))throw Error('industry-only defaults changed tax');
    const previousTypes=state.project.regionTypes;
    state.project.regionTypes=boardAttributes.assign(previousTypes,[10],'large city');
    state.project.regionTypes=boardAttributes.assign(state.project.regionTypes,[20],'normal city');
    const symbols=[];boardAttributeUI.draw({save(){},restore(){},strokeText(){},fillText(text){symbols.push(text);}});
    state.project.regionTypes=previousTypes;
    if(symbols.join(',')!=='○,●')throw Error('large/normal city symbols are reversed');
    selector.value='edge';selector.dispatchEvent(new Event('change'));boardSelection.pick({x:5.1,y:5});
    if(state.selectedEdges.size!==1)throw Error('shared edge click failed');
    if(boardSelection.selectedRegionIds().length||boardSelection.selectedRegionIds(true).length!==2)throw Error('edge selection leaked into region attribute scope');
    if(!document.getElementById('applyBlockCountButton').disabled||!document.getElementById('applyRegionEconomy').disabled)throw Error('edge enables repartition/economy edits');
    setWorkspaceStage('hex');refreshAll();const confirmOriginal=globalThis.confirm;
    globalThis.confirm=()=>true;try{boardSelection.beginAdjust();}finally{globalThis.confirm=confirmOriginal;}
    if(state.mode!=='edge-redraw'||state.edgeAdjustment.regionIds.length!==2)throw Error('atomic edge redraw did not start');
    setWorkspaceStage('region-attributes');setMode('select');refreshAll();
    return {type:state.project.regionTypes.entries[0].type,baseTax:state.project.regionEconomy.entries[0].baseTax,selection:state.selectionKind};
  })()`);
  console.log('PASS unified selection dropdown, block-scoped attributes, editable defaults and edge-redraw preparation',selection);
  const brushPoints=await evaluate(`(()=>{
    state.selected.clear();setMode('select');
    const method=document.getElementById('selectionInteraction');method.value='brush';method.dispatchEvent(new Event('change'));
    const size=document.getElementById('selectionBrushSize');size.value='18';size.dispatchEvent(new Event('input'));
    document.getElementById('selectionBrushAction').value='add';refreshMetrics();focusWorkArea();
    globalThis.brushRenderCacheBefore=state.vectorRenderCache;
    const box=canvas.getBoundingClientRect(),at=p=>{const s=mapToScreen(p);return {x:box.x+s.x,y:box.y+s.y};};
    return {first:at({x:2,y:5}),second:at({x:8,y:5})};
  })()`);
  await call('Input.dispatchMouseEvent',{type:'mouseMoved',...brushPoints.first});
  await call('Input.dispatchMouseEvent',{type:'mousePressed',...brushPoints.first,button:'left',buttons:1,clickCount:1});
  await call('Input.dispatchMouseEvent',{type:'mouseMoved',...brushPoints.second,buttons:1});
  await call('Input.dispatchMouseEvent',{type:'mouseReleased',...brushPoints.second,button:'left',buttons:0,clickCount:1});
  const painted=await evaluate(`({selected:[...state.selected].sort(),diameter:document.getElementById('selectionBrushPreview').getBoundingClientRect().width,
    cachePreserved:state.vectorRenderCache===globalThis.brushRenderCacheBefore,
    saved:JSON.parse(localStorage.getItem('wc2-board-selection-brush:v1')),number:document.getElementById('selectionBrushSizeNumber').value})`);
  assert.deepEqual(painted.selected,[0,1]);assert.equal(painted.diameter,18);assert.equal(painted.saved.size,18);
  assert.equal(painted.number,'18');assert.equal(painted.cachePreserved,true);
  await evaluate(`document.getElementById('selectionBrushAction').value='erase';document.getElementById('selectionBrushAction').dispatchEvent(new Event('change'))`);
  await call('Input.dispatchMouseEvent',{type:'mousePressed',...brushPoints.second,button:'left',buttons:1,clickCount:1});
  await call('Input.dispatchMouseEvent',{type:'mouseReleased',...brushPoints.second,button:'left',buttons:0,clickCount:1});
  assert.deepEqual(await evaluate('[...state.selected]'),[0]);
  console.log('PASS physical brush drag, adjustable screen diameter, erase and retained render cache',painted);
  const geography=await evaluate(`(async()=>{
    document.getElementById('selectionInteraction').value='click';setMode('select');
    if(state.project.regionGeography?.entries.map(e=>e.domain).join(',')!=='land,sea')throw Error('region geography was not inherited on workspace creation');
    const typeTable=state.project.regionTypes,economy=state.project.regionEconomy;
    state.selected=new Set([0]);refreshMetrics();document.getElementById('regionGeographyDomain').value='sea';boardGeographyUI.apply('region');
    if(state.project.regionGeography.entries[0].domain!=='sea')throw Error('manual region geography edit failed');
    state.project.regionGeography=null;await boardGeographyUI.run('region','reset');
    if(state.project.regionGeography.entries[0].domain!=='land'||state.project.regionTypes!==typeTable||state.project.regionEconomy!==economy)throw Error('legacy reset damaged non-geographic tables');
    const regionDoc=ensureWorkspace().currentDocumentId;
    const linkDoc=ensureWorkspace().stageSources.links;await switchWorkspaceDocument(linkDoc);
    if(!state.project.linkGeography?.topologyEdges[0].coast)throw Error('coast was not inherited on link creation');
    state.project.guides=[{id:'rivers',source:'world-rivers.svg'}];state.guidePaths.set('rivers',[[{x:5,y:0},{x:5,y:10}]]);
    state.project.atomicTopology={...state.project.atomicTopology,edges:state.project.atomicTopology.edges.map(e=>({...e,segments:[{a:{x:5,y:0},b:{x:5,y:10}}]}))};
    state.project.linkGeography=null;const graph=state.project.regionLinks;
    await boardGeographyUI.run('link','reset');
    if(!state.project.linkGeography.topologyEdges[0].coast||!state.project.linkGeography.topologyEdges[0].river)throw Error('legacy river/coast reset failed');
    state.selected=new Set([0,1]);setMode('select');refreshMetrics();
    document.getElementById('linkGeographycoast').checked=false;document.getElementById('linkGeographyriver').checked=true;boardGeographyUI.apply('link');
    if(state.project.linkGeography.topologyEdges[0].coast||!state.project.linkGeography.topologyEdges[0].river||state.project.regionLinks!==graph)throw Error('geography edit changed links');
    const linkGeo=state.project.linkGeography;captureWorkspaceDocument('links');
    await switchWorkspaceDocument(regionDoc);
    const basis=await boardLinkUI.basis(),selectedGraph=await boardLinkUI.graphForExport();
    const refs=await boardGeographyUI.resourcesForExport(basis,selectedGraph);
    if(refs.regionGeography.entries[0].domain!=='land'||!refs.linkGeography.topologyEdges[0].river||refs.linkGeography.topologyEdges[0].coast)throw Error('independent geographic resource selection failed');
    return {region:refs.regionGeography.entries.map(e=>e.domain),coast:refs.linkGeography.topologyEdges[0].coast,river:refs.linkGeography.topologyEdges[0].river};
  })()`);
  console.log('PASS inherited/manual/reset geography and sibling geographic resources',geography);
  const neutralBase=await evaluate(`(async()=>{
    const source=new Blob(['<svg xmlns="http://www.w3.org/2000/svg" width="100" height="80" viewBox="0 0 100 80"><rect width="100" height="80" fill="#c9dce4"/><g fill="#e9e2cf"><rect x="10" width="80" height="80"/></g><g fill="#c9dce4" stroke="#756f61"><rect x="40" y="20" width="20" height="20"/></g><g fill="none" stroke="#91b9c8"><path d="M20 55 L80 55"/></g></svg>'],{type:'image/svg+xml'});
    const neutral=await boardBaseAppearance.neutralize(source),url=URL.createObjectURL(neutral),image=await loadImage(url);
    const view=document.createElement('canvas');view.width=100;view.height=80;const context=view.getContext('2d');context.drawImage(image,0,0);
    const alpha=(x,y)=>context.getImageData(x,y,1,1).data[3],color=(x,y)=>[...context.getImageData(x,y,1,1).data];
    const result={sea:alpha(5,30),lake:alpha(50,30),land:alpha(20,30),outline:alpha(50,20),riverPixel:color(25,55),landPixel:color(25,50)};
    URL.revokeObjectURL(url);if(await boardBaseAppearance.neutralize(neutral)!==neutral)throw Error('neutralization is not idempotent');
    return result;
  })()`);
  assert.equal(neutralBase.sea,0);assert.equal(neutralBase.lake,0);assert.equal(neutralBase.land,255);assert(neutralBase.outline>0);
  assert.deepEqual(neutralBase.riverPixel,neutralBase.landPixel);
  console.log('PASS export-only neutral SVG removes water/river colors and preserves lake outlines',neutralBase);
  const exportedGeography=await evaluate(`(async()=>{
    const files=new Map(),directory=(prefix='')=>({getDirectoryHandle:async name=>directory(prefix+name+'/'),getFileHandle:async(name,options)=>{
      const path=prefix+name;if(!files.has(path)&&!options?.create)throw Object.assign(Error('missing'),{name:'NotFoundError'});
      return {getFile:async()=>files.get(path),createWritable:async()=>({write:async blob=>files.set(path,blob),close:async()=>{}})};
    }});
    const picker=globalThis.showDirectoryPicker;globalThis.showDirectoryPicker=async()=>directory();
    try{await exportBoard();}finally{globalThis.showDirectoryPicker=picker;}
    if(ui.taskCompleteDialog.open)ui.taskCompleteDialog.close();
    const entry=[...files].find(([name])=>name.endsWith('/map.document.json'));if(!entry)throw Error(ui.validationText.textContent);
    const map=JSON.parse(await entry[1].text()),prefix=entry[0].slice(0,entry[0].lastIndexOf('/')+1);
    if(!map.regionGeography||!map.linkGeography||map.source.appearance!=='geography-neutral')throw Error('geography references or neutral appearance omitted');
    for(const ref of [map.regionGeography,map.linkGeography])if(!files.has(prefix+ref.uri)||ref.sha256)throw Error('named geographic resource missing or checksum still exported');
    const base=[...files].find(([name])=>name.endsWith(map.source.uri.split('/').at(-1)))[1];
    const xml=new DOMParser().parseFromString(await base.text(),'image/svg+xml');
    if(xml.documentElement.getAttribute('data-wc2-appearance')!=='geography-neutral')throw Error('colorful source was exported');
    if(!state.background.src.includes('world-gameplay-background-rivers-v24.svg'))throw Error('export altered the editor background');
    return {sourceAppearance:map.source.appearance,regionGeography:!!map.regionGeography,linkGeography:!!map.linkGeography,fileCount:files.size};
  })()`);
  console.log('PASS real map export retains geography resources while exporting a neutral copy of the colored base',exportedGeography);
  const placement=await evaluate(`(async()=>{
    setWorkspaceStage('smoothed');captureWorkspaceDocument('smoothed');refreshAll();
    await boardPresentationUI.run('create');
    if(workspaceStage()!=='presentation'||!state.project.regionPresentation)throw Error(document.getElementById('presentationStatus').textContent);
    focusWorkArea();document.getElementById('presentationPointKind').value='army';
    const entry=state.project.regionPresentation.entries[0],a=state.project.workArea,p=mapToScreen({x:a.x+entry.army[0],y:a.y+entry.army[1]}),rect=canvas.getBoundingClientRect();
    globalThis.placementBefore=structuredClone(entry);
    return {id:entry.areaId,x:p.x+rect.left,y:p.y+rect.top,delta:.1*state.transform.scale,count:state.project.regionPresentation.entries.length};
  })()`);
  await call('Input.dispatchMouseEvent',{type:'mousePressed',x:placement.x,y:placement.y,button:'left',buttons:1,clickCount:1});
  await call('Input.dispatchMouseEvent',{type:'mouseMoved',x:placement.x-placement.delta,y:placement.y,buttons:1});
  await call('Input.dispatchMouseEvent',{type:'mouseReleased',x:placement.x-placement.delta,y:placement.y,button:'left',buttons:0,clickCount:1});
  const placed=await evaluate(`(async()=>{
    const entry=state.project.regionPresentation.entries[0];
    if(Math.abs(entry.army[0]-placementBefore.army[0]+.1)>.001)throw Error('physical point drag failed: '+document.getElementById('presentationStatus').textContent);
    if(JSON.stringify(entry.marker)!==JSON.stringify(placementBefore.marker)||JSON.stringify(entry.flag)!==JSON.stringify(placementBefore.flag))throw Error('army drag changed property/building anchors');
    document.getElementById('savePresentation').click();const saved=ensureWorkspace().currentDocumentId;
    const latest=ensureWorkspace().documents.find(d=>d.id===saved);if(latest.presentationData!==state.project.regionPresentation)throw Error('point snapshot metadata missing');
    const panel=document.querySelector('.right-panel');panel.scrollTop=panel.scrollHeight;
    await new Promise(resolve=>requestAnimationFrame(resolve));
    const bar=document.querySelector('.workspace-save-bar').getBoundingClientRect(),bounds=panel.getBoundingClientRect();
    if(Math.abs(bar.top-bounds.top)>2)throw Error('save bar scrolled away');panel.scrollTop=0;
    const data=captureWorkspaceData();if(!data.regionPresentation)throw Error('points missing from project snapshot');
    const geometry=await buildExportAreas(state.project.workArea),basis=await boardLinkUI.basis(),hash=await sha256(buildExportGeometry(geometry,state.project.workArea,basis.topologyId));
    boardPresentation.importTable(geometry,basis.topologyId,hash,state.project.regionPresentation);
    const manual=state.project.regionPresentation;
    const smooth=[...ensureWorkspace().documents].reverse().find(d=>d.stage==='smoothed');await switchWorkspaceDocument(smooth.id);
    if(await boardPresentationUI.resourceForExport()!==manual)throw Error('sibling manual point selection lost');
    await switchWorkspaceDocument(saved);
    if(Math.abs(state.project.regionPresentation.entries[0].army[0]-entry.army[0])>.0001)throw Error('point snapshot did not restore');
    return {stage:workspaceStage(),count:manual.entries.length,manual:entry.army,snapshot:saved};
  })()`);
  assert.equal(placed.stage,'presentation');assert.equal(placed.count,placement.count);
  console.log('PASS presentation workspace, physical dragging, fixed save bar and sibling point resource',placed);
  const placementShot=await call('Page.captureScreenshot',{format:'png'});fs.writeFileSync(path.join(review,'presentation-workspace.png'),Buffer.from(placementShot.data,'base64'));
  const attributeShot=await call('Page.captureScreenshot',{format:'png'});
  fs.writeFileSync(path.join(review,'attributes-workspace.png'),Buffer.from(attributeShot.data,'base64'));
  const importedSize=await evaluate(`(async()=>{
    const file=new File(['<svg xmlns="http://www.w3.org/2000/svg" width="200" height="100" viewBox="0 0 100 50"><rect width="100" height="50" fill="tan"/></svg>'],
      'retina-source.svg',{type:'image/svg+xml'});
    const transfer=new DataTransfer();transfer.items.add(file);ui.backgroundInput.files=transfer.files;ui.backgroundInput.dispatchEvent(new Event('change'));
    for(let i=0;i<200&&state.project.source.image!=='retina-source.svg';i++)await new Promise(resolve=>setTimeout(resolve,10));
    return {width:state.project.source.width,height:state.project.source.height,intrinsic:state.background.naturalWidth};
  })()`);
  assert.equal(importedSize.width,100);assert.equal(importedSize.height,50);assert.equal(importedSize.intrinsic,200);
  console.log('PASS imported SVG viewBox dimensions keep 2x assets aligned with guides',importedSize);
  assert.deepEqual(errors,[]);
  console.log('PASS real-browser links workspace, manual edits, sibling resource selection and topology reuse',result,sibling);
})().catch(error=>{console.error(error);process.exitCode=1;}).finally(async()=>{
  if(ws?.readyState===WebSocket.OPEN){ws.send(JSON.stringify({id:++next,method:'Browser.close'}));ws.close();}
  browser.kill();for(const request of pending.values())clearTimeout(request.timeout);
});
