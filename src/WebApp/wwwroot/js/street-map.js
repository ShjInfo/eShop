document.addEventListener('DOMContentLoaded', async function () {
    const root = document.querySelector('[data-street-map]');
    if (!root) return;
    const find = selector => root.querySelector(selector);
    const status = find('[data-map-status]'), loading = find('[data-map-loading]'), list = find('[data-map-shops]');
    const radiusMeters = '1000', sortOrder = 'distance', more = find('[data-map-more]');
    const focusShopId=Number(root.dataset.focusShop)||0;
    const communityPicker=find('[data-community-picker]');
    let map, popup, currentPin, pins = [], shops = [], total = 0, sequence = 0, pending, idleTimer, refreshTimer, promotionExpiryTimer, disposed = false, viewRevision = 0;
    const promotions = new Map(), promotionRequests = new Map();
    let offices = [], officePins = [];
    let mode='discover',scene='all',searchLimited=false;
    const discoveries=new Map(), discoveryRequests=new Map();
    let selectedDirectoryShop=0;
    let directoryTimer, directoryTimerOwner, hideIntroduction=()=>{};
    const introductions=new Map();
    function stopDirectoryCarousel(){clearInterval(directoryTimer);directoryTimer=null;directoryTimerOwner=null;}
    function collapseDirectoryShop(){
        popup?.close();selectedDirectoryShop=0;hideIntroduction();syncDirectorySelection();
    }
    function directoryCard(shop){
        const card=element('article','','street-map-shop street-map-spotlight');card.dataset.directoryShop=String(shop.id);
        const heading=element('header','','street-shop-heading');
        const select=element('button','','street-shop-select');select.type='button';select.setAttribute('aria-label','查看'+shop.name+'名片');select.setAttribute('aria-pressed','false');
        const name=element('span',shop.name,'street-shop-name');
        const image=element('img');image.alt=shop.name+' Logo';image.hidden=true;image.decoding='async';
        image.onerror=()=>{image.hidden=true;image.removeAttribute('src');name.hidden=false;};
        const details=element('button','详情...','street-shop-details');details.type='button';details.setAttribute('aria-label','查看'+shop.name+'详情并选中店铺');
        select.append(image,name);heading.append(select,details);card.append(heading);
        const tip=element('div','','street-shop-introduction');tip.id='shop-introduction-'+shop.id;tip.setAttribute('role','tooltip');tip.hidden=true;document.body.append(tip);
        let longPress,suppressUntil=0,hovering=false;
        function hideTip(){hovering=false;tip.hidden=true;select.removeAttribute('aria-describedby');}
        async function showTip(){
            hideIntroduction();hideIntroduction=hideTip;hovering=true;
            tip.textContent=shop.name+' · 正在读取店铺介绍…';tip.hidden=false;select.setAttribute('aria-describedby',tip.id);
            const bounds=select.getBoundingClientRect();tip.style.left=Math.max(8,Math.min(bounds.left,window.innerWidth-292))+'px';tip.style.top=Math.max(8,Math.min(bounds.bottom+6,window.innerHeight-140))+'px';
            if(!introductions.has(shop.id))introductions.set(shop.id,fetch('/map/shops/'+shop.id+'/card',{cache:'no-store'}).then(r=>r.ok?r.json():null).catch(()=>null));
            const data=await introductions.get(shop.id);
            if(disposed||!card.isConnected){tip.remove();return;}
            if(hovering)tip.textContent=shop.name+' · '+(data?.introduction||data?.announcement||shop.categoryName||'店铺尚未填写介绍');
        }
        select.onpointerenter=e=>{if(e.pointerType==='mouse')showTip();};select.onpointerleave=()=>{clearTimeout(longPress);hideTip();};
        select.onfocus=()=>{if(select.matches(':focus-visible'))showTip();};select.onblur=hideTip;
        select.onpointerdown=e=>{if(e.pointerType!=='mouse')longPress=setTimeout(()=>{suppressUntil=Date.now()+1500;showTip();},550);};
        select.onpointerup=select.onpointercancel=()=>clearTimeout(longPress);
        select.onclick=()=>{if(Date.now()<suppressUntil){suppressUntil=0;return;}hideTip();if(selectedDirectoryShop===shop.id)collapseDirectoryShop();else show(shop);};
        select.onkeydown=e=>{if(e.key==='Escape')hideTip();};
        details.onclick=()=>{hideTip();show(shop);};
        const gallery=element('section','','street-shop-gallery');gallery.hidden=true;gallery.setAttribute('aria-label',shop.name+'特色商品轮播');
        const productLink=element('div','','street-shop-product'),productImage=element('img');productImage.decoding='async';productLink.append(productImage);
        const previous=element('button','‹','street-shop-carousel-previous'),next=element('button','›','street-shop-carousel-next');
        for(const [button,label] of [[previous,'上一张特色商品'],[next,'下一张特色商品']]){button.type='button';button.setAttribute('aria-label',label);}
        gallery.append(productLink,previous,next);card.append(gallery);
        const footer=element('footer','','street-shop-strip'),labels=element('div','','street-shop-tags'),facts=discoveryFacts(shop);footer.hidden=true;
        for(const [enabled,text] of [[facts.fresh,'新店'],[facts.daily,'优惠'],[facts.lottery,'抽奖'],[facts.special,'特色']])if(enabled)labels.append(element('span',text));
        if(!labels.childElementCount)labels.append(element('span',shop.isOpen?'营业中':'休息中'));
        let enterTarget,enterForm;
        function setEnterProduct(id){const url='/?shop='+shop.id+(id?'&product='+id:'');if(enterTarget?.tagName==='INPUT'){enterTarget.value=url;enterForm.action='/context/shop?returnUrl='+encodeURIComponent(url);}else if(enterTarget)enterTarget.href=url;}
        const template=find('[data-map-shop-form]');
        if(template){
            const form=template.content.querySelector('form').cloneNode(true);enterForm=form;form.querySelector('[name=shopId]').value=shop.id;enterTarget=form.querySelector('[name=returnUrl]');setEnterProduct(0);
            const enter=form.querySelector('button');enter.textContent='到店';enter.setAttribute('aria-label','到店：'+shop.name);footer.append(labels,form);
        }else{const enter=element('a','到店','workspace-button primary');enterTarget=enter;enter.href='/?shop='+shop.id;enter.setAttribute('aria-label','到店：'+shop.name);footer.append(labels,enter);}
        const collapse=element('button','×','street-shop-collapse');collapse.type='button';collapse.title='收起店铺展示';collapse.setAttribute('aria-label','收起'+shop.name+'展示并关闭地图名片');collapse.onclick=collapseDirectoryShop;
        collapse.hidden=true;card.append(footer,collapse);
        let active=false,index=0,frames=[],paused=window.matchMedia('(prefers-reduced-motion:reduce)').matches;
        function paintFrame(){
            if(!active)return;
            if(!frames.length){if(directoryTimerOwner===card)stopDirectoryCarousel();gallery.hidden=true;heading.hidden=false;image.hidden=false;name.hidden=true;if(!image.getAttribute('src'))image.src=`/map/shops/${shop.id}/design-public/logo`;productImage.removeAttribute('src');setEnterProduct(0);return;}
            heading.hidden=true;gallery.hidden=false;const item=frames[index];
            productImage.alt=item.name;productImage.src=`/map/shops/${shop.id}/discovery/image/${item.id}`+(item.imageKey?'/'+encodeURIComponent(item.imageKey):'');productLink.title=item.name;setEnterProduct(item.id);
            previous.hidden=next.hidden=frames.length<2;
        }
        function advance(step){if(frames.length){index=(index+step+frames.length)%frames.length;paintFrame();}}
        previous.onclick=()=>advance(-1);next.onclick=()=>advance(1);
        productImage.onerror=()=>{if(!active)return;frames.splice(index,1);index=0;paintFrame();};
        card.setDirectorySelected=selected=>{
            if(selected===active)return;active=selected;select.setAttribute('aria-pressed',String(active));select.setAttribute('aria-expanded',String(active));footer.hidden=!active;details.hidden=active;collapse.hidden=!active;
            if(!active){if(directoryTimerOwner===card)stopDirectoryCarousel();gallery.hidden=true;heading.hidden=false;image.hidden=true;image.removeAttribute('src');name.hidden=false;productImage.removeAttribute('src');return;}
            stopDirectoryCarousel();hideTip();frames=(discoveries.get(shop.id)?.featured??[]).filter(p=>p.hasImage).slice(0,6);index=0;paintFrame();
            if(frames.length>1){directoryTimerOwner=card;directoryTimer=setInterval(()=>{if(!card.isConnected||disposed||selectedDirectoryShop!==shop.id){stopDirectoryCarousel();return;}if(!paused&&!document.hidden&&!gallery.matches(':hover')&&!gallery.contains(document.activeElement))advance(1);},4500);}
        };
        return card;
    }
    function syncDirectorySelection(reveal=false){
        const directory=find('#street-map-directory');if(!directory)return;
        if(reveal)root.dispatchEvent(new CustomEvent('street-map-reveal-directory'));
        for(const card of directory.querySelectorAll('[data-directory-shop]')){
            const selected=Number(card.dataset.directoryShop)===selectedDirectoryShop;
            card.classList.toggle('is-selected',selected);
            card.setDirectorySelected?.(selected);
            if(selected)card.setAttribute('aria-current','true');else card.removeAttribute('aria-current');
            if(selected&&reveal){
                const category=card.closest('.street-map-category');if(category)category.open=true;
                requestAnimationFrame(()=>{
                    if(!card.isConnected||Number(card.dataset.directoryShop)!==selectedDirectoryShop||!window.matchMedia('(min-width:801px)').matches)return;
                    const bounds=directory.getBoundingClientRect(),item=card.getBoundingClientRect();
                    if(item.top<bounds.top+12||item.bottom>bounds.bottom-12)directory.scrollTo({top:directory.scrollTop+item.top-bounds.top-12,behavior:'auto'});
                });
            }
        }
    }
    const recentShop=shop=>Number.isFinite(Date.parse(shop.openedOnUtc))&&Date.parse(shop.openedOnUtc)<=Date.now()&&Date.parse(shop.openedOnUtc)>=Date.now()-30*86400000;
    function discoveryFacts(shop) {
        const items=discoveries.get(shop.id)?.items??[];
        return {fresh:recentShop(shop),daily:items.filter(p=>p.dailyDeal).length,lottery:items.filter(p=>p.lottery).length,special:items.filter(p=>p.newOrSpecial).length};
    }
    function renderDiscovery() {
        stopDirectoryCarousel();hideIntroduction();
        for(const tip of document.querySelectorAll('.street-shop-introduction'))tip.remove();
        const container=find('[data-map-discovery-shops]');container.replaceChildren();let count=0;
        const searching=Boolean(find('[data-map-shop-keyword]').value.trim()),categories=new Map();
        find('[data-map-results-title]').textContent=searching?'搜索结果':'附近店铺 · 按类别';
        for(const shop of shops){
            const facts=discoveryFacts(shop);
            if(scene==='new-shops'&&!facts.fresh||scene==='daily'&&!facts.daily||scene==='lottery'&&!facts.lottery||scene==='special'&&!facts.special)continue;
            count++;
            const card=directoryCard(shop);
            if(searching)container.append(card);
            else{
                const category=shop.categoryName?.trim()||'其他店铺';
                if(!categories.has(category)){
                    const section=element('details','','street-map-category');section.open=true;
                    const heading=element('summary',category);const body=element('div','','street-map-category-shops');
                    section.append(heading,body);container.append(section);categories.set(category,{heading,body,count:0});
                }
                const group=categories.get(category);group.body.append(card);group.count++;group.heading.textContent=`${category} · ${group.count}家`;
            }
        }
        find('[data-map-discovery-status]').textContent=shops.length?count?`当前已加载店铺中有 ${count} 家可看看，点开卡片查看具体内容。`:discoveryRequests.size?'正在查找附近店铺的对应内容…':'当前已加载店铺暂没有符合此项的内容，可扩大范围或查看全部附近店铺。':'当前范围未找到对应店铺，可扩大范围、换个地点或更换关键词。';
        if(searchLimited)find('[data-map-discovery-status]').textContent+=' 结果仅包括当前可核验的附近店铺，可刷新或缩小范围继续查找。';
        if(searching)find('[data-map-discovery-status]').textContent=`找到 ${count} 家匹配店铺，按距离从上往下排列。`+(searchLimited?' 部分店铺暂不可核验，可刷新重试。':'');
        syncDirectorySelection();
        const moreDiscovery=find('[data-map-discovery-more]');moreDiscovery.hidden=mode!=='discover'||shops.length>=total;moreDiscovery.disabled=more.disabled;
    }
    async function loadDiscoveries(current,signal){
        const queue=shops.filter(shop=>!discoveries.has(shop.id)&&!discoveryRequests.has(shop.id));
        if(queue.length&&scene!=='all')find('[data-map-discovery-status]').textContent='正在核对附近店铺的商品与活动…';
        await Promise.all(Array.from({length:Math.min(3,queue.length)},async()=>{
            while(queue.length&&!disposed&&current===sequence&&!signal.aborted){
                const shop=queue.shift(),request={};discoveryRequests.set(shop.id,request);
                try{
                    const reply=await fetch(`/map/shops/${shop.id}/discovery`,{cache:'no-store',signal});
                    if(!reply.ok)continue;const data=await reply.json();
                    if(!disposed&&current===sequence&&!signal.aborted&&Array.isArray(data.items))discoveries.set(shop.id,data);
                }catch{/* Discovery failures do not hide the shop. */}
                finally{if(discoveryRequests.get(shop.id)===request)discoveryRequests.delete(shop.id);}
            }
        }));
        if(!disposed&&current===sequence&&!signal.aborted)renderDiscovery();
    }
    function chooseMode(value){
        popup?.close();
        mode=value;
        root.dataset.mode=mode;
        find('[data-map-scenes]').hidden=mode!=='discover';find('[data-map-shop-search-form]').hidden=mode==='services';
        find('[data-map-discovery-section]').hidden=mode!=='discover';find('[data-map-shop-section]').hidden=mode!=='shops';find('[data-map-office-section]').hidden=mode!=='services';
        find('[data-map-results-title]').textContent=mode==='services'?'附近小区服务':mode==='shops'?'附近店铺':'附近的新鲜事';
        render();renderOffices();
    }
    let center = [Number(root.dataset.lng), Number(root.dataset.lat)];
    function element(tag, text, className) {
        const node = document.createElement(tag); if (text) node.textContent = text; if (className) node.className = className; return node;
    }
    function message(shop) { return shop.isOpen ? '营业中' : shop.businessHoursMessage || '本店休息中，仍可下单，营业后处理。'; }
    function privateContact(path) {
        const contact=element('a','私信留言 · 平台推荐','workspace-button primary service-card-message');contact.href=path;
        return contact;
    }
    function officeDetail(office, className) {
        const card = element('article', '', className);
        card.append(element('h2', office.districtName + ' · 团长服务点'), element('p', '小区团长：' + office.captainName),
            element('p', office.address || '服务地址尚未填写'), element('p', office.distanceMeters + ' 米'));
        if (office.hours) card.append(element('p', '办公时间：' + office.hours));
        if (office.contact) card.append(element('p', '服务联系方式：' + office.contact));
        card.append(privateContact('/messages/contact/community/'+office.id));
        const page=element('a','查看小区服务详情','service-card-detail');page.href='/community/'+office.id;card.append(page);
        return card;
    }
    function showOffice(office) {
        if (!map) return;
        openCard(officeDetail(office, 'street-map-popup'), [office.longitude, office.latitude]);
        find('#street-map-canvas').scrollIntoView({block: 'nearest', behavior: 'auto'});
    }
    function openCard(content, position) {
        activeShopCard=content;clearTimeout(cardThemeTimer);
        const shell = element('section', '', 'street-map-floating-card');
        shell.setAttribute('role', 'region');
        shell.setAttribute('aria-label', '地图服务卡片');
        const close = element('button', '×', 'street-map-card-close');
        close.type = 'button'; close.setAttribute('aria-label', '关闭卡片');
        close.onclick = () => popup.close();
        shell.onkeydown = event => { if (event.key === 'Escape') { event.stopPropagation(); popup.close(); } };
        shell.append(close, content);
        Object.defineProperty(content,'cardShell',{value:shell});
        popup.setContent(shell); popup.open(map, position);
        centerCard(shell,position);
    }
    function centerCard(shell,position){
        // Center the visible card, rather than putting the pin at the map center.
        // Project before moving so there is only one map movement and no intermediate query.
        const point = map.lngLatToContainer(position);
        const target = map.containerToLngLat(new AMap.Pixel(point.getX(), point.getY() - 96 - shell.offsetHeight / 2));
        clearTimeout(idleTimer); viewRevision++;
        map.setCenter(target, true);
    }
    function renderOffices() {
        if (map) { map.remove(officePins); officePins = []; }
        const container = find('[data-map-offices]'); container.replaceChildren();
        for (const office of offices) {
            const card = officeDetail(office, 'street-map-office');
            if (map) {
                const button = element('button', '查看团长服务点', 'workspace-button'); button.type = 'button'; button.onclick = () => showOffice(office); card.append(button);
                const pin = element('div', '', 'street-map-captain-pin');
                pin.setAttribute('role', 'img'); pin.setAttribute('aria-label', office.districtName + ' · 小区团长服务点');
                const icon = element('img'); icon.src = '/icons/map-pin-captain.svg'; icon.alt = ''; icon.width = 48; icon.height = 54;
                pin.append(icon, element('span', '团长服务点'));
                const marker = new AMap.Marker({map, position: [office.longitude, office.latitude], content: pin, anchor: 'bottom-center', title: office.districtName + ' · 团长服务点'});
                marker.on('click', () => showOffice(office)); officePins.push(marker);
            }
            container.append(card);
        }
    }
    async function queryOffices(current, point, signal) {
        offices = []; renderOffices();
        const label = find('[data-map-office-status]'); label.textContent = '正在读取附近团长服务点…';
        try {
            const parameters = new URLSearchParams({lat: String(point[1]), lng: String(point[0]), radiusMeters});
            const reply = await fetch('/map/community-offices?' + parameters, {cache: 'no-store', signal});
            if (!reply.ok) throw new Error();
            const page = await reply.json();
            if (disposed || current !== sequence || signal.aborted) return;
            if (!Array.isArray(page.items)) throw new Error();
            offices = page.items.filter(office => typeof office.id === 'string' && /^[0-9a-f-]{36}$/i.test(office.id)
                && Number.isFinite(office.latitude) && Math.abs(office.latitude) <= 90 && Number.isFinite(office.longitude) && Math.abs(office.longitude) <= 180);
            renderOffices();
            label.textContent = offices.length ? `当前范围显示 ${offices.length} 个团长服务点。` : '当前范围暂无已配置位置的团长服务点。';
        } catch {
            if (!disposed && current === sequence && !signal.aborted) label.textContent = '团长服务点暂时无法读取，可稍后刷新；店铺浏览不受影响。';
        }
    }
    function promotion(shop) {
        const value = promotions.get(shop.id);
        return value && Date.parse(value.endsAt) > Date.now() ? value : null;
    }
    function brandPin(shop) {
        const pin = element('div', '', 'street-map-pin' + (shop.isOpen ? ' is-open' : ' is-resting'));
        pin.setAttribute('role', 'img'); pin.setAttribute('aria-label', shop.name + ' · ' + (shop.isOpen ? '营业中' : '休息中') + (promotion(shop) ? ' · 有促销活动' : ''));
        const logo = element('img'); logo.src = '/icons/map-pin-brand.svg'; logo.alt = ''; logo.width = 46; logo.height = 60;
        pin.append(logo);
        if(!shop.isOpen)pin.append(element('span','☾ 休息中','street-map-pin-state'));
        if (promotion(shop)) pin.append(element('span', '促', 'street-map-pin-promotion'));
        return pin;
    }
    async function loadPromotions(current, signal) {
        // Three workers keep a large visible directory from opening every shop database at once.
        const queue = shops.filter(shop => !promotions.has(shop.id) && !promotionRequests.has(shop.id));
        await Promise.all(Array.from({length: Math.min(3, queue.length)}, async () => {
            while (queue.length && !disposed && current === sequence && !signal.aborted) {
                const shop = queue.shift(), request = {};
                promotionRequests.set(shop.id, request);
                try {
                    const reply = await fetch(`/map/shops/${shop.id}/promotion`, {cache: 'no-store', signal});
                    let value = null;
                    if (reply.status !== 204) {
                        if (!reply.ok) continue;
                        value = await reply.json();
                        if (!value || !Number.isInteger(value.productId) || value.productId <= 0 || !Number.isFinite(Date.parse(value.endsAt))) continue;
                    }
                    if (!disposed && current === sequence && !signal.aborted) promotions.set(shop.id, value);
                } catch { /* Promotion failures must not hide the shop or its business status. */ }
                finally { if (promotionRequests.get(shop.id) === request) promotionRequests.delete(shop.id); }
            }
        }));
        if (!disposed && current === sequence && !signal.aborted) render();
    }
    function selectionForm(shop) {
        const template = find('[data-map-shop-form]'); if (!template) return null;
        const fragment = template.content.cloneNode(true); fragment.querySelector('[name=shopId]').value = String(shop.id); return fragment;
    }
    function detail(shop, className) {
        const card = element('article', '', className);
        card.dataset.directoryShop=String(shop.id);
        const heading=element('header','','service-card-compact-heading');
        const icon=element('img');icon.src='/icons/map-pin-brand.svg';icon.alt='';icon.width=28;icon.height=38;
        heading.append(icon,element('h2',shop.name));
        card.append(heading,element('p', shop.categoryName + ' · ' + shop.distanceMeters + ' 米','service-card-eyebrow'),
            element('p', shop.address), element('p', message(shop),shop.isOpen?'service-card-open-note':'service-card-rest-note'));
        if (shop.rating != null) card.append(element('p', '评分 ' + shop.rating));
        if(Array.isArray(shop.matchingProducts)&&shop.matchingProducts.length)card.append(element('p','本店有：'+shop.matchingProducts.join('、')));
        if (promotion(shop)) card.append(element('p', '有促销活动，可打开店铺卡片查看。'));
        return card;
    }
    let activeShopCard, cardThemeTimer;
    function show(shop) {
        if (!map) {selectedDirectoryShop=shop.id;syncDirectorySelection(true);return;}
        clearTimeout(cardThemeTimer);
        const content = element('article', '', 'shop-card-four-rows shop-card-logo');activeShopCard=content;
        content.setAttribute('aria-label',shop.name+'店铺名片');
        const backdrop=element('a','','shop-card-logo-backdrop');backdrop.href='/shops/'+shop.id;
        backdrop.title='查看'+shop.name+'店铺';backdrop.setAttribute('aria-label',backdrop.title);
        const icon=element('img');icon.alt=shop.name+' Logo';icon.decoding='async';
        const fallback=element('span',shop.name,'shop-card-logo-fallback');
        icon.onload=()=>{content.classList.add('has-shop-logo');centerCard(content.cardShell,[shop.longitude,shop.latitude]);};
        icon.onerror=()=>{icon.onerror=null;content.classList.remove('has-shop-logo');icon.removeAttribute('src');};
        backdrop.append(icon,fallback);
        const state=element('small',shop.isOpen?'营业中':'休息中','shop-card-logo-state');state.title=message(shop);
        const contacts=element('nav','','street-map-contact-icons');contacts.setAttribute('aria-label','联系店铺');
        function contactIcon(kind,label){
            const button=element('a','','street-map-contact-icon');button.title=label;button.setAttribute('aria-label',label);
            const image=element('img');image.src='/icons/contact-'+kind+'.svg';image.alt='';image.width=20;image.height=20;button.append(image);return button;
        }
        function unavailableContact(kind,label,reason){
            const item=element('span','','street-map-contact-icon is-unavailable');
            item.title=label+'：'+reason;item.setAttribute('role','link');item.setAttribute('aria-disabled','true');item.setAttribute('aria-label',item.title);item.setAttribute('tabindex','0');
            const image=element('img');image.src='/icons/contact-'+kind+'.svg';image.alt='';image.width=20;image.height=20;
            item.append(image);return item;
        }
        const contact=contactIcon('message','站内私信联系店主');contact.href='/messages/contact/shop/'+shop.id;
        contacts.append(unavailableContact('wechat','微信','公开联系方式尚未核验'),unavailableContact('phone','电话','公开联系方式尚未核验'),contact);
        const nav=element('div','','shop-card-nav');nav.append(element('span',shop.isOpen?'导航到店 · '+shop.distanceMeters+'米':'休息可下单，营业后处理'));
        const navigate=element('a','导航 ↗');navigate.href='https://uri.amap.com/navigation?to='+shop.longitude+','+shop.latitude+','+encodeURIComponent(shop.name)+'&mode=walk&coordinate=gaode&callnative=0';navigate.target='_blank';navigate.rel='noopener noreferrer';nav.append(navigate);
        content.append(backdrop,state,contacts,nav);
        icon.src='/map/shops/'+shop.id+'/design-public/logo';
        // Use only public backend fields. Optional contact details never come from the owner account.
        async function refreshCard(){try{
            const reply=await fetch('/map/shops/'+shop.id+'/card',{cache:'no-store'});const card=reply.ok?await reply.json():null;
            if(!card||disposed||activeShopCard!==content||!popup.getIsOpen())return;
            if(card.logoDesignId)icon.src='/map/shops/'+shop.id+'/design-public/logo?v='+encodeURIComponent(card.logoDesignId);
            contacts.replaceChildren();
            if(typeof card.weChatId==='string'&&card.weChatId.trim()){
                const wechat=element('details','','street-map-wechat');const summary=element('summary');summary.title='微信联系';summary.setAttribute('aria-label','查看店铺微信');
                const image=element('img');image.src='/icons/contact-wechat.svg';image.alt='';image.width=20;image.height=20;summary.append(image);
                wechat.append(summary,element('span','微信号：'+card.weChatId));contacts.append(wechat);
            }else contacts.append(unavailableContact('wechat','微信','店铺未配置或未公开微信'));
            if(typeof card.phone==='string'&&/\d/.test(card.phone)&&/^[+\d\s().-]+$/.test(card.phone)){
                const phone=contactIcon('phone','电话联系店主');phone.href='tel:'+card.phone.replace(/[^+\d]/g,'');contacts.append(phone);
            }else contacts.append(unavailableContact('phone','电话','店铺未配置有效号码或未公开电话'));
            contacts.append(contact);
            centerCard(content.cardShell,[shop.longitude,shop.latitude]);
            const ends=Date.parse(card.themeRefreshAt);if(Number.isFinite(ends)&&ends>Date.now())cardThemeTimer=setTimeout(()=>{if(!disposed&&activeShopCard===content&&popup.getIsOpen())show(shop);},Math.min(2147483647,ends-Date.now()+100));
        }catch{/* A temporary metadata failure leaves the shop and private messaging usable. */}}
        openCard(content, [shop.longitude, shop.latitude]);
        selectedDirectoryShop=shop.id;
        syncDirectorySelection(true);
        refreshCard();
        find('#street-map-canvas').scrollIntoView({ block: 'nearest', behavior: 'auto' });
    }
    function render() {
        clearTimeout(promotionExpiryTimer);
        if (map) { map.remove(pins); pins = []; }
        list.replaceChildren();
        for (const shop of shops) {
            const card = detail(shop, 'street-map-shop' + (shop.isOpen ? ' is-open' : ' is-resting'));
            const actions = element('div', '', 'street-map-shop-actions');
            if (map) { const locate = element('button', '打开店铺卡片', 'workspace-button'); locate.type = 'button'; locate.onclick = () => show(shop); actions.append(locate); }
            card.append(actions); list.append(card);
            if (map) {
                const pin = new AMap.Marker({ position: [shop.longitude, shop.latitude], title: shop.name + ' · ' + (shop.isOpen ? '营业中' : '休息中'),
                    content: brandPin(shop), anchor: 'bottom-center', map:mode==='services'?null:map });
                pin.on('click', () => show(shop)); pins.push(pin);
            }
        }
        status.textContent = shops.length ? `当前范围共 ${total} 家店铺，已显示 ${shops.length} 家。` : '当前范围暂无店铺，可以扩大范围、搜索地点或移动地图。';
        if(searchLimited)status.textContent+=' 结果仅包括当前可核验的附近店铺，可刷新或缩小范围继续查找。';
        more.hidden = shops.length >= total;
        renderDiscovery();
        const expiry = shops.map(shop => promotion(shop)).filter(Boolean).map(offer => Date.parse(offer.endsAt));
        if (expiry.length) promotionExpiryTimer = setTimeout(() => { if (!disposed) { popup?.close(); render(); } }, Math.min(2147483647, Math.max(1, Math.min(...expiry) - Date.now())));
    }
    async function query(append = false) {
        popup?.close();
        clearTimeout(idleTimer); pending?.abort(); promotionRequests.clear(); discoveryRequests.clear();pending = new AbortController();
        const controller = pending, current = ++sequence, point = center.slice();
        queryOffices(current, point, controller.signal);
        if (!append) { shops = []; total = 0; render(); }
        status.textContent = '正在读取当前区域店铺…'; more.disabled = true;
        find('[data-map-discovery-status]').textContent='正在查找附近能满足需求的店铺…';
        const parameters = new URLSearchParams({lat: String(point[1]), lng: String(point[0]), radiusMeters, sort: sortOrder, skip: String(append ? shops.length : 0),q:find('[data-map-shop-keyword]').value.trim(),openOnly:'false'});
        try {
            const response = await fetch('/map/shops?' + parameters, {cache: 'no-store', signal: controller.signal});
            if (!response.ok) throw new Error(response.status === 429 ? '查询较频繁，请稍后再试。' : '暂时无法读取附近店铺，请点击刷新重试。');
            const page = await response.json(); if (current !== sequence) return;
            if (!Array.isArray(page.items)) throw new Error('店铺数据暂不可用，请重试。');
            const valid = page.items.filter(shop => Number.isInteger(shop.id) && shop.id > 0 && Number.isFinite(shop.latitude) && Math.abs(shop.latitude) <= 90 && Number.isFinite(shop.longitude) && Math.abs(shop.longitude) <= 180);
            shops = Array.from(new Map((append ? shops.concat(valid) : valid).map(shop => [shop.id, shop])).values());
            total = Math.max(shops.length, Number(page.total) || 0);searchLimited=page.searchLimited===true; render();
            await Promise.all([loadPromotions(current, controller.signal),loadDiscoveries(current,controller.signal)]);
        } catch (error) { if (!controller.signal.aborted && current === sequence){status.textContent = error.message;find('[data-map-discovery-status]').textContent=error.message;} }
        finally { if (current === sequence) {more.disabled = false;find('[data-map-discovery-more]').disabled=false;} }
    }
    function plugin(name) { return new Promise((resolve, reject) => { const timer = setTimeout(() => reject(new Error('地图服务响应超时，请重试。')), 12000); AMap.plugin(name, () => { clearTimeout(timer); resolve(); }); }); }
    function sdk(settings) {
        return new Promise((resolve, reject) => {
            const script = document.createElement('script'); const timer = setTimeout(() => reject(new Error('地图加载超时。')), 15000);
            if (settings.securityJsCode) window._AMapSecurityConfig = {securityJsCode: settings.securityJsCode};
            script.src = 'https://webapi.amap.com/maps?v=2.0&key=' + encodeURIComponent(settings.key);
            script.onload = () => { clearTimeout(timer); resolve(); }; script.onerror = () => { clearTimeout(timer); reject(new Error('地图加载失败。')); };
            document.head.append(script);
        });
    }
    more.onclick = () => query(true);
    find('[data-map-refresh]').onclick = () => { promotions.clear();discoveries.clear();introductions.clear(); query(); };
    find('[data-map-discovery-more]').onclick=()=>query(true);
    const sceneNames=['new-shops','daily','lottery','special'];
    function updateScenes(){for(const name of sceneNames)find(`[data-map-scene="${name}"]`).setAttribute('aria-pressed',String(name===scene));}
    find('[data-map-shop-search-form]').onsubmit=event=>{event.preventDefault();scene='all';updateScenes();query();};
    for(const kind of sceneNames)find(`[data-map-scene="${kind}"]`).onclick=()=>{
        scene=scene===kind?'all':kind;updateScenes();renderDiscovery();
    };
    async function locateCurrent(automatic = false) {
        const button = find('[data-map-locate-shortcut]'), locationStatus = find('[data-map-location-status]');
        if (!map || button.disabled || disposed) return;
        const revision = automatic ? viewRevision : ++viewRevision;
        button.disabled = true; button.title = '正在定位…';
        find('[data-map-locate-shortcut]').disabled=true;
        locationStatus.textContent = '正在获取位置，请在浏览器中选择是否允许定位。';
        const finish = () => { button.disabled = false; button.title = '重新定位当前位置'; };
        try {
            await plugin('AMap.Geolocation');
            if (disposed) return;
            new AMap.Geolocation({enableHighAccuracy: true, timeout: 10000, convert: true, showButton: false, showMarker: false, panToLocation: false}).getCurrentPosition(async (resultStatus, result) => {
                if (disposed) return;
                if (resultStatus !== 'complete' || !result.position) {
                    finish();
                    locationStatus.textContent = '未能获取当前位置。当前显示参考区域，可点击“当前位置”重试，或搜索地点、拖动地图。';
                    if (automatic && revision === viewRevision) query();
                    return;
                }
                const point = [result.position.getLng(), result.position.getLat()];
                if (!Number.isFinite(point[0]) || !Number.isFinite(point[1]) || Math.abs(point[0]) > 180 || Math.abs(point[1]) > 90) {
                    finish();
                    locationStatus.textContent = '定位结果无效。当前显示参考区域，可重试定位或搜索地点。';
                    if (automatic && revision === viewRevision) query();
                    return;
                }
                currentPin?.setMap(null);
                currentPin = new AMap.Marker({map, position: point, title: '当前位置', content: '<div class="street-map-current" role="img" aria-label="当前位置"></div>', anchor: 'center', zIndex: 200});
                currentPin.setLabel({content: '当前位置', direction: 'top', offset: new AMap.Pixel(0, -12)});
                locationStatus.textContent = '正在查找最近的平台小区…';
                let community=null,communityError=false;
                try{
                    const reply=await fetch(`/map/nearest-community?lat=${point[1]}&lng=${point[0]}`,{cache:'no-store',signal:AbortSignal.timeout(10000)});
                    if(reply.status!==204){
                        if(!reply.ok)throw Error('community');
                        const found=await reply.json();
                        if(typeof found.name!=='string'||!Number.isFinite(found.latitude)||!Number.isFinite(found.longitude)||Math.abs(found.latitude)>90||Math.abs(found.longitude)>180)throw Error('community');
                        community=found;
                    }
                }catch{communityError=true;}
                if(disposed)return;
                finish();
                locationStatus.textContent=community?`已定位到平台小区：${community.name}`:communityError?'平台小区暂不可用，已显示当前位置。':'暂未找到配置中心点的平台小区，已显示当前位置。';
                // A late location response must not pull the map away from a place the customer is exploring.
                if (revision === viewRevision) { root.dispatchEvent(new CustomEvent('street-map-current-location',{detail:{longitude:point[0],latitude:point[1],community,communityError}}));center = community?[community.longitude,community.latitude]:point; map.setZoomAndCenter(15, center); query(); }
            });
        } catch (error) {
            if (!disposed) {
                finish(); locationStatus.textContent = '定位暂不可用。当前显示参考区域，可重试定位或搜索地点。';
                if (automatic && revision === viewRevision) query();
            }
        }
    }
    find('[data-map-locate-shortcut]').onclick = () => locateCurrent();
    window.addEventListener('street-community-selected',event=>{
        const item=event.detail;
        if(disposed||!map||!item?.id||!Number.isFinite(item.latitude)||!Number.isFinite(item.longitude)||Math.abs(item.latitude)>90||Math.abs(item.longitude)>180)return;
        viewRevision++;pending?.abort();collapseDirectoryShop();center=[item.longitude,item.latitude];
        communityPicker.dataset.latitude=String(item.latitude);communityPicker.dataset.longitude=String(item.longitude);
        map.setZoomAndCenter(15,center);query();
    });
    window.addEventListener('pagehide', () => { disposed = true;stopDirectoryCarousel();hideIntroduction();document.querySelectorAll('.street-shop-introduction').forEach(t=>t.remove()); pending?.abort(); clearTimeout(idleTimer); clearTimeout(promotionExpiryTimer); clearInterval(refreshTimer); map?.destroy(); }, {once: true});
    // BFCache restores the old DOM without DOMContentLoaded; rebuild the canvas and live account header.
    window.addEventListener('pageshow', event => { if (event.persisted) window.location.reload(); });
    try {
        const response = await fetch('/map/config', {cache: 'no-store'}); if (!response.ok) throw new Error('地图暂不可用。');
        const settings = await response.json(); await sdk(settings);
        if (disposed) return;
        map = new AMap.Map('street-map-canvas', {viewMode: '2D', zoom: 15, center, resizeEnable: true});
        communityPicker.dataset.latitude=String(center[1]);communityPicker.dataset.longitude=String(center[0]);
        // Marker coordinates are at the pin's bottom; keep the card above its full 88px height.
        popup = new AMap.InfoWindow({isCustom: true, anchor: 'bottom-center', offset: new AMap.Pixel(0, -96), autoMove: false, closeWhenClickMap: true}); render();
        popup.on('close',()=>{clearTimeout(cardThemeTimer);hideIntroduction();selectedDirectoryShop=0;syncDirectorySelection();});
        const completeTimer = setTimeout(() => { loading.hidden = false; loading.textContent = '底图暂未加载完成，可稍后刷新；店铺列表仍可查看。'; }, 15000);
        map.on('complete', () => { clearTimeout(completeTimer); loading.hidden = true; });
        map.on('moveend', () => { const point = map.getCenter();communityPicker.dataset.latitude=String(point.getLat());communityPicker.dataset.longitude=String(point.getLng());if (popup.getIsOpen()) return; center = [point.getLng(), point.getLat()]; clearTimeout(idleTimer); idleTimer = setTimeout(() => query(), 650); });
        map.on('dragstart', () => { viewRevision++; popup.close(); });
        find('[data-map-locate-shortcut]').disabled=false;
        chooseMode('discover');
        refreshTimer = setInterval(() => {
            if (!disposed && !document.hidden && !selectedDirectoryShop && !find('[data-map-locate-shortcut]').disabled) { promotions.clear();discoveries.clear();introductions.clear(); query(); }
        }, 60000);
        if(focusShopId>0){
            find('[data-map-location-status]').textContent='正在查看指定店铺所在区域；这不是客户当前位置，可点击“当前位置”返回附近。';
            const revision=viewRevision;await query();
            const focused=shops.find(shop=>shop.id===focusShopId);
            if(focused&&!disposed&&revision===viewRevision)show(focused);
        }else{
            status.textContent = '正在定位，随后显示当前位置附近的店铺…';
            await locateCurrent(true);
        }
    } catch {
        if (disposed) return;
        loading.textContent = '地图暂不可用，请稍后刷新。附近店铺列表仍可查看。';
        find('[data-map-location-status]').textContent = '尚未获取当前位置，列表显示参考区域的店铺。';
        // Directory browsing remains available even if the third-party map cannot load.
        query();
    }
});
