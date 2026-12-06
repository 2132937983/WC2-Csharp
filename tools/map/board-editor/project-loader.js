"use strict";

// Locate selected JSON values in UTF-8 bytes without creating one enormous
// string/object. Historical snapshot bodies remain slices of the source Blob.
(() => {
  const space=b=>b===32||b===9||b===10||b===13;
  const delimiter=b=>space(b)||b===44||b===93||b===125;
  class RangeScanner {
    constructor(){this.offset=0;this.stack=[];this.records=[];this.started=false;this.complete=false;this.skip=null;this.key=null;this.bom=0;}
    fail(message){throw Error(`工程 JSON 无效（字节 ${this.offset}）：${message}`);}
    descend(path,b) {
      return b===123&&(path.length===1&&path[0]==='workspace'||path.length===3&&path[0]==='workspace'&&path[1]==='documents')||
        b===91&&path.length===2&&path[0]==='workspace'&&path[1]==='documents';
    }
    doneValue(path,start,end){
      this.records.push({path,start,end});
      const parent=this.stack.at(-1);parent.mode='comma';parent.afterComma=false;if(parent.kind==='array')parent.index++;
    }
    close(b) {
      const context=this.stack.pop();
      if((context.kind==='object'?125:93)!==b)this.fail('括号不匹配');
      if(!this.stack.length){this.complete=true;return;}
      const parent=this.stack.at(-1);parent.mode='comma';parent.afterComma=false;if(parent.kind==='array')parent.index++;
    }
    feed(bytes) {
      for(let i=0;i<bytes.length;i++,this.offset++) {
        const b=bytes[i];
        if(this.bom){if(b!==(this.bom===1?187:191))this.fail('UTF-8 BOM 无效');this.bom=this.bom===1?2:0;continue;}
        if(!this.started){if(this.offset===0&&b===239){this.bom=1;continue;}if(space(b))continue;
          if(b!==123)this.fail('工程根节点应为对象');this.started=true;
          this.stack.push({kind:'object',path:[],mode:'key',afterComma:false});continue;}
        if(this.complete){if(!space(b))this.fail('根节点后有多余内容');continue;}
        if(this.key) {
          this.key.bytes.push(b);if(this.key.bytes.length>65536)this.fail('属性名称过长');
          if(this.key.escape)this.key.escape=false;
          else if(b===92)this.key.escape=true;
          else if(b===34){const parent=this.stack.at(-1);
            parent.name=JSON.parse(new TextDecoder().decode(new Uint8Array(this.key.bytes)));parent.mode='colon';this.key=null;}
          continue;
        }
        if(this.skip) {
          const skip=this.skip;
          if(skip.primitive) {
            if(!delimiter(b))continue;
            this.doneValue(skip.path,skip.start,this.offset);this.skip=null;
          } else {
            if(skip.string) {
              if(skip.escape)skip.escape=false;
              else if(b===92)skip.escape=true;
              else if(b===34){skip.string=false;if(!skip.brackets.length){
                this.doneValue(skip.path,skip.start,this.offset+1);this.skip=null;}}
            } else if(b===34)skip.string=true;
            else if(b===123||b===91)skip.brackets.push(b===123?125:93);
            else if(b===125||b===93){if(skip.brackets.pop()!==b)this.fail('值中的括号不匹配');
              if(!skip.brackets.length){this.doneValue(skip.path,skip.start,this.offset+1);this.skip=null;}}
            continue;
          }
        }
        if(space(b))continue;
        const context=this.stack.at(-1);
        if(context.mode==='comma') {
          if(b===(context.kind==='object'?125:93)){this.close(b);continue;}
          if(b!==44)this.fail('缺少逗号');
          context.mode=context.kind==='object'?'key':'value';context.afterComma=true;continue;
        }
        if(context.mode==='key') {
          if(b===125&&!context.afterComma){this.close(b);continue;}
          if(b!==34)this.fail('缺少属性名称');this.key={bytes:[34],escape:false};continue;
        }
        if(context.mode==='colon'){if(b!==58)this.fail('缺少冒号');context.mode='value';continue;}
        if(context.kind==='array'&&b===93&&!context.afterComma){this.close(b);continue;}
        if(b===93||b===125||b===44||b===58)this.fail('缺少属性值');
        const path=[...context.path,context.kind==='object'?context.name:context.index];
        if(this.descend(path,b)) {
          this.stack.push({kind:b===123?'object':'array',path,mode:b===123?'key':'value',index:0,afterComma:false});
        } else this.skip={path,start:this.offset,primitive:b!==123&&b!==91&&b!==34,string:b===34,
          escape:false,brackets:b===123?[125]:b===91?[93]:[]};
      }
    }
    finish(){if(!this.complete||this.stack.length||this.skip||this.key)this.fail('文件未完整结束');return this.records;}
  }
  async function scan(file,progress=()=>{}) {
    const scanner=new RangeScanner(),reader=file.stream().getReader();
    try {while(true){const {done,value}=await reader.read();if(done)break;scanner.feed(value);progress(scanner.offset,file.size);}}
    finally {reader.releaseLock();}
    return scanner.finish();
  }
  async function value(file,range){return JSON.parse(await file.slice(range.start,range.end).text());}
  globalThis.boardProjectLoader={RangeScanner,scan,value};
})();
