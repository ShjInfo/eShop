// No plaintext drafts in browser storage. Saved state is account-bound on the server.
function validMessageFiles(form, submitter) {
    const files = form.querySelector('input[type="file"]');
    if (!files) return true;
    if (submitter?.name === 'RemoveFiles') { files.value = ''; return true; }
    const error = form.querySelector('[data-message-file-error]');
    const limit = Number(form.dataset.attachmentLimit);
    const selected = Array.from(files.files || []);
    if (selected.some(file => file.size === 0) || selected.reduce((sum, file) => sum + file.size, 0) > limit) {
        error.textContent = `附件不能为空文件，总大小不能超过 ${(limit / 1048576).toFixed(2)} MB。文字仍保留在本页，请重新选择。`;
        error.hidden = false; files.focus(); return false;
    }
    error.hidden = true; return true;
}

document.addEventListener('DOMContentLoaded', function () {
    const root = document.querySelector('[data-message-draft-root]');
    if (root?.dataset.draftUrl) history.replaceState(null, '', root.dataset.draftUrl);
    const form = document.querySelector('form[data-message-compose]');
    if (!form) return;
    const status = root.querySelector('[data-draft-save-status]');
    const token = form.querySelector('[name="Token"]');
    const fileInput = form.querySelector('input[type="file"]');
    const editor = crypto.randomUUID();
    let sequence = 0, saved = 0, filesVersion = 0, timer, pending, navigating = false, bypassSubmit = false, blocked = false;
    const say = (text,state='pending') => { status.textContent = text; status.dataset.state=state; };
    const savedAt=data=>'✓ 已保存 '+new Date(data.updatedOnUtc).toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit'});
    let fileBusy=false;
    function fileButtons(){for(const button of form.querySelectorAll('[name="RemoveAttachment"]'))button.disabled=fileBusy||!!fileInput?.files.length;}
    function selectedFiles(){
        const panel=form.querySelector('[data-selected-files]');if(!panel)return;
        panel.replaceChildren();const files=Array.from(fileInput?.files??[]);panel.hidden=!files.length;
        for(const file of files){const item=document.createElement('span');item.className='letter-attachment';item.textContent='新选：'+file.name+' · 待保存';panel.append(item);}fileButtons();
    }
    function recipientChips(){
        const panel=form.querySelector('[data-letter-recipient-chips]'),input=form.querySelector('[name="Recipient"]');if(!panel||!input)return;
        const names=[...new Set(input.value.split(/[，,/|]/).map(v=>v.trim()).filter(Boolean))];panel.replaceChildren();
        for(const name of names){const chip=document.createElement('span');chip.className='letter-attachment';const label=document.createElement('span');label.textContent=name;chip.append(label);const remove=document.createElement('button');remove.type='button';remove.textContent='×';remove.setAttribute('aria-label','移除收件账号 '+name);remove.onclick=()=>{input.value=names.filter(n=>n!==name).join('，');input.dispatchEvent(new Event('input',{bubbles:true}));};chip.append(remove);panel.append(chip);}
    }
    const filesNote = data => {
        const note = form.querySelector('[data-saved-files]');
        if (note) {
            note.replaceChildren();note.hidden=data.files.length===0;
            data.files.forEach((file,index)=>{
                const item=document.createElement('span');item.className='letter-attachment';const name=document.createElement('span');name.textContent=file.fileName;
                const size=document.createElement('small');size.textContent=(file.size/1024).toFixed(1)+' KB';
                const button=document.createElement('button');button.type='submit';button.name='RemoveAttachment';button.value=String(index);button.formAction='/messages/remove-attachment';button.formNoValidate=true;button.textContent='×';button.dataset.version=String(data.version);button.setAttribute('aria-label','移除附件 '+file.fileName);
                item.append(name,size,button);note.append(item);
            });fileButtons();
        }
        const remove = form.querySelector('[data-remove-files]');
        if (remove) remove.hidden = data.files.length === 0;
    };
    const apply = (data, fields) => {
        token.value = data.token; form.dataset.version = String(data.version);
        if (fields) for (const [name, value] of [['Recipient', data.recipient], ['Title', data.title], ['Text', data.text]]) {
            const field = form.querySelector(`[name="${name}"]`); if (field) field.value = value;
        }
        recipientChips();
        filesNote(data);
    };
    const read = async () => {
        const response = await fetch(`/messages/draft-state/${form.dataset.draftId}`, { credentials: 'same-origin', cache: 'no-store', redirect: 'error' });
        if (!response.ok) throw new Error('无法恢复草稿，请核对登录账号后重新打开草稿箱。');
        return await response.json();
    };
    const body = (textOnly = false) => {
        const data = new FormData(form);
        if (textOnly) data.delete('Files');
        data.set('Editor', editor); data.set('Sequence', String(sequence)); data.set('Autosave', 'true'); return data;
    };
    async function persist(retry = true) {
        if (blocked || !validMessageFiles(form)) return false;
        const at = sequence, fileAt = filesVersion;
        say('保存中…','saving');fileBusy=true;fileButtons();
        try {
            const response = await fetch('/messages/save', { method: 'POST', body: body(), credentials: 'same-origin', redirect: 'error', headers: { 'X-Message-Autosave': 'true' } });
            if (response.status === 409 && retry) {
                const state = await read();
                if (!state.ready && !state.sent && (state.lastEditor === editor || state.version === Number(form.dataset.version))) {
                    apply(state, false); return await persist(false);
                }
                blocked = true;
                throw new Error('草稿已在其他页面更新或进入确认，请重新打开草稿箱。本页尚未保存的文字仍在输入框内，请先保留。');
            }
            const data = await response.json();
            if (!response.ok) throw new Error(data.detail || '草稿尚未保存，请核对账号并重试。');
            apply(data, false);
            if (data.error) throw new Error(data.error);
            if (fileInput && fileAt === filesVersion) fileInput.value = '';
            selectedFiles();saved = at; say(sequence === saved ? savedAt(data) : '待保存',sequence===saved?'saved':'pending');
            return true;
        } catch (error) { say(error.message || '保存失败，请保留当前页面并重试。','error'); return false; }
        finally{fileBusy=false;fileButtons();}
    }
    async function flush() {
        clearTimeout(timer);
        if (pending) await pending;
        if (saved === sequence) return !blocked;
        pending = persist(); const ok = await pending; pending = null;
        if (ok && saved !== sequence) return await flush();
        return ok;
    }
    form.addEventListener('input', event => {
        if (!event.target.matches('input:not([type="hidden"]), textarea')) return;
        sequence++; if (event.target === fileInput) filesVersion++;
        say('待保存');recipientChips();const count=form.querySelector('[data-letter-count]');if(count)count.textContent=(form.querySelector('[name="Text"]')?.value.length??0)+' / 4000'; clearTimeout(timer); timer = setTimeout(flush, 500);
    });
    form.addEventListener('change', event => { if (event.target === fileInput) { sequence++; filesVersion++;selectedFiles(); clearTimeout(timer); timer = setTimeout(flush, 0); } });
    form.addEventListener('submit', async event => {
        if (bypassSubmit) return;
        event.preventDefault();
        const submitter = event.submitter;
        if(submitter?.name==='RemoveAttachment'){
            clearTimeout(timer);if(fileBusy||fileInput?.files.length){say('请等待新选附件保存完成，再逐项移除。');return;}
            if(pending)await pending;
            if(submitter.dataset.version!==form.dataset.version){say('附件列表已更新，请重新选择要移除的附件。','error');return;}
            const at=++sequence,payload=body();payload.set('RemoveAttachment',submitter.value);fileBusy=true;fileButtons();say('保存中…','saving');
            pending=(async()=>{try{
                const response=await fetch('/messages/remove-attachment',{method:'POST',body:payload,credentials:'same-origin',redirect:'error',headers:{'X-Message-Autosave':'true'}});
                const data=await response.json();if(!response.ok)throw Error(data.detail||'移除未确认，请重新核对附件列表。');
                apply(data,false);if(data.error)throw Error(data.error);saved=at;say(sequence===at?savedAt(data):'待保存',sequence===at?'saved':'pending');return true;
            }catch(error){blocked=true;say(error.message,'error');return false;}finally{fileBusy=false;fileButtons();}})();
            await pending;pending=null;if(sequence!==saved&&!blocked)timer=setTimeout(flush,0);return;
        }
        if (!validMessageFiles(form, submitter)) return;
        clearTimeout(timer); if (pending) await pending;
        if (submitter?.name !== 'RemoveFiles' && !(await flush())) return;
        // Defer to a new task: some browsers ignore a re-entrant requestSubmit
        // while the original cancelled submit event is still being dispatched.
        navigating = true; bypassSubmit = true; setTimeout(()=>form.requestSubmit(submitter),0);
    });
    window.addEventListener('pagehide', () => {
        if (!navigating && !blocked && saved !== sequence) navigator.sendBeacon('/messages/save', body(true));
    });
    // Reconcile a save sent by the previous page during refresh. Never replace new typing.
    async function reconcile() {
        if (sequence !== 0 || navigating) return;
        try {
            const state = await read();
            if (sequence !== 0) return;
            if (state.ready || state.sent) { blocked = true; say('草稿状态已更新，请刷新页面继续核对。'); return; }
            if (state.version > Number(form.dataset.version)) apply(state, true);
            else token.value = state.token;
        } catch (error) { blocked = true; say(error.message); }
    }
    reconcile(); setTimeout(reconcile, 650);
    recipientChips();selectedFiles();
});
