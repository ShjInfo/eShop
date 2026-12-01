(()=>{
    function initialize(){
        document.querySelectorAll('[data-design-assistant]').forEach(panel=>{
            if(panel.dataset.designInitialized)return;panel.dataset.designInitialized='true';
            const dialog=panel.querySelector('[data-design-dialog]');if(!dialog)return;
            let timer;
            function remember(open){const url=new URL(location.href);if(open)url.searchParams.set('design',dialog.dataset.designKind);else if(url.searchParams.get('design')===dialog.dataset.designKind)url.searchParams.delete('design');history.replaceState(null,'',url);}
            function refreshPending(){clearTimeout(timer);if(dialog.querySelector('[data-design-pending]'))timer=setTimeout(()=>{if(dialog.open&&!document.hidden)location.reload();else if(dialog.open)refreshPending();},8000);}
            function open(){dialog.showModal();remember(true);refreshPending();}
            panel.querySelector('[data-design-open]')?.addEventListener('click',open);
            dialog.querySelector('[data-design-close]')?.addEventListener('click',()=>dialog.close());
            dialog.addEventListener('close',()=>{clearTimeout(timer);remember(false);});
            if(dialog.dataset.designAutoOpen==='true')open();
        });
    }
    if(document.readyState==='loading')document.addEventListener('DOMContentLoaded',initialize);else initialize();
    new MutationObserver(initialize).observe(document.documentElement,{childList:true,subtree:true});
})();
