"use strict";
(() => {
  const main=document.querySelector('main'),stage=document.querySelector('#stage');
  const handles=[...document.querySelectorAll('.panel-resizer')];
  const key='wc2-board-panel-widths:v1',widths={left:250,right:250};
  try {
    const saved=JSON.parse(localStorage.getItem(key));
    for(const side of ['left','right'])if(Number.isFinite(saved?.[side]))widths[side]=saved[side];
  } catch {}
  const narrow=()=>matchMedia('(max-width: 900px)').matches;
  function maximum(side) {
    const other=narrow()?0:widths[side==='left'?'right':'left'];
    return Math.max(160,main.clientWidth-other-(narrow()?6:12)-(narrow()?160:300));
  }
  function apply() {
    widths.left=Math.max(160,Math.min(widths.left,maximum('left')));
    if(!narrow())widths.right=Math.max(160,Math.min(widths.right,maximum('right')));
    for(const side of ['left','right'])main.style.setProperty(`--${side}-panel-width`,`${widths[side]}px`);
    for(const handle of handles) {
      const side=handle.dataset.panel;
      handle.setAttribute('aria-valuemin','160');handle.setAttribute('aria-valuemax',String(maximum(side)));
      handle.setAttribute('aria-valuenow',String(Math.round(widths[side])));
    }
  }
  function save(){try{localStorage.setItem(key,JSON.stringify(widths));}catch{}}
  let drag=null,frame=0;
  const update=()=>{frame=0;if(drag){widths[drag.side]=drag.width+(drag.x-drag.start)*(drag.side==='left'?1:-1);}apply();};
  function finish(event) {
    if(!drag||event.pointerId!==drag.id)return;
    if(frame){cancelAnimationFrame(frame);frame=0;}update();
    const handle=drag.handle;drag=null;handle.classList.remove('dragging');document.body.classList.remove('panel-resizing');
    if(handle.hasPointerCapture(event.pointerId))handle.releasePointerCapture(event.pointerId);
    save();
  }
  for(const handle of handles) {
    const side=handle.dataset.panel;
    handle.addEventListener('pointerdown',event=>{
      if(event.button!==0||drag)return;event.preventDefault();
      drag={side,id:event.pointerId,start:event.clientX,x:event.clientX,width:widths[side],handle};
      handle.setPointerCapture(event.pointerId);handle.classList.add('dragging');document.body.classList.add('panel-resizing');
    });
    handle.addEventListener('dblclick',()=>{widths[side]=250;apply();save();});
    handle.addEventListener('keydown',event=>{
      if(!['ArrowLeft','ArrowRight','Home'].includes(event.key))return;event.preventDefault();
      widths[side]=event.key==='Home'?250:widths[side]+(event.key==='ArrowRight'?1:-1)*(side==='left'?1:-1)*(event.shiftKey?40:10);
      apply();save();
    });
  }
  window.addEventListener('pointermove',event=>{
    if(!drag||event.pointerId!==drag.id)return;
    if(!event.buttons){finish(event);return;}drag.x=event.clientX;
    if(!frame)frame=requestAnimationFrame(update);
  });
  window.addEventListener('pointerup',finish);
  window.addEventListener('pointercancel',finish);
  window.addEventListener('blur',()=>{if(drag)finish({pointerId:drag.id});});
  apply();window.addEventListener('resize',apply);
  // Grid changes do not emit window.resize. Resize only the map backing canvas;
  // keep its transform and editing state, and avoid rebuilding geometry caches.
  new ResizeObserver(()=>{if(typeof resizeCanvas==='function')resizeCanvas();}).observe(stage);
})();
