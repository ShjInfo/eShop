// Real Matrix SDK and IndexedDB integration, using isolated synthetic accounts.
// Run with NODE_PATH pointing to a Playwright installation. No real accounts or messages.
const {chromium}=require('playwright');
const http=require('node:http');
const fs=require('node:fs/promises');
const path=require('node:path');
const assert=require('node:assert/strict');

(async()=>{
 const root=path.resolve('src/WebApp/wwwroot/private-chat');
 const server=http.createServer(async(req,res)=>{
  if(req.url==='/'){res.setHeader('Content-Type','text/html');res.end('<!doctype html><title>Isolated encrypted conversation test</title>');return;}
  const file=path.resolve(root,'.'+decodeURIComponent(req.url.split('?')[0]));
  if(!file.startsWith(root+path.sep)){res.writeHead(404).end();return;}
  try{res.setHeader('Content-Type',file.endsWith('.wasm')?'application/wasm':'text/javascript');res.end(await fs.readFile(file));}
  catch{res.writeHead(404).end();}
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 const url='http://127.0.0.1:'+server.address().port;
 const actors=[{user:'@unified-a:example.invalid'},{user:'@unified-b:example.invalid'}];
 for(const actor of actors){actor.connected=true;actor.record=null;actor.pending=null;actor.packets=[];}
 async function rpc(index,action,input){
  const own=actors[index],peer=actors[1-index];
  if(!own.connected)throw new Error('503 offline transport');
  if(action==='state')return {ownUser:own.user,peerUser:peer.user,own:own.record,peer:peer.record,peerListening:!!peer.pending};
  if(action==='keys'){
   if(!own.record)own.record={deviceId:input.device,deviceKeys:input.upload.device_keys,verified:false,oneTimeKeys:{},keyCount:0};
   Object.assign(own.record.oneTimeKeys,input.upload.one_time_keys||{});
   own.record.keyCount=Object.keys(own.record.oneTimeKeys).length;
   return {count:own.record.keyCount};
  }
  if(action==='confirmed'){own.record.verified=true;return true;}
  if(action==='claim'){
   const entry=Object.entries(peer.record.oneTimeKeys)[0];assert.ok(entry);
   delete peer.record.oneTimeKeys[entry[0]];peer.record.keyCount--;
   return {[entry[0]]:entry[1]};
  }
  if(action==='receive')return new Promise(resolve=>{
   const deliver=event=>{clearTimeout(timer);if(own.pending===deliver)own.pending=null;resolve({event});};
   const timer=setTimeout(()=>deliver(null),350);
   own.pending=deliver;
  });
  if(action==='send'){
   if(input.type==='m.room.encrypted')for(const value of Object.values(input.content.ciphertext))assert.ok(value.body.length<22000,'Existing relay ciphertext size limit');
   if(!peer.connected||!peer.pending)return false;
   own.packets.push({type:input.type,content:input.content});
   peer.pending({sender:own.user,type:input.type,content:input.content});
   return true;
  }
  throw new Error('Unexpected action '+action);
 }
 const browser=await chromium.launch({channel:'msedge',headless:true});
 const contexts=await Promise.all([browser.newContext(),browser.newContext()]);
 async function open(index){
  const page=await contexts[index].newPage();
  await page.exposeFunction('testRpc',(action,input)=>rpc(index,action,input));
  await page.goto(url);
  await page.evaluate(async index=>{
   const {openPrivateChat}=await import('/session.mjs');
   window.testAbort=new AbortController();
   window.testStates=[];
   window.testRun=openPrivateChat('isolated-unified-'+index,window.testRpc,v=>{window.testView=v;window.testStates.push({sending:v.sendingId,awaiting:v.awaitingAckIds?.length});},window.testAbort.signal,{media:true}).catch(e=>window.testFailure=e.message);
  },index);
  return page;
 }
 async function wait(page,expression){await page.waitForFunction(expression,{},{timeout:30000});}
 try{
  let a=await open(0),b=await open(1);
  await wait(a,()=>window.testView?.canStart); await a.evaluate(()=>window.testView.start());
  await wait(b,()=>window.testView?.canAccept); await b.evaluate(()=>window.testView.accept());
  await wait(a,()=>window.testView?.code);await wait(b,()=>window.testView?.code);
  assert.deepEqual(await a.evaluate(()=>window.testView.code),await b.evaluate(()=>window.testView.code));
  await a.evaluate(()=>window.testView.confirm());await b.evaluate(()=>window.testView.confirm());
  await wait(a,()=>window.testView?.ready);await wait(b,()=>window.testView?.ready);
  await a.evaluate(()=>window.testView.send('实时消息-隔离测试'));
  await wait(b,()=>window.testView.rows.some(row=>row.text==='实时消息-隔离测试'));
  await wait(a,()=>window.testView.rows.some(row=>row.text==='实时消息-隔离测试'&&row.delivered));
  await b.evaluate(()=>window.testView.send('双向回复-隔离测试'));
  await wait(a,()=>window.testView.rows.some(row=>row.text==='双向回复-隔离测试'));
  await b.close();await new Promise(resolve=>setTimeout(resolve,1900));
  await a.evaluate(()=>window.testView.send('离线留言-隔离测试'));
  await wait(a,()=>window.testView.rows.some(row=>row.text==='离线留言-隔离测试'&&!row.delivered));
  actors[0].connected=false;
  await a.close();a=await open(0);
  await wait(a,()=>window.testView?.ready&&window.testView.rows.some(row=>row.text==='离线留言-隔离测试'&&!row.delivered));
  await a.evaluate(()=>window.testView.send('断网重启后留言-隔离测试'));
  await a.close();a=await open(0);
  await wait(a,()=>window.testView?.ready&&window.testView.rows.filter(row=>row.own&&!row.delivered).length===2);
  const pendingIds=await a.evaluate(()=>window.testView.rows.filter(row=>row.own&&!row.delivered).map(row=>row.id));
  await a.evaluate(()=>window.testView.retry().catch(()=>{}));
  assert.deepEqual(await a.evaluate(()=>window.testView.rows.filter(row=>row.own&&!row.delivered).map(row=>row.id)),pendingIds);
  actors[0].connected=true;b=await open(1);
  await wait(b,()=>window.testView?.ready&&window.testView.rows.some(row=>row.text==='断网重启后留言-隔离测试'));
  await wait(a,()=>window.testView.rows.filter(row=>row.own&&!row.delivered).length===0);
  const rows=await b.evaluate(()=>window.testView.rows);
  assert.equal(rows.filter(row=>row.text==='离线留言-隔离测试').length,1);
  assert.equal(rows.filter(row=>row.text==='断网重启后留言-隔离测试').length,1);
  assert.ok(rows.findIndex(row=>row.text==='离线留言-隔离测试')<rows.findIndex(row=>row.text==='断网重启后留言-隔离测试'));
  assert.ok(await a.evaluate(()=>window.testStates.some(state=>state.sending)));
  assert.ok(await a.evaluate(()=>window.testStates.some(state=>state.awaiting>0)));
  await wait(a,()=>window.testView.peerMedia===true);
  await b.close();await new Promise(resolve=>setTimeout(resolve,1900));
  const files=await a.evaluate(async()=>{
   const {base64}=await import('/media-transfer.mjs');const {encodeVoice,voiceInfo}=await import('/voice-format.mjs');
   const wave=encodeVoice(Float32Array.from({length:4000},(_,i)=>Math.sin(i*.12)*.2));
   const data=new Uint8Array(72000);for(let offset=0;offset<data.length;offset+=32000)crypto.getRandomValues(data.subarray(offset,Math.min(offset+32000,data.length)));
   return [{id:crypto.randomUUID(),name:'私密附件-完整性验收.bin',type:'application/octet-stream',size:data.length,data:base64(data)},
    {id:crypto.randomUUID(),name:'私密说明.txt',type:'text/plain',size:new TextEncoder().encode('附件内容只留双方设备-验收').length,data:base64(new TextEncoder().encode('附件内容只留双方设备-验收'))},
    {id:crypto.randomUUID(),name:'语音留言.wav',type:'audio/wav',size:wave.length,data:base64(wave),voice:voiceInfo(wave)}];
  });
  await a.evaluate(files=>window.testView.send('离线加密附件验收',files),files);
  const attachmentId=await a.evaluate(()=>window.testView.rows.find(row=>row.text==='离线加密附件验收').id);
  await a.close();a=await open(0);
  await wait(a,()=>window.testView?.rows.some(row=>row.files?.length===3&&!row.delivered));
  b=await open(1);
  await wait(a,()=>Object.values(window.testView.mediaProgress).some(row=>row.received>=2&&row.received<row.total));
  actors[1].connected=false;await b.close();
  await a.close();a=await open(0);
  await wait(a,()=>window.testView?.rows.some(row=>row.files?.length===3&&!row.delivered));
  await a.evaluate(()=>window.testView.send('附件后的文字顺序验收'));
  actors[1].connected=true;b=await open(1);
  await wait(b,()=>window.testView?.rows.some(row=>row.text==='离线加密附件验收'));
  await wait(a,()=>window.testView.rows.find(row=>row.text==='离线加密附件验收')?.delivered);
  await wait(b,()=>window.testView.rows.some(row=>row.text==='附件后的文字顺序验收'));
  const received=await b.evaluate(()=>window.testView.rows.find(row=>row.text==='离线加密附件验收'));
  assert.equal(received.id,attachmentId);assert.deepEqual(received.files,files);
  assert.equal(await b.evaluate(()=>window.testView.rows.filter(row=>row.text==='离线加密附件验收').length),1);
  await b.close();b=await open(1);
  await wait(b,()=>window.testView?.rows.some(row=>row.files?.length===3));
  assert.deepEqual(await b.evaluate(()=>window.testView.rows.find(row=>row.files?.length===3).files),files);
  const atRest=await a.evaluate(async()=>{
   const db=await new Promise((resolve,reject)=>{const req=indexedDB.open('jieshanghui-private-v1');req.onsuccess=()=>resolve(req.result);req.onerror=reject;});
   const values=await new Promise(resolve=>{const req=db.transaction('messages').objectStore('messages').getAll();req.onsuccess=()=>resolve(req.result);});db.close();
   return JSON.stringify(values);
  });
  assert.ok(!atRest.includes(files[0].name)&&!atRest.includes(files[0].data));
  const packets=JSON.stringify(actors.flatMap(actor=>actor.packets));
  for(const text of ['实时消息-隔离测试','双向回复-隔离测试','离线留言-隔离测试','断网重启后留言-隔离测试'])assert.ok(!packets.includes(text));
  for(const text of ['离线加密附件验收',files[0].name,files[0].data,files[1].data])assert.ok(!packets.includes(text));
  console.log('PASS: same SAS, text/attachment encryption, sender-only offline queue, restart mid-transfer and resume, original IDs/order, byte-identical files, encrypted local storage, no plaintext in relay, existing ciphertext bounds.');
 }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);process.exitCode=1;});
