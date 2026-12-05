import {openPrivateChat,OlmRemoteError} from "./session.mjs?v=9";
import {mountDeliverySettings} from "./delivery-settings.mjs?v=2";
import {mountExcerpt} from "./excerpt.mjs?v=9";
import {forwardingOutboxes,mountForwarding} from "./forward.mjs?v=4";
import {conversationEntries} from "./conversation-order.mjs";
import {mountWindowsComposer} from "./windows-composer.mjs?v=16";
import {createAttachmentViewer} from "./attachment-ui.mjs";

const root = document.querySelector("[data-private-chat]");
if (root) mount(root);

function mount(root) {
    const abort = new AbortController();
    const native = root.hasAttribute("data-native");
    // All clients share the composer, encrypted media queue and message rendering.
    const enhanced = root.dataset.readonly !== "true";
    root.classList.add("private-media-chat");
    let view, contactId, nativeRequest, busy = false, lastRows = "", focused = false, followOwnSend = false;
    let orderWitness = root.dataset.orderWitness ? JSON.parse(root.dataset.orderWitness) : null;
    let lastPresentation = "";
    let composer, forwardManager;
    let initialPositioned = false, localReadKey, readThrough = 0, newMessagesBelow = false;
    let letters = Array.from(root.querySelectorAll("[data-letter-id]"));
    let focusThread = root.dataset.focusThread;

    function add(parent,tag,text,css) {
        const node = document.createElement(tag);
        if (text) node.textContent = text;
        if (css) node.className = css;
        parent.append(node);
        return node;
    }

    const title = native ? add(root,"h2","统一会话","private-chat-title") : null;
    if (native) add(root,"p","端到端加密；发送后按双方设置自动投递。","conversation-access-note");
    const status = native ? add(root,"p","正在打开本机加密会话…","private-chat-status") : root.querySelector("[data-chat-status]");
    if (native) status.setAttribute("role","status");
    const error = add(root,"p","","private-chat-status");
    error.setAttribute("role","alert");
    const updateDelivery=mountDeliverySettings({parent:root,add,button,view:()=>view,changed:()=>{if(view)updateDelivery(view);lockButtons();}});
    const pair = add(root,"section","","private-chat-panel");
    pair.hidden = true;
    pair.classList.add("private-chat-pair-guide");
    add(pair,"strong","联系人已添加 · 核对本机设备");
    add(pair,"p","请与对方通过当面或电话比较各自屏幕上的三组数字。这里只显示本机配对码，不代替对方核对。");
    add(pair,"p","聊天记录和密钥保存在本机；换设备、清除浏览器数据或卸载应用后，未迁移的记录可能无法恢复。同账号登录不会自动恢复原设备历史。","conversation-access-note");
    const deviceStatus=add(pair,"small","本机核对状态待确认","private-chat-device");
    deviceStatus.hidden=!enhanced;
    const code = add(pair,"p","","private-chat-code");
    const start = button(pair,"请求核对配对码",() => view?.start());
    const accept = button(pair,"接受配对",() => view?.accept());
    const confirm = button(pair,"配对码一致",() => view?.confirm());
    const cancel = button(pair,"不一致，停止核对",() => view?.cancel());
    const conversation = add(root,"section","",native ? "private-chat-panel" : "private-chat-conversation");
    const consultation=add(conversation,"small",root.dataset.consultation ? "咨询商品："+root.dataset.consultation : "","conversation-access-note");
    consultation.hidden=!root.dataset.consultation;
    conversation.hidden = false;
    const archive = enhanced ? add(conversation,"details","","conversation-archive") : null;
    const archiveSummary = archive ? add(archive,"summary") : null;
    const archiveList = archive ? add(archive,"div","","conversation-archive-list") : null;
    if (archive) archive.hidden = true;
    const history = add(conversation,"div","","private-chat-log");
    const attachmentViewer=enhanced?createAttachmentViewer(conversation,add,abort.signal,
        native ? file=>nativeRequest("attachment-save",{name:file.name,data:file.data}) : undefined):null;
    const forwarding=enhanced?mountForwarding({parent:conversation,add,viewer:attachmentViewer,signal:abort.signal,
        manager:async()=>{if(!forwardManager)throw Error("会话尚未打开。");return forwardManager;}}):null;
    history.setAttribute("role","log");
    const jumpLatest = enhanced ? button(conversation,"有新消息 ↓",() => { showLatest(); }) : null;
    if (jumpLatest) {
        jumpLatest.classList.add("private-chat-jump");
        jumpLatest.hidden = true;
        history.setAttribute("aria-label","聊天记录");
        history.tabIndex = 0;
        history.addEventListener("scroll",() => {
            if (atLatest()) { newMessagesBelow = false; jumpLatest.hidden = true; }
            rememberVisible();
        },{signal:abort.signal});
        addEventListener("focus",rememberVisible,{signal:abort.signal});
        document.addEventListener("visibilitychange",rememberVisible,{signal:abort.signal});
    }
    if (!native) {
        history.setAttribute("aria-label","聊天记录");
        history.tabIndex = 0;
    }
    const excerpt = mountExcerpt(conversation,() => contactId,add,button,() => view,
        () => renderRows(view?.rows ?? []),abort.signal,native ? (action,input) => nativeRequest(action,input) : null,enhanced,
        () => orderWitness);
    const witnessTools = conversation.querySelector(".chat-excerpt-tools");
    witnessTools.hidden = true;
    const form = add(conversation,"form","","private-chat-send");
    if (enhanced) form.append(witnessTools);
    const label = add(form,"label",native && !enhanced ? "消息" : "");
    const text = add(label,"textarea","");
    if (!native || enhanced) {
        text.setAttribute("aria-label","消息");
        text.placeholder = "输入消息";
        text.rows = 1;
    }
    text.maxLength = 2000;
    text.required = !enhanced;
    text.disabled = true;
    text.autocomplete = "off";
    const send = add(form,"button","发送","private-chat-button");
    send.type = "submit";
    send.disabled = true;
    const deliveryHint = add(form,"small","双方核对配对码后可回复。","conversation-delivery-hint");
    if (enhanced) composer = mountWindowsComposer({form,text,send,witnessTools,add,signal:abort.signal,viewer:attachmentViewer,
        pickFiles:native ? images=>nativeRequest("attachment-pick",{images}) : undefined,
        changed:lockButtons,retry:() => act(() => view?.retry()),locate:id => {
            Array.from(history.querySelectorAll("[data-message-id]")).find(node => node.dataset.messageId === id)?.scrollIntoView({block:"center"});
        }});
    form.addEventListener("submit",event => {
        event.preventDefault();
        void act(async () => {
            if (!view?.ready || (!text.value.trim() && !composer?.files.length)) return;
            followOwnSend = true;
            await view.send(text.value,composer?.files);
            text.value = "";
            if (enhanced) { composer.clearFiles(); composer.refreshInput(); text.focus({preventScroll:true}); }
        });
    });

    function button(parent,label,handler) {
        const item = add(parent,"button",label,"private-chat-button");
        item.type = "button";
        item.addEventListener("click",() => void act(handler));
        return item;
    }

    function close() {
        abort.abort();
        view = undefined;
        text.value = "";
        history.replaceChildren();
        conversation.hidden = true;
        pair.hidden = true;
    }

    function lockButtons() {
        for (const action of [start,accept,confirm,cancel]) action.disabled = busy;
        send.disabled = busy || !view?.ready || (enhanced && (composer?.loadingFiles || (!text.value.trim() && !composer?.files.length)));
        text.disabled = busy || !view?.ready;
        composer?.setDisabled(text.disabled);
    }

    async function act(handler) {
        if (busy || abort.signal.aborted) return;
        busy = true;
        lockButtons();
        try { await handler(); }
        catch (failure) {
            if (!abort.signal.aborted && !excerpt.showError(failure.message)) error.textContent = failure.message;
        }
        finally { busy = false; lockButtons(); }
    }

    const dayFormat = new Intl.DateTimeFormat("zh-CN",{dateStyle:"long"});
    const timeFormat = new Intl.DateTimeFormat("zh-CN",{hour:"2-digit",minute:"2-digit",hour12:false});

    function atLatest() { return history.scrollHeight - history.clientHeight - history.scrollTop < 48; }

    function rememberVisible() {
        if (!enhanced || !localReadKey || document.hidden || abort.signal.aborted) return;
        const bounds = history.getBoundingClientRect();
        let latest = readThrough;
        for (const entry of history.querySelectorAll("[data-incoming-created]")) {
            const box = entry.getBoundingClientRect();
            if (box.top >= bounds.top && box.bottom <= bounds.bottom + 1)
                latest = Math.max(latest,Number(entry.dataset.incomingCreated));
        }
        if (latest <= readThrough) return;
        readThrough = latest;
        // Only a read-position timestamp, scoped by account/environment/contact; no message text or receipts.
        try { localStorage.setItem(localReadKey,String(readThrough)); } catch { /* Reading still works without a saved cursor. */ }
    }

    function showLatest() {
        if (jumpLatest) { newMessagesBelow = false; jumpLatest.hidden = true; }
        history.scrollTop = history.scrollHeight;
        requestAnimationFrame(() => {
            if (abort.signal.aborted) return;
            history.scrollTop = history.scrollHeight;
            rememberVisible();
        });
    }

    function renderRows(messages) {
        const previousTop = history.scrollTop;
        const previousIds = enhanced ? new Set(Array.from(history.querySelectorAll("[data-message-id]"),node => node.dataset.messageId)) : null;
        const follow = followOwnSend || history.scrollHeight - history.clientHeight - previousTop < 48;
        followOwnSend = false;
        const fragment = document.createDocumentFragment();
        const selected = excerpt.selectedIds();
        const firstLoad = enhanced && !initialPositioned && messages.length > 0;
        const firstUnread = firstLoad && readThrough > 0 ? messages.find(row => !row.own && Number(new Date(row.created)) > readThrough) : null;
        if (firstLoad) initialPositioned = true;
        if (archive) {
            archive.hidden = letters.length === 0;
            archiveSummary.textContent = `历史信件 · ${letters.length} 封`;
            if (archiveList.childElementCount !== letters.length) archiveList.replaceChildren(...letters);
        }
        let lastDay, previousMessage;
        for (const item of conversationEntries(messages,enhanced ? [] : letters)) {
            if (item.kind === "letter") { fragment.append(item.value); previousMessage = undefined; continue; }
            const row = item.value;
            const date = new Date(row.created);
            const delivery = row.own ? (enhanced ? composer.delivery(row) : row.delivered ? "已送达" : "待对方上线送达 · 本机保存") : "";
            if (native && !enhanced) {
                const entry = add(fragment,"div","","private-chat-note");
                add(entry,"small",(row.own ? "我" : "对方") + " · " + date.toLocaleString() +
                    (delivery ? " · " + delivery : ""));
                add(entry,"div",row.text);
                excerpt.decorate(entry,row,selected.has(row.id));
                continue;
            }
            const day = dayFormat.format(date);
            if (day !== lastDay) add(fragment,"div",day,"private-chat-day");
            lastDay = day;
            if (row.id === firstUnread?.id) add(fragment,"div","以下为新消息","private-chat-unread-divider");
            const entry = add(fragment,"div","",row.own ? "private-chat-entry is-own" : "private-chat-entry");
            if (enhanced) {
                entry.dataset.messageId = row.id;
                if (!row.own) entry.dataset.incomingCreated = String(Number(date));
            }
            if(row.forwarded) {
                add(entry,"small","转发内容","private-forward-badge");
                if(row.forwarded.note)add(entry,"div",row.forwarded.note,"private-forward-note");
            }
            if(row.text) add(entry,"div",row.text,"private-chat-note");
            if(enhanced)for(const file of row.files??[])attachmentViewer.render(entry,file);
            const showTime = !enhanced || !previousMessage || previousMessage.own !== row.own ||
                Math.floor(new Date(previousMessage.created).getTime()/60000) !== Math.floor(date.getTime()/60000);
            const metaText = enhanced ? [showTime ? timeFormat.format(date) : "",delivery].filter(Boolean).join(" · ")
                : (row.own ? "我 · " : "对方 · ") + timeFormat.format(date) + (delivery ? " · " + delivery : "");
            const meta = add(entry,"small",metaText,"private-chat-meta");
            if (row.own && !row.delivered) meta.classList.add("is-pending");
            excerpt.decorate(entry,row,selected.has(row.id));
            forwarding?.decorate(entry,row);
            previousMessage = row;
        }
        if (!messages.length && (enhanced || !letters.length)) add(fragment,"p",enhanced ? "暂无聊天消息" : "暂无消息","private-chat-empty");
        history.replaceChildren(fragment);
        const target = !focused && focusThread ? letters.find(node => node.dataset.letterThread === focusThread) : null;
        if (target) {
            if (archive) archive.open = true;
            target.open = true; target.scrollIntoView({block:"center"}); focused = true;
        }
        else if (firstLoad && firstUnread && !focusThread) {
            requestAnimationFrame(() => {
                if (abort.signal.aborted) return;
                history.querySelector(".private-chat-unread-divider")?.scrollIntoView({block:"start"});
                rememberVisible();
            });
        }
        else if (enhanced && (firstLoad && !focusThread || follow)) showLatest();
        else history.scrollTop = follow ? history.scrollHeight : previousTop;
        if (enhanced && !firstLoad && !follow && messages.some(row => !row.own && !previousIds.has(row.id))) {
            newMessagesBelow = true;
            jumpLatest.hidden = false;
        }
        if (enhanced && newMessagesBelow) jumpLatest.hidden = false;
    }

    function update(next) {
        const wasReady = view?.ready;
        view = next;
        updateDelivery(next);
        deviceStatus.textContent=next.ready?"本机已核对":"联系人已添加 · 本机待核对";
        document.dispatchEvent(new CustomEvent("jsh-device-verification",{detail:{id:contactId,ready:!!next.ready}}));
        pair.hidden = next.ready || !enhanced;
        conversation.hidden = false;
        status.textContent = next.ready
            ? (next.online ? "已连接 · 即时收发" : next.delivery?.own?.allowSend&&next.delivery?.peerAllowsReceive ? "对方暂不可接收 · 自动加密投递" : "对方暂不可接收 · 本机待发")
            : next.state + (next.ready && !next.online ? " 对方设备暂未接收。" : "");
        root.classList.toggle("is-ready",!!next.ready);
        root.classList.toggle("is-offline",!!next.ready && !next.online);
        error.textContent = next.error;
        composer?.update(next);
        witnessTools.hidden = !next.ready;
        deliveryHint.textContent = next.ready
            ? "收到对方设备保存确认后才显示已送达；未送达消息可查看投递状态。"
            : "双方核对配对码后可回复。";
        code.textContent = next.code?.join("  ") ?? "";
        if (enhanced && nativeRequest) {
            const latest = next.rows.reduce((last,row) => !last || new Date(row.created) > new Date(last.created) ? row : last,null);
            const presentation = {verified:!!next.ready,state:next.error ? "连接异常" : next.ready && next.online && next.sendingId ? "已连接 · 正在发送" : status.textContent,connection:next.error ? "warning" : next.ready && next.online ? "online" : "idle",
                preview:(latest?.text || latest?.files?.map(file=>file.voice ? "[语音留言]" : "[附件] "+file.name).join("、") || "").replace(/\s+/g," ").slice(0,160),
                ...(latest ? {created:new Date(latest.created).toISOString()} : {})};
            const signature = JSON.stringify(presentation);
            if (signature !== lastPresentation) {
                lastPresentation = signature;
                // Local native presentation only: this action is never sent to a server.
                void nativeRequest("local-presentation",presentation).catch(() => {});
            }
        }
        code.hidden = !next.code;
        start.hidden = !next.canStart;
        accept.hidden = !next.canAccept;
        confirm.hidden = !next.canConfirm;
        cancel.hidden = !next.canCancel;
        const rows = next.rows.map(row => row.id + row.delivered+JSON.stringify(row.mail??null)).join(",") +
            (enhanced ? ":" + next.sendingId + ":" + (next.awaitingAckIds ?? []).join(",")+":"+JSON.stringify(next.mediaProgress??{})+":"+next.peerMedia+":"+next.peerForward : "");
        if (rows !== lastRows || (!native && next.ready && !wasReady)) {
            lastRows = rows;
            renderRows(next.rows);
        }
        if (next.ready && !wasReady) void excerpt.ready();
        lockButtons();
    }

    addEventListener("pagehide",close,{once:true});
    renderRows([]);
    addEventListener("pageshow",event => { if (event.persisted) location.reload(); });
    if (window.visualViewport) {
        const viewport = window.visualViewport;
        const resize = () => {
            if (viewport.scale === 1)
                document.documentElement.style.setProperty("--private-chat-viewport",viewport.height + "px");
            else
                document.documentElement.style.removeProperty("--private-chat-viewport");
        };
        viewport.addEventListener("resize",resize,{signal:abort.signal});
        resize();
    }

    void (async () => {
        try {
            if (!native && root.dataset.readonly === "true") {
                status.textContent = "信件与通知";
                form.hidden = true;
                return;
            }
            if (!globalThis.isSecureContext || !navigator.locks || !indexedDB || !globalThis.crypto?.subtle)
                throw new Error("当前设备的安全浏览组件不可用，请更新后重新打开。");
            let id = root.dataset.contact, scope = root.dataset.scope, name = root.dataset.name;
            let request;
            if (native) {
                const bridge = window.HybridWebView;
                const context = await bridge.InvokeDotNet("Context");
                const [contact,account,...caption] = context.split("|");
                id = contact; scope = account; name = caption.join("|");
                request = async (action,input) => {
                    // Android HybridWebView transports the arguments in an HTTP header.
                    const body = JSON.stringify(input).replace(/[^\x00-\x7f]/g,
                        character => "\\u" + character.charCodeAt(0).toString(16).padStart(4,"0"));
                    const response = await bridge.InvokeDotNet("Query",[action,body]);
                    const split = response.indexOf("\n");
                    const code = Number(split < 0 ? response : response.slice(0,split));
                    if (code !== 200) throw new OlmRemoteError(code,split < 0 ? "操作暂不可用。" : response.slice(split+1));
                    return JSON.parse(response.slice(split+1));
                };
                nativeRequest = request;
                const productContext=await request("consultation",{}).catch(()=>({}));
                orderWitness=productContext.order ?? null;
                if(productContext.name){root.dataset.consultation=productContext.name;consultation.textContent="咨询商品："+productContext.name;consultation.hidden=false;}
                const legacy = await request("letters",{}).catch(failure => {
                    error.textContent = "历史信件暂不可读取。已配对设备仍可保存离线留言。";
                    return {thread:null,rows:[]};
                });
                focusThread = legacy.thread;
                letters = legacy.rows.map(row => {
                    const card = document.createElement("details");
                    card.className = "conversation-letter";
                    card.dataset.letterId = row.id;
                    card.dataset.letterThread = row.threadId;
                    card.dataset.letterCreated = row.createdOnUtc;
                    card.open = row.threadId === focusThread;
                    const summary = add(card,"summary",(row.isSystem ? "通知" : "历史信件") + " · " + row.subject);
                    add(summary,"small",row.fromName + " · " + new Date(row.createdOnUtc).toLocaleString());
                    add(card,"p",row.text,"conversation-letter-body");
                    for (const file of row.attachments)
                        button(card,file.fileName,() => request("letters-file",{id:file.id}));
                    if (row.isIncoming && !row.isRead)
                        button(card,"标为已读",async () => { await request("letters-read",{thread:row.threadId});
                            row.isRead = true; card.querySelectorAll("button").forEach(node => {if(node.textContent==="标为已读") node.remove();}); });
                    return card;
                });
                renderRows([]);
                if (!id) { status.textContent = "双方同意添加联系人并核对配对码后可回复；平台通知仅供查看。"; form.hidden = true; return; }
            } else {
                const token = root.querySelector("[name=__RequestVerificationToken]").value;
                request = async (action,input) => {
                    const response = await fetch("/messages/private-chat-command/" + id + "/" + action,{
                        method:"POST", cache:"no-store", signal:abort.signal, redirect:"manual",
                        headers:{"Content-Type":"application/json","RequestVerificationToken":token,"X-Chat-Token":root.dataset.token},
                        body:JSON.stringify(input)
                    });
                    if (!response.ok) {
                        const details = await response.json().catch(() => ({}));
                        throw new OlmRemoteError(response.type === "opaqueredirect" ? 401 : response.status,
                            details.detail || "聊天连接暂不可用。");
                    }
                    return response.json();
                };
            }
            if (title) title.textContent = name;
            if(root.dataset.consultation&&!text.value)text.value="咨询商品："+root.dataset.consultation.slice(0,180)+"\n";
            contactId = id.toLowerCase();
            const localScope = "jsh-olm:" + scope + ":" + id.toLowerCase();
            if (enhanced) {
                composer.setScope(scope);
                localReadKey = localScope + ":read-position";
                try { readThrough = Number(localStorage.getItem(localReadKey)) || 0; } catch { readThrough = 0; }
                const webRequest=async(target,action,input,signal)=>{
                    const response=await fetch("/messages/private-chat-command/"+target.id+"/"+action,{
                        method:"POST",cache:"no-store",redirect:"manual",signal,
                        headers:{"Content-Type":"application/json","RequestVerificationToken":root.querySelector("[name=__RequestVerificationToken]").value,"X-Chat-Token":target.token},
                        body:JSON.stringify(input)});
                    if(!response.ok)throw new OlmRemoteError(response.type==="opaqueredirect"?401:response.status,"目标会话连接暂不可用，请重新打开。");
                    return response.json();
                };
                forwardManager=forwardingOutboxes({scope,source:contactId,current:()=>view,signal:abort.signal,
                    targets:async()=>{
                        if(native)return request("forward-targets",{});
                        const response=await fetch("/messages/private-forward-targets/"+id,{method:"POST",cache:"no-store",redirect:"manual",signal:abort.signal,
                            headers:{"RequestVerificationToken":root.querySelector("[name=__RequestVerificationToken]").value,"X-Chat-Token":root.dataset.token}});
                        if(!response.ok)throw new OlmRemoteError(response.type==="opaqueredirect"?401:response.status,"联系人暂不可读取，请重新打开会话。");
                        return response.json();
                    },
                    rpc:native?(target,action,input)=>request("forward-olm",{contactId:target.id,action,input}):webRequest});
                // Surface initialization errors on use, rather than an unhandled rejection while reading.
                forwardManager.catch(()=>{});
            }
            await navigator.locks.request(localScope,{ifAvailable:true},async lock => {
                if (!lock) throw new Error("这台设备已打开此会话，请返回原窗口。");
                await openPrivateChat(localScope,request,update,abort.signal,{media:enhanced,forwarding:enhanced});
            });
        } catch (failure) {
            if (!abort.signal.aborted) {
                const message = failure.message || String(failure);
                const otherDevice = !native && message.includes("另一台设备配对");
                status.textContent = native ? "私密会话未打开。" : otherDevice ? "其他设备已配对" : "私密会话不可用";
                error.textContent = otherDevice ? "此会话已在其他设备配对，请在原设备打开。" : message;
                if (enhanced && nativeRequest)
                    void nativeRequest("local-presentation",{state:"会话需处理",connection:"warning",preview:""}).catch(() => {});
            }
        }
    })();
}
