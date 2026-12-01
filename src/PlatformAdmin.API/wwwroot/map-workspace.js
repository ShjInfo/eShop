'use strict';
const byId=id=>document.getElementById(id);
const send=(action,data={})=>{location.href='eshop-map://'+action+'?'+new URLSearchParams(data);};
const node=(tag,css,text)=>{const el=document.createElement(tag);if(css)el.className=css;if(text!==undefined)el.textContent=text;return el;};
const button=(text,action,css)=>{const el=node('button',css,text);el.type='button';el.onclick=action;return el;};
const markers=new Map(),cards=new Map(),drawer=byId('drawer'),layout=byId('layout');
let map,popup,selected=null,lastCenter='',lastShops='',lastProducts='',currentProducts=[],productPosition=0,lastState={},manualCamera=false,pauseUntil=0;
function imageUrl(value){try{const url=new URL(value,location.href);return url.origin===location.origin&&/^https?:$/.test(url.protocol)?url.href:null;}catch{return null;}}
function publicUrl(path){return new URL(path,location.href).href;}
async function shopCard(id){
    if(!cards.has(id))cards.set(id,fetch(publicUrl('api/public/cards/shops/'+id),{cache:'no-store'}).then(r=>r.ok?r.json():null).catch(()=>{cards.delete(id);return null;}));
    return cards.get(id);
}
function contactIcon(kind){
    const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');svg.setAttribute('viewBox','0 0 24 24');svg.setAttribute('aria-hidden','true');svg.setAttribute('fill','none');svg.setAttribute('stroke','currentColor');svg.setAttribute('stroke-width','1.6');svg.setAttribute('stroke-linecap','round');svg.setAttribute('stroke-linejoin','round');
    svg.innerHTML={wechat:'<path d="M13 15a7 7 0 1 1 4-10 5.5 5.5 0 0 1 4 9.5l.8 3-3-1a6 6 0 0 1-5.8-1.5ZM4 12l-1 4 4-1"/><path d="M6 7h.1M10 7h.1M16 10h.1M19 10h.1"/>',phone:'<path d="M7 3H4a1 1 0 0 0-1 1c0 9.4 7.6 17 17 17a1 1 0 0 0 1-1v-3l-5-2-2 2a15 15 0 0 1-7-7l2-2Z"/>',message:'<path d="M4 4h16v12H9l-5 4Z"/><path d="M8 8h8M8 12h5"/>'}[kind];return svg;
}
function pinContent(shop){const pin=node('div','brand-pin'+(shop.open?'':' rest'));const img=node('img');img.src='icons/map-pin-brand.svg';img.alt=shop.open?'街商汇店铺':'休息中，仍可下单';pin.append(img);return pin;}
async function openBubble(entry,recenter){
    const shop=entry.shop,view=node('section','shop-card');view.setAttribute('aria-label',shop.name+'的店铺名片');
    const name=node('div','card-name',shop.name);view.append(name);
    view.append(button('×',()=>send('clear'),'close'));view.lastChild.setAttribute('aria-label','关闭店铺名片和侧栏展示');
    if(!shop.open)view.append(node('span','card-rest','休息中'));
    const bottom=node('div','card-bottom'),contacts=node('div','card-contact');
    for(const [kind,title,enabled] of [['wechat','微信',shop.wechat],['phone','电话',shop.phone],['message','站内私信',true]]){
        const contact=button(title,()=>send('contact',{shopId:shop.id,kind}));contact.disabled=!enabled;
        contact.prepend(contactIcon(kind));
        contact.title=enabled?title:'店铺尚未配置'+title;contacts.append(contact);
    }
    const nav=node('div','card-nav');nav.append(node('span','', '导航到店'));
    const go=button('导航 ↗',()=>send('contact',{shopId:shop.id,kind:'nav'}));go.disabled=!shop.canNavigate;nav.append(go);bottom.append(contacts,nav);view.append(bottom);
    popup.setContent(view);
    if(recenter){manualCamera=false;map.setCenter(entry.pin.getPosition());const height=map.getSize().height;map.panBy(0,Math.max(0,Math.min(height/2-8,280/1.6/2+44)));}
    popup.open(map,entry.pin.getPosition());
    const card=await shopCard(shop.id);
    if(selected!==shop.id||!view.isConnected||!card?.logoDesignId)return;
    const logo=node('img','card-logo');logo.alt=shop.name;logo.src=publicUrl('api/shops/'+shop.id+'/design-public/logo?v='+encodeURIComponent(card.logoDesignId));
    logo.onload=()=>{if(view.isConnected)name.hidden=true;};logo.onerror=()=>logo.remove();view.prepend(logo);
}
window.eshopSetShops=shops=>{
    if(!map)return;const key=JSON.stringify(shops);if(lastShops===key)return;lastShops=key;
    const ids=new Set(shops.map(shop=>shop.id));
    for(const [id,entry]of markers)if(!ids.has(id)){map.remove(entry.pin);markers.delete(id);if(selected===id){popup.close();selected=null;}}
    for(const shop of shops){
        const entry=markers.get(shop.id);
        if(entry){const changed=JSON.stringify(entry.shop)!==JSON.stringify(shop);entry.shop=shop;entry.pin.setPosition([shop.lng,shop.lat]);entry.pin.setContent(pinContent(shop));if(changed&&selected===shop.id)openBubble(entry,false);}
        else{const pin=new AMap.Marker({position:[shop.lng,shop.lat],title:shop.name,content:pinContent(shop),anchor:'bottom-center',bubble:false});pin.on('click',()=>send('pin',{shopId:shop.id}));markers.set(shop.id,{pin,shop});map.add(pin);}
    }
    renderDirectory();
};
window.eshopSetMapState=state=>{
    if(!map)return;lastState=state;
    byId('community').textContent=state.community||'位置待确认';if(!byId('festival').dataset.platformCalendar)byId('festival').textContent=state.festival||'';
    byId('community').dataset.latitude=String(state.centerLatitude??'');byId('community').dataset.longitude=String(state.centerLongitude??'');byId('community').dataset.communityId=state.communityId||'';
    window.dispatchEvent(new CustomEvent('street-community-context',{detail:state.communityId?{id:state.communityId,name:state.community}:null}));
    byId('message').textContent=state.error||'';byId('message').hidden=!state.error;
    byId('quota').textContent=state.quota||'';byId('quota').hidden=!state.quota;
    byId('more').hidden=!state.hasMore;byId('refresh').disabled=state.loading;
    byId('locate').disabled=state.locating;byId('locate').setAttribute('aria-busy',String(!!state.locating));byId('locate').title=state.locating?'正在定位…':'定位到当前位置';
    for(const el of document.querySelectorAll('[data-scene]'))el.setAttribute('aria-pressed',String(el.dataset.scene===state.scene));
    byId('map-loading').hidden=!state.loading;byId('map-loading').textContent='正在加载店铺…';
    if(state.lat!=null&&state.lng!=null){const key=[state.lat,state.lng,state.radiusMeters].join(',');if(key!==lastCenter){lastCenter=key;manualCamera=false;const lat=state.radiusMeters/111195,lng=lat/Math.max(.01,Math.cos(state.lat*Math.PI/180));map.setBounds(new AMap.Bounds([state.lng-lng,state.lat-lat],[state.lng+lng,state.lat+lat]));}}
    const entry=markers.get(state.shopId),next=entry?state.shopId:null;
    if(selected!==next){selected=next;popup.close();if(entry){revealDirectory();openBubble(entry,true);}}
    const open=!!entry&&state.featuredOpen;drawer.hidden=!open;
    byId('status').textContent=state.status||'';byId('status').hidden=!state.status;
    byId('promotion-tags').textContent=state.promotionTags||'特色';
    const productsKey=open?JSON.stringify([selected,state.products]):'';
    if(productsKey!==lastProducts){lastProducts=productsKey;const current=currentProducts[productPosition];currentProducts=open?(state.products||[]).slice(0,6):[];productPosition=Math.max(0,currentProducts.findIndex(p=>p.id===current?.id&&p.imageKey===current?.imageKey));paintProduct();}
    renderDirectory();
};
function paintProduct(){
    const panel=byId('products');panel.replaceChildren();const product=currentProducts[productPosition];
    if(!product){panel.append(node('div','photo-fallback',lastState.status||'暂无特色商品'));return;}
    const src=imageUrl(product.picture);
    if(src){const img=node('img');img.alt=product.name;img.title=product.name;img.src=src;img.onerror=()=>img.replaceWith(node('div','photo-fallback',product.name+' · 图片暂不可用'));panel.append(img);}
    else panel.append(node('div','photo-fallback',product.name+' · 图片暂不可用'));
    if(currentProducts.length>1){const previous=button('‹',()=>moveProduct(-1,true),'previous'),next=button('›',()=>moveProduct(1,true),'next');previous.setAttribute('aria-label','上一张特色商品');next.setAttribute('aria-label','下一张特色商品');panel.append(previous,next);}
}
function moveProduct(step,manual=false){if(!currentProducts.length)return;if(manual)pauseUntil=Date.now()+15000;productPosition=(productPosition+step+currentProducts.length)%currentProducts.length;paintProduct();}
setInterval(()=>{const panel=byId('products');if(!document.hidden&&!drawer.hidden&&Date.now()>pauseUntil&&!panel.matches(':hover')&&!panel.contains(document.activeElement))moveProduct(1);},4500);
let introPopup=null;
function hideIntroduction(){introPopup?.remove();introPopup=null;}
function renderDirectory(){
    const container=byId('shops');drawer.remove();container.replaceChildren();hideIntroduction();
    const groups=new Map();for(const entry of markers.values()){const category=lastState.hasSearch?'搜索结果':entry.shop.category||'其他店铺';if(!groups.has(category))groups.set(category,[]);groups.get(category).push(entry);}
    byId('results-title').textContent=(lastState.hasSearch?'搜索结果':'附近的新鲜事')+' · '+markers.size;
    if(!markers.size&&!lastState.loading&&!lastState.error)container.append(node('p','muted','当前区域暂无匹配店铺，可换个关键词或移动地图浏览。'));
    for(const [category,entries]of groups){container.append(node('h3','category',category));for(const entry of entries){
        if(entry.shop.id===selected&&!drawer.hidden){container.append(drawer);continue;}
        const row=node('article','spotlight'),heading=node('div','shop-heading');
        const name=button(entry.shop.name,()=>{if(Date.now()>=suppressUntil)send('pin',{shopId:entry.shop.id});},'shop-name');
        const details=button('详情…',()=>send('pin',{shopId:entry.shop.id}),'shop-details');details.setAttribute('aria-label','查看'+entry.shop.name+'的详情');
        let press,suppressUntil=0;
        async function showIntro(){hideIntroduction();const tip=node('div','introduction',entry.shop.category||entry.shop.name);introPopup=tip;document.body.append(tip);const rect=name.getBoundingClientRect();tip.style.left=Math.max(8,Math.min(innerWidth-292,rect.left))+'px';tip.style.top=Math.max(8,Math.min(innerHeight-130,rect.bottom+4))+'px';const card=await shopCard(entry.shop.id);if(introPopup===tip)tip.textContent=card?.introduction||entry.shop.category||entry.shop.name;}
        name.onpointerenter=e=>{if(e.pointerType==='mouse')showIntro();};name.onpointerleave=()=>{hideIntroduction();clearTimeout(press);};name.onfocus=showIntro;name.onblur=hideIntroduction;
        name.onpointerdown=e=>{if(e.pointerType!=='mouse')press=setTimeout(()=>{suppressUntil=Date.now()+1500;showIntro();},550);};name.onpointerup=name.onpointercancel=()=>clearTimeout(press);
        heading.append(name,details);row.append(heading);container.append(row);
    }}
    if(!drawer.isConnected)byId('directory').append(drawer);
}
byId('fold').onclick=()=>send('clear');
byId('enter').onclick=()=>{const product=currentProducts[productPosition];if(selected!=null)send(product?'product':'enter',product?{shopId:selected,productId:product.id}:{shopId:selected});};
byId('search-form').onsubmit=event=>{event.preventDefault();byId('search').blur();send('search',{q:byId('search').value.trim()});};
for(const el of document.querySelectorAll('[data-scene]'))el.onclick=()=>send('scene',{kind:el.dataset.scene});
byId('help-close').onclick=()=>{byId('help').open=false;};
byId('locate').onclick=()=>send('locate');byId('refresh').onclick=()=>send('refresh');byId('more').onclick=()=>send('more');
window.addEventListener('street-community-selected',event=>{if(event.detail?.id)send('community',{id:event.detail.id});});
setInterval(()=>{if(!document.hidden&&map)send('calendar');},30000);
let directoryWidth=320,collapsed=false,dragging=false;
try{const saved=JSON.parse(localStorage.getItem('eshop.street-map.directory')||'null');if(Number.isFinite(saved?.width))directoryWidth=saved.width;collapsed=saved?.collapsed===true;}catch{}
const grip=byId('resizer'),toggle=byId('directory-toggle');
function paintDirectory(){const max=Math.max(240,Math.min(600,layout.clientWidth-300));directoryWidth=Math.round(Math.max(240,Math.min(max,directoryWidth)));document.documentElement.style.setProperty('--directory-width',directoryWidth+'px');layout.classList.toggle('collapsed',collapsed);toggle.textContent=collapsed?'‹':'›';toggle.setAttribute('aria-expanded',String(!collapsed));toggle.setAttribute('aria-label',collapsed?'展开店铺栏':'收起店铺栏');toggle.title=collapsed?'展开店铺栏':'收起店铺栏';grip.setAttribute('aria-valuenow',directoryWidth);grip.setAttribute('aria-valuemax',max);requestAnimationFrame(()=>map?.resize());}
function saveDirectory(){try{localStorage.setItem('eshop.street-map.directory',JSON.stringify({width:directoryWidth,collapsed}));}catch{}}
function revealDirectory(){if(collapsed){collapsed=false;paintDirectory();saveDirectory();}}
toggle.onclick=()=>{collapsed=!collapsed;paintDirectory();saveDirectory();};
grip.onpointerdown=event=>{if(event.button!==0)return;dragging=true;grip.setPointerCapture(event.pointerId);document.body.classList.add('resizing');event.preventDefault();};
grip.onpointermove=event=>{if(dragging){directoryWidth=layout.getBoundingClientRect().right-event.clientX;paintDirectory();}};
function stopResize(){if(!dragging)return;dragging=false;document.body.classList.remove('resizing');saveDirectory();}
grip.onpointerup=grip.onpointercancel=grip.onlostpointercapture=stopResize;
grip.onkeydown=event=>{if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;event.preventDefault();directoryWidth=event.key==='Home'?240:event.key==='End'?600:directoryWidth+(event.key==='ArrowLeft'?20:-20);paintDirectory();saveDirectory();};
new ResizeObserver(paintDirectory).observe(layout);
async function start(){
    const timeout=setTimeout(()=>send('unavailable'),15000);
    try{
        const response=await fetch('./map-config',{cache:'no-store'});if(!response.ok)throw new Error('map unavailable');const config=await response.json();if(!config.key)throw new Error('map unavailable');
        if(config.securityJsCode)window._AMapSecurityConfig={securityJsCode:config.securityJsCode};
        await new Promise((resolve,reject)=>{const script=node('script');script.src='https://webapi.amap.com/maps?v=2.0&key='+encodeURIComponent(config.key);script.onload=resolve;script.onerror=reject;document.head.append(script);});
        map=new AMap.Map('map',{viewMode:'2D',zoom:15,center:[120.1675,30.248]});
        popup=new AMap.InfoWindow({isCustom:true,anchor:'bottom-center',offset:new AMap.Pixel(0,-44),autoMove:false,closeWhenClickMap:false});
        AMap.plugin('AMap.Scale',()=>{try{map.addControl(new AMap.Scale({position:'LB',offset:[12,32]}));}catch{}});
        map.on('click',()=>send('clear'));let idle;
        // Card placement and resizing move the rendering camera, not the user's
        // discovery area. Only a real map gesture may query a different center.
        const surface=byId('map');
        const markGesture=event=>{if(!event.target.closest('button,a,input,.brand-pin,.shop-card,.amap-marker'))manualCamera=true;};
        map.on('dragstart',()=>{manualCamera=true;});
        surface.addEventListener('wheel',markGesture,{capture:true,passive:true});
        surface.addEventListener('keydown',event=>{if(['ArrowLeft','ArrowRight','ArrowUp','ArrowDown','+','-','='].includes(event.key))manualCamera=true;});
        const camera=()=>{clearTimeout(idle);idle=setTimeout(()=>{if(!manualCamera)return;manualCamera=false;const point=map.getCenter();send('camera',{lat:point.getLat(),lng:point.getLng()});},250);};
        map.on('moveend',camera);map.on('zoomend',camera);
        map.on('error',()=>{clearTimeout(timeout);send('unavailable');});
        map.on('complete',()=>{clearTimeout(timeout);byId('map-loading').hidden=true;send('ready');});
        paintDirectory();
    }catch{clearTimeout(timeout);send('unavailable');}
}
start();
