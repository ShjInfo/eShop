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
 const actors=[{user:'@forward-a:example.invalid'},{user:'@forward-b:example.invalid'},{user:'@forward-a:example.invalid'},{user:'@forward-c:example.invalid'}];
 for(const actor of actors){actor.connected=true;actor.record=null;actor.pending=null;actor.packets=[];}
 async function rpc(index,action,input){
  const own=actors[index],peer=actors[index^1];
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
 const browser=await chromium.launch({channel:'msedge',headless:true,args:['--disable-background-timer-throttling','--disable-renderer-backgrounding','--disable-backgrounding-occluded-windows']});
 const contexts=await Promise.all([browser.newContext(),browser.newContext(),browser.newContext()]);
 const source="aaaaaaaa-1111-4111-8111-111111111111",target="aaaaaaaa-2222-4222-8222-222222222222";
 async function open(index,forwarding=true){
  const page=await contexts[index===2?0:index===3?2:index].newPage();
  await page.exposeFunction('testRpc',(action,input)=>rpc(index,action,input));
  await page.goto(url);
  await page.evaluate(async ({index,forwarding})=>{
   const {openPrivateChat}=await import('/session.mjs');
   window.testAbort=new AbortController();
   window.testStates=[];
   window.testRun=openPrivateChat('jsh-olm:forward-isolated:'+ (index<2?'aaaaaaaa-1111-4111-8111-111111111111':'aaaaaaaa-2222-4222-8222-222222222222'),window.testRpc,v=>{window.testView=v;window.testStates.push({sending:v.sendingId,awaiting:v.awaitingAckIds?.length});},window.testAbort.signal,{media:true,forwarding}).catch(e=>window.testFailure=e.message);
  },{index,forwarding});
  return page;
 }
 async function wait(page,expression){await page.waitForFunction(expression,{},{timeout:30000});}
 try{
  let a=await open(0),b=await open(1),ac=await open(2),c=await open(3);
  async function pair(first,second) {
   await wait(first,()=>window.testView?.canStart);await first.evaluate(()=>window.testView.start());
   await wait(second,()=>window.testView?.canAccept);await second.evaluate(()=>window.testView.accept());
   await wait(first,()=>window.testView?.code);await wait(second,()=>window.testView?.code);
   assert.deepEqual(await first.evaluate(()=>window.testView.code),await second.evaluate(()=>window.testView.code));
   await first.evaluate(()=>window.testView.confirm());await second.evaluate(()=>window.testView.confirm());
   await wait(first,()=>window.testView?.ready);await wait(second,()=>window.testView?.ready);
  }
  await pair(a,b);await pair(ac,c);
  try{await wait(b,()=>window.testView.peerMedia);}
  catch(issue){console.error(await a.evaluate(()=>({failure:window.testFailure,error:window.testView?.error,ready:window.testView?.ready,online:window.testView?.online})),await b.evaluate(()=>({failure:window.testFailure,error:window.testView?.error,ready:window.testView?.ready,online:window.testView?.online})));throw issue;}
  await b.evaluate(async()=>{
   const {base64}=await import('/media-transfer.mjs');const {encodeVoice,voiceInfo}=await import('/voice-format.mjs');
   const voice=encodeVoice(Float32Array.from({length:4000},(_,i)=>Math.sin(i*.1)*.2));
   const image='iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mNk+A8AAQUBAScY42YAAAAASUVORK5CYII=';
   const text=new TextEncoder().encode('原始文件内容-只留双方设备');
   await window.testView.send('原始文字-转发不代表原发送人确认',[
    {id:crypto.randomUUID(),name:'测试图.png',type:'image/png',size:atob(image).length,data:image},
    {id:crypto.randomUUID(),name:'测试文件.txt',type:'text/plain',size:text.length,data:base64(text)},
    {id:crypto.randomUUID(),name:'语音.wav',type:'audio/wav',size:voice.length,data:base64(voice),voice:voiceInfo(voice)}]);
  });
  try {await wait(a,()=>window.testView?.rows.some(row=>row.files?.length===3));}
  catch(issue){console.error(await a.evaluate(()=>({failure:window.testFailure,ready:window.testView?.ready,error:window.testView?.error,media:window.testView?.peerMedia})),await b.evaluate(()=>({ready:window.testView?.ready,error:window.testView?.error,progress:window.testView?.mediaProgress,media:window.testView?.peerMedia})));throw issue;}
  await wait(b,()=>window.testView.rows.every(row=>row.delivered));
  const original=await a.evaluate(()=>window.testView.rows[0]);
  await ac.close();await c.close();actors[3].connected=false;actors[2].connected=false;
  await a.exposeFunction('forwardRpc',(action,input)=>rpc(2,action,input));
  async function mount(page) {
   await page.exposeFunction('forwardRpc',(action,input)=>rpc(2,action,input)).catch(()=>{});
   await page.evaluate(async({source,target})=>{
    const {forwardingOutboxes}=await import('/forward.mjs');
    window.manager=await forwardingOutboxes({scope:'forward-isolated',source,current:()=>window.testView,
     signal:window.testAbort.signal,targets:async()=>{if(window.forwardOffline)throw Error('503 offline');return [{id:target,name:'已添加的C'}];},rpc:(_target,action,input)=>window.forwardRpc(action,input)});
   },{source,target});
  }
  await mount(a);
  const forwardedId=await a.evaluate(async original=>{
   const target=(await window.manager.list())[0];window.forwardOffline=true;
   if((await window.manager.list())[0].id!==target.id)throw Error('Offline contact cache unavailable');
   const handle=await window.manager.select(target);
   try{return await window.manager.send(target,handle,original,'请核对转发的附件',original.files);}finally{handle.release();}
  },original);
  assert.notEqual(forwardedId,original.id);
  // Reload the source conversation, not the target. Its encrypted registry must resume the other outbox.
  await a.close();a=await open(0);await mount(a);
  actors[2].connected=true;actors[3].connected=true;c=await open(3);
  await wait(c,()=>window.testView?.rows.some(row=>row.forwarded));
  const received=await c.evaluate(()=>window.testView.rows.find(row=>row.forwarded));
  assert.equal(received.id,forwardedId);assert.equal(received.text,original.text);
  assert.deepEqual(received.forwarded,{version:1,note:'请核对转发的附件'});
  for(let index=0;index<3;index++) {
   assert.notEqual(received.files[index].id,original.files[index].id);
   for(const key of ['name','type','size','data','voice'])assert.deepEqual(received.files[index][key],original.files[index][key]);
  }
  assert.equal(received.witness,undefined);assert.equal(received.originalSender,undefined);
  await c.close();c=await open(3);
  await c.waitForFunction(id=>window.testView?.rows.some(row=>row.id===id),forwardedId);
  assert.equal(await c.evaluate(id=>window.testView.rows.filter(row=>row.id===id).length,forwardedId),1);
  await a.waitForTimeout(18000); // allow ACK + encrypted pointer cleanup
  const pointers=await a.evaluate(async()=>{const {localChat}=await import('/local.mjs');const db=await localChat('jsh-forward-outboxes:forward-isolated');try{return await db.rows();}finally{db.close();}});
  assert.equal(pointers.length,0);
  await c.close();c=await open(3,false);ac=await open(2);
  await wait(ac,()=>window.testView?.ready&&window.testView.peerMedia);
  const oldClientId=await ac.evaluate(()=>window.testView.send('旧端升级后才送达',[],{version:1,note:''}));
  await ac.waitForTimeout(4000);
  assert.equal(await ac.evaluate(id=>window.testView.rows.find(row=>row.id===id).delivered,oldClientId),false);
  assert.equal(await c.evaluate(id=>window.testView?.rows.some(row=>row.id===id)??false,oldClientId),false);
  await c.close();c=await open(3);
  await c.waitForFunction(id=>window.testView?.rows.some(row=>row.id===id),oldClientId,{timeout:30000});
  await ac.waitForFunction(id=>window.testView.rows.find(row=>row.id===id).delivered,oldClientId);
  const atRest=await a.evaluate(async()=>{
   const db=await new Promise(resolve=>{const request=indexedDB.open('jieshanghui-private-v1');request.onsuccess=()=>resolve(request.result);});
   const data=await new Promise(resolve=>{const request=db.transaction('messages').objectStore('messages').getAll();request.onsuccess=()=>resolve(request.result);});db.close();return JSON.stringify(data);
  });
  for(const value of [original.text,original.files[1].data,'请核对转发的附件'])assert.ok(!atRest.includes(value));
  const packets=JSON.stringify(actors.flatMap(actor=>actor.packets));
  for(const value of [original.text,'测试文件.txt',original.files[1].data,'请核对转发的附件'])assert.ok(!packets.includes(value));
  assert.equal(await a.evaluate(()=>window.testView.rows[0].id),original.id);
  assert.deepEqual(await a.evaluate(()=>window.testView.rows[0].forwarded),undefined);
  console.log('PASS: two independent SAS-verified pairs, target Olm re-encryption, text/image/file/voice identical bytes and new IDs, sender-only offline forwarding, source reopen resumes target queue, receiver deduplication, old recipient held until upgrade, encrypted local pointers, no plaintext/identity/witness in relay.');
 }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);process.exitCode=1;});
