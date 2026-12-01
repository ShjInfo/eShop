// Presentation integration test. The actual controller and witness UI use a synthetic session;
// private-conversation-offline.cjs separately exercises the real Matrix SDK and device store.
const {chromium}=require('playwright');
const http=require('node:http');
const fs=require('node:fs/promises');
const path=require('node:path');
const assert=require('node:assert/strict');
(async()=>{
 const root=path.resolve('src/WebApp/wwwroot/private-chat');
 const server=http.createServer(async(req,res)=>{
  if(req.url==='/' || req.url.startsWith('/?')){
   res.setHeader('Content-Type','text/html');
   res.end('<!doctype html><html class="private-native-windows"><meta name="viewport" content="width=device-width,initial-scale=1"><link rel="stylesheet" href="/chat.css"><body class="private-native"><main data-private-chat data-native></main><script type="module" src="/chat.mjs"></script>');return;
  }
  const file=path.resolve(root,'.'+req.url.split('?')[0]);
  if(!file.startsWith(root+path.sep)){res.writeHead(404).end();return;}
  try{res.setHeader('Content-Type',file.endsWith('.css')?'text/css':'text/javascript');res.end(await fs.readFile(file));}
  catch{res.writeHead(404).end();}
 });
 await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
 const browser=await chromium.launch({channel:'msedge',headless:true});
 try{
  const page=await browser.newPage({viewport:{width:1100,height:550}});
  await page.addInitScript(()=>{
   window.localPresentation=[];
   window.HybridWebView={InvokeDotNet:async(method,args)=>{
    if(method==='Context')return 'c2222222-2222-2222-2222-222222222222|windows-layout-isolated|测试联系人';
    if(args[0]==='letters')return '200\n'+JSON.stringify({thread:location.search ? 'old-letter' : null,rows:[
     {id:'letter-1',threadId:'old-letter',createdOnUtc:'2026-11-29T00:00:00Z',subject:'历史信件一',text:'旧信件内容\n'.repeat(30),fromName:'测试联系人',attachments:[],isRead:false,isIncoming:true},
     {id:'letter-2',threadId:'second-letter',createdOnUtc:'2026-11-29T00:01:00Z',subject:'历史信件二',text:'另一封信件',fromName:'测试联系人',attachments:[],isRead:true,isIncoming:true}]});
    if(args[0]==='local-presentation'){window.localPresentation.push(JSON.parse(args[1]));return '200\ntrue';}
    if(args[0]==='attachment-pick'){window.nativePickImages=JSON.parse(args[1]).images;return '200\n'+JSON.stringify([{id:crypto.randomUUID(),name:'native-picker.txt',type:'text/plain',size:6,data:btoa('native')}]);}
    if(args[0]==='attachment-save'){window.nativeSavedFile=JSON.parse(args[1]);return '200\ntrue';}
    throw Error('Unexpected bridge command '+args[0]);
   }};
  });
  await page.route('**/session.mjs*',route=>route.fulfill({contentType:'text/javascript',body:`
   export class OlmRemoteError extends Error {}
   export async function openPrivateChat(scope,request,update,signal){
    const rows=[...Array.from({length:26},(_,index)=>({id:'older-'+index,text:'较早的聊天记录 '+index,created:new Date(Date.UTC(2026,10,29,0,index)).toISOString(),own:index%2===0,delivered:true})),
     {id:'11111111-1111-1111-1111-111111111111',text:'客户消息',created:'2026-11-30T00:01:00Z',own:false,delivered:true},
     {id:'22222222-2222-2222-2222-222222222222',text:'店主答复',created:'2026-11-30T00:02:00Z',own:true,delivered:true},
     {id:'33333333-3333-3333-3333-333333333333',text:'本机待发',created:'2026-11-30T00:03:00Z',own:true,delivered:false}];
    window.witnessCalls=[];
    if(localStorage.getItem('test-add-unread'))rows.push({id:'new-unread',text:'尚未查看的新消息',created:'2026-11-30T01:00:00Z',own:false,delivered:true});
    window.testSends=[];
    const view={ready:true,online:false,delivery:{protocol:1,own:{allowSend:false,allowReceive:false,revision:0},peerAllowsReceive:false},rows,send:async(text,files)=>{
     if(window.testFailSave)throw Error('模拟本机保存失败');
     rows.push({id:crypto.randomUUID(),text,...(files?.length?{files}:{}),created:Date.now(),own:true,delivered:false});window.testSends.push(text);update(view);
    },retry:async()=>{window.testRetries=(window.testRetries||0)+1;view.error='';update(view);},excerpt:async(action,input)=>{
     window.witnessCalls.push(action);if(action==='list')return [];throw Error('Unexpected witness write');
    }};
    window.testPush=()=>{rows.push({id:'live-new',text:'阅读旧记录时的新消息',created:'2026-11-30T00:04:00Z',own:false,delivered:true});update(view);};
    window.testConnection=(online,error)=>{view.online=online;view.error=error;update(view);};
    window.testDelivery=phase=>{view.sendingId=phase==='sending'?'33333333-3333-3333-3333-333333333333':null;
     view.awaitingAckIds=phase==='ack'?['33333333-3333-3333-3333-333333333333']:[];
     if(phase==='done')rows.forEach(row=>{if(row.own)row.delivered=true;});update(view);};
    update(view);await new Promise(resolve=>signal.addEventListener('abort',resolve,{once:true}));
   }` }));
  await page.goto('http://127.0.0.1:'+server.address().port);
  await page.waitForSelector('.private-chat-entry.is-own');
  await page.waitForFunction(()=>window.localPresentation.length>0);
  const presentation=await page.evaluate(()=>window.localPresentation.at(-1));
  assert.equal(presentation.preview,'本机待发');
  assert.match(presentation.state,/对方暂不可接收.*本机待发/);
  assert.equal(presentation.connection,'idle');
  await page.waitForFunction(()=>{const log=document.querySelector('.private-chat-log');return log.scrollHeight-log.clientHeight-log.scrollTop<2;});
  assert.equal(await page.locator('.private-chat-log .conversation-letter').count(),0);
  assert.equal(await page.locator('.conversation-archive').getAttribute('open'),null);
  assert.match(await page.locator('.conversation-archive > summary').textContent(),/2 封/);
  for(const size of [{width:1100,height:550},{width:700,height:360}]){
   await page.setViewportSize(size);await page.waitForTimeout(100);
   const boxes=await page.evaluate(()=>{
    const box=s=>{const r=document.querySelector(s).getBoundingClientRect();return {left:r.left,right:r.right,bottom:r.bottom,width:r.width,height:r.height};};
    return {own:box('.is-own'),peer:box('.private-chat-entry:not(.is-own)'),log:box('.private-chat-log'),send:box('[type="submit"]'),input:box('textarea'),scrollWidth:document.body.scrollWidth};
   });
   assert.ok(boxes.own.left>boxes.peer.right);
   assert.ok(boxes.own.width<=boxes.log.width*.73);
   assert.ok(boxes.input.height>=43 && boxes.log.height>80);
   assert.ok(boxes.send.bottom<=size.height && boxes.scrollWidth<=size.width,JSON.stringify({size,boxes}));
  }
  const toolPosition=await page.evaluate(()=>{
   const tool=document.querySelector('.chat-excerpt-menu').getBoundingClientRect(),input=document.querySelector('textarea').getBoundingClientRect(),send=document.querySelector('[type=submit]').getBoundingClientRect();
   return tool.top>=input.bottom-1 && Math.abs(tool.top-send.top)<5;
  });
  assert.ok(toolPosition,'Witness and Send share the bottom row of the framed input');
  await page.locator('.private-delivery-settings > summary').click();
  for(const size of [{width:1100,height:550},{width:700,height:360},{width:360,height:330}]){
   await page.setViewportSize(size);await page.waitForTimeout(150);
   const boxes=await page.evaluate(()=>{
    const send=document.querySelector('[type=submit]').getBoundingClientRect();
    const log=document.querySelector('.private-chat-log').getBoundingClientRect();
    return {sendBottom:send.bottom,logHeight:log.height,bodyWidth:document.body.scrollWidth};
   });
   assert.ok(boxes.sendBottom<=size.height+1&&boxes.logHeight>=31&&boxes.bodyWidth<=size.width,
    'Expanded delivery settings must leave the composer visible: '+JSON.stringify({size,boxes}));
  }
  await page.locator('.private-delivery-settings > summary').click();
  await page.setViewportSize({width:700,height:360});
  await page.evaluate(()=>window.testConnection(true,''));
  assert.equal(await page.evaluate(()=>window.localPresentation.at(-1).connection),'online');
  await page.evaluate(()=>window.testConnection(false,'模拟网络异常'));
  assert.equal(await page.evaluate(()=>window.localPresentation.at(-1).connection),'warning');
  await page.evaluate(()=>{const log=document.querySelector('.private-chat-log');log.scrollTop=0;log.dispatchEvent(new Event('scroll'));window.testPush();});
  await page.getByRole('button',{name:'有新消息 ↓',exact:true}).waitFor();
  assert.equal(await page.locator('.private-chat-log').evaluate(log=>log.scrollTop),0);
  await page.getByRole('button',{name:'有新消息 ↓',exact:true}).click();
  await page.waitForFunction(()=>{const log=document.querySelector('.private-chat-log');return log.scrollHeight-log.clientHeight-log.scrollTop<2;});
  await page.locator('.chat-excerpt-menu summary').click();
  await page.getByRole('button',{name:'选择见证片段',exact:true}).click();
  await page.getByRole('button',{name:'取消选择',exact:true}).click();
  await page.locator('.chat-excerpt-menu summary').waitFor({state:'visible'});
  assert.equal(await page.getByRole('button',{name:'选入片段',exact:true}).count(),0);
  await page.locator('.chat-excerpt-menu summary').click();
  await page.getByRole('button',{name:'选择见证片段',exact:true}).click();
  await page.getByRole('button',{name:'选入片段',exact:true}).first().click();
  assert.equal(await page.locator('.chat-excerpt-selected').count(),1);
  // Unacknowledged messages remain ineligible for witnessing.
  assert.equal(await page.locator('[data-message-id="33333333-3333-3333-3333-333333333333"]').getByRole('button',{name:'选入片段',exact:true}).count(),0);
  await page.getByRole('button',{name:'核对所选片段',exact:true}).click();
  await page.getByRole('button',{name:'同意并发起见证',exact:true}).waitFor();
  assert.ok((await page.evaluate(()=>window.witnessCalls)).every(action=>action==='list'));
  await page.getByRole('button',{name:'关闭',exact:true}).click();
  await page.getByRole('button',{name:'取消选择',exact:true}).click();
  const editor=page.getByRole('textbox',{name:'消息',exact:true});
  const submit=page.getByRole('button',{name:'发送',exact:true});
  assert.ok(await submit.isDisabled());
  await editor.fill('输入法验收');
  await editor.evaluate(node=>{node.dispatchEvent(new CompositionEvent('compositionstart'));node.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true,isComposing:true}));node.dispatchEvent(new CompositionEvent('compositionend'));});
  assert.equal(await page.evaluate(()=>window.testSends.length),0);
  await editor.press('Shift+Enter');
  assert.match(await editor.inputValue(),/\n/);
  await editor.press('Enter');
  await page.waitForFunction(()=>window.testSends.length===1);
  assert.equal(await editor.inputValue(),'');
  await editor.fill('保存失败时保留文字');
  await page.evaluate(()=>window.testFailSave=true);
  await editor.press('Enter');
  await page.getByRole('alert').filter({hasText:'模拟本机保存失败'}).waitFor();
  assert.equal(await editor.inputValue(),'保存失败时保留文字');
  await page.evaluate(()=>window.testFailSave=false);
  await page.locator('.composer-settings > summary').click();
  await page.getByRole('radio',{name:'Ctrl+Enter 发送',exact:true}).check();
  await editor.press('Enter');
  assert.equal(await page.evaluate(()=>window.testSends.length),1);
  await editor.press('Control+Enter');
  await page.waitForFunction(()=>window.testSends.length===2);
  await page.locator('.composer-emoji > summary').click();
  await page.getByRole('button',{name:'插入 👍',exact:true}).click();
  assert.equal(await editor.inputValue(),'👍');
  await editor.fill('');
  await page.getByRole('button',{name:'文件',exact:true}).click();
  await page.waitForFunction(()=>document.querySelectorAll('.composer-attachment-item').length===1);
  assert.equal(await page.evaluate(()=>window.nativePickImages),false);
  await page.locator('.composer-attachment-strip').getByRole('button',{name:'预览附件 native-picker.txt',exact:true}).click();
  await page.getByRole('button',{name:'另存文件',exact:true}).click();
  await page.getByText('文件已另存。',{exact:true}).waitFor();
  assert.deepEqual(await page.evaluate(()=>window.nativeSavedFile),{name:'native-picker.txt',data:'bmF0aXZl'});
  await page.getByRole('dialog',{name:'附件预览',exact:true}).getByRole('button',{name:'关闭',exact:true}).click();
  await page.getByRole('button',{name:'移除附件 native-picker.txt',exact:true}).click();
  const image={name:'测试图片.png',mimeType:'image/png',buffer:Buffer.from('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jf9sAAAAASUVORK5CYII=','base64')};
  const document={name:'验收文件.txt',mimeType:'text/plain',buffer:Buffer.from('本机附件预览与加密发送验收')};
  await page.locator('input[type=file][aria-label=文件]').setInputFiles([image,document]);
  await page.waitForFunction(()=>document.querySelectorAll('.composer-attachment-item').length===2);
  assert.ok(!(await submit.isDisabled()));
  await page.locator('.composer-attachment-strip').getByRole('button',{name:'预览附件 验收文件.txt',exact:true}).click();
  await page.getByRole('dialog',{name:'附件预览',exact:true}).getByText('本机附件预览与加密发送验收',{exact:true}).waitFor();
  await page.getByRole('dialog',{name:'附件预览',exact:true}).getByRole('button',{name:'关闭',exact:true}).click();
  await page.getByRole('button',{name:'移除附件 测试图片.png',exact:true}).click();
  assert.equal(await page.locator('.composer-attachment-item').count(),1);
  await page.evaluate(()=>{
   const transfer=new DataTransfer();transfer.items.add(new File(['粘贴图片测试'],'粘贴文件.txt',{type:'text/plain'}));
   document.querySelector('textarea').dispatchEvent(new ClipboardEvent('paste',{clipboardData:transfer,bubbles:true}));
  });
  await page.waitForFunction(()=>document.querySelectorAll('.composer-attachment-item').length===2);
  await page.evaluate(()=>{
   const transfer=new DataTransfer();transfer.items.add(new File(['拖入测试'],'拖入文件.txt',{type:'text/plain'}));
   document.querySelector('form').dispatchEvent(new DragEvent('drop',{dataTransfer:transfer,bubbles:true,cancelable:true}));
  });
  await page.waitForFunction(()=>document.querySelectorAll('.composer-attachment-item').length===3);
  await page.locator('input[type=file][aria-label=文件]').setInputFiles({name:'过大.bin',mimeType:'application/octet-stream',buffer:Buffer.alloc(2*1024*1024+1)});
  await page.locator('.composer-attachment-notice').filter({hasText:'单个不超过 2 MB'}).waitFor();
  assert.equal(await page.locator('.composer-attachment-item').count(),3);
  await page.evaluate(()=>window.testFailSave=true);
  await submit.click();
  await page.getByRole('alert').filter({hasText:'模拟本机保存失败'}).waitFor();
  assert.equal(await page.locator('.composer-attachment-item').count(),3);
  await page.evaluate(()=>window.testFailSave=false);
  await submit.click();
  await page.waitForFunction(()=>!document.querySelectorAll('.composer-attachment-item').length);
  assert.equal(await page.locator('.private-chat-log .private-attachment-card').count(),3);
  await page.evaluate(()=>window.testDelivery('sending'));
  await page.locator('[data-message-id="33333333-3333-3333-3333-333333333333"] .private-chat-meta').filter({hasText:'正在发送'}).waitFor();
  await page.evaluate(()=>window.testDelivery('ack'));
  await page.locator('[data-message-id="33333333-3333-3333-3333-333333333333"] .private-chat-meta').filter({hasText:'等待对方设备确认'}).waitFor();
  await page.evaluate(()=>window.testConnection(false,'模拟网络中断'));
  await page.locator('.composer-queue-toggle').click();
  await page.getByRole('button',{name:'重试连接',exact:true}).click();
  await page.waitForFunction(()=>window.testRetries===1);
  assert.equal(await page.evaluate(()=>window.testSends.length),3);
  await page.locator('.composer-queue-dialog').getByRole('button',{name:'关闭',exact:true}).click();
  await page.evaluate(()=>window.testDelivery('done'));
  await page.locator('.composer-completion').filter({hasText:'条留言已送达'}).waitFor();
  await page.locator('.chat-excerpt-menu summary').click();
  await page.getByRole('button',{name:'选择见证片段',exact:true}).click();
  assert.equal(await page.locator('.private-chat-entry:has(.private-attachment-card) .chat-excerpt-mark').count(),0);
  await page.getByRole('button',{name:'取消选择',exact:true}).click();
  await page.evaluate(()=>localStorage.setItem('test-add-unread','true'));
  await page.reload();
  await page.locator('.private-chat-unread-divider').waitFor();
  await page.locator('.composer-settings > summary').click();
  assert.ok(await page.getByRole('radio',{name:'Ctrl+Enter 发送',exact:true}).isChecked());
  await page.locator('.composer-settings > summary').click();
  await page.waitForFunction(()=>{const marker=document.querySelector('.private-chat-unread-divider').getBoundingClientRect(),log=document.querySelector('.private-chat-log').getBoundingClientRect();return marker.top>=log.top && marker.bottom<=log.bottom;});
  await page.goto('http://127.0.0.1:'+server.address().port+'/?focus');
  await page.locator('.conversation-archive[open] .conversation-letter[open]').waitFor();
  assert.equal(await page.locator('.private-chat-log .conversation-letter').count(),0);
  console.log('PASS: Windows bubbles/composer, separate collapsed letters and notification focus, latest/first-unread positioning, incoming-message jump without interrupting reading, local preview and three-state status, witness menu/selection without writes.');
 }finally{await browser.close();await new Promise(resolve=>server.close(resolve));}
})().catch(error=>{console.error(error);process.exitCode=1;});
