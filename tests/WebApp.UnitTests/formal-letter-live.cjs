// Real local backend acceptance. Uses only the dedicated unified1130* test accounts.
const {chromium}=require('playwright'),fs=require('node:fs/promises'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const base='https://localhost:7298',root=path.resolve('.codex/validation/unified-delivery-live'),out=path.resolve('.codex/validation/formal-letter-live');await fs.mkdir(out,{recursive:true});
 const fixture=JSON.parse(await fs.readFile(path.join(root,'acceptance.json'),'utf8'));
 const actors=[{user:process.env.UD_A,password:process.env.UD_AP},{user:process.env.UD_B,password:process.env.UD_BP}];
 if(actors.some(a=>!a.user?.startsWith('unified1130')||!a.password))throw Error('Dedicated credentials required');
 const contexts=[],pages=[],run='LETTER-'+Date.now();let sends=0;
 try{
  for(const actor of actors){const c=await chromium.launchPersistentContext(path.join(root,actor.user),{channel:'chrome',headless:false,ignoreHTTPSErrors:true,viewport:{width:1280,height:900},locale:'zh-CN'});contexts.push(c);const p=c.pages()[0]||await c.newPage();pages.push(p);p.setDefaultTimeout(45000);p.on('pageerror',e=>console.log('PAGEERROR '+e.message));
  }
  async function open(p,actor,url){await p.goto(base+url);if(await p.locator('input[name=Username]').count()){await p.locator('input[name=Username]').fill(actor.user);await p.locator('input[name=Password]').fill(actor.password);await p.locator('button[name=button][value=login]').click();}}
  const [a,b]=pages;await open(a,actors[0],'/messages/compose?contact='+fixture.contactId);const form=a.locator('[data-message-compose]');await form.waitFor();
  assert.equal(await form.locator('[name=Recipient]').count(),0);assert.match(await a.locator('.letter-bound-recipient').innerText(),new RegExp(actors[1].user));
  await form.locator('[name=Title]').fill('正式信件验收 '+run);await form.locator('[name=Text]').fill(run+' 专用账号商业通知：核对后发送，正文及附件由平台保存。');
  const content=Buffer.from(run+' only the retained attachment');
  await form.locator('input[type=file]').setInputFiles([{name:'待移除.txt',mimeType:'text/plain',buffer:Buffer.from('remove')},{name:'保留附件.txt',mimeType:'text/plain',buffer:content}]);
  await a.waitForFunction(()=>document.querySelectorAll('[data-saved-files] button').length===2&&!document.querySelector('[data-saved-files] button').disabled);
  await form.getByRole('button',{name:'移除附件 待移除.txt',exact:true}).click();await a.waitForFunction(()=>document.querySelectorAll('[data-saved-files] button').length===1);
  await a.locator('.letter-heading').scrollIntoViewIfNeeded();await a.screenshot({path:path.join(out,'compose.png'),fullPage:true});
  a.on('request',r=>{if(r.method()==='POST'&&new URL(r.url()).pathname==='/messages/send')sends++;});
  await form.getByRole('button',{name:'核对发送内容',exact:true}).click();await a.getByRole('button',{name:'确认发送',exact:true}).waitFor();
  await a.screenshot({path:path.join(out,'review.png'),fullPage:true});await a.getByRole('button',{name:'确认发送',exact:true}).click();await a.getByRole('heading',{name:'正式信件已发送',exact:true}).waitFor();
  const href=await a.locator('.letter-success').getByRole('link',{name:'查看会话',exact:true}).getAttribute('href');assert.match(href,/^\/messages\/[0-9a-f-]{36}$/);
  await a.reload();await a.getByRole('heading',{name:'正式信件已发送',exact:true}).waitFor();assert.equal(sends,1);
  await a.screenshot({path:path.join(out,'sent.png'),fullPage:true});
  await open(b,actors[1],href);const letter=b.locator('.conversation-letter').filter({hasText:run});await letter.waitFor();if(!await letter.evaluate(e=>e.open))await letter.locator('summary').click();
  assert.match(await letter.innerText(),/保留附件.txt/);assert.doesNotMatch(await letter.innerText(),/待移除.txt/);
  const [download]=await Promise.all([b.waitForEvent('download'),letter.getByRole('link',{name:'下载',exact:true}).click()]);assert.deepEqual(await fs.readFile(await download.path()),content);
  await b.screenshot({path:path.join(out,'received.png'),fullPage:true});
  await fs.writeFile(path.join(out,'acceptance.json'),JSON.stringify({run,thread:href.split('/').pop(),contact:fixture.contactId,checks:['real accepted-contact identity resolution','save and remove exactly one attachment','explicit review then send','reload does not resend','recipient sees original body and only retained attachment','download equals original bytes'],actors:actors.map(a=>a.user)},null,2));
  console.log('PASS real two-account formal letter: bound recipient, atomic file removal, explicit review, single send across refresh, receiver and byte-identical download.');
 }catch(e){for(let i=0;i<pages.length;i++)await pages[i].screenshot({path:path.join(out,'failure-'+i+'.png')}).catch(()=>{});throw e;}
 finally{for(const c of contexts)await c.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
