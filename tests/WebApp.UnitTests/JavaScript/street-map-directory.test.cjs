const {test}=require('node:test');
const assert=require('node:assert/strict');
const vm=require('node:vm');
const fs=require('node:fs');
const path=require('node:path');
const source=fs.readFileSync(path.resolve(__dirname,'../../../src/WebApp/wwwroot/js/street-map-directory.js'),'utf8');
function start(saved){
    const node=()=>({events:{},attributes:{},addEventListener(k,f){this.events[k]=f;},setAttribute(k,v){this.attributes[k]=v;},setPointerCapture(){}});
    const toggle=node(),grip=node(),css={},storage={};
    const layout={getBoundingClientRect:()=>({width:1000,right:1000})};
    const root={dataset:{},style:{setProperty(k,v){css[k]=v;}},classList:{add(){},remove(){}},querySelector(s){return s==='.street-map-layout'?layout:s.includes('toggle')?toggle:grip;}};
    let boot;
    vm.runInNewContext(source,{document:{querySelector:()=>root,addEventListener(k,f){boot=f;}},window:{matchMedia:()=>({matches:true,addEventListener(){}}),dispatchEvent(){},addEventListener(){}},
        localStorage:{getItem:()=>saved,setItem(k,v){storage[k]=JSON.parse(v);}},ResizeObserver:class{observe(){}disconnect(){}},requestAnimationFrame:()=>1,cancelAnimationFrame(){},Event:class{}});
    boot();return {toggle,grip,root,css,storage};
}
test('directory collapse toggles access label and remembers display preference',()=>{
    const app=start();app.toggle.events.click();assert.equal(app.root.dataset.directoryCollapsed,'true');assert.equal(app.toggle.attributes['aria-expanded'],'false');
    app.toggle.events.click();assert.equal(app.root.dataset.directoryCollapsed,'false');assert.equal(app.toggle.attributes['aria-label'],'收起店铺栏');
    assert.equal(app.storage['eshop.street-map.directory'].collapsed,false);
});
test('directory resize supports keyboard and dragging with safe width limits',()=>{
    const app=start();const key=k=>app.grip.events.keydown({key:k,preventDefault(){}});
    key('ArrowLeft');assert.equal(app.css['--street-directory-width'],'380px');key('End');assert.equal(app.css['--street-directory-width'],'600px');
    app.grip.events.pointerdown({button:0,pointerId:1,preventDefault(){}});app.grip.events.pointermove({clientX:950});app.grip.events.pointerup();
    assert.equal(app.css['--street-directory-width'],'240px');assert.equal(app.storage['eshop.street-map.directory'].width,240);
});
test('invalid or excessive remembered width cannot hide the map',()=>{
    assert.equal(start('{bad').css['--street-directory-width'],'360px');
    assert.equal(start('{"width":99999}').css['--street-directory-width'],'600px');
});
