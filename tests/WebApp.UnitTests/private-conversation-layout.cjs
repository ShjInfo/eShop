// Exercise the actual native chat controller and styles in a narrow WebView viewport.
const {chromium}=require('playwright');
const http=require('node:http');
const fs=require('node:fs/promises');
const path=require('node:path');
const assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve('src/WebApp/wwwroot/private-chat');
 const server=http.createServer(async(req,res)=>{
  if(req.url==='/'){
   res.setHeader('Content-Type','text/html');
   res.end('<!doctype html><meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/chat.css"><body class="private-native"><main data-private-chat data-native></main><script type="module" src="/chat.mjs"></script>');return;
  }
  const file=path.resolve(root,'.'+req.url.split('?')[0]);
  if(!file.startsWith(root+path.sep)){res.writeHead(404).end();return;}
  try{res.setHeader('Content-Type',file.endsWith('.css')?'text/css':file.endsWith('.wasm')?'application/wasm':'text/javascript');res.end(await fs.readFile(file));}catch{res.writeHead(404).end();}
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 const browser=await chromium.launch({channel:'msedge',headless:true});
 try{
  const page=await browser.newPage({viewport:{width:360,height:590}});
  await page.addInitScript(()=>{
   window.HybridWebView={InvokeDotNet:async(method,args)=>{
    if(method==='Context')return 'c2222222-2222-2222-2222-222222222222|layout-isolated|测试联系人';
    if(args[0]==='letters')return '200\n'+JSON.stringify({thread:'old-letter',rows:[{id:'letter-1',threadId:'old-letter',createdOnUtc:'2026-11-30T00:00:00Z',subject:'多行历史信件',text:'历史信件内容\n'.repeat(80),fromName:'测试联系人',attachments:[],isRead:true,isIncoming:true}]});
    return '503\n隔离布局测试';
   }};
  });
  await page.goto('http://127.0.0.1:'+server.address().port);
  await page.waitForSelector('.conversation-letter');
  // Present the connected-state controls; encryption is covered separately by the real SDK test.
  await page.evaluate(()=>{
   document.querySelector('.chat-excerpt-tools').hidden=false;
   const status=document.querySelector('[role="status"]');status.textContent='已连接 · 即时收发';
  });
  for(const size of [{width:360,height:590},{width:360,height:330},{width:1200,height:500}]){
   await page.setViewportSize(size);await page.waitForTimeout(100);
   const boxes=await page.evaluate(()=>{
    const box=s=>{const r=document.querySelector(s).getBoundingClientRect();return {left:r.left,right:r.right,top:r.top,bottom:r.bottom,height:r.height};};
    return {send:box('.private-chat-send button[type="submit"]'),input:box('.private-chat-send textarea'),log:box('.private-chat-log'),body:document.body.scrollWidth,vh:visualViewport.height};
   });
   assert.ok(boxes.send.bottom<=size.height+1,JSON.stringify({size,boxes}));
   assert.ok(boxes.input.height>=43);
   assert.ok(boxes.log.height>=31);
   assert.ok(boxes.body<=size.width);
   assert.ok(boxes.send.right<=size.width);
  }
  console.log('PASS: actual native controller, long expanded letter, connected witness controls, 360px portrait, keyboard-height viewport, Windows viewport, input/send stay visible without horizontal overflow.');
 }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);process.exitCode=1;});
