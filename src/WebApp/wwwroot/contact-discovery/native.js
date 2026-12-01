(()=>{
 const $=id=>document.getElementById(id);let state,local=[],candidates=[],busy=false,closed=false;
 const status=text=>$('status').textContent=text;
 async function query(action,value={}){
  const body=JSON.stringify(value).replace(/[^\x00-\x7f]/g,c=>'\\u'+c.charCodeAt(0).toString(16).padStart(4,'0'));
  const response=await window.HybridWebView.InvokeDotNet('Query',[action,body]);const split=response.indexOf('\n');
  if(Number(response.slice(0,split))!==200){const error=new Error(response.slice(split+1));if(response.startsWith('409')||response.startsWith('401'))clear();throw error;}
  return JSON.parse(response.slice(split+1));
 }
 function controls(){const on=state?.discoverContacts&&!busy;for(const id of ['pick','read','find','clear'])$(id).disabled=!on; $('find').disabled=!on||!local.some(c=>c.selected)||!state?.runtimeReady;$('discover').disabled=busy||!state;$('allow').disabled=busy||!state?.phoneVerified;}
 function render(){
  $('selected').replaceChildren();for(const row of local){const label=document.createElement('label');label.className='contact';const check=document.createElement('input');check.type='checkbox';check.checked=row.selected;check.onchange=()=>{row.selected=check.checked;counts();};const text=document.createElement('div');text.textContent=row.name;const small=document.createElement('small');small.textContent=row.phone.replace(/(.{4}).*(.{3})/,'$1…$2');text.append(small);label.append(check,text);$('selected').append(label);}counts();
 }
 function counts(){$('count').textContent=`本机有效号码 ${local.length} 个 · 已选 ${local.filter(c=>c.selected).length} 个`;controls();}
 function clear(){local=[];candidates=[];window.jshContactPsi.clear();$('results').replaceChildren();render();}
 function apply(value){state=value;$('discover').checked=value.discoverContacts;$('allow').checked=value.allowPhoneDiscovery;$('phone').textContent=value.phoneVerified?'关闭被找到后，后续匹配不再展示你；原有联系人保留。':'请先在「我的 → 账号安全」验证手机号，才能开启被找到。';if(!value.runtimeReady)status('隐私匹配服务尚未就绪，可继续使用名片或邀请链接添加。');if(!value.discoverContacts)clear();controls();}
 async function run(action){if(busy||closed)return;busy=true;controls();try{await action();}catch(e){status(e.message||'操作未完成，请重试。');}finally{busy=false;controls();}}
 for(const id of ['discover','allow'])$(id).onchange=()=>run(async()=>{try{apply(await query('save',{discoverContacts:$('discover').checked,allowPhoneDiscovery:$('allow').checked,consentVersion:1}));status('设置已保存。');}catch(e){apply(await query('settings'));throw e;}});
 for(const id of ['pick','read'])$(id).onclick=()=>run(async()=>{
  const rows=await query(id);for(const row of rows){const phone=window.jshContactPsi.normalize(row.phone);if(phone&&!local.some(c=>c.phone===phone))local.push({name:row.name,phone,selected:false});}
  render();status(rows.length?'已在本机整理号码，请勾选需要匹配的联系人。':'未选择联系人。');
 });
 $('clear').onclick=()=>{clear();status('已清空本机列表和候选。');};
 $('find').onclick=()=>run(async()=>{
  const selected=local.filter(c=>c.selected);if(selected.length<1||selected.length>256)throw Error('每次请选择 1 至 256 个有效号码。');
  candidates=[];$('results').replaceChildren();status('正在本机加密并进行隐私匹配…');
  try{
   const request=await window.jshContactPsi.blind(selected.map(c=>c.phone));
   const start=await query('start',{count:selected.length});
   const evaluated=await query('evaluate',{session:start.session,request});
   const matches=await window.jshContactPsi.finish(start.setup,evaluated.response);
   const found=await query('candidates',{session:start.session,lookups:matches.map(m=>m.lookup)});
   if(closed)return;candidates=found;for(const candidate of found){
    const match=matches.find(m=>m.lookup===candidate.lookup);if(!match)continue;const contact=selected[match.index];
    const row=document.createElement('section');row.className='contact';const avatar=document.createElement('span');avatar.className='avatar';avatar.textContent=Array.from(candidate.name)[0]||'人';
    const title=document.createElement('div');title.textContent=contact.name;const caption=document.createElement('small');caption.textContent='站内昵称：'+candidate.name;title.append(caption);
    const button=document.createElement('button');button.textContent='申请添加';button.onclick=()=>run(async()=>{
     const entry=await query('request',{ticket:candidate.ticket});candidate.contactId=entry.id;candidate.button=button;button.disabled=true;button.textContent=entry.state==='Accepted'?'已添加':entry.state==='Declined'?'暂不可申请':'等待对方同意';
     status(entry.state==='Accepted'?'已是联系人，仍需在私聊中核对设备。':'申请状态已同步到三端通讯录，请等待对方同意。');
    });row.append(avatar,title,button);$('results').append(row);
   }
   status(found.length?`发现 ${found.length} 位，可逐个申请添加。`:'没有可展示的匹配对象。你仍可使用扫码或邀请链接联系对方。');
  }finally{window.jshContactPsi.clear();}
 });
 async function init(){try{for(let i=0;i<100&&!window.HybridWebView?.InvokeDotNet;i++)await new Promise(r=>setTimeout(r,50));const platform=await window.HybridWebView.InvokeDotNet('Context');$('android').hidden=platform!=='android';apply(await query('settings'));}catch(e){status(e.message);}}
 const poll=setInterval(()=>{if(closed||busy||document.hidden||!candidates.some(c=>c.contactId))return;void run(async()=>{const rows=await query('contacts');for(const candidate of candidates){const entry=rows.find(r=>r.id===candidate.contactId);if(!entry||!candidate.button)continue;candidate.button.textContent=entry.state==='Accepted'?'已添加':entry.state==='Declined'?'暂不可申请':'等待对方同意';candidate.button.disabled=true;if(entry.state==='Accepted')status('对方已同意，结果已同步。请返回通讯录，在私聊中核对双方设备。');}});},12000);
 window.addEventListener('pagehide',()=>{closed=true;clearInterval(poll);clear();});void init();
})();
