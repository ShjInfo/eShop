document.addEventListener('DOMContentLoaded',()=>{
    // A direct link has the server-provided shop-home fallback. Normal browsing
    // returns to its same-origin source page without changing the shop cookie.
    const close=document.querySelector('[data-product-detail-close]');
    if(close&&document.referrer){
        try{
            const source=new URL(document.referrer),current=new URL(location.href);
            if(source.origin===current.origin&&source.href!==current.href&&
                (['/','/catalog','/map','/cart'].includes(source.pathname)||/^\/(store|shops)\//.test(source.pathname)))close.href=source.href;
        }catch{}
    }
    document.querySelectorAll('[data-product-gallery]').forEach(gallery=>{
        const buttons=[...gallery.querySelectorAll('[data-product-thumbnail]')],picture=gallery.querySelector('[data-product-main]'),caption=gallery.querySelector('[data-product-caption]');
        let index=0,startX=null;
        function select(next){if(!buttons.length)return;index=(next+buttons.length)%buttons.length;picture.src=buttons[index].dataset.imageSrc;caption.textContent=`${index+1} / ${buttons.length}`;buttons.forEach((button,i)=>button.setAttribute('aria-pressed',String(i===index)));}
        buttons.forEach((button,i)=>button.addEventListener('click',()=>select(i)));
        gallery.querySelector('[data-product-previous]').addEventListener('click',()=>select(index-1));
        gallery.querySelector('[data-product-next]').addEventListener('click',()=>select(index+1));
        picture.addEventListener('touchstart',event=>{startX=event.touches[0]?.clientX??null;},{passive:true});
        picture.addEventListener('touchend',event=>{const end=event.changedTouches[0]?.clientX;if(startX!==null&&end!==undefined&&Math.abs(end-startX)>40)select(index+(end<startX?1:-1));startX=null;},{passive:true});
        const detail=gallery.closest('[data-product-detail]');detail?.querySelectorAll('[data-product-option]').forEach(input=>input.addEventListener('change',()=>{const key=input.selectedOptions[0]?.dataset.imageKey;if(key){const i=buttons.findIndex(button=>button.dataset.imageKey===key);if(i>=0)select(i);}}));
    });
});
