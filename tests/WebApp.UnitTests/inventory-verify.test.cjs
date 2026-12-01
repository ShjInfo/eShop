// Run: node --test tests/WebApp.UnitTests/inventory-verify.test.cjs
// Media/DOM mocks verify lifecycle and privacy; they are not a physical webcam acceptance test.
const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const base = path.resolve(__dirname, '../../src/WebApp/wwwroot');
const jsQR = require(path.join(base, 'lib/jsqr/jsQR.js'));
const source = fs.readFileSync(path.join(base, 'js/inventory-verify.js'), 'utf8');
// These matrices were produced independently by QRCoder, the shared print implementation.
const fixtures = JSON.parse(fs.readFileSync(path.join(__dirname, 'Fixtures/inventory-qr.json'), 'utf8').replace(/^\uFEFF/, ''));
function pixels(fixture, invert = false) {
    const size = fixture.rows.length * 5, data = new Uint8ClampedArray(size * size * 4);
    for (let y=0; y<size; y++) for (let x=0; x<size; x++) {
        const dark = fixture.rows[Math.floor(y/5)][Math.floor(x/5)] === '1';
        const color = dark !== invert ? 0 : 255, index = (y*size+x)*4;
        data.set([color,color,color,255], index);
    }
    return { data, width:size, height:size };
}
class Element {
    constructor() { this.events = {}; this.value = ''; this.textContent = ''; this.open = false; this.files = []; this.classList = { toggle() {} }; }
    addEventListener(name, fn) { (this.events[name] ||= []).push(fn); }
    async emit(name) { for (const fn of this.events[name] || []) await fn({ preventDefault() {} }); }
    scrollIntoView() {} focus() {} click() { this.clicked = true; }
    showModal() { this.open = true; } close() { this.open = false; }
}
const flush = async () => { await new Promise(setImmediate); await new Promise(setImmediate); };
function deferred() { let resolve, reject; const promise = new Promise((a,b) => { resolve=a; reject=b; }); return {promise,resolve,reject}; }
function setup(options = {}) {
    const selectors = ['form','result','file','dialog','video','camera-state','camera','photo','close'];
    const elements = Object.fromEntries(selectors.map(key => [key,new Element()]));
    const code = new Element(), root = new Element(), document = new Element(), window = new Element();
    root.open = true;
    root.querySelector = selector => elements[selector.replace('[data-verify-', '').replace(']', '')];
    elements.form.elements = { namedItem: () => code };
    elements.form.action = 'https://web.test/operations/print/purchases/verify';
    const frame = pixels(fixtures[1]);
    elements.video.readyState = 2; elements.video.videoWidth = frame.width; elements.video.videoHeight = frame.height;
    elements.video.play = async () => {};
    let stopped = 0, mediaCalls = 0, revoked = 0, nextTimer = 0;
    const tracks = [{stop() { stopped++; }}], timers = new Map(), calls = [];
    const media = { getTracks: () => tracks };
    const canvas = {getContext: () => ({drawImage() {}, getImageData: () => frame})};
    document.createElement = () => canvas; document.querySelector = () => root;
    window.jsQR = options.decoder || jsQR; window.isSecureContext = options.secure !== false;
    class Image { constructor() { this.naturalWidth=frame.width; this.naturalHeight=frame.height; } async decode() { if(options.decode) await options.decode(); } }
    class Fields extends Map { constructor() { super([['Code',code.value],['Token','protected'],['View','purchases'],['__RequestVerificationToken','csrf']]); } }
    vm.runInNewContext(source, {
        window, document, navigator:{mediaDevices:{getUserMedia: async constraints => { mediaCalls++; return options.media ? options.media(constraints) : media; }}},
        FormData:Fields, URLSearchParams, AbortController, Image,
        URL:{createObjectURL: () => 'blob:local-test-photo', revokeObjectURL() {revoked++;}},
        setTimeout(fn,delay) { const id=++nextTimer; timers.set(id,{fn,delay}); return id; }, clearTimeout(id) {timers.delete(id);},
        fetch:async (url,request) => {
            calls.push({url,request});
            if(options.fetch) return options.fetch(url,request);
            return {ok:true,redirected:false,headers:{get:()=>'application/json'},json:async()=>({shopName:'测试店',number:'PO-1',description:'商品 #8',code:request.body.get('Code'),notice:'仅识别核对，库存与账务未改变。'})};
        }
    });
    return {elements,root,document,window,code,calls,timers,media,tracks,stats:()=>({stopped,mediaCalls,revoked})};
}

test('vendored decoder reads purchase, product and exact batch print matrices, including inversion', () => {
    for(const fixture of fixtures) for(const inverted of [false,true]) {
        const frame = pixels(fixture,inverted);
        assert.equal(jsQR(frame.data,frame.width,frame.height,{inversionAttempts:'attemptBoth'}).data, fixture.value);
    }
});
test('photo decoding submits only a code and bound form tokens, without activating camera or uploading image', async () => {
    const s=setup(); await s.elements.photo.emit('click');
    assert.equal(s.elements.file.clicked,true);
    s.elements.file.files=[{type:'image/jpeg',size:1200,name:'private-receipt.jpg'}];
    await s.elements.file.emit('change');
    assert.equal(s.stats().mediaCalls,0); assert.equal(s.stats().revoked,1);
    assert.equal(s.calls.length,1); assert.equal(s.calls[0].request.body.get('Code'),fixtures[1].value);
    assert.deepEqual([...s.calls[0].request.body.keys()],['Code','Token','View','__RequestVerificationToken']);
    assert.match(s.elements.result.textContent,/核对通过 · 照片识读/);
});
test('camera result stops all tracks and closes preview before server verification', async () => {
    const s=setup(); await s.elements.camera.emit('click'); await flush();
    assert.equal(s.stats().mediaCalls,1); assert.equal(s.stats().stopped,1);
    assert.equal(s.elements.dialog.open,false); assert.equal(s.elements.video.srcObject,null);
    assert.match(s.elements.result.textContent,/核对通过 · 相机识读/);
});
for(const stop of ['close','escape','pagehide','hidden','collapse']) test(`camera is released on ${stop}`,async()=>{
    const s=setup({decoder:()=>null}); await s.elements.camera.emit('click');
    if(stop==='close') await s.elements.close.emit('click');
    if(stop==='escape') await s.elements.dialog.emit('cancel');
    if(stop==='pagehide') await s.window.emit('pagehide');
    if(stop==='hidden'){s.document.hidden=true; await s.document.emit('visibilitychange');}
    if(stop==='collapse'){s.root.open=false; await s.root.emit('toggle');}
    assert.equal(s.stats().stopped,1); assert.equal(s.elements.dialog.open,false);
    assert.equal(s.timers.size,0); assert.equal(s.calls.length,0);
});
test('permission granted after cancellation is immediately stopped and cannot overwrite UI',async()=>{
    const pending=deferred(), s=setup({media:()=>pending.promise});
    const opened=s.elements.camera.emit('click'); await flush();
    await s.elements.close.emit('click'); pending.resolve(s.media); await opened;
    assert.equal(s.stats().stopped,1); assert.equal(s.calls.length,0);
});
test('permission denial and insecure origins offer photos without claiming success',async()=>{
    const denied=setup({media:()=>{throw Object.assign(new Error(),{name:'NotAllowedError'});}});
    await denied.elements.camera.emit('click'); assert.match(denied.elements.result.textContent,/未获得相机授权/);
    const insecure=setup({secure:false}); await insecure.elements.camera.emit('click');
    assert.equal(insecure.stats().mediaCalls,0); assert.match(insecure.elements.result.textContent,/HTTPS/);
});
test('invalid, oversized and unreadable photos never post a verification request',async()=>{
    for(const file of [{type:'text/plain',size:1},{type:'image/png',size:13*1024*1024},{type:'image/png',size:10}]){
        const s=setup({decoder:()=>null}); s.elements.file.files=[file]; await s.elements.file.emit('change');
        assert.equal(s.calls.length,0); assert.match(s.elements.result.textContent,/请选择|未识别到二维码/);
    }
});
test('rejected or redirected responses cannot display a false successful match',async()=>{
    for(const redirected of [false,true]){
        const s=setup({fetch:async()=>({ok:false,redirected,headers:{get:()=>redirected?'text/html':'application/problem+json'},json:async()=>({detail:'账号或店铺已切换'})})});
        s.code.value=fixtures[1].value; await s.elements.form.emit('submit'); await flush();
        assert.match(s.elements.result.textContent,/核对未通过/); assert.doesNotMatch(s.elements.result.textContent,/核对通过 ·/);
    }
});
test('editing a code while response JSON is pending cancels stale result display',async()=>{
    const body=deferred(); const s=setup({fetch:async()=>({ok:true,redirected:false,headers:{get:()=>'application/json'},json:()=>body.promise})});
    s.code.value=fixtures[1].value; await s.elements.form.emit('submit'); await flush();
    s.code.value='a new code'; await s.code.emit('input');
    body.resolve({shopName:'OLD',number:'OLD',description:'OLD'}); await flush();
    assert.match(s.elements.result.textContent,/已变化/); assert.doesNotMatch(s.elements.result.textContent,/OLD/);
});
