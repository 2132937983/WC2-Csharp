"use strict";
(() => {
  const water='#c9dce4',riverColors=new Set(['#91b9c8','#5e9db8']),ns='http://www.w3.org/2000/svg';
  async function neutralize(blob){
    const text=await blob.text();if(!/<svg[\s>]/i.test(text))throw Error('去色导出需要 SVG 底图；可取消去色选项以导出原图');
    const xml=new DOMParser().parseFromString(text,'image/svg+xml'),root=xml.documentElement;
    if(root.localName!=='svg'||xml.querySelector('parsererror'))throw Error('SVG 底图无法解析');
    if(root.getAttribute('data-wc2-appearance')==='geography-neutral')return blob;
    const groups=[...root.children],ocean=groups.filter(e=>e.localName==='rect'&&e.getAttribute('fill')?.toLowerCase()===water);
    const lakes=groups.filter(e=>e.localName==='g'&&e.getAttribute('fill')?.toLowerCase()===water);
    const land=groups.filter(e=>e.localName==='g'&&e.getAttribute('fill')?.toLowerCase()==='#e9e2cf');
    const rivers=groups.filter(e=>e.localName==='g'&&riverColors.has(e.getAttribute('stroke')?.toLowerCase()));
    if(ocean.length!==1||!land.length)throw Error('无法识别底图的海陆分层；请使用标准 SVG 底图，或取消去色选项');
    for(const e of [...ocean,...rivers])e.remove();
    if(lakes.length){
      const box=(root.getAttribute('viewBox')||'').trim().split(/[\s,]+/).map(Number);
      if(box.length!==4||!box.every(Number.isFinite)||box[2]<=0||box[3]<=0)throw Error('去色底图缺少有效 viewBox');
      const defs=xml.createElementNS(ns,'defs'),mask=xml.createElementNS(ns,'mask'),id='wc2-dynamic-water-cutout';
      mask.setAttribute('id',id);mask.setAttribute('maskUnits','userSpaceOnUse');mask.setAttribute('maskContentUnits','userSpaceOnUse');
      mask.setAttribute('mask-type','luminance');mask.setAttribute('style','mask-type:luminance');
      for(const [key,value] of Object.entries({x:box[0],y:box[1],width:box[2],height:box[3]}))mask.setAttribute(key,String(value));
      const background=xml.createElementNS(ns,'rect');
      for(const key of ['x','y','width','height'])background.setAttribute(key,mask.getAttribute(key));
      background.setAttribute('fill','white');mask.append(background);
      for(const group of lakes){
        const cutout=group.cloneNode(true);cutout.removeAttribute('id');cutout.setAttribute('fill','black');cutout.setAttribute('stroke','none');
        for(const e of cutout.querySelectorAll('*')){e.removeAttribute('id');e.setAttribute('fill','black');e.setAttribute('stroke','none');}
        mask.append(cutout);group.setAttribute('fill','none');group.setAttribute('data-wc2-role','water');
      }
      defs.append(mask);root.insertBefore(defs,root.firstChild);
      for(const group of land)group.setAttribute('mask',`url(#${id})`);
    }
    root.setAttribute('data-wc2-appearance','geography-neutral');
    return new Blob([new XMLSerializer().serializeToString(xml)],{type:'image/svg+xml'});
  }
  globalThis.boardBaseAppearance={neutralize};
})();
