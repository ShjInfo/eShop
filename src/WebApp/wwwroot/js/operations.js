function fallbackStoreImage(image){
    if(!image.matches?.('img[data-store-image]')||image.dataset.storeImageFailed)return;
    image.dataset.storeImageFailed='true';image.src='/images/store-placeholder.svg';
}
document.addEventListener('error',event=>fallbackStoreImage(event.target),true);
for(const image of document.querySelectorAll('img[data-store-image]'))if(image.complete&&image.naturalWidth===0)fallbackStoreImage(image);
document.addEventListener('click',event=>{
    const railSearch=event.target.closest('[data-maintenance-search-open]');
    const railGroup=event.target.closest('.maintenance-menu-collapsed > .operations-sidebar summary');
    if(railSearch||railGroup){
        event.preventDefault();
        const shell=(railSearch||railGroup).closest('.workspace-icon-navigation');
        setMaintenanceCollapsed(shell,false);
        if(railGroup)railGroup.closest('details').open=true;
        else shell.querySelector('.operations-sidebar [data-maintenance-menu-search]')?.focus();
        return;
    }
    const maintenanceToggle=event.target.closest('[data-maintenance-sidebar-toggle]');
    if(maintenanceToggle){
        const shell=maintenanceToggle.closest('.workspace-icon-navigation');
        if(window.matchMedia('(max-width:800px)').matches){
            const menu=shell.querySelector(':scope > .operations-mobile-menu > [data-workspace-menu-open]');menu?.click();
            updateMaintenanceToggle();
        }else{
            setMaintenanceCollapsed(shell,!shell.classList.contains('maintenance-menu-collapsed'));
        }
        return;
    }
    const menuOpen=event.target.closest('[data-workspace-menu-open]');
    if(menuOpen){const drawer=document.getElementById(menuOpen.getAttribute('aria-controls'));if(drawer&&!drawer.open){drawer.showModal();menuOpen.setAttribute('aria-expanded','true');document.documentElement.classList.add('operations-drawer-open');}return;}
    const drawer=event.target.closest('[data-workspace-menu-drawer]');
    if(drawer&&(event.target.closest('[data-workspace-menu-close]')||event.target.closest('a'))){drawer.close();return;}
    if(drawer&&event.target===drawer){const rect=drawer.getBoundingClientRect();if(event.clientX<rect.left||event.clientX>rect.right||event.clientY<rect.top||event.clientY>rect.bottom)drawer.close();}
    const guidance=event.target.closest('[data-operation-ai]');
    if(event.target.closest('[data-guidance-open]')){guidance?.querySelector('dialog').showModal();return;}
    if(event.target.closest('[data-guidance-close]')){guidance?.querySelector('dialog').close();return;}
    const add=event.target.closest('[data-add-line]'),remove=event.target.closest('[data-remove-line]');
    if(remove){remove.closest('[data-operation-line]')?.remove();return;}
    if(!add)return;
    const group=add.closest('[data-operation-lines]');if(!group)return;
    const count=Array.from(group.children).find(x=>x.matches('[data-line-count]')),container=Array.from(group.children).find(x=>x.matches('[data-line-container]')),template=Array.from(group.children).find(x=>x.matches('[data-line-template]'));
    if(!count||!container||!template||Number(count.value)>=Number(group.dataset.lineLimit||200))return;
    const index=Number(count.value);container.insertAdjacentHTML('beforeend',template.innerHTML.replaceAll(group.dataset.rowMarker,String(index)));count.value=String(index+1);
});
document.addEventListener('close',event=>{
    if(!event.target.matches?.('[data-workspace-menu-drawer]'))return;
    event.target.parentElement.querySelector('[data-workspace-menu-open]')?.setAttribute('aria-expanded','false');
    document.documentElement.classList.toggle('operations-drawer-open',!!document.querySelector('[data-workspace-menu-drawer][open]'));
    updateMaintenanceToggle();
},true);
window.matchMedia('(min-width:801px)').addEventListener('change',event=>{
    if(event.matches)document.querySelectorAll('[data-workspace-menu-drawer][open]').forEach(drawer=>drawer.close());
});

document.addEventListener('input',event=>{
    if(event.target.matches('[data-contact-list-search]')){
        const list=event.target.closest('.message-contacts');
        const query=event.target.value.trim().toLocaleLowerCase();
        const rows=Array.from(list.querySelectorAll('.message-contacts-list > li'));
        for(const row of rows)row.hidden=!row.textContent.toLocaleLowerCase().includes(query);
        list.querySelector('[data-contact-list-empty]').hidden=rows.some(row=>!row.hidden);
        return;
    }
    if(!event.target.matches('[data-maintenance-menu-search]'))return;
    const menu=event.target.closest('[data-maintenance-menu]'),query=event.target.value.trim().toLocaleLowerCase();
    let matches=0;
    for(const group of menu.querySelectorAll('.operations-menu-group')){
        if(group.dataset.searchOpen===undefined)group.dataset.searchOpen=String(group.open);
        const groupMatches=group.querySelector('summary').textContent.toLocaleLowerCase().includes(query);
        let count=0;
        for(const link of group.querySelectorAll('a')){link.hidden=!!query&&!groupMatches&&!link.textContent.toLocaleLowerCase().includes(query);if(!link.hidden)count++;}
        group.hidden=count===0;group.open=query?count>0:group.dataset.searchOpen==='true';matches+=count;
    }
    for(const link of menu.querySelectorAll(':scope > a')){link.hidden=!!query&&!link.textContent.toLocaleLowerCase().includes(query);if(!link.hidden)matches++;}
    menu.querySelector('.maintenance-menu-empty').hidden=matches>0;
});

function updateMaintenanceToggle(){
    for(const toggle of document.querySelectorAll('[data-maintenance-sidebar-toggle]')){
        const mobile=window.matchMedia('(max-width:800px)').matches;
        const shell=toggle.closest('.workspace-icon-navigation');
        const label=toggle.dataset.navigationLabel||'维护',drawer=toggle.dataset.navigationDrawer||'maintenance-menu-drawer';
        const expanded=mobile?!!document.getElementById(drawer)?.open:!shell.classList.contains('maintenance-menu-collapsed');
        const panel=toggle.dataset.navigationPanelLabel||label+'菜单';
        toggle.setAttribute('aria-expanded',String(expanded));toggle.setAttribute('aria-label',(expanded?'折叠':'展开')+panel);
        toggle.setAttribute('aria-controls',mobile?drawer:drawer+'-sidebar');
    }
}
function setMaintenanceCollapsed(shell,collapsed){
    shell.classList.toggle('maintenance-menu-collapsed',collapsed);
    try{sessionStorage.setItem((shell.dataset.navigationKey||'maintenance')+'-sidebar-collapsed',String(collapsed));}catch{}
    updateMaintenanceToggle();
}
for(const shell of document.querySelectorAll('.workspace-icon-navigation:has(> .operations-sidebar)')){
    try{if(sessionStorage.getItem((shell.dataset.navigationKey||'maintenance')+'-sidebar-collapsed')==='true')shell.classList.add('maintenance-menu-collapsed');}catch{}
}
updateMaintenanceToggle();
window.matchMedia('(max-width:800px)').addEventListener('change',updateMaintenanceToggle);
document.addEventListener('submit',async event=>{
    const form=event.target.closest('[data-guidance-form]');if(!form)return;event.preventDefault();
    const dialog=form.closest('dialog'),status=dialog.querySelector('[data-guidance-status]'),button=form.querySelector('[data-guidance-send]');
    if(form._controller){form._controller.abort();return;}
    const output=dialog.querySelector('[data-guidance-answer]');
    const asked=form.elements.Question.value;
    const headquarters=form.elements.Scene.value==='headquarters-voucher-entry';
    const entry=headquarters||form.elements.Scene.value==='voucher-entry';
    const target=entry?dialog.closest('.voucher-entry')?.querySelector(headquarters?'form[data-platform-voucher]':'form[data-shop-voucher-evidence]'):null;
    const date=entry?target?.elements.namedItem(headquarters?'PostingDate':'body.voucherDate'):null;
    const postingDate=date?.value;
    if(entry&&!postingDate){status.textContent='请先选择凭证日期。';return;}
    if(headquarters){
        const key=postingDate+'\n'+asked;
        if(form._guidanceKey&&form._guidanceKey!==key)form.elements.Token.value=crypto.randomUUID();
        form._guidanceKey=key;
    }
    const payload=new FormData(form);
    if(entry)payload.set('PostingDate',postingDate);
    output.replaceChildren();
    const controller=new AbortController();form._controller=controller;button.textContent='■';button.setAttribute('aria-label','停止等待指导');status.textContent='正在读取本店事实并请求指导…';
    try{
        const response=await fetch(form.action,{method:'POST',body:payload,credentials:'same-origin',signal:controller.signal,headers:{Accept:'application/json'}});
        const result=await response.json();if(!response.ok)throw Error(result.detail||'指导暂时不可用，请保留问题稍后重试。');
        form.elements.Token.value=result.token;const answer=result.answer;
        if(entry&&(form.elements.Question.value!==asked||date?.value!==postingDate)){
            status.textContent='问题或日期已修改，请重新生成建议。';return;
        }
        function paragraph(text,style){if(!text)return;const p=document.createElement('p');p.textContent=text;if(style)p.className=style;output.append(p);}
        function list(title,items){if(!items?.length)return;const h=document.createElement('h3');h.textContent=title;const ul=document.createElement('ul');for(const text of items){const li=document.createElement('li');li.textContent=text;ul.append(li);}output.append(h,ul);}
        paragraph(answer.advice,'operation-result');list('重点核对',answer.checks);list('建议步骤',answer.steps);list('请你确认',answer.questions);paragraph(answer.notice);
        if(entry&&answer.suggestedEntry){
            const suggestion=answer.suggestedEntry;
            const accounts=JSON.parse(target?.dataset.voucherAccounts||'[]');
            const view=suggestion.lines.map(line=>{
                const name=accounts.find(account=>account.code===line.accountCode)?.name;
                return `${line.accountCode} ${name||''} · ${line.debit?'借':'贷'} ${Number(line.debit||line.credit).toFixed(2)} 元`;
            });
            list('待核对分录',[suggestion.summary,...view]);
            const apply=document.createElement('button');
            apply.type='button';apply.className='workspace-button';apply.textContent='采用并填入凭证';
            apply.onclick=()=>{
                if(form.elements.Question.value!==asked||date?.value!==postingDate){status.textContent='问题或日期已修改，请重新生成建议。';return;}
                if(suggestion.lines.some(line=>!accounts.some(account=>account.code===line.accountCode))){
                    status.textContent='页面的可用科目已变化，请刷新后重新生成建议。';return;
                }
                const rows=Array.from(target?.querySelectorAll('[data-voucher-line]')||[]);
                const fields=['summary','account','debit','credit'];
                const entries=rows.slice(0,2).map(row=>fields.map(field=>row.querySelector(`[data-voucher-${field}]`)));
                if(rows.length!==2||entries.some(entry=>entry.some(input=>!input))||
                    rows.some(row=>Array.from(row.querySelectorAll('input:not([type=hidden]),textarea,select,[data-evidence-key]')).some(input=>input.value.trim()))||
                    target?.querySelector('[data-evidence-count]:not([hidden]),[data-evidence-stored]')||
                    (!headquarters&&target?.elements.namedItem('body.memo')?.value.trim())||
                    headquarters&&['Summary','SourceReference','SettlesVoucher'].some(name=>target?.elements.namedItem(name)?.value.trim())){
                    status.textContent='凭证已有录入或附件，请参照建议手工填写。';return;
                }
                const memo=target.elements.namedItem(headquarters?'Summary':'body.memo');
                if(memo)memo.value=suggestion.summary;
                for(const [index,line] of suggestion.lines.entries()){
                    const [summary,account,debit,credit]=entries[index];
                    summary.value=suggestion.summary;account.value=line.accountCode;
                    account.dispatchEvent(new Event('focusout',{bubbles:true}));
                    debit.value=line.debit?Number(line.debit).toFixed(2):'';
                    credit.value=line.credit?Number(line.credit).toFixed(2):'';
                    (line.debit?debit:credit).dispatchEvent(new Event('input',{bubbles:true}));
                }
                const message=document.createElement('p');message.className='operation-result';message.setAttribute('role','status');
                message.textContent='建议已填入。请核对实际资金账户、原单和分录，再按原流程办理。';
                target.prepend(message);dialog.close();entries[0][0].focus();apply.disabled=true;
            };
            output.append(apply);
        }
        if(answer.suggestedVoucher){const draft=answer.suggestedVoucher;list('待确认更正草稿',[draft.postingDate,draft.reason,draft.evidence,...draft.lines.map(x=>`${x.accountCode} · 借 ${x.debit} · 贷 ${x.credit} · ${x.summary||''}`)]);
            const edit=document.querySelector('.operation-form input[name="body.originalVoucherKey"]');
            // System fields are intentionally not in the DOM. Locate the correction form by its editable posting date.
            const date=document.querySelector('.operation-form [name="body.postingDate"]');
            if(date){const apply=document.createElement('button');apply.type='button';apply.className='workspace-button';apply.textContent='将上方草稿填入更正申请';apply.onclick=()=>{
                const target=date.closest('form');for(const [key,value] of Object.entries({postingDate:draft.postingDate,reason:draft.reason,evidence:draft.evidence})){const input=target.elements.namedItem('body.'+key);if(input)input.value=value??'';}
                const group=Array.from(target.querySelectorAll('[data-operation-lines]')).find(x=>Array.from(x.children).some(y=>y.name==='body.lines.__count'));
                if(group){const container=Array.from(group.children).find(x=>x.matches('[data-line-container]')),count=Array.from(group.children).find(x=>x.matches('[data-line-count]'));container.replaceChildren();count.value='0';for(const line of draft.lines){group.querySelector('[data-add-line]').click();const index=Number(count.value)-1;for(const [key,value] of Object.entries(line)){const input=target.elements.namedItem('body.lines.'+index+'.'+key);if(input)input.value=value??'';}}}
                dialog.close();const message=document.createElement('p');message.className='operation-result';message.textContent='已填入，尚未保存或提交。请核对日期、科目、金额和依据。';target.prepend(message);target.scrollIntoView({behavior:'smooth'});apply.disabled=true;
            };output.append(apply);}
        }
        const rules=document.createElement('details'),summary=document.createElement('summary');summary.textContent='规则依据 · '+(answer.rulesVersion||'');rules.append(summary);for(const rule of answer.rules||[]){const p=document.createElement('p');p.textContent=rule.title+'：'+rule.text+'（'+rule.source+'）';rules.append(p);}output.append(rules);
        const usage=answer.usage;dialog.querySelector('[data-guidance-cost]').textContent=usage?`Token ${usage.inputTokens+usage.outputTokens} · 预估 ${answer.estimatedCost??'待核对'} · ${headquarters?'总部用量':`店铺费用 ${answer.shopCharge??0}`}`:answer.notice?.includes('未调用模型')?'未调用模型 · 未产生 Token 用量':'用量与费用待核对';status.textContent='指导已返回，业务操作仍需单独核对。';
    }catch(error){status.textContent=error.name==='AbortError'?'已停止等待；已开始的分析仍可能完成并计量。重试时保留原问题。':error.message;}
    finally{form._controller=null;button.textContent='↑';button.setAttribute('aria-label','发送指导问题');}
});
