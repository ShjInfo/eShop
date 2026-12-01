// Shared forwarding presentation on all three hosts. Crypto/transport are tested separately with the real SDK.
const {chromium}=require('playwright'),http=require('node:http'),fs=require('node:fs/promises'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve('src/WebApp/wwwroot/private-chat'),source='aaaaaaaa-1111-4111-8111-111111111111',target='aaaaaaaa-2222-4222-8222-222222222222';
 const server=http.createServer(async(req,res)=>{
  if(req.url==='/'||req.url.startsWith('/?')){
   const native=req.url.includes('native');res.setHeader('Content-Type','text/html');
   res.end(`<!doctype html><meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/chat.css"><body class="private-native"><main data-private-chat ${native?'data-native':`data-contact="${source}" data-scope="layout-test" data-name="联系人" data-token="source-token"`}><input name="__RequestVerificationToken" value="csrf" type="hidden"><p data-chat-status></p></main><script type="module" src="/chat.mjs"></script>`);return;
  }
  if(req.url.startsWith('/messages/private-forward-targets/')){res.setHeader('Content-Type','application/json');res.end(JSON.stringify([{id:target,name:'已添加的联系人',token:'target-token'}]));return;}
  const file=path.resolve(root,'.'+req.url.split('?')[0]);
  if(!file.startsWith(root+path.sep)){res.writeHead(404).end();return;}
  try{res.setHeader('Content-Type',file.endsWith('.css')?'text/css':'text/javascript');res.end(await fs.readFile(file));}catch{res.writeHead(404).end();}
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 const browser=await chromium.launch({channel:'msedge',headless:true});
 try{
  for(const [host,width] of [['web',1000],['windows',1100],['android',360]]){
   const context=await browser.newContext({viewport:{width,height:host==='android'?690:720},hasTouch:host==='android'});
   const page=await context.newPage();
   await page.addInitScript(({source,target})=>{
    window.testSends=[];
    window.HybridWebView={InvokeDotNet:async(method,args)=>{
     if(method==='Context')return source+'|layout-test|当前联系人';
     if(args[0]==='letters')return '200\n'+JSON.stringify({rows:[]});
     if(args[0]==='local-presentation')return '200\ntrue';
     if(args[0]==='forward-targets')return '200\n'+JSON.stringify([{id:target,name:'已添加的联系人'}]);
     throw Error('Unexpected local bridge '+args[0]);
    }};
   },{source,target});
   await page.route('**/session.mjs*',route=>route.fulfill({contentType:'text/javascript',body:`
    export class OlmRemoteError extends Error {}
    export async function openPrivateChat(scope,rpc,update,signal){
     const rows=scope.endsWith('${source}')?[{id:'bbbbbbbb-1111-4111-8111-111111111111',text:'需要预览核对的原文',own:false,delivered:true,created:Date.now(),files:[{id:crypto.randomUUID(),name:'说明.txt',type:'text/plain',size:4,data:btoa('test')}]}]:[];
     const view={ready:!window.unpaired,online:false,peerForward:true,rows,error:'',excerpt:async()=>[],send:async(text,files,forwarded)=>{
      if(window.failSave)throw Error('本机保存失败');
      const id=crypto.randomUUID();window.testSends.push({id,text,files,forwarded,scope});rows.push({id,text,own:true,delivered:false,created:Date.now(),files,forwarded});update(view);return id;
     }};if(scope.endsWith('${target}'))window.unpairTarget=()=>{view.ready=false;update(view);};update(view);await new Promise(resolve=>signal.addEventListener('abort',resolve,{once:true}));
    }`}));
   await page.goto('http://127.0.0.1:'+server.address().port+(host==='web'?'/':'/?native'));
   await page.getByRole('button',{name:'转发此消息'}).click();
   const dialog=page.getByRole('dialog',{name:'转发消息'}),submit=dialog.getByRole('button',{name:'确认转发'});
   await dialog.getByRole('combobox',{name:'转发联系人'}).selectOption(target);
   await submit.waitFor({state:'visible'});await page.waitForFunction(()=>!document.querySelector('.private-forward-dialog button.private-chat-button').disabled);
   assert.equal(await page.evaluate(()=>window.testSends.length),0,'Preview and selecting never send');
   assert.match(await dialog.innerText(),/对方离线/);
   await dialog.getByRole('button',{name:'文件 · 说明.txt'}).click();
   await page.getByRole('dialog').filter({has:page.getByText('私聊附件未提交平台见证。完整文件可通过合约见证由双方核对确认。',{exact:true})}).getByRole('button',{name:'关闭',exact:true}).click();
   await dialog.getByRole('button',{name:'移除 说明.txt'}).click();
   await dialog.getByRole('textbox',{name:'转发附言'}).fill('核对后发送');
   const box=await dialog.boundingBox();assert.ok(box.x>=0&&box.x+box.width<=width+1);
   await page.evaluate(()=>window.failSave=true);await submit.click();await dialog.getByRole('status').filter({hasText:'本机保存失败'}).waitFor();
   assert.equal(await dialog.getByRole('textbox',{name:'转发附言'}).inputValue(),'核对后发送');
   await page.evaluate(()=>window.failSave=false);await submit.click();await dialog.waitFor({state:'detached'});
   const sent=await page.evaluate(()=>window.testSends[0]);assert.equal(sent.text,'需要预览核对的原文');assert.equal(sent.files.length,0);assert.deepEqual(sent.forwarded,{version:1,note:'核对后发送'});assert.ok(sent.scope.endsWith(target));
   await page.evaluate(()=>window.unpairTarget());
   await page.getByRole('button',{name:'转发此消息'}).click();
   const blocked=page.getByRole('dialog',{name:'转发消息'});
   await blocked.getByRole('combobox',{name:'转发联系人'}).selectOption(target);
   await blocked.getByRole('status').filter({hasText:'双方核对配对码后再转发'}).waitFor();
   assert.equal(await blocked.getByRole('button',{name:'确认转发'}).isDisabled(),true);
   await page.keyboard.press('Escape');assert.equal(await page.evaluate(()=>window.testSends.length),1);
   await context.close();console.log('PASS: '+host+' forwarding preview, local file preview/remove, confirmation, failure retention, note and target scope, unpaired block, cancel without send, narrow dialog bounds.');
  }
 }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(issue=>{console.error(issue);process.exitCode=1;});
