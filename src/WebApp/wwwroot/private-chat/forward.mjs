import {localChat} from "./local.mjs?v=2";
import {openPrivateChat} from "./session.mjs?v=8";
import {validateFiles} from "./media-transfer.mjs";
import {forwardInfo} from "./forward-format.mjs";

const contactPattern=/^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/i;
const pending=view=>view?.rows.some(row=>row.own&&!row.delivered);

// Only encrypted local pointers are shared between the account's conversations. Message bodies live
// in the target's existing encrypted outbox, with the target's own Olm device and delivery IDs.
export async function forwardingOutboxes({scope,source,current,targets,rpc,signal}) {
    const saved=await localChat("jsh-forward-outboxes:"+scope);
    if(signal.aborted){saved.close();throw Error("会话已关闭。");}
    const entries=new Map();
    let refreshing=false,closed=false;
    const records=new Map((await saved.rows()).filter(row=>contactPattern.test(row.id)).map(row=>[row.id,row]));
    let accepted=(await saved.transfer("contacts"))?.rows??[];
    function stop(entry) { entry.abort.abort(); }
    async function refresh() {
        let rows;
        try { rows=await targets(); }
        catch(issue) {
            if([400,401,403,404,409].includes(issue.status)||!accepted.length)throw issue;
            // Cached consent is only a local chooser aid; every delivery still checks server permission.
            return accepted;
        }
        accepted=rows.filter(row=>contactPattern.test(row.id)).map(row=>({...row,id:row.id.toLowerCase()}));
        await saved.saveTransfer({id:"contacts",rows:accepted});
        for(const row of accepted)if(records.has(row.id)) {
            records.set(row.id,row);await saved.save(row);
        }
        return accepted;
    }
    async function open(target) {
        if(closed||signal.aborted)throw Error("会话已关闭。");
        if(target.id===source)return {get view(){return current();},release(){}};
        let entry=entries.get(target.id);
        if(!entry) {
            if(entries.size>=2)throw Error("还有转发正在补送，请稍后再试。");
            entry={abort:new AbortController(),view:null,pins:0,error:null};
            entries.set(target.id,entry);
            const localScope="jsh-olm:"+scope+":"+target.id;
            entry.first=new Promise((resolve,reject)=>{
                const timer=setTimeout(()=>reject(Error("目标会话打开超时，请重试。")),15000);
                const ready=view=>{entry.view=view;clearTimeout(timer);resolve();};
                entry.run=navigator.locks.request(localScope,{ifAvailable:true},async lock=>{
                    if(entry.abort.signal.aborted)throw Error("目标会话已关闭。");
                    if(!lock)throw Error("目标会话已在本机另一窗口打开，请先关闭那个窗口。");
                    await openPrivateChat(localScope,(action,input)=>rpc(records.get(target.id)??target,action,input,entry.abort.signal),ready,
                        entry.abort.signal,{media:true,forwarding:true});
                }).catch(issue=>{entry.error=issue;clearTimeout(timer);reject(issue);})
                    .finally(()=>{if(entries.get(target.id)===entry)entries.delete(target.id);});
            });
        }
        entry.pins++;
        try {await entry.first;if(entry.error)throw entry.error;}
        catch(issue){entry.pins--;if(!entry.pins)stop(entry);throw issue;}
        return {get view(){if(entry.error)throw entry.error;return entry.view;},release(){entry.pins--;if(!entry.pins&&!records.has(target.id))stop(entry);}};
    }
    async function sweep() {
        if(refreshing||closed)return;
        refreshing=true;
        try {
            // Refresh permissions/tokens when possible; cached tokens do not bypass server authorization.
            await refresh().catch(()=>{});
            for(const row of records.values()) {
                if(closed)break;
                if(row.id!==source&&!entries.has(row.id)&&entries.size>=2)continue;
                try {
                    const handle=await open(row);
                    try {
                        if(handle.view?.ready&&!pending(handle.view)&&!(entries.get(row.id)?.pins>1)) {
                            await saved.remove(row.id);records.delete(row.id);
                        }
                    } finally {handle.release();}
                } catch { /* Retain the pointer/outbox; reattempt after reconnect or reopening a conversation. */ }
            }
            for(const [id,entry] of entries)if(!entry.pins&&!records.has(id))stop(entry);
        } finally {refreshing=false;}
    }
    const timer=setInterval(()=>void sweep(),15000);
    signal.addEventListener("abort",()=>{
        closed=true;clearInterval(timer);for(const entry of entries.values())stop(entry);
        // Let in-flight registry transactions finish; no plaintext is retained in this index.
        void Promise.allSettled(Array.from(entries.values(),entry=>entry.run)).then(()=>saved.close());
    },{once:true});
    void sweep();
    return {
        list:refresh,
        async select(target) {
            if(!accepted.some(row=>row.id===target.id))throw Error("请选择已添加的联系人。");
            return open(target);
        },
        async send(target,handle,row,note,files) {
            const forwarded=forwardInfo({version:1,note:note.trim()});
            if(!handle.view?.ready)throw Error("请先在目标会话中完成双方配对码核对，再转发。");
            const attachments=files.length?validateFiles(files.map(file=>({...file,id:crypto.randomUUID()}))):[];
            if(!row.text.trim()&&!attachments.length)throw Error("请保留文字或至少一个附件。");
            // Persist the resume pointer BEFORE enqueue, so a crash after local save cannot strand the queue.
            await saved.save(target);records.set(target.id,target);
            if(signal.aborted)throw Error("会话已关闭。");
            const id=await handle.view.send(row.text,attachments,forwarded);
            if(!id)throw Error("会话已关闭，未能确认保存，请重新打开目标会话核对。");
            return id;
        }
    };
}

export function mountForwarding({parent,add,viewer,signal,manager}) {
    let dialog,handle,selection,busy=false,previousFocus;
    function close() {
        if(busy)return;
        handle?.release();handle=null;selection=null;
        dialog?.close();dialog?.remove();dialog=null;previousFocus?.focus({preventScroll:true});
    }
    signal.addEventListener("abort",()=>{busy=false;close();},{once:true});
    async function open(row) {
        if(dialog)return;
        previousFocus=document.activeElement;
        dialog=add(parent,"dialog","","private-forward-dialog");
        dialog.setAttribute("aria-label","转发消息");
        const heading=add(dialog,"header");add(heading,"strong","转发消息");
        const cancel=add(heading,"button","×");cancel.type="button";cancel.setAttribute("aria-label","关闭转发");cancel.onclick=close;
        add(dialog,"p","请确认对方可以接收这些内容。转发不继承原消息的送达或见证记录。","private-forward-hint");
        const label=add(dialog,"label","发给已添加的联系人");
        const select=add(label,"select");select.setAttribute("aria-label","转发联系人");select.disabled=true;
        add(select,"option","请选择联系人").value="";
        const preview=add(dialog,"section","","private-forward-preview");
        add(preview,"small","转发内容");
        if(row.text)add(preview,"p",row.text,"private-forward-text");
        let files=Array.from(row.files??[]);
        const attachments=add(preview,"div");
        function renderFiles() {
            attachments.replaceChildren();
            for(const file of files) {
                const item=add(attachments,"div","","private-forward-file");
                const show=add(item,"button",(file.voice?"语音 · ":file.type.startsWith("image/")?"图片 · ":"文件 · ")+file.name);
                show.type="button";show.onclick=()=>viewer.open(file);
                const remove=add(item,"button","移除");remove.type="button";remove.setAttribute("aria-label","移除 "+file.name);
                remove.onclick=()=>{files=files.filter(value=>value!==file);renderFiles();};
            }
        }
        renderFiles();
        const noteLabel=add(dialog,"label","附言（选填）");const note=add(noteLabel,"textarea");note.maxLength=500;note.rows=2;note.setAttribute("aria-label","转发附言");
        const status=add(dialog,"p","正在读取联系人…","private-forward-hint");status.setAttribute("role","status");
        const submit=add(dialog,"button","确认转发","private-chat-button");submit.type="button";submit.disabled=true;
        let targets=[];
        select.onchange=async()=>{
            handle?.release();handle=null;submit.disabled=true;
            selection=targets.find(item=>item.id===select.value);const chosen=selection;
            if(!chosen)return;
            status.textContent="正在检查目标会话的配对状态…";
            try {
                const next=await (await manager()).select(chosen);
                if(!dialog||selection!==chosen){next.release();return;}
                handle=next;
                if(!handle.view?.ready)throw Error("请先打开该联系人的会话，双方核对配对码后再转发。");
                status.textContent=handle.view.online?"用目标会话密钥重新加密；收到确认后显示已送达。":"对方离线；确认后保存在本机，双方连接后自动补送。";
                submit.disabled=false;
            } catch(issue){if(dialog&&selection===chosen)status.textContent=issue.message;}
        };
        submit.onclick=async()=>{
            if(busy||!selection||!handle)return;
            busy=true;submit.disabled=select.disabled=note.disabled=cancel.disabled=true;
            attachments.querySelectorAll("button").forEach(button=>button.disabled=true);
            try {
                await (await manager()).send(selection,handle,row,note.value,files);
                busy=false;close();
            } catch(issue) {
                status.textContent=issue.message;busy=false;submit.disabled=select.disabled=note.disabled=cancel.disabled=false;
                attachments.querySelectorAll("button").forEach(button=>button.disabled=false);
            }
        };
        dialog.addEventListener("cancel",event=>{event.preventDefault();close();});
        dialog.showModal();
        try {
            targets=await (await manager()).list();
            if(!dialog)return;
            for(const target of targets)add(select,"option",target.name).value=target.id;
            select.disabled=false;status.textContent=targets.length?"请选择一位联系人，核对内容后再发送。":"暂无已添加的联系人。";
        } catch(issue){if(dialog)status.textContent=issue.message;}
    }
    return {
        decorate(entry,row) {
            if(!row.text&&!row.files?.length)return;
            const action=add(entry,"button","转发","private-forward-action");action.type="button";action.setAttribute("aria-label","转发此消息");
            action.onclick=()=>void open(row);
            entry.addEventListener("contextmenu",event=>{if(event.target.closest("input,textarea"))return;event.preventDefault();void open(row);});
            let timer;
            entry.addEventListener("pointerdown",event=>{
                if(event.pointerType!=="touch"||event.target.closest("button,a,input,textarea,audio"))return;
                timer=setTimeout(()=>void open(row),650);
            });
            for(const event of ["pointerup","pointercancel","pointermove"])entry.addEventListener(event,()=>clearTimeout(timer));
        }
    };
}
