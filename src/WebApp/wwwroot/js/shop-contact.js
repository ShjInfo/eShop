(()=>{
    const root=document.querySelector('[data-shop-contact]');
    const button=root?.querySelector('[data-shop-contact-request]');
    if(!button)return;
    const status=root.querySelector('[data-shop-contact-status]');
    let stopped=false,busy=false;
    async function check(){
        const manager=window.jshContactManager;if(stopped||busy||document.hidden||!manager)return;
        busy=true;
        try{
            const target=await manager.command('shop-preview',{shop:Number(root.dataset.shop)});
            if(stopped)return;
            if(target.ownerPerson!==root.dataset.owner){button.disabled=true;status.textContent='店主已变更，请重新打开名片核对。';return;}
            if(target.contact?.state==='Accepted'){location.reload();return;}
            button.disabled=target.isSelf||(target.contact?.state==='Declined'&&new Date(target.contact.updatedOnUtc)>new Date(Date.now()-86400000))||(target.contact?.state==='Pending'&&!target.contact.incoming);
            button.dataset.incoming=target.contact?.state==='Pending'&&target.contact.incoming?target.contact.id:'';
            button.textContent=button.dataset.incoming?'同意添加后核对设备':'申请添加';
            status.textContent=target.contact?.state==='Pending'?'等待对方同意，可以关闭继续浏览。':target.contact?.state==='Declined'?'该申请已拒绝，暂不能重复申请。':'核对店主后申请添加。';
        }catch(error){if(!stopped)status.textContent=error.message;}finally{busy=false;}
    }
    button.onclick=async()=>{
        if(busy||stopped||!window.jshContactManager)return;busy=true;button.disabled=true;
        try{
            const manager=window.jshContactManager;
            const row=button.dataset.incoming?await manager.command('decision',{id:button.dataset.incoming,accept:true}):await manager.command('shop-request',{shop:Number(root.dataset.shop),ownerPerson:root.dataset.owner});
            if(!stopped){status.textContent=row.state==='Accepted'?'已添加，正在打开本机设备核对…':'申请已发送，等待对方同意。可以关闭继续浏览。';if(row.state==='Accepted')location.reload();await manager.refresh();}
        }catch(error){if(!stopped){status.textContent=error.message;button.disabled=false;}}finally{busy=false;}
    };
    const timer=setInterval(check,12000);
    document.addEventListener('jsh-contacts-changed',check);
    window.addEventListener('pagehide',()=>{stopped=true;clearInterval(timer);});
})();
