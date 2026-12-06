// Real-file import check in an isolated Edge profile; never changes the input.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {spawn}=require('node:child_process');
const file=path.resolve(process.argv[2]||'tools/test/d-day-coast.smoothed.board.json');
const review=path.resolve(__dirname,'../../review'),port=9348;
fs.mkdirSync(review,{recursive:true});
const browser=spawn('C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',[
  '--headless=new','--disable-gpu','--no-first-run','--no-default-browser-check',
  `--remote-debugging-port=${port}`,`--user-data-dir=${path.join(review,'project-browser-profile')}`,'about:blank',
],{windowsHide:true,stdio:'ignore'});
let ws,next=0;const pending=new Map(),errors=[];
const delay=ms=>new Promise(resolve=>setTimeout(resolve,ms));
function call(method,params={}){return new Promise((resolve,reject)=>{
  const id=++next,timeout=setTimeout(()=>{pending.delete(id);reject(Error(`CDP timeout: ${method}`));},120000);
  pending.set(id,{resolve,reject,timeout});ws.send(JSON.stringify({id,method,params}));
});}
async function evaluate(expression){const result=await call('Runtime.evaluate',{expression,awaitPromise:true,returnByValue:true});
  if(result.exceptionDetails)throw Error(result.exceptionDetails.exception?.description||result.exceptionDetails.text);return result.result.value;}
(async()=>{
  let targets;
  for(let i=0;i<100;i++){try{targets=await(await fetch(`http://127.0.0.1:${port}/json/list`,{signal:AbortSignal.timeout(1000)})).json();break;}catch{await delay(100);}}
  if(!targets)throw Error('Edge unavailable');
  ws=new WebSocket(targets.find(target=>target.type==='page').webSocketDebuggerUrl);
  await new Promise((resolve,reject)=>{ws.addEventListener('open',resolve,{once:true});ws.addEventListener('error',reject,{once:true});});
  ws.addEventListener('message',event=>{const message=JSON.parse(event.data);
    if(message.method==='Runtime.exceptionThrown')errors.push(message.params.exceptionDetails.exception?.description||message.params.exceptionDetails.text);
    const request=pending.get(message.id);if(!request)return;pending.delete(message.id);clearTimeout(request.timeout);
    message.error?request.reject(Error(message.error.message)):request.resolve(message.result);
  });
  await call('Runtime.enable');await call('Page.enable');
  await call('Emulation.setDeviceMetricsOverride',{width:1440,height:1000,deviceScaleFactor:1,mobile:false});
  await call('Page.navigate',{url:'http://127.0.0.1:8765/tools/map/board-editor/'});
  let ready=false;
  for(let i=0;i<300;i++){if(await evaluate("typeof state!=='undefined'&&!!state.background&&typeof boardProjectOpener==='object'")){ready=true;break;}await delay(100);}
  assert(ready,'editor initialization failed');
  const root=await call('DOM.getDocument'),input=await call('DOM.querySelector',{nodeId:root.root.nodeId,selector:'#projectInput'});
  const started=Date.now();await call('DOM.setFileInputFiles',{nodeId:input.nodeId,files:[file]});
  let loaded=false,last='';
  for(let i=0;i<240;i++){
    const status=await evaluate(`({busy:state.generating,title:ui.taskCompleteTitle.textContent,
      message:document.querySelector('dialog:not(#taskCompleteDialog) p')?.textContent||ui.taskCompleteMessage.textContent})`);
    if(status.message!==last){last=status.message;console.log(last);}
    if(!status.busy&&status.title==='工程打开完成'){loaded=true;break;}
    if(!status.busy&&status.title==='打开工程失败')throw Error(status.message);
    await delay(1000);
  }
  assert(loaded,'project import did not finish');
  const result=await evaluate(`(async()=>{
    if(ui.taskCompleteDialog.open)ui.taskCompleteDialog.close();
    const stats=await boardWorkspaceArchive.stats(workspaceArchiveReferences());
    return {regions:state.project.regions.length,cells:state.project.cells.length,
      atoms:state.project.hexWorkspace?.atoms?.length,documents:state.project.workspace.documents.length,
      stage:workspaceStage(),encoded:state.project.workspace.documents.every(document=>!document.data&&!!document.archiveKey),
      fallback:state.project.workspace.documents.filter(document=>document.archiveError).length,bytes:stats.bytes};
  })()`);
  assert(result.regions>0&&result.atoms>0&&result.documents>0&&result.encoded);assert.equal(result.fallback,0);
  const heap=await call('Runtime.getHeapUsage');
  const shot=await call('Page.captureScreenshot',{format:'png'});
  fs.writeFileSync(path.join(review,'project-loaded.png'),Buffer.from(shot.data,'base64'));
  const graph=await evaluate(`(async()=>{const graph=await boardLinkUI.basis();
    return {regions:graph.regions.length,links:graph.autoEdges.length,topologyId:graph.topologyId};})()`);
  assert.equal(graph.regions,result.regions);assert(graph.links>0);assert.deepEqual(errors,[]);
  console.log('PASS real-file streaming import',result,'seconds',(Date.now()-started)/1000,
    'main JS heap MiB',(heap.usedSize/1048576).toFixed(1),'link basis',graph);
})().catch(error=>{console.error(error);process.exitCode=1;}).finally(async()=>{
  if(ws?.readyState===WebSocket.OPEN){
    // Reclaim only this dedicated test profile's copied history blobs.
    try{await call('Storage.clearDataForOrigin',{origin:'http://127.0.0.1:8765',storageTypes:'indexeddb'});}catch{}
    ws.send(JSON.stringify({id:++next,method:'Browser.close'}));ws.close();
  }
  browser.kill();for(const request of pending.values())clearTimeout(request.timeout);
});
