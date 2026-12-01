const {test} = require('node:test');
const assert = require('node:assert/strict');
const vm = require('node:vm');
const fs = require('node:fs');
const path = require('node:path');
const source = fs.readFileSync(path.resolve(__dirname, '../../../src/WebApp/wwwroot/js/street-map.js'), 'utf8');

async function start(options = {}) {
    const nodes = {}, requests = [], markers = [], positions = [], events = {}, timers = new Map();
    const node = () => ({textContent: '', disabled: false, value: '', children: [], attributes: {}, dataset: {},style:{setProperty(name,value){this[name]=value;}}, offsetHeight: 200, scrollIntoView() {},
        append(...items) { this.children.push(...items); }, replaceChildren() { this.children = []; },
        setAttribute(name, value) { this.attributes[name] = value; }, remove() { this.removed = true; }});
    const find = selector => selector === '[data-map-shop-form]' ? null : nodes[selector] ??= node();
    find('[data-map-locate-shortcut]').disabled = true;
    const map = {on(name, action) { events[name] = action; }, remove() {}, setZoomAndCenter(zoom, point) { positions.push(point); },
        lngLatToContainer() { return {getX: () => 400, getY: () => 300}; },
        containerToLngLat(point) { return point; }, setCenter(point) { positions.push(point); events.moveend(); }, destroy() {}};
    const geo = [];
    const popup = {close() { this.closed = true; }, getIsOpen() { return this.closed === false; }, setContent(content) { this.content = content; }, open(map, position) { this.closed = false; this.position = position; }};
    let boot, nextTimer = 0;
    const context = {
        URLSearchParams, AbortController, AbortSignal, console,
        CustomEvent: class {constructor(type, options) {this.type=type;this.detail=options.detail;}},
        setInterval(fn) { events.refresh = fn; return 99; }, clearInterval() {},
        setTimeout(fn) { const id = ++nextTimer; timers.set(id, fn); return id; }, clearTimeout(id) { timers.delete(id); },
        document: {
            addEventListener(name, action) { if (name === 'DOMContentLoaded') boot = action; },
            querySelector() { return {dataset: {lat: '30.24', lng: '120.17',focusShop:String(options.focusShop??0)}, querySelector: find,dispatchEvent(event){events[event.type]=event.detail;}}; },
            createElement: node, head: {append(script) { script.onload(); }}
        },
        window: {addEventListener(name, action) { events[name] = action; }},
        fetch: async url => {
            requests.push(url);
            if(url.startsWith('/map/nearest-community?'))return {ok:true,status:options.community?200:204,json:async()=>options.community};
            if(url==='/map/templates')return {ok:true,json:async()=>options.templates??[{id:'winter',accent:'#34668c',background:'#edf5fc',motif:'❄'}]};
            if(/\/card$/.test(url))return {ok:true,json:async()=>options.card??{introduction:'本店简介',templateId:'winter',phone:'12345678',weChatId:'shop-demo'}};
            if (url.startsWith('/map/community-offices?')) return {ok: true, json: async () => ({total: options.offices?.length ?? 0, items: options.offices ?? []})};
            if (/\/discovery$/.test(url)) return {ok:true,json:async()=>options.discovery??{items:[],currencyCode:'CNY'}};
            if (/\/promotion$/.test(url)) return {ok: !options.promotionFailure, status: options.promotion ? 200 : 204, json: async () => options.promotion};
            return {ok: true, json: async () => url === '/map/config' ? {key: 'synthetic-test-key'} : {total: options.items?.length ?? 0, items: options.items ?? []}};
        },
        AMap: {
            Map: function () { return map; },
            InfoWindow: function (input) { popup.options = input; return popup; },
            Marker: function (input) { this.input = input; this.events = {}; this.setLabel = label => this.label = label; this.setMap = value => this.map = value; this.on = (name, action) => this.events[name] = action; markers.push(this); },
            Pixel: function (x, y) { this.x = x; this.y = y; }, plugin(name, done) { done(); },
            Geolocation: function () { this.getCurrentPosition = callback => geo.push(callback); }
        }
    };
    vm.runInNewContext(source, context); await boot();
    const settle = () => new Promise(resolve => setImmediate(resolve));
    const succeed = (index = 0, lat = 36.85, lng = 121.74) => geo[index]('complete', {position: {getLng: () => lng, getLat: () => lat}});
    return {find, requests, markers, positions, geo, events, popup, settle, succeed};
}

test('entry locates automatically and queries the customer position instead of the reference city', async () => {
    const app = await start();
    assert.equal(app.geo.length, 1);
    assert.equal(app.requests.filter(url => url.startsWith('/map/shops')).length, 0);
    app.succeed(); await app.settle();
    const query = new URL(app.requests.find(url => url.startsWith('/map/shops')), 'https://test.invalid');
    assert.equal(query.searchParams.get('lat'), '36.85'); assert.equal(query.searchParams.get('lng'), '121.74');
    assert.equal(app.markers[0].label.content, '当前位置');
    assert.equal(app.find('[data-map-locate-shortcut]').disabled, false);
});
test('permission failure explains the reference region and permits a manual retry', async () => {
    const app = await start(); app.geo[0]('error', {}); await app.settle();
    assert.match(app.find('[data-map-location-status]').textContent, /参考区域/);
    assert.equal(app.requests.filter(url => url.startsWith('/map/shops')).length, 1);
    await app.find('[data-map-locate-shortcut]').onclick(); assert.equal(app.geo.length, 2);
    app.succeed(1); await app.settle(); assert.equal(app.positions.length, 1);
});
test('a late automatic location adds its marker without overriding customer map movement', async () => {
    const app = await start(); app.events.dragstart(); app.succeed(); await app.settle();
    assert.equal(app.markers.length, 1); assert.equal(app.positions.length, 0);
});
test('leaving the page suppresses late position results and map queries', async () => {
    const app = await start(); app.events.pagehide(); app.succeed(); await app.settle();
    assert.equal(app.markers.length, 0); assert.equal(app.positions.length, 0);
    assert.equal(app.requests.filter(url => url.startsWith('/map/shops')).length, 0);
});
test('invalid location is rejected and reference browsing remains usable', async () => {
    const app = await start(); app.succeed(0, NaN, 121); await app.settle();
    assert.equal(app.markers.length, 0); assert.equal(app.positions.length, 0);
    assert.match(app.find('[data-map-location-status]').textContent, /定位结果无效/);
    assert.equal(app.requests.filter(url => url.startsWith('/map/shops')).length, 1);
});

const store = {id: 10, name: '<script>店铺名</script>', categoryName: '便利店', address: '示例街',
    longitude: 121.74, latitude: 36.85, distanceMeters: 10, isOpen: true};
test('directory groups map shops by category and search displays matches top to bottom',async()=>{
    const app=await start({items:[store,{...store,id:11,name:'新饭店',categoryName:'餐饮'}]});await app.succeed();await app.settle();
    const groups=app.find('[data-map-discovery-shops]').children;
    assert.equal(groups.length,2);assert.equal(groups[0].children[0].textContent,'便利店 · 1家');assert.equal(groups[1].children[0].textContent,'餐饮 · 1家');
    app.find('[data-map-shop-keyword]').value='店';app.find('[data-map-shop-search-form]').onsubmit({preventDefault(){}});await app.settle();
    assert.equal(app.find('[data-map-results-title]').textContent,'搜索结果');
    const results=app.find('[data-map-discovery-shops]').children;assert.equal(results.length,2);assert.match(results[0].className,/street-map-shop/);assert.match(results[1].className,/street-map-shop/);
});
test('missing public contacts remain visible but disabled while private messaging stays usable',async()=>{
    const app=await start({items:[store],card:{templateId:'winter',weChatId:null,phone:'invalid-number'}});
    app.succeed();await app.settle();await app.settle();
    app.markers.filter(m=>m.input.title?.includes('营业中')).at(-1).events.click();await app.settle();await app.settle();
    const contacts=app.popup.content.children[1].children[2].children;assert.equal(contacts.length,3);
    for(const item of contacts.slice(0,2)){assert.equal(item.attributes['aria-disabled'],'true');assert.equal(item.href,undefined);assert.equal(item.onclick,undefined);}
    assert.match(contacts[0].title,/微信/);assert.match(contacts[1].title,/电话/);
    assert.equal(contacts[2].href,'/messages/contact/shop/10');
});
test('explicit shop link queries the requested shop area and opens its pin without relocating to customer',async()=>{
    const app=await start({items:[store],focusShop:10});await app.settle();
    assert.equal(app.geo.length,0);assert.equal(app.popup.closed,false);
    assert.deepEqual(Array.from(app.popup.position),[store.longitude,store.latitude]);
    assert.match(app.find('[data-map-location-status]').textContent,/不是客户当前位置/);
});
test('image template adds decorative artwork while keeping four content rows and the shop contact target',async()=>{
    const app=await start({items:[store],templates:[{id:'art-spring',accent:'#477b39',background:'#fffdf5',motif:'',artwork:'/images/card-templates/spring.png'}],card:{templateId:'art-spring',introduction:'真实店铺简介'}});
    app.succeed();await app.settle();await app.settle();
    app.markers.filter(m=>m.input.title?.includes('营业中')).at(-1).events.click();await app.settle();await app.settle();
    const card=app.popup.content.children[1],art=card.children.find(c=>c.className==='card-template-artwork');
    assert.equal(art.src,'/images/card-templates/spring.png');assert.equal(art.attributes['aria-hidden'],'true');
    assert.equal(card.children.filter(c=>c!==art).length,4);
    assert.ok(JSON.stringify(card).includes('真实店铺简介'));
    assert.ok(card.children[2].children.some(c=>c.href==='/messages/contact/shop/10'));
});
test('floating card stays above its own shop and can be closed without entering the shop', async () => {
    const app = await start({items: [store, {...store, id: 11, longitude: 121.75}]});
    app.succeed(); await app.settle(); await app.settle();
    const pins = app.markers.filter(marker => marker.input.title?.includes('营业中'));
    pins.at(-1).events.click();
    assert.deepEqual(Array.from(app.popup.position), [121.75, 36.85]);
    assert.equal(app.popup.options.anchor, 'bottom-center');
    assert.equal(app.popup.options.offset.y, -96);
    assert.equal(app.popup.options.closeWhenClickMap, true);
    assert.equal(app.positions.at(-1).x, 400);
    assert.equal(app.positions.at(-1).y, 104); // 300 - 96px pin clearance - half the 200px card.
    assert.equal(app.popup.closed, false); // Repositioning must not trigger a query that dismisses the card.
    const close = app.popup.content.children[0];
    assert.equal(close.attributes['aria-label'], '关闭卡片');
    close.onclick(); assert.equal(app.popup.closed, true);
    pins.at(-2).events.click();
    assert.deepEqual(Array.from(app.popup.position), [121.74, 36.85]);
    assert.equal(app.popup.closed, false);
    app.popup.content.onkeydown({key: 'Escape', stopPropagation() {}});
    assert.equal(app.popup.closed, true);
});
test('brand pins show open and rest in text as well as different appearances', async () => {
    const app = await start({items: [store, {...store, id: 11, isOpen: false}]}); app.succeed(); await app.settle();
    const open = app.markers.find(marker => marker.input.title?.includes('营业中'));
    const rest = app.markers.find(marker => marker.input.title?.includes('休息中'));
    assert.match(open.input.content.className, /is-open/); assert.match(rest.input.content.className, /is-resting/);
    assert.equal(open.input.content.children[0].src, '/icons/map-pin-brand.svg');
    assert.ok(open.input.content.attributes['aria-label'].includes(store.name));
});
test('active promotions keep the uniform badge and display a clickable image in the four row card', async () => {
    const offer = {productId: 7, productName: '<img onerror=bad>青茶', title: '限时优惠', hasImage: true, endsAt: new Date(Date.now() + 60000).toISOString()};
    const app = await start({items: [store], promotion: offer}); app.succeed(); await app.settle(); await app.settle();
    const pin = app.markers.at(-1).input.content;
    assert.ok(pin.children.some(child => child.textContent === '促'));
    const card = app.find('[data-map-shops]').children[0];
    assert.ok(!card.children.some(child => child.className === 'street-map-ad'));
    app.markers.at(-1).events.click();
    const businessCard = app.popup.content.children[1];
    assert.equal(businessCard.children.length,4);
    const banner=businessCard.children[1];assert.equal(banner.href,'/shops/10');
    assert.ok(banner.children.some(child=>child.src==='/map/shops/10/promotion/image/7'));
    assert.ok(!JSON.stringify(businessCard).includes(offer.productName));
    const expired = await start({items: [store], promotion: {...offer, endsAt: new Date(0).toISOString()}});
    expired.succeed(); await expired.settle(); await expired.settle();
    assert.ok(!expired.markers.at(-1).input.content.children.some(child => child.textContent === '促'));
});
test('promotion service failure leaves shop status and brand pin visible', async () => {
    const app = await start({items: [store], promotion: {productId: 7}, promotionFailure: true});
    app.succeed(); await app.settle(); await app.settle();
    assert.equal(app.find('[data-map-shops]').children.length, 1);
    assert.match(app.markers.at(-1).input.content.className, /is-open/);
    assert.ok(!app.markers.at(-1).input.content.children.some(child => child.textContent === '促'));
});
test('captain service points have a distinct shape and card without shop entry or promotion', async () => {
    const office = {id: '77777777-7777-7777-7777-777777777777', districtName: '测试小区', captainName: '团长', address: '社区服务站', hours: '9:00–17:00', contact: '服务电话', latitude: 36.85, longitude: 121.74, distanceMeters: 20};
    const app = await start({items: [store], offices: [office]}); app.succeed(); await app.settle(); await app.settle();
    const captain = app.markers.find(marker => marker.input.title?.includes('团长服务点'));
    assert.equal(captain.input.content.children[0].src, '/icons/map-pin-captain.svg');
    assert.equal(captain.input.content.className, 'street-map-captain-pin');
    assert.equal(app.find('[data-map-offices]').children.length, 1);
    captain.events.click();
    assert.ok(app.popup.content.children[1].children.some(child => child.textContent === '办公时间：9:00–17:00'));
    assert.ok(!app.popup.content.children[1].children.some(child => child.className === 'street-map-ad'));
});
test('customer intent filters lead to four rows with template, public contacts and navigation', async () => {
    const discovery={currencyCode:'CNY',items:[{id:7,name:'日用纸巾',price:12,dailyDeal:true,lottery:true,newOrSpecial:true,lotteryTerms:'购买后参与抽奖',hasImage:false}]};
    const app=await start({items:[store],discovery});app.succeed();await app.settle();await app.settle();
    app.find('[data-map-scene="daily"]').onclick();
    const cards=app.find('[data-map-discovery-shops]').children;assert.equal(cards.length,1);
    assert.ok(JSON.stringify(cards).includes('有日用优惠'));assert.ok(!JSON.stringify(cards).includes('购买后参与抽奖'));
    app.markers.filter(m=>m.input.title?.includes('营业中')).at(-1).events.click();
    await app.settle();await app.settle();
    const businessCard=app.popup.content.children[1];
    assert.ok(!JSON.stringify(businessCard).includes('购买后参与抽奖'));
    assert.ok(!JSON.stringify(businessCard).includes('日用纸巾'));
    assert.equal(businessCard.children.length,4);
    assert.equal(businessCard.dataset.template,'winter');
    assert.equal(businessCard.style['--card-accent'],'#34668c');
    const contacts=businessCard.children[2];
    assert.equal(contacts.children.length,3);
    assert.ok(contacts.children.some(child=>child.href==='tel:12345678'));
    assert.ok(contacts.children.some(child=>child.href==='/messages/contact/shop/10'));
    assert.ok(businessCard.children[3].children.some(child=>child.href?.startsWith('https://uri.amap.com/navigation?to=121.74,36.85,')));
    assert.equal(app.find('[data-map-office-section]').hidden,true);
});
test('keyword search uses distance order and includes resting shops after toolbar removal', async () => {
    const app=await start();app.succeed();await app.settle();
    app.find('[data-map-shop-keyword]').value='纸巾';
    app.find('[data-map-shop-search-form]').onsubmit({preventDefault(){}});await app.settle();
    const request=new URL(app.requests.filter(url=>url.startsWith('/map/shops?')).at(-1),'https://test.invalid');
    assert.equal(request.searchParams.get('q'),'纸巾');assert.equal(request.searchParams.get('openOnly'),'false');assert.equal(request.searchParams.get('skip'),'0');
    assert.equal(request.searchParams.get('radiusMeters'),'1000');assert.equal(request.searchParams.get('sort'),'distance');
});

test('nearest platform community centers the map while customer marker keeps the actual location',async()=>{
    const community={id:'district',name:'乳山银滩',latitude:36.84,longitude:121.73};
    const app=await start({community});await app.succeed();await app.settle();
    assert.deepEqual(Array.from(app.positions[0]),[121.73,36.84]);
    assert.deepEqual(Array.from(app.markers[0].input.position),[121.74,36.85]);
    assert.equal(app.events['street-map-current-location'].community.name,'乳山银滩');
});
