// Real browser recorder/decoder/player with a synthetic audio stream, never the user's microphone.
const {chromium}=require('playwright'),http=require('node:http'),fs=require('node:fs/promises'),path=require('node:path'),assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve('src/WebApp/wwwroot/private-chat');
 const server=http.createServer(async(req,res)=>{
  if(req.url==='/'){res.setHeader('Content-Type','text/html');res.end('<!doctype html><html class="private-native-windows"><meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/chat.css"><body class="private-native"><main data-private-chat data-native></main><script type="module" src="/chat.mjs"></script>');return;}
  const file=path.resolve(root,'.'+req.url.split('?')[0]);if(!file.startsWith(root+path.sep)){res.writeHead(404).end();return;}
  try{res.setHeader('Content-Type',file.endsWith('.css')?'text/css':'text/javascript');res.end(await fs.readFile(file));}catch{res.writeHead(404).end();}
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 const browser=await chromium.launch({channel:'msedge',headless:true});
 try{
  const page=await browser.newPage({viewport:{width:1000,height:650}});
  await page.addInitScript(()=>{
   window.captures=[];window.contexts=[];
   navigator.mediaDevices.getUserMedia=async()=>{
    if(window.denyCapture)throw new DOMException('Denied','NotAllowedError');
    const context=new AudioContext(),oscillator=context.createOscillator(),destination=context.createMediaStreamDestination();
    oscillator.frequency.value=440;oscillator.connect(destination);oscillator.start();await context.resume();
    window.contexts.push(context);window.captures.push(destination.stream);return destination.stream;
   };
   window.HybridWebView={InvokeDotNet:async(method,args)=>{
    if(method==='Context')return 'c3333333-3333-3333-3333-333333333333|voice-isolated|语音测试';
    if(args[0]==='letters')return '200\n'+JSON.stringify({thread:null,rows:[]});
    if(args[0]==='local-presentation')return '200\ntrue';throw Error('Unexpected action '+args[0]);
   }};
  });
  await page.route('**/session.mjs*',route=>route.fulfill({contentType:'text/javascript',body:`
   export class OlmRemoteError extends Error {}
   export async function openPrivateChat(scope,rpc,update,signal){
    const rows=[];window.sent=[];
    const view={ready:true,online:false,rows,excerpt:async()=>[],send:async(text,files)=>{
     window.lastFiles=files;if(window.failSave)throw Error('模拟语音保存失败');
     const row={id:crypto.randomUUID(),text,files,own:true,delivered:false,created:Date.now()};rows.push(row);window.sent.push(row);update(view);
    }};update(view);await new Promise(resolve=>signal.addEventListener('abort',resolve,{once:true}));
   }` }));
  await page.goto('http://127.0.0.1:'+server.address().port);
  const record=page.getByRole('button',{name:'语音',exact:true}),submit=page.getByRole('button',{name:'发送',exact:true});
  await record.waitFor();await page.waitForFunction(()=>!document.querySelector('.composer-toolbar button[aria-label="语音"]').disabled);
  async function start(){await record.click();await page.getByText('正在录音',{exact:true}).waitFor();assert.ok(await submit.isDisabled());}
  async function stop(){await page.waitForTimeout(700);await page.getByRole('button',{name:'停止录音',exact:true}).click();await page.getByRole('button',{name:'重录',exact:true}).waitFor();}
  await start();await stop();
  assert.equal(await page.evaluate(()=>window.sent.length),0);
  assert.ok(await page.evaluate(()=>window.captures.every(stream=>stream.getTracks().every(track=>track.readyState==='ended'))));
  const preview=page.locator('audio[aria-label="试听语音留言"]'),firstUrl=await preview.getAttribute('src');
  await preview.evaluate(audio=>audio.play());await page.waitForFunction(()=>document.querySelector('audio').currentTime>0);
  await preview.evaluate(audio=>audio.pause());
  await page.getByRole('button',{name:'重录',exact:true}).click();await page.getByText('正在录音',{exact:true}).waitFor();
  await page.getByRole('button',{name:'取消录音',exact:true}).click();await page.getByRole('button',{name:'重录',exact:true}).waitFor();
  assert.equal(await preview.getAttribute('src'),firstUrl);
  await page.getByRole('button',{name:'重录',exact:true}).click();await page.getByText('正在录音',{exact:true}).waitFor();await stop();
  assert.notEqual(await preview.getAttribute('src'),firstUrl);
  assert.equal(await page.evaluate(async url=>fetch(url).then(()=>true,()=>false),firstUrl),false);
  await page.getByRole('button',{name:'移除语音',exact:true}).click();assert.ok(await submit.isDisabled());
  await page.evaluate(()=>window.denyCapture=true);await record.click();await page.getByText(/麦克风未获允许/).waitFor();
  await page.evaluate(()=>window.denyCapture=false);
  await page.clock.install();await start();await page.waitForTimeout(400);await page.clock.fastForward(60001);
  await page.getByRole('button',{name:'重录',exact:true}).waitFor();
  assert.ok(await page.evaluate(()=>window.captures.every(stream=>stream.getTracks().every(track=>track.readyState==='ended'))));
  await page.clock.resume();
  await page.evaluate(()=>window.failSave=true);await submit.click();await page.getByRole('alert').filter({hasText:'模拟语音保存失败'}).waitFor();
  assert.equal(await preview.count(),1);
  const failedId=await page.evaluate(()=>window.lastFiles[0].id);
  await page.evaluate(()=>window.failSave=false);await submit.click();await page.waitForFunction(()=>window.sent.length===1);
  const file=await page.evaluate(()=>window.sent[0].files[0]);assert.equal(file.id,failedId);assert.equal(file.type,'audio/wav');
  assert.ok(file.voice.durationMs>=100&&file.voice.durationMs<=60000&&file.size<=2*1024*1024);
  assert.equal(await preview.count(),0);assert.ok(await page.locator('audio[aria-label="播放语音留言"]').evaluate(audio=>audio.paused));
  await page.setViewportSize({width:360,height:590});await page.waitForTimeout(100);
  const bubble=await page.locator('.private-voice-bubble').boundingBox();
  assert.ok(bubble.height<=56&&bubble.width<=230,JSON.stringify(bubble));
  await page.getByRole('button',{name:'播放语音留言',exact:true}).click();
  await page.waitForFunction(()=>document.querySelector('.private-voice-bubble audio').currentTime>0);
  await page.getByRole('button',{name:'暂停语音留言',exact:true}).click();
  assert.ok(await page.locator('.private-voice-bubble audio').evaluate(audio=>audio.paused));
  await page.getByRole('button',{name:'查看录音',exact:true}).click();
  assert.equal(await page.locator('dialog[open] audio[controls]').count(),1);
  await page.locator('dialog[open]').getByRole('button',{name:'关闭',exact:true}).click();
  await start();await page.evaluate(()=>dispatchEvent(new PageTransitionEvent('pagehide')));
  assert.ok(await page.evaluate(()=>window.captures.every(stream=>stream.getTracks().every(track=>track.readyState==='ended'))));
  await page.evaluate(()=>Promise.all(window.contexts.map(context=>context.close())));
  console.log('PASS: actual recording/decoding/resampling/playback; no auto-send; preview/re-record/cancel/remove; permission denial; accelerated 60s stop; failed-save preservation; encrypted-send payload; close releases microphone.');
 }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);process.exitCode=1;});
