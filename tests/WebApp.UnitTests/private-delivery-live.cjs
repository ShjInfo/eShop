// Local real-service acceptance; isolated unified1130* accounts required. Run from repository root.
const {chromium,request}=require('playwright'),fs=require('node:fs/promises'),path=require('node:path'),assert=require('node:assert/strict');
const dir=path.resolve('.codex/validation/unified-delivery-live'),base='https://localhost:7298',gateway='http://127.0.0.1:8080';
const contexts=[],pages=[],checks=[],wire=[];let privateHref;
const actors=[{user:process.env.UD_A,password:process.env.UD_AP},{user:process.env.UD_B,password:process.env.UD_BP}];
const run='UD-'+new Date().toISOString().replace(/\D/g,'').slice(0,14);
const entry=(p,text)=>p.locator('.private-chat-entry').filter({has:p.locator('.private-chat-note',{hasText:text})});
async function note(s){checks.push(s);console.log('PASS '+s);await fs.writeFile(path.join(dir,'results.json'),JSON.stringify(checks,null,2));}
async function shot(p,name){await p.screenshot({path:path.join(dir,name+'.png')});}
async function ready(p){await p.locator('[data-private-chat].is-ready').waitFor({timeout:90000});}
async function send(p,text){await p.getByRole('textbox',{name:'消息',exact:true}).fill(text);await p.getByRole('button',{name:'发送',exact:true}).click();}
async function received(p,text){await entry(p,text).waitFor({timeout:120000});assert.equal(await entry(p,text).count(),1);}
async function delivered(p,text){await entry(p,text).locator('.private-chat-meta').filter({hasText:'已送达'}).waitFor({timeout:120000});}
async function prefs(p,sendAllowed,receiveAllowed){const d=p.locator('.private-delivery-settings');if(!await d.evaluate(e=>e.open))await d.locator('summary').click();await d.locator('[name=allowSendMailbox]').setChecked(sendAllowed);await d.locator('[name=allowReceiveMailbox]').setChecked(receiveAllowed);await d.getByRole('button',{name:'保存投递设置'}).click();await d.getByRole('status').filter({hasText:'已保存'}).waitFor();await d.locator('summary').click();}
(async()=>{
 if(actors.some(a=>!a.user?.startsWith('unified1130')||!a.password))throw Error('Dedicated credentials required');
 await fs.mkdir(dir,{recursive:true});const api=await request.newContext();
 async function call(token,p,data){const r=await api.fetch(gateway+p,{method:data===undefined?'GET':'POST',headers:{Authorization:'Bearer '+token},data});if(!r.ok())throw Error('Test API '+p+' HTTP '+r.status()+' '+(await r.text()).slice(0,200));return r.json();}
 for(const actor of actors){const reg=await api.post(gateway+'/identity/api/identity/account/register',{data:{userName:actor.user,password:actor.password,confirmPassword:actor.password}});assert.ok([200,409].includes(reg.status()),'registration '+reg.status());actor.token=(await call('', '/identity/api/identity/auth/login',{userName:actor.user,password:actor.password,machineId:'unified-delivery-acceptance'})).access_token;}
 const contact=await call(actors[0].token,'/api/messages/chats/contacts/share',{userName:actors[1].user});
 if(contact.state!=='Accepted')await call(actors[1].token,'/api/messages/chats/contacts/decision',{id:contact.id,accept:true});
 privateHref='/messages/contacts/'+contact.id+'/private';
 for(const actor of actors){const state=await call(actor.token,'/api/messages/chats/contacts/'+contact.id+'/olm/state',{});if(state.own)await call(actor.token,'/api/messages/chats/contacts/'+contact.id+'/olm/delivery-settings',{device:state.own.deviceId,peer:state.peer?.deviceId,allowSend:false,allowReceive:false,revision:state.delivery.own.revision,consentVersion:1});}
 for(const actor of actors){const c=await chromium.launchPersistentContext(path.join(dir,actor.user),{channel:'chrome',headless:false,ignoreHTTPSErrors:true,viewport:{width:1180,height:850},locale:'zh-CN',args:['--use-fake-device-for-media-stream','--use-fake-ui-for-media-stream','--disable-background-timer-throttling','--disable-renderer-backgrounding','--disable-backgrounding-occluded-windows']});contexts.push(c);const p=c.pages()[0]||await c.newPage();pages.push(p);p.setDefaultTimeout(30000);p.on('pageerror',e=>console.log('PAGEERROR '+e.message));p.on('request',r=>{if(/\/(mail-|send|delivery-settings)/.test(r.url()))wire.push({url:r.url().split('/').pop(),body:r.postData()});});await p.goto(base+privateHref);if(await p.locator('input[name=Username]').count()){await p.locator('input[name=Username]').fill(actor.user);await p.locator('input[name=Password]').fill(actor.password);await p.locator('button[name=button][value=login]').click();}await p.locator('[data-private-chat]').waitFor({timeout:60000});}
 const [a,b]=pages;
 await a.waitForFunction(()=>document.querySelector('[data-private-chat]')?.classList.contains('is-ready')||Array.from(document.querySelectorAll('button')).some(b=>b.textContent==='请求核对配对码'&&b.offsetParent!==null),{},{timeout:90000});
 if(!await a.locator('[data-private-chat].is-ready').count()){await a.getByRole('button',{name:'请求核对配对码',exact:true}).click();await b.getByRole('button',{name:'接受配对',exact:true}).waitFor({timeout:90000});await b.getByRole('button',{name:'接受配对',exact:true}).click();await a.locator('.private-chat-code').waitFor();await b.locator('.private-chat-code').waitFor();assert.equal(await a.locator('.private-chat-code').innerText(),await b.locator('.private-chat-code').innerText());await a.getByRole('button',{name:'配对码一致',exact:true}).click();await b.getByRole('button',{name:'配对码一致',exact:true}).click();}
 await ready(a);await ready(b);await note('real accounts consent and matching SAS device verification');
 assert.equal(await a.locator('form.private-chat-send').count(),1);assert.equal(await a.getByRole('button',{name:'发送',exact:true}).count(),1);
 const stateUrl='/api/messages/chats/contacts/'+contact.id+'/olm/';const state=await call(actors[0].token,stateUrl+'state',{});assert.equal(state.delivery.own.allowSend,false);assert.equal(state.delivery.peerAllowsReceive,false);
 await send(a,run+'-LIVE');await received(b,run+'-LIVE');await delivered(a,run+'-LIVE');await send(b,run+'-REPLY');await received(a,run+'-REPLY');await delivered(b,run+'-REPLY');await note('one composer, one send button and bidirectional instant encrypted delivery');
 await b.goto('about:blank');await a.locator('[data-private-chat].is-offline').waitFor({timeout:30000});await send(a,run+'-LOCAL');await received(a,run+'-LOCAL');const localId=await entry(a,run+'-LOCAL').getAttribute('data-message-id');await a.reload();await ready(a);await received(a,run+'-LOCAL');assert.equal(await entry(a,run+'-LOCAL').getAttribute('data-message-id'),localId);assert.equal((await call(actors[0].token,stateUrl+'state',{})).delivery.own.allowSend,false);await shot(a,'local-only');await b.goto(base+privateHref);await ready(b);await received(b,run+'-LOCAL');await delivered(a,run+'-LOCAL');await note('default local-only queue survives refresh and delivers once on reconnection');
 await prefs(a,true,true);await prefs(b,true,true);await shot(a,'delivery-settings');await b.goto('about:blank');await a.locator('[data-private-chat].is-offline').waitFor({timeout:30000});
 const file={name:'离线验收文件.txt',mimeType:'text/plain',buffer:Buffer.from((run+' encrypted payload\n').repeat(1200))};
 await a.locator('input[type=file]:not([accept])').setInputFiles([file,{name:'离线验收图.png',mimeType:'image/png',buffer:await fs.readFile('src/WebApp/wwwroot/favicon.png')}]);
 await a.getByRole('button',{name:'语音',exact:true}).click();await a.getByRole('button',{name:'停止录音',exact:true}).waitFor();await a.waitForTimeout(1400);await a.getByRole('button',{name:'停止录音',exact:true}).click();await a.getByRole('button',{name:'重录',exact:true}).waitFor();
 await send(a,run+'-MAIL');await entry(a,run+'-MAIL').locator('.private-chat-meta').filter({hasText:'已加密投递'}).waitFor({timeout:180000});await shot(a,'encrypted-mail-queued');
 const envelope=wire.filter(x=>x.url==='mail-begin').map(x=>JSON.parse(x.body)).at(-1);assert.ok(envelope?.mailId);const mailId=envelope.mailId;
 for(const x of wire.filter(x=>x.url==='mail-put')){assert.ok(!x.body.includes(run));assert.ok(!x.body.includes(file.name));}
 await a.goto('about:blank');await b.goto(base+privateHref);await ready(b);await received(b,run+'-MAIL');await shot(b,'mail-received-sender-offline');
 await entry(b,run+'-MAIL').getByRole('button',{name:'预览附件 离线验收文件.txt',exact:true}).click();
 const download=await Promise.all([b.waitForEvent('download'),b.locator('dialog[open]').getByRole('link',{name:'另存文件',exact:true}).click()]);assert.deepEqual(await fs.readFile(await download[0].path()),file.buffer);
 await b.locator('dialog[open]').getByRole('button',{name:'关闭',exact:true}).click();
 await entry(b,run+'-MAIL').getByRole('button',{name:'预览附件 离线验收图.png',exact:true}).click();await b.waitForFunction(()=>document.querySelector('dialog[open] img')?.naturalWidth>0);await b.locator('dialog[open]').getByRole('button',{name:'关闭',exact:true}).click();
 await entry(b,run+'-MAIL').getByRole('button',{name:'播放语音留言',exact:true}).click();await b.waitForFunction(()=>Array.from(document.querySelectorAll('.private-voice-bubble audio')).some(e=>e.currentTime>0));await entry(b,run+'-MAIL').getByRole('button',{name:'暂停语音留言',exact:true}).click();
 await a.goto(base+privateHref);await ready(a);await delivered(a,run+'-MAIL');const st=await call(actors[0].token,stateUrl+'state',{});const status=await call(actors[0].token,stateUrl+'mail-status',{device:st.own.deviceId,peer:st.peer.deviceId,mailId});assert.equal(status.state,'Delivered');await b.reload();await ready(b);await received(b,run+'-MAIL');assert.equal(await entry(b,run+'-MAIL').count(),1);await note('ciphertext offline mail with file and voice arrives while sender is offline; byte-identical file, playback, durable receipt and no duplicate after reload');
 await prefs(b,true,false);await a.waitForTimeout(2300);await b.goto('about:blank');await a.locator('[data-private-chat].is-offline').waitFor({timeout:30000});await send(a,run+'-RECEIVER-LOCAL');await received(a,run+'-RECEIVER-LOCAL');await a.waitForTimeout(2500);assert.ok(!(await entry(a,run+'-RECEIVER-LOCAL').locator('.private-chat-meta').innerText()).includes('已加密投递'));await b.goto(base+privateHref);await ready(b);await received(b,run+'-RECEIVER-LOCAL');await delivered(a,run+'-RECEIVER-LOCAL');await note('recipient online-only setting overrides sender offline consent without plaintext fallback');

 for(const online of [true,false])for(const sendAllowed of [false,true])for(const receiveAllowed of [false,true]){
  await prefs(a,sendAllowed,false);await prefs(b,false,receiveAllowed);await a.waitForTimeout(2400);
  const text=run+'-MATRIX-'+Number(online)+Number(sendAllowed)+Number(receiveAllowed);
  const before=wire.filter(x=>x.url==='mail-begin').length;
  if(!online){await b.goto('about:blank');await a.locator('[data-private-chat].is-offline').waitFor({timeout:30000});}
  await send(a,text);
  if(online){await received(b,text);await delivered(a,text);assert.equal(wire.filter(x=>x.url==='mail-begin').length,before);}
  else if(sendAllowed&&receiveAllowed){
   await entry(a,text).locator('.private-chat-meta').filter({hasText:'已加密投递'}).waitFor({timeout:120000});
   assert.equal(wire.filter(x=>x.url==='mail-begin').length,before+1);await a.goto('about:blank');
   await b.goto(base+privateHref);await ready(b);await received(b,text);await a.goto(base+privateHref);await ready(a);await delivered(a,text);
  }else{
   await a.waitForTimeout(3500);assert.equal(wire.filter(x=>x.url==='mail-begin').length,before);
   assert.ok(!(await entry(a,text).locator('.private-chat-meta').innerText()).includes('已送达'));
   await b.goto(base+privateHref);await ready(b);await received(b,text);await delivered(a,text);
  }
  await note('matrix online='+online+' senderConsent='+sendAllowed+' recipientConsent='+receiveAllowed+' routes correctly, one copy');
 }
 await prefs(a,false,false);await prefs(b,false,true);await a.waitForTimeout(2400);await b.goto('about:blank');
 await a.locator('[data-private-chat].is-offline').waitFor({timeout:30000});const consentText=run+'-OLD-LOCAL';await send(a,consentText);
 const beginCount=wire.filter(x=>x.url==='mail-begin').length;await prefs(a,true,false);await a.waitForTimeout(4000);
 assert.equal(wire.filter(x=>x.url==='mail-begin').length,beginCount);await b.goto(base+privateHref);await ready(b);await received(b,consentText);await delivered(a,consentText);
 await note('enabling sender consent does not retroactively upload an old local message');
 await contexts[0].setOffline(true);const networkText=run+'-NETWORK-OFF';await send(a,networkText);await a.waitForTimeout(2000);
 assert.ok(!(await entry(a,networkText).locator('.private-chat-meta').innerText()).includes('已送达'));assert.equal(await entry(b,networkText).count(),0);
 await contexts[0].setOffline(false);await received(b,networkText);await delivered(a,networkText);await b.reload();await ready(b);await received(b,networkText);
 await note('sender network disconnected/reconnected: durable local queue, no premature delivery, one received copy');
 await prefs(a,false,false);await prefs(b,false,false);await note('dedicated preferences restored to both switches off; real user accounts unchanged');
 await shot(a,'final-sender');await shot(b,'final-recipient');await fs.writeFile(path.join(dir,'acceptance.json'),JSON.stringify({contactId:contact.id,mailId,privateHref,actors:actors.map(x=>x.user),run,checks},null,2));console.log('ACCEPTANCE_COMPLETE');
 await Promise.all(contexts.map(c=>c.close()));
})().catch(async e=>{console.log('FAIL '+e.stack);for(let i=0;i<pages.length;i++)await shot(pages[i],'failure-'+i).catch(()=>{});for(const c of contexts)await c.close().catch(()=>{});process.exitCode=1;});
