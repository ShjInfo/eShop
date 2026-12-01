import {mountAttachmentDraft} from "./attachment-ui.mjs";
import {mountVoiceNote} from "./voice-note.mjs";
import {composerIcon} from "./composer-icons.mjs";
// Shared desktop, Android and web presentation. All sends/retries still use the verified session and its encrypted queue.
export function mountWindowsComposer({form,text,send,witnessTools,add,signal,changed,retry,locate,viewer,pickFiles}) {
    form.classList.add("windows-composer");
    const toolbar = add(form,"div","","composer-toolbar");
    form.prepend(toolbar);
    const emojiMenu = add(toolbar,"details","","composer-menu composer-emoji");
    const emojiToggle = add(emojiMenu,"summary","☺");
    emojiToggle.setAttribute("aria-label","表情");
    emojiToggle.title = "插入表情";
    const emojiPanel = add(emojiMenu,"div","","composer-emoji-panel");
    for (const emoji of ["😀","😊","👍","🙏","🤝","✅","📦","🚚","🌹","🎉","🤔","❤️"]) {
        const item = action(emojiPanel,emoji,() => {
            if (text.disabled || text.value.length - (text.selectionEnd-text.selectionStart) + emoji.length > 2000) return;
            text.setRangeText(emoji,text.selectionStart,text.selectionEnd,"end");
            text.dispatchEvent(new Event("input",{bubbles:true}));
            emojiMenu.open = false;
            text.focus({preventScroll:true});
        });
        item.setAttribute("aria-label","插入 " + emoji);
    }
    toolbar.append(witnessTools);
    const queueButton = action(toolbar,"",() => { renderQueue(); dialog.showModal(); });
    queueButton.classList.add("composer-queue-toggle");
    queueButton.hidden = true;
    const queueState = add(toolbar,"small","","composer-queue-state");
    queueState.setAttribute("role","status");
    const footer = add(form,"div","","composer-footer");
    const shortcutHint = add(footer,"small","","composer-shortcut-hint");
    const count = add(footer,"small","0 / 2000","composer-count");
    footer.append(send);
    const settings = add(footer,"details","","composer-menu composer-settings");
    const settingsToggle = add(settings,"summary","▾");
    settingsToggle.setAttribute("aria-label","发送方式");
    settingsToggle.title = "设置发送快捷键";
    const settingsPanel = add(settings,"div","","composer-settings-panel");
    const radios = [];
    for (const [value,caption] of [["enter","Enter 发送"],["ctrl-enter","Ctrl+Enter 发送"]]) {
        const label = add(settingsPanel,"label");
        const input = add(label,"input"); input.type = "radio"; input.name = "send-shortcut"; input.value = value;
        add(label,"span",caption);
        input.addEventListener("change",() => {
            mode = value; refreshInput();
            if (preferenceKey) try { localStorage.setItem(preferenceKey,mode); } catch { /* Current session preference remains usable. */ }
            settings.open = false;
        },{signal});
        radios.push(input);
    }
    const toast = add(form,"small","","composer-completion");
    toast.setAttribute("role","status"); toast.hidden = true;
    const dialog = add(form,"dialog","","chat-excerpt-dialog composer-queue-dialog");
    dialog.setAttribute("aria-label","本机待送达留言");
    const heading = add(dialog,"div","","chat-excerpt-header");
    add(heading,"h2","本机待送达留言");
    action(heading,"关闭",() => dialog.close());
    add(dialog,"p","留言保存在此设备，双方恢复会话后按序补送。关闭应用期间不会发送；未送达内容不会自动清除。","composer-help");
    const queueBody = add(dialog,"div","","composer-queue-body");
    let current, preferenceKey, mode = "enter", composing = false, batch = new Set(), offlineBatch = false, toastTimer, lastQueueSignature;
    const draft=mountAttachmentDraft({form,toolbar,text,add,signal,changed,viewer,before:witnessTools,pick:pickFiles});
    const voice=mountVoiceNote({form,toolbar,add,signal,changed});
    // A single framed input: tools and Send share its bottom edge on all clients.
    footer.prepend(toolbar);
    shortcutHint.hidden=true;
    composerIcon(emojiToggle,"emoji","表情");
    for(const [caption,kind] of [["图片","image"],["文件","file"],["语音","voice"]]){
        const button=Array.from(toolbar.querySelectorAll('button')).find(item=>item.textContent===caption);
        if(button)composerIcon(button,kind,caption);
        if(button && kind==="voice")toolbar.insertBefore(button,witnessTools);
    }
    const witness=witnessTools.querySelector('summary');
    if(witness)composerIcon(witness,"witness","见证");
    composerIcon(send,"send","发送");

    function action(parent,caption,handler) {
        const button = add(parent,"button",caption,"private-chat-button"); button.type = "button";
        button.addEventListener("click",handler,{signal}); return button;
    }
    function refreshInput() {
        count.textContent = `${text.value.length} / 2000`;
        shortcutHint.textContent = mode === "enter" ? "Enter 发送 · Shift+Enter 换行" : "Ctrl+Enter 发送 · Enter 换行";
        for (const radio of radios) radio.checked = radio.value === mode;
        text.style.height = "auto";
        const limit = Math.min(160,Math.max(44,window.innerHeight / 3));
        text.style.height = Math.min(text.scrollHeight,limit) + "px";
        changed();
    }
    text.addEventListener("input",refreshInput,{signal});
    text.addEventListener("compositionstart",() => { composing = true; },{signal});
    text.addEventListener("compositionend",() => { composing = false; refreshInput(); },{signal});
    text.addEventListener("keydown",event => {
        if (event.key !== "Enter" || event.isComposing || composing || event.keyCode === 229 || event.repeat) return;
        const submit = !event.shiftKey && !event.altKey && !event.metaKey && (mode === "enter" ? !event.ctrlKey : event.ctrlKey);
        if (submit) { event.preventDefault(); if (!send.disabled) form.requestSubmit(); }
    },{signal});
    form.addEventListener("keydown",event => {
        if (event.key === "Escape") { emojiMenu.open = false; settings.open = false; }
    },{signal});

    function delivery(row) {
        if (row.delivered) return "已送达";
        if(row.mail?.state==="Queued")return "待送达 · 已加密投递，等待对方领取";
        if(row.mail?.state==="Expired")return "投递已过期 · 原消息仍在本机，可重试";
        if(row.mail)return "待送达 · 正在上传加密内容";
        if(row.forwarded&&!current?.peerForward)return "已存本机 · 等待对方支持转发的客户端上线";
        if(row.files?.length) {
            const progress=current?.mediaProgress?.[row.id];
            if(progress?.error)return progress.error;
            if(!current?.peerMedia)return "已存本机 · 等待对方支持附件的客户端上线";
            if(progress?.total)return `附件传输 · 对方已接收 ${progress.received}/${progress.total} 块`;
        }
        if (current?.sendingId === row.id) return "正在发送…";
        if (current?.awaitingAckIds?.includes(row.id)) return "等待对方设备确认";
        return "已存本机 · 待送达";
    }
    function pending() { return (current?.rows ?? []).filter(row => row.own && !row.delivered); }
    function queueSignature() { return JSON.stringify([current?.ready,current?.error,pending().map(row=>[row.id,delivery(row)])]); }
    function renderQueue() {
        lastQueueSignature = queueSignature();
        queueBody.replaceChildren();
        const mediaError=Object.values(current?.mediaProgress??{}).some(row=>row.error);
        if (current?.error) add(queueBody,"p",current.error,"composer-queue-error");
        if ((current?.error||mediaError||pending().some(row=>row.mail?.state==="Expired")) && current.ready && current.retry)
            action(queueBody,"重试连接",() => { void retry(); });
        const rows = pending();
        if (!rows.length) add(queueBody,"p","暂无待送达留言。");
        for (const row of rows) {
            const card = add(queueBody,"section","","composer-queue-card");
            add(card,"small",new Date(row.created).toLocaleString() + " · " + delivery(row));
            add(card,"p",row.text);
            for(const file of row.files??[])viewer.render(card,file);
            action(card,"在会话中定位",() => { dialog.close(); locate(row.id); });
        }
    }
    signal.addEventListener("abort",() => {
        clearTimeout(toastTimer); batch.clear(); current = undefined;
        if (dialog.open) dialog.close(); queueBody.replaceChildren();
    },{once:true});
    refreshInput();
    return {
        refreshInput,
        delivery,
        get files(){return [...draft.payload(),...(voice.file?[voice.file]:[])];},get loadingFiles(){return !draft.ready||voice.busy;},
        clearFiles(){draft.clear();voice.clear();},setDisabled(value){draft.setDisabled(value);voice.setDisabled(value);},
        setScope(account) {
            preferenceKey = "jsh-olm-send-shortcut:" + account;
            try { mode = localStorage.getItem(preferenceKey) === "ctrl-enter" ? "ctrl-enter" : "enter"; } catch { mode = "enter"; }
            refreshInput();
        },
        update(next) {
            current = next;
            const rows = pending();
            for (const row of rows) batch.add(row.id);
            if (rows.length && (!next.online || next.error)) offlineBatch = true;
            queueButton.hidden = rows.length === 0;
            composerIcon(queueButton,"queue",`待送达 ${rows.length} 条`);
            queueButton.dataset.count=rows.length>99?"…":String(rows.length);
            const mediaPending=rows.find(row=>row.files?.length);
            const done = next.rows.filter(row => row.delivered && batch.has(row.id)).length;
            queueState.textContent = rows.length ? (next.error ? "连接异常 · 自动重试中" : next.sendingId ? "正在发送…" :
                rows.some(row=>row.mail?.state==="Queued") ? "已加密投递 · 等待接收设备确认" :
                next.online ? rows.some(row=>next.awaitingAckIds?.includes(row.id)) ? "等待设备确认" : "已连接 · 按序发送" : "本机待发 · 恢复连接后自动补送") + (done ? ` · 已送达 ${done} 条` : "") : "";
            if (!next.ready && next.error) queueState.textContent = "会话需处理，请核对上方提示";
            else if(mediaPending)queueState.textContent=delivery(mediaPending);
            if (rows.length) { toast.hidden = true; clearTimeout(toastTimer); }
            else if (next.ready && batch.size && done === batch.size) {
                if (offlineBatch) {
                    toast.textContent = `${done} 条留言已送达`; toast.hidden = false;
                    clearTimeout(toastTimer); toastTimer = setTimeout(() => { toast.hidden = true; },4500);
                }
                batch.clear(); offlineBatch = false;
            }
            if (dialog.open && lastQueueSignature !== queueSignature()) renderQueue();
        }
    };
}
