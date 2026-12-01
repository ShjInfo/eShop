const {chromium}=require('playwright');
const http=require('node:http'),fs=require('node:fs/promises'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve('src/WebApp/wwwroot/private-chat');
 const server=http.createServer(async(req,res)=>{
  if(req.url==='/'){res.setHeader('Content-Type','text/html');res.end('<!doctype html><title>Local migration test</title>');return;}
  const file=path.resolve(root,'.'+req.url);if(!file.startsWith(root+path.sep)){res.writeHead(404).end();return;}
  try{res.setHeader('Content-Type','text/javascript');res.end(await fs.readFile(file));}catch{res.writeHead(404).end();}
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 const browser=await chromium.launch({channel:'msedge',headless:true});
 try{
  const page=await browser.newPage();await page.goto('http://127.0.0.1:'+server.address().port);
  const result=await page.evaluate(async()=>{
   const scope='migration-original',id='11111111-1111-1111-1111-111111111111',text='原有私聊记录保留';
   const db=await new Promise((resolve,reject)=>{const req=indexedDB.open('jieshanghui-private-v1',1);
    req.onupgradeneeded=()=>{req.result.createObjectStore('devices');req.result.createObjectStore('messages',{keyPath:['scope','id']});};req.onsuccess=()=>resolve(req.result);req.onerror=reject;});
   const key=await crypto.subtle.generateKey({name:'AES-GCM',length:256},false,['encrypt','decrypt']),iv=crypto.getRandomValues(new Uint8Array(12));
   const data=await crypto.subtle.encrypt({name:'AES-GCM',iv,additionalData:new TextEncoder().encode(scope+'/'+id)},key,new TextEncoder().encode(JSON.stringify({id,text,own:true,delivered:true,created:1})));
   await new Promise((resolve,reject)=>{const tx=db.transaction(['devices','messages'],'readwrite');
    tx.objectStore('devices').put({id:'original-device',password:'original-sdk-secret',key,state:{verified:true}},scope);
    tx.objectStore('messages').put({scope,id,iv,data});tx.oncomplete=resolve;tx.onabort=reject;});db.close();
   const {localChat}=await import('/local.mjs');const original=await localChat(scope),other=await localChat('different-account');
   await original.saveTransfer({id,hash:'a'.repeat(64),next:1,privateName:'不可明文保存的文件名'});
   await original.saveTransfer({id:id+':0',index:0,data:'YWJj'});
   const answer={device:original.device.id,password:original.device.password,text:(await original.rows())[0].text,
    otherMessages:(await other.rows()).length,otherTransfer:await other.transfer(id),parts:(await original.transferParts(id)).length};
   original.close();other.close();const reopened=await localChat(scope);answer.resumed=(await reopened.transfer(id)).next;
   await reopened.clearTransfer(id);answer.remaining=(await reopened.transferParts(id)).length;reopened.close();return answer;
  });
  assert.deepEqual(result,{device:'original-device',password:'original-sdk-secret',text:'原有私聊记录保留',otherMessages:0,otherTransfer:null,parts:1,resumed:1,remaining:0});
  console.log('PASS: v1 to v2 preserves device/key/password/history, encrypted partial transfer restart, account isolation and scoped cleanup.');
 }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);process.exitCode=1;});
