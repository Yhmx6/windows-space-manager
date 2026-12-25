import {createRequire} from 'node:module';
const {chromium}=createRequire(import.meta.url)('playwright');
import fs from 'node:fs/promises';
import path from 'node:path';
import {fileURLToPath} from 'node:url';
import {createServer} from 'node:http';
import {execFile} from 'node:child_process';
import {promisify} from 'node:util';
import {randomUUID} from 'node:crypto';
import assert from 'node:assert/strict';
const run=promisify(execFile);
const root=path.resolve(path.dirname(fileURLToPath(import.meta.url)),'..','dist','browser-verification');
await fs.mkdir(root,{recursive:true});
assert.equal((await fs.lstat(root)).isSymbolicLink(),false);
process.chdir(root);
const binary=process.argv[2];
const set=path.join(root,"browser-lab",randomUUID().replaceAll("-",""));
await fs.mkdir(set,{recursive:true});
await fs.writeFile(path.join(set,"WSM-Isolated.txt"),path.basename(set));
let hits=0;
const assets=new Map([49,240,900,1300,4000,12600,17301,80384,230500,424218].map((size,i)=>['/asset'+i,Buffer.alloc(size,0x41+i)]));
const srv=createServer((req,res)=>{
 if(assets.has(req.url)){
    const content=assets.get(req.url);
    hits++;
    res.writeHead(200,{'Content-Type':'application/octet-stream','Content-Length':content.length,'Cache-Control':'public, max-age=86400, immutable'});
    res.end(content)
 } else {
    res.writeHead(200,{'Content-Type':'text/html; charset=utf-8','Cache-Control':'no-store'});
    res.end('<!doctype html><meta charset=utf-8><title>WSM QA local</title><body>local HTTP cache test</body>');
 }
});
await new Promise(r=>srv.listen(0,'127.0.0.1',r));
const url='http://127.0.0.1:'+srv.address().port;
const variants=[
 ['chrome','C:/Program Files/Google/Chrome/Application/chrome.exe'],
 ['edge','C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe']
];
try{
 for (const [vendor,executablePath] of variants){
   let profile=path.join(set,vendor,'User Data');await fs.mkdir(profile,{recursive:true});
   const cache=path.join(profile,'Default','Cache','Cache_Data');
   async function open(init=false){
    let context=await chromium.launchPersistentContext(profile,{executablePath,headless:true,timeout:25000,args:['--disable-gpu','--disable-gpu-shader-disk-cache','--disable-background-networking','--no-default-browser-check','--disable-component-update','--disable-sync','--disable-default-apps','--no-first-run','--disable-extensions']});
    try{
      assert.equal(context.browser().version().split('.')[0],"159");
      let page=context.pages()[0]||await context.newPage();
      await page.goto(url,{waitUntil:'load'});
      let check=await page.evaluate(async({first,names})=>{
        if(first)localStorage.setItem("sample","retained");
        const replies=await Promise.all(names.map(async name=>{
          const data=new Uint8Array(await (await fetch(name)).arrayBuffer());
          return [data.byteLength,data[0],data[data.length-1]]
        }));
        return [localStorage.getItem("sample"),replies];
      },{first:init,names:[...assets.keys()]});
      assert.deepEqual(check,['retained',[...assets.values()].map(data=>[data.length,data[0],data[data.length-1]])]);
    }finally{await context.close()}
   }
   hits=0;await open(true);const hit1=hits;await open();const hit2=hits;
   console.log('controlled',vendor,hit1,hit2,'directory',path.relative(root,cache));
   const entries=await fs.readdir(cache,{withFileTypes:true});
   for(const f of entries.slice(0,12)){
      if(!f.isFile()){console.log("folder",f.name);continue}
      const h=await fs.open(path.join(cache,f.name),'r');
      const b=Buffer.alloc(12);await h.read(b,0,12,0);const sz=(await h.stat()).size;await h.close();
      console.log(f.name,sz,b.toString('hex'));
   }
   if(!binary)continue;
   assert.equal(hit1,assets.size);assert.equal(hit2,hit1);
   const sub=await run(binary,['browser-fixture',path.basename(set),vendor],{cwd:root,windowsHide:true,timeout:90000,encoding:'utf8'});
   console.log(sub.stdout);
   const isMissing=await fs.stat(cache).then(()=>false).catch(e=>e.code==='ENOENT');
   assert.equal(isMissing,true);
   await open();assert.equal(hits,hit2+assets.size);await open();assert.equal(hits,hit2+assets.size);
   console.log('cache recreated and reused',vendor,hits,'localStorage intact');
 }
}catch(e){
 if(e.stdout)console.error(e.stdout);
 if(e.stderr)console.error(e.stderr);
 throw e;
}finally{srv.close()}

