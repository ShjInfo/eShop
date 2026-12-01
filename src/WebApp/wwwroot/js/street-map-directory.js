document.addEventListener('DOMContentLoaded', () => {
    const root=document.querySelector('[data-street-map]');
    if(!root)return;
    const layout=root.querySelector('.street-map-layout'),toggle=root.querySelector('[data-map-directory-toggle]'),grip=root.querySelector('[data-map-directory-resizer]');
    if(!layout||!toggle||!grip)return;
    const desktop=window.matchMedia('(min-width:801px)');
    let width=360,collapsed=false,dragging=false,frame=0;
    try{const saved=JSON.parse(localStorage.getItem('eshop.street-map.directory')||'null');if(saved){if(Number.isFinite(saved.width))width=saved.width;collapsed=saved.collapsed===true;}}catch{}
    const maximum=()=>Math.max(240,Math.min(600,layout.getBoundingClientRect().width-336));
    const notify=()=>{if(!frame)frame=requestAnimationFrame(()=>{frame=0;window.dispatchEvent(new Event('resize'));});};
    function paint(){
        width=Math.round(Math.max(240,Math.min(maximum(),width)));
        root.style.setProperty('--street-directory-width',width+'px');root.dataset.directoryCollapsed=String(collapsed);
        toggle.textContent=collapsed?'‹':'›';toggle.setAttribute('aria-expanded',String(!collapsed));
        toggle.setAttribute('aria-label',collapsed?'展开店铺栏':'收起店铺栏');toggle.title=collapsed?'展开店铺栏':'收起店铺栏';
        grip.setAttribute('aria-valuenow',String(width));grip.setAttribute('aria-valuemax',String(maximum()));notify();
    }
    function save(){try{localStorage.setItem('eshop.street-map.directory',JSON.stringify({width,collapsed}));}catch{}}
    toggle.addEventListener('click',()=>{collapsed=!collapsed;paint();save();});
    root.addEventListener('street-map-reveal-directory',()=>{if(desktop.matches&&collapsed){collapsed=false;paint();save();}});
    grip.addEventListener('pointerdown',event=>{if(!desktop.matches||event.button!==0)return;dragging=true;grip.setPointerCapture(event.pointerId);root.classList.add('is-resizing-directory');event.preventDefault();});
    grip.addEventListener('pointermove',event=>{if(!dragging)return;width=layout.getBoundingClientRect().right-event.clientX;paint();});
    function stop(){if(!dragging)return;dragging=false;root.classList.remove('is-resizing-directory');save();}
    grip.addEventListener('pointerup',stop);grip.addEventListener('pointercancel',stop);grip.addEventListener('lostpointercapture',stop);
    grip.addEventListener('keydown',event=>{
        if(!['ArrowLeft','ArrowRight','Home','End'].includes(event.key))return;
        event.preventDefault();width=event.key==='Home'?240:event.key==='End'?maximum():width+(event.key==='ArrowLeft'?20:-20);paint();save();
    });
    desktop.addEventListener('change',()=>{stop();paint();});
    const observer=new ResizeObserver(()=>{if(desktop.matches)paint();});observer.observe(layout);
    window.addEventListener('pagehide',()=>{observer.disconnect();if(frame)cancelAnimationFrame(frame);},{once:true});
    paint();
});
