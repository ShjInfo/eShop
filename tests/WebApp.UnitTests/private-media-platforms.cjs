// Real composer/controller with isolated synthetic sessions. SDK encryption/restart is tested separately.
const {chromium}=require('playwright');
const http=require('node:http'),fs=require('node:fs/promises'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve('src/WebApp/wwwroot/private-chat');
 const server=http.createServer(async(req,res)=>{
  res.setHeader('Content-Type',req.url.includes('.css')?'text/css':'text/javascript');
  const file=path.resolve(root,'.'+req.url.split('?')[0]);
  if(!file.startsWith(root+path.sep))return res.writeHead(404).end();
  try{res.end(await fs.readFile(file));}catch{res.writeHead(404).end();}
 });
 await new Promise(r=>server.listen(0,'127.0.0.1',r));
 const browser=await chromium.launch({channel:'msedge',headless:true});
 try{
  for(const native of [true,false]){
   const page=await browser.newPage({viewport:{width:360,height:590}}),origin='http://127.0.0.1:'+server.address().port;
   await page.route(origin+'/',route=>route.fulfill({contentType:'text/html',body:`<!doctype html><meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/chat.css">${!native?'<link rel="stylesheet" href="/web-chat.css">':''}<body class="${native?'private-native':''}"><main data-private-chat ${native?'data-native':'class="private-chat-window" data-contact="a2222222-2222-2222-2222-222222222222" data-scope="web-media-isolated" data-name="测试联系人"'}><span data-chat-status></span><input type="hidden" name="__RequestVerificationToken" value="isolated"></main><script type="module" src="/chat.mjs"></script>`}));
   await page.addInitScript(()=>{window.HybridWebView={InvokeDotNet:async(method,args)=>{
    if(method==='Context')return 'a2222222-2222-2222-2222-222222222222|android-media-isolated|测试联系人';
    if(args[0]==='letters')return '200\n'+JSON.stringify({rows:[]});
    if(args[0]==='attachment-pick')return '200\n'+JSON.stringify([{name:'Android文件.txt',size:6,type:'text/plain',data:btoa('native')}]);
    if(args[0]==='local-presentation')return '200\ntrue';
    throw Error('Unexpected '+args[0]);
   }};});
   await page.route('**/session.mjs*',route=>route.fulfill({contentType:'text/javascript',body:`export class OlmRemoteError extends Error{};export async function openPrivateChat(scope,rpc,update,signal,options){
    window.mediaEnabled=options.media;const rows=[];window.sent=[];
    const view={ready:true,online:false,peerMedia:true,rows,send:async(text,files)=>{window.sent.push({text,files});rows.push({id:crypto.randomUUID(),text,files,own:true,delivered:false,created:Date.now()});update(view);},excerpt:async()=>[],retry:async()=>{}};
    update(view);await new Promise(r=>signal.addEventListener('abort',r));}` }));
   await page.goto(origin);await page.waitForFunction(()=>window.mediaEnabled===true);
   if(native)await page.getByRole('button',{name:'文件',exact:true}).click();
   else await page.locator('input[type=file]:not([accept])').setInputFiles({name:'网页文件.txt',mimeType:'text/plain',buffer:Buffer.from('web media')});
   await page.waitForSelector('.composer-attachment-item');
   await page.locator('[type=submit]').click();
   await page.waitForFunction(()=>window.sent.length===1);
   assert.equal(await page.evaluate(()=>window.sent[0].files.length),1);
   assert.match(await page.locator('.private-chat-meta').innerText(),/本机/);
   await page.getByRole('button',{name:/预览附件/}).click();
   assert.equal(await page.locator('dialog[open] pre').innerText(),native?'native':'web media');
   await page.locator('dialog[open]').getByRole('button',{name:'关闭',exact:true}).click();
   if(process.env.CHAT_LAYOUT_PREVIEW)await page.screenshot({path:'.codex/validation/private-media-layout-'+(native?'android':'web')+'.png'});
   for(const height of [590,330]){
    await page.setViewportSize({width:360,height});
    await page.waitForTimeout(100); // visualViewport resize updates the keyboard-height CSS variable asynchronously.
    const box=await page.locator('[type=submit]').boundingBox();assert.ok(box.y+box.height<=height+1,JSON.stringify({native,height,box}));
    assert.ok(await page.evaluate(()=>document.body.scrollWidth<=360));
   }
   await page.close();
  }
  console.log('PASS: Android native picker and web file input, attachment-only local queue, preview, media-enabled session, narrow and keyboard-height layout.');
 }finally{await browser.close();server.close();}
})().catch(e=>{console.error(e);process.exitCode=1});
