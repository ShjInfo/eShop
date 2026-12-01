// Actual Razor-rendered page + production browser controller; synthetic HTTP responses.
// Run FormalLetterPickerAndConversationEntryExposeStorageRulesWithoutChatFallback first.
const {chromium}=require('playwright'),http=require('node:http'),fs=require('node:fs/promises'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const html=await fs.readFile('tests/WebApp.UnitTests/bin/Debug/net10.0/formal-letter-ui/compose.html','utf8');
 const root=path.resolve('src/WebApp/wwwroot'),out=path.resolve('.codex/validation/formal-letter-ui');await fs.mkdir(out,{recursive:true});
 const id=html.match(/data-draft-id="([^"]+)"/)[1],token=html.match(/name="Token" value="([^"]+)"/)[1];
 let state={id,token,version:0,recipient:'',title:'',text:'',files:[],updatedOnUtc:new Date().toISOString(),ready:false,sent:false},fail=false;
 const server=http.createServer(async(req,res)=>{
  const url=new URL(req.url,'http://localhost');
  if(url.pathname==='/'){res.setHeader('Content-Type','text/html');res.end(html);return;}
  if(url.pathname.startsWith('/messages/draft-state/')){res.setHeader('Content-Type','application/json');res.end(JSON.stringify(state));return;}
  const file=path.resolve(root,'.'+url.pathname);if(!file.startsWith(root+path.sep)){res.writeHead(404).end();return;}
  try{if(file.endsWith('.js')&&!file.endsWith(path.sep+'messages.js')){res.setHeader('Content-Type','text/javascript');res.end(';');return;}
   res.setHeader('Content-Type',file.endsWith('.css')?'text/css':file.endsWith('.js')?'text/javascript':'application/octet-stream');
   let bytes=await fs.readFile(file);
   res.end(bytes);
  }catch{res.writeHead(404).end();}
 });await new Promise(r=>server.listen(0,'127.0.0.1',r));
 const browser=await chromium.launch({channel:'chrome',headless:true});
 try{
  const page=await browser.newPage({viewport:{width:1280,height:900}});
  await page.route('**/messages/save',async route=>{
   if(fail){fail=false;await route.fulfill({status:503,json:{detail:'测试保存失败：文字仍在输入框内'}});return;}
   const request=route.request();const data=await new Request(request.url(),{method:'POST',headers:request.headers(),body:request.postDataBuffer()}).formData();
   state={...state,version:state.version+1,token:'test-version-'+(state.version+1),recipient:String(data.get('Recipient')??''),title:String(data.get('Title')??''),text:String(data.get('Text')??''),lastEditor:data.get('Editor'),updatedOnUtc:new Date().toISOString()};
   const files=data.getAll('Files').filter(v=>typeof v!=='string'&&v.name);if(files.length)state.files=files.map(v=>({fileName:v.name,size:v.size}));
   await route.fulfill({json:state});
  });
  await page.route('**/messages/remove-attachment',async route=>{
   const r=route.request(),data=await new Request(r.url(),{method:'POST',headers:r.headers(),body:r.postDataBuffer()}).formData();
   assert.equal(data.get('Token'),state.token);const index=Number(data.get('RemoveAttachment'));
   state={...state,text:String(data.get('Text')),version:state.version+1,token:'test-version-'+(state.version+1),files:state.files.filter((_,i)=>i!==index),updatedOnUtc:new Date().toISOString()};await route.fulfill({json:state});
  });
  await page.goto('http://127.0.0.1:'+server.address().port);const form=page.locator('[data-message-compose]');
  await form.locator('[name=Recipient]').fill('alice，bob');await form.locator('[name=Title]').fill('正式商业通知');await form.locator('[name=Text]').fill('核对后发送；不自动成为见证记录。');
  await page.locator('[data-draft-save-status][data-state=saved]').waitFor();await page.waitForFunction(()=>document.querySelectorAll('[data-letter-recipient-chips] button').length===2);
  await form.locator('input[type=file]').setInputFiles([{name:'甲.txt',mimeType:'text/plain',buffer:Buffer.from('A')},{name:'乙.txt',mimeType:'text/plain',buffer:Buffer.from('B')}]);
  await page.waitForFunction(()=>document.querySelectorAll('[data-saved-files] button').length===2&&!document.querySelector('[data-saved-files] button').disabled);
  await form.locator('[name=Text]').fill('移除时仍未保存的正文');await form.getByRole('button',{name:'移除附件 甲.txt',exact:true}).click();
  await page.waitForFunction(()=>document.querySelectorAll('[data-saved-files] button').length===1);
  assert.equal(state.text,'移除时仍未保存的正文');assert.deepEqual(state.files.map(f=>f.fileName),['乙.txt']);assert.equal(await form.locator('[name=Text]').inputValue(),state.text);
  fail=true;await form.locator('[name=Text]').fill('保存失败也要保留的文字');await page.locator('[data-draft-save-status][data-state=error]').waitFor();assert.equal(await form.locator('[name=Text]').inputValue(),'保存失败也要保留的文字');
  await form.locator('[name=Text]').fill('保存失败也要保留的文字，重试');await page.locator('[data-draft-save-status][data-state=saved]').waitFor();
  for(const [name,size] of [['desktop',{width:1280,height:900}],['mobile',{width:390,height:844}]]){
   await page.setViewportSize(size);await form.getByRole('button',{name:'核对发送内容',exact:true}).scrollIntoViewIfNeeded();
   const hit=await form.getByRole('button',{name:'核对发送内容',exact:true}).evaluate(e=>{const r=e.getBoundingClientRect();return e.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2));});assert.ok(hit,'Primary action must not be hidden under navigation: '+name);
   assert.ok(await page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth));await page.screenshot({path:path.join(out,name+'.png')});
  }
  let prepared=0;await page.route('**/messages/prepare',async route=>{prepared++;await route.fulfill({contentType:'text/html; charset=utf-8',body:'<!doctype html><meta charset="utf-8"><h1>核对后发送</h1>'});});
  await form.getByRole('button',{name:'核对发送内容',exact:true}).click();await page.getByRole('heading',{name:'核对后发送'}).waitFor();assert.equal(prepared,1);
  console.log('PASS actual Razor page: recipient chips, truthful save states, replace-and-remove attachments, preserve unsaved text, retry save failure, desktop/mobile layout and actionable primary button.');
 }finally{await browser.close();await new Promise(r=>server.close(r));}
})().catch(e=>{console.error(e);process.exitCode=1;});
