// Fault-injection tests for the shared three-client mailbox state machine.
// Crypto is deliberately a test double here; real SDK + API coverage is separate.
const assert=require('node:assert/strict');
const {pathToFileURL}=require('node:url');
const path=require('node:path');
let clock=Date.now();Date.now=()=>clock;
const clone=value=>structuredClone(value);
const checks=[];
async function test(name,body){await body();checks.push(name);console.log('PASS '+name);}
(async()=>{
 const {createMailbox}=await import(pathToFileURL(path.resolve('src/WebApp/wwwroot/private-chat/mailbox.mjs')));
 function fixture(options={}){
  const history=new Map(),transfers=new Map(),calls=[],boxes=new Map();
  const p={protocol:1,own:{allowSend:true},peerAllowsReceive:true,...options.policy};let enabled=options.ready??true,failOnce;
  const saved={async transfer(id){return clone(transfers.get(id));},async saveTransfer(row){transfers.set(row.id,clone(row));},async clearTransfer(prefix){for(const k of transfers.keys())if(k===prefix||k.startsWith(prefix+':'))transfers.delete(k);}};
  const save=async row=>history.set(row.id,clone(row));
  const rpc=async(action,input)=>{
   calls.push({action,input:clone(input)});let result;
   const box=boxes.get(input.mailId);
   if(action==='mail-begin'){
    if(!p.own.allowSend||!p.peerAllowsReceive){const e=Error('consent');e.status=412;throw e;}
    if(!box)boxes.set(input.mailId,{state:'Uploading',packets:new Map(),count:input.packetCount});
    result={state:boxes.get(input.mailId).state};
   }else if(action==='mail-status'){
    if(!box){const e=Error('missing');e.status=404;throw e;}
    result={state:box.state,receipt:box.receipt?{sender:'peer',type:'m.room.encrypted',content:box.receipt}:undefined,deliveredOnUtc:'2026-11-30T12:00:00Z'};
   }else if(action==='mail-put'){
    for(const packet of input.packets){const old=box.packets.get(packet.position);if(old)assert.deepEqual(old,packet.content,'retry must reuse ciphertext');box.packets.set(packet.position,clone(packet.content));}result={state:box.state};
   }else if(action==='mail-commit'){assert.equal(box.packets.size,box.count);box.state='Queued';result={state:box.state};}
   else if(action==='mail-list')result=[...boxes.entries()].filter(([,b])=>b.state==='Queued').map(([id,b])=>({id,packetCount:b.count}));
   else if(action==='mail-fetch')result={sender:'peer',packets:[...box.packets.entries()].filter(([pos])=>pos>=input.position).slice(0,8).map(([position,content])=>({position,content}))};
   else if(action==='mail-ack'){box.state='Delivered';box.receipt=input.content;box.packets.clear();result={state:box.state};}
   else throw Error('Unexpected '+action);
   if(failOnce===action){failOnce=null;throw Error('response lost AFTER server mutation');}
   return result;
  };
  let persistFailure=false;
  const incoming=async(event,recovery)=>{
   const value=event.content;
   if(value.kind==='ack'){
    if(value.valid!==true)return;
    const row=history.get(value.id);if(row?.own)await save({...row,delivered:true});return;
   }
   // Mirrors durable decrypted-event caching before application processing/cursor advancement.
   if(!recovery.cached)await saved.saveTransfer({id:recovery.key,events:[value]});
   if(persistFailure){persistFailure=false;throw Error('local save unavailable');}
   const cached=(recovery.cached?.events??[value])[0];
   await save({id:cached.id,own:false,delivered:true,text:cached.text});return cached.id;
  };
  const deps={saved,history,save,rpc,seal:async value=>({...value,valid:true}),incoming,
   identity:()=>({device:'own',peer:'peer'}),policy:()=>p,ready:()=>enabled,
   media:{async *offlinePackets(row){for(let n=0;n<5;n++)yield {id:row.id,kind:'part',n};},delivered(){}}};
  const f={history,transfers,calls,boxes,p,save,deps,
   reset(){f.mail=createMailbox(deps);},lose(action){failOnce=action;},failSave(){persistFailure=true;},setReady(v){enabled=v;},
   async send(row){clock+=2000;return f.mail.send(clone(row??history.get('message')));},
   async receive(){clock+=2000;return f.mail.receive();},
   async row(extra={}){const row={id:'message',own:true,delivered:false,text:'private',created:clock,allowMailbox:true,...extra};await save(row);return row;}};
  f.reset();return f;
 }
 await test('all four consent combinations; readiness and protocol gates',async()=>{
  for(const send of [false,true])for(const receive of [false,true]){
   const f=fixture({policy:{own:{allowSend:send},peerAllowsReceive:receive}});await f.send(await f.row());assert.equal(f.calls.some(c=>c.action==='mail-begin'),send&&receive);
  }
  for(const options of [{ready:false},{policy:{protocol:0}}]){const f=fixture(options);await f.send(await f.row());await f.receive();assert.equal(f.calls.length,0);}
 });
 await test('old local messages never gain upload consent retrospectively',async()=>{
  for(const extra of [{allowMailbox:false},{allowMailbox:undefined}]){const f=fixture();await f.send(await f.row(extra));assert.equal(f.calls.length,0);}
 });
 for(const action of ['mail-begin','mail-put','mail-commit'])await test(action+' response loss resumes same ID and ciphertext without duplicate',async()=>{
  const f=fixture();await f.row();f.lose(action);await assert.rejects(()=>f.send());const id=f.history.get('message').mail.id;
  f.reset();for(let n=0;n<4&&f.boxes.get(id)?.state!=='Queued';n++)await f.send();
  assert.equal(f.history.get('message').mail.id,id);assert.equal(f.boxes.size,1);assert.equal(f.boxes.get(id).state,'Queued');assert.equal(f.boxes.get(id).packets.size,1);
 });
 await test('multi-batch attachment upload survives restart and consent remains required at begin',async()=>{
  const f=fixture();await f.send(await f.row({files:[{}]}));assert.equal(f.history.get('message').mail.uploaded,2);f.reset();await f.send();await f.send();
  assert.equal(f.boxes.size,1);assert.equal([...f.boxes.values()][0].state,'Queued');assert.equal([...f.boxes.values()][0].packets.size,5);
  const g=fixture();await g.row();g.lose('mail-begin');await assert.rejects(()=>g.send());g.boxes.clear();g.p.peerAllowsReceive=false;await g.send();assert.equal(g.history.get('message').mail,null);assert.equal(g.history.get('message').allowMailbox,false);assert.equal(g.transfers.size,0);
 });
 await test('server accepted/delivered is not a verified recipient receipt',async()=>{
  const f=fixture();await f.send(await f.row());const id=f.history.get('message').mail.id;const box=f.boxes.get(id);box.state='Delivered';
  await assert.rejects(()=>f.send(),/加密回执/);assert.equal(f.history.get('message').delivered,false);
  box.receipt={kind:'ack',id:'message',valid:false};await assert.rejects(()=>f.send(),/未通过核对/);assert.equal(f.history.get('message').delivered,false);
  box.receipt={kind:'ack',id:'some-other-message',valid:true};await assert.rejects(()=>f.send(),/未通过核对/);assert.equal(f.history.get('message').delivered,false);
  box.receipt={kind:'ack',id:'message',valid:true};await f.send();assert.equal(f.history.get('message').delivered,true);assert.equal(f.transfers.size,0);
 });
 await test('expiry clears ciphertext but retains original undelivered local message',async()=>{
  const f=fixture();await f.send(await f.row());f.boxes.get(f.history.get('message').mail.id).state='Expired';await f.send();
  assert.equal(f.history.get('message').mail.state,'Expired');assert.equal(f.history.get('message').delivered,false);assert.equal(f.history.get('message').text,'private');assert.equal(f.transfers.size,0);
 });
 await test('receiver local persistence failure sends no ACK; restart recovers cached decrypted event',async()=>{
  const f=fixture();const id='incoming';f.boxes.set(id,{state:'Queued',count:1,packets:new Map([[0,{id:'remote',text:'safe',kind:'note'}]])});
  f.failSave();await assert.rejects(()=>f.receive(),/local save/);assert.equal(f.calls.filter(c=>c.action==='mail-ack').length,0);assert.equal(f.boxes.get(id).state,'Queued');
  f.reset();await f.receive();assert.equal(f.history.get('remote').text,'safe');assert.equal(f.boxes.get(id).state,'Delivered');assert.equal(f.transfers.size,0);await f.receive();assert.equal(f.history.size,1);
 });
 await test('receiver ACK response loss never duplicates message and returns encrypted receipt',async()=>{
  const f=fixture();f.boxes.set('incoming',{state:'Queued',count:1,packets:new Map([[0,{id:'remote',kind:'note',text:'once'}]])});
  f.lose('mail-ack');await assert.rejects(()=>f.receive(),/response lost/);f.reset();await f.receive();assert.equal(f.history.size,1);assert.equal(f.boxes.get('incoming').receipt.kind,'ack');assert.equal(f.boxes.get('incoming').packets.size,0);
 });
 console.log('TOTAL '+checks.length+' state groups passed (transport tests; not a cryptographic audit).');
})().catch(e=>{console.error(e);process.exitCode=1;});
