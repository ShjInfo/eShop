// Dedicated existing test identities and browser profiles only; never reset a paired device.
const {chromium,request}=require('playwright'),fs=require('node:fs/promises'),path=require('node:path'),assert=require('node:assert/strict');
const root=path.resolve('.codex/validation/unified-delivery-live'),out=path.resolve('.codex/validation/messaging-hardening-live');
const actors=[{name:process.env.UD_A,password:process.env.UD_AP},{name:process.env.UD_B,password:process.env.UD_BP}];
const base='https://localhost:7298',gateway='http://127.0.0.1:8080',contexts=[],checks=[],run='HARDEN-'+Date.now();
const row=(p,text)=>p.locator('.private-chat-entry').filter({has:p.locator('.private-chat-note',{hasText:text})});
async function ready(p){await p.locator('[data-private-chat].is-ready').waitFor({timeout:90000});}
async function send(p,text){await p.getByRole('textbox',{name:'消息',exact:true}).fill(text);await p.getByRole('button',{name:'发送',exact:true}).click();}
async function delivered(p,text){await row(p,text).locator('.private-chat-meta').filter({hasText:'已送达'}).waitFor({timeout:120000});}
(async()=>{
 if(actors.some(a=>!a.name?.startsWith('unified1130')||!a.password))throw Error('Dedicated existing test actors required');
 await fs.mkdir(out,{recursive:true});const api=await request.newContext();
 try{
  for(const a of actors){const r=await api.post(gateway+'/identity/api/identity/auth/login',{data:{userName:a.name,password:a.password,machineId:'unified-delivery-acceptance'}});assert.equal(r.status(),200);a.token=(await r.json()).access_token;}
  const shared=await api.post(gateway+'/api/messages/chats/contacts/share',{headers:{Authorization:'Bearer '+actors[0].token},data:{userName:actors[1].name}});assert.equal(shared.status(),200);
  const contact=await shared.json();assert.equal(contact.state,'Accepted','Do not change or reset existing device pairing');
  const url=base+'/messages/contacts/'+contact.id+'/private';
  for(const a of actors){const c=await chromium.launchPersistentContext(path.join(root,a.name),{channel:'chrome',headless:true,ignoreHTTPSErrors:true,viewport:{width:1180,height:850},locale:'zh-CN',args:['--disable-background-timer-throttling','--disable-renderer-backgrounding']});contexts.push(c);const p=c.pages()[0]||await c.newPage();a.page=p;p.setDefaultTimeout(45000);await p.goto(url);if(await p.locator('input[name=Username]').count()){await p.locator('input[name=Username]').fill(a.name);await p.locator('input[name=Password]').fill(a.password);await p.locator('button[name=button][value=login]').click();}}
  const [a,b]=actors.map(a=>a.page);await Promise.all([ready(a),ready(b)]);
  let armed=true,blocked=0;
  await a.route('**/messages/private-chat-command/*/send',async route=>{
   const input=route.request().postDataJSON();
   if(armed&&input.type==='m.room.encrypted'){armed=false;blocked++;await route.fulfill({status:429,headers:{'Retry-After':'10'},contentType:'application/problem+json',body:JSON.stringify({status:429,detail:'验收限流：内容仍保留在本机。'})});}
   else await route.continue();
  });
  const text=run+'-429';await send(a,text);await row(a,text).waitFor();const id=await row(a,text).getAttribute('data-message-id');assert.ok(id);
  await a.getByRole('alert').filter({hasText:'操作频繁'}).waitFor();assert.equal(blocked,1);assert.equal(await row(a,text).getAttribute('data-message-id'),id);
  await delivered(a,text);await row(b,text).waitFor();assert.equal(await row(b,text).count(),1);
  await a.reload();await ready(a);assert.equal(await row(a,text).getAttribute('data-message-id'),id);checks.push('429 preserves original encrypted outbox ID; automatically retries once and survives reload without duplication');
  const reply=run+'-reply';await send(b,reply);await delivered(b,reply);await row(a,reply).waitFor();checks.push('bidirectional verified Olm communication');
  const offline=run+'-offline';await contexts[0].setOffline(true);await send(a,offline);await row(a,offline).waitFor();const offlineId=await row(a,offline).getAttribute('data-message-id');
  await contexts[0].setOffline(false);await delivered(a,offline);await row(b,offline).waitFor();await a.reload();await ready(a);
  assert.equal(await row(a,offline).getAttribute('data-message-id'),offlineId);assert.equal(await row(b,offline).count(),1);checks.push('real browser network interruption resumes the same local message and produces one receipt');
  // The real API rejects repeated contact requests before mutation, without storing a test request.
  let last;for(let n=0;n<14;n++){last=await api.post(gateway+'/api/messages/chats/contacts/request',{headers:{Authorization:'Bearer '+actors[0].token},data:{code:'hardening-invalid-card'}});if(last.status()===429)break;assert.ok([400,404].includes(last.status()),'Invalid card must not create a request');}
  assert.equal(last.status(),429);assert.ok(last.headers()['retry-after']);checks.push('real backend account limit returns 429 with Retry-After; invalid cards create no contacts');
  await a.screenshot({path:path.join(out,'sender.png')});await b.screenshot({path:path.join(out,'receiver.png')});
  await fs.writeFile(path.join(out,'acceptance.json'),JSON.stringify({run,actors:actors.map(a=>a.name),contact:contact.id,checks},null,2));
  checks.forEach(s=>console.log('PASS '+s));
 }finally{for(const c of contexts)await c.close();await api.dispose();}
})().catch(e=>{console.error(e.stack);process.exitCode=1;});
