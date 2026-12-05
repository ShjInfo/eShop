import {renderReceipt} from "./receipt.mjs";

const maxLines = 10;
const maxLength = 6000;
const encoder = new TextEncoder();

export async function excerptDigest(contact, id, lines) {
    const manifest = lines.map(line => `${line.id}:${line.fromInitiator ? 1 : 0}:` +
        btoa(String.fromCharCode(...encoder.encode(line.text))) + "\n").join("");
    const hash = await crypto.subtle.digest("SHA-256",encoder.encode(`jsh-chat-excerpt-v1\n${contact}\n${id}\n${manifest}`));
    return Array.from(new Uint8Array(hash),byte => byte.toString(16).padStart(2,"0")).join("").toUpperCase();
}

export function mountExcerpt(conversation, contact, add, button, current, renderRows, signal, localAction, compact = false, orderContext = () => null) {
    const tools = add(conversation,"div","","chat-excerpt-tools");
    function toggleSelection() {
        selecting = !selecting;
        first = last = undefined;
        redraw();
    }
    const choose = button(tools,"选择见证片段",toggleSelection);
    const review = button(tools,"核对所选片段",startPreview);
    const open = button(tools,"聊天片段见证",openCases);
    const hint = add(tools,"small");
    let menu, menuLabel, cancelSelection;
    if (compact) {
        menu = add(tools,"details","","chat-excerpt-menu");
        menuLabel = add(menu,"summary","见证");
        const choices = add(menu,"div","","chat-excerpt-choices");
        choices.append(choose,open);
        for (const action of [choose,open]) action.addEventListener("click",() => { menu.open = false; });
        cancelSelection = button(tools,"取消选择",toggleSelection);
        cancelSelection.hidden = true;
        tools.prepend(menu);
        tools.addEventListener("keydown",event => {if(event.key === "Escape") menu.open = false;},{signal});
    }
    const dialog = add(conversation,"dialog","","chat-excerpt-dialog");
    const header = add(dialog,"div","","chat-excerpt-header");
    const title = add(header,"h2","聊天片段见证");
    title.id = "chat-excerpt-title";
    const receiptChip = add(header,"span","✓ 双方已确认","excerpt-receipt-chip");
    receiptChip.hidden = true;
    dialog.setAttribute("aria-labelledby",title.id);
    button(header,"关闭",() => dialog.close());
    const notice = add(dialog,"p");
    notice.setAttribute("role","status");
    const body = add(dialog,"div");
    let selecting = false, first, last, request, lastSelection, fetching = false, generation = 0;

    const rows = () => current()?.rows ?? [];
    const call = (action,input) => current().excerpt(action,input);
    const belongsToOrder = row => {
        const order = orderContext();
        return !order || row.order && ["purpose","shopId","orderId","version"].every(key => row.order[key] === order[key]);
    };
    const selected = () => {
        if (!selecting || !first) return [];
        const items = rows();
        const start = items.findIndex(row => row.id === first);
        if (start < 0) return [];
        const end = last ? items.findIndex(row => row.id === last) : start;
        return end < 0 ? [] : items.slice(Math.min(start,end),Math.max(start,end)+1);
    };
    const canWitness = items => items.length > 0 && items.length <= maxLines &&
        items.every(row => row.delivered && !row.files?.length && !row.forwarded) && items.reduce((sum,row) => sum + row.text.length,0) <= maxLength;
    const linesFor = (items, initiator) => items.map(row => ({
        id:row.id, fromInitiator:row.own === initiator, text:row.text
    }));

    function redraw() {
        const items = selected();
        choose.textContent = selecting ? "取消选择" : "选择见证片段";
        tools.classList.toggle("is-selecting",selecting);
        if (menu) { menu.hidden = selecting; cancelSelection.hidden = !selecting; }
        review.hidden = !selecting || !canWitness(items);
        hint.textContent = selecting ? (items.length ? `已选 ${items.length} 条 · 可再点一条确定范围（最多 10 条）`
            : "点选一条消息，或点选起止两条消息。") : "";
        renderRows();
    }

    function prepare(titleText) {
        generation++;
        dialog.classList.remove("is-receipt");
        receiptChip.hidden = true;
        title.textContent = titleText;
        notice.textContent = "";
        body.replaceChildren();
        if (!dialog.open) dialog.showModal();
    }

    function showLines(lines, initiatedByMe) {
        const preview = add(body,"div","","chat-excerpt-preview");
        for (const line of lines) {
            const entry = add(preview,"div","","private-chat-note");
            add(entry,"small",line.fromInitiator === initiatedByMe ? "我" : "对方");
            add(entry,"div",line.text);
        }
    }

    async function startPreview() {
        const items = selected();
        if (!canWitness(items)) return;
        const lines = linesFor(items,true);
        const selection = lines.map(line => line.id).join(",");
        if (selection !== lastSelection || !request) request = crypto.randomUUID();
        lastSelection = selection;
        const id = request;
        prepare("核对见证片段");
        const order = orderContext();
        if (order) add(body,"p",`本次见证仅用于订单 ${order.orderId} · 版本 ${order.version}`);
        showLines(lines,true);
        add(body,"p","发起时只提交片段指纹。对方在本机核对并同意后，平台才保存以上消息和确认记录。平台可读取这份双方确认的见证内容，普通私聊的端到端加密保护不适用于这份托管记录。");
        button(body,"同意并发起见证",async () => {
            const digest = await excerptDigest(contact(),id,lines);
            await call("start",{id,digest,count:lines.length,order});
            request = first = last = undefined;
            selecting = false;
            redraw();
            await openCases();
        });
    }

    const status = row => ({Pending:row.initiatedByMe ? "待对方确认" : "待我确认",
        Witnessed:"已见证", Declined:"已拒绝", Withdrawn:"已撤回", Expired:"已过期"})[row.state];
    const format = timestamp => new Date(timestamp).toLocaleString("zh-CN");

    async function openCases() {
        prepare("聊天片段见证");
        button(body,"刷新记录",openCases);
        const list = add(body,"div");
        const records = (await call("list",{})).filter(belongsToOrder);
        if (!records.length) add(list,"p","暂无聊天片段见证。");
        for (const row of records) {
            const card = add(list,"section","","chat-excerpt-case");
            card.dataset.witnessId = row.id;
            card.dataset.witnessDigest = row.digest;
            add(card,"strong",`${status(row)} · ${row.count} 条消息`);
            add(card,"div",format(row.requestedOnUtc));
            if (row.order) add(card,"p",`订单 ${row.order.orderId} · 版本 ${row.order.version} · 见证编号 ${row.id} · 片段指纹 ${row.digest}`);
            if (row.state === "Pending") {
                if (!row.initiatedByMe) button(card,"在本机核对",() => confirmPreview(row));
                const action = row.initiatedByMe ? "withdraw" : "decline";
                button(card,row.initiatedByMe ? "撤回" : "拒绝",async () => {
                    await call(action,{id:row.id});
                    await openCases();
                });
            }
            if (row.state === "Witnessed") button(card,"查看见证记录",() => receipt(row));
        }
        showPending(records);
    }

    async function confirmPreview(row) {
        prepare("在本机核对片段");
        button(body,"返回见证列表",openCases);
        notice.textContent = "正在本机查找对方选中的片段…";
        const local = rows().slice();
        const expectedGeneration = generation;
        if (row.order) add(body,"p",`确认后仅用于订单 ${row.order.orderId} · 版本 ${row.order.version}`);
        let match;
        for (let offset = 0; offset + row.count <= local.length && !match; offset += 24) {
            if (signal.aborted || generation !== expectedGeneration || !dialog.open) return;
            const windows = [];
            for (let index = offset; index < offset + 24 && index + row.count <= local.length; index++) {
                const items = local.slice(index,index+row.count);
                if (canWitness(items)) windows.push(linesFor(items,false));
            }
            const checks = await Promise.all(windows.map(lines => excerptDigest(contact(),row.id,lines)));
            match = windows[checks.indexOf(row.digest)];
        }
        if (signal.aborted || generation !== expectedGeneration || !dialog.open) return;
        if (!match) {
            notice.textContent = "本机没有找到与发起方一致的片段。请在原配对设备打开私聊，待消息补送后重新核对。";
            return;
        }
        notice.textContent = "片段指纹一致。请阅读以下消息，再决定是否同意交给平台保存和读取；仅提交这段已核对的内容。";
        showLines(match,false);
        button(body,"同意保存这段对话",async () => {
            await call("confirm",{id:row.id,lines:match});
            await receipt(row);
        });
    }

    async function receipt(row) {
        prepare("聊天片段见证记录");
        button(body,"返回见证列表",openCases);
        const expectedGeneration = generation;
        const record = await call("receipt",{id:row.id});
        if (!dialog.open || generation !== expectedGeneration || signal.aborted) return;
        body.replaceChildren();
        dialog.classList.add("is-receipt");
        receiptChip.hidden = false;
        renderReceipt(body,record,add,button,{
            back:openCases,
            copy:async id => {
                try {
                    if (localAction) await localAction("receipt-copy",{id});
                    else await navigator.clipboard.writeText(id);
                    notice.textContent = "见证编号已复制。";
                } catch { notice.textContent = "复制失败，请展开全号后手动复制。"; }
            },
            export:async (id,text) => {
                if (localAction) {
                    const saved = await localAction("receipt-export",{id,text});
                    notice.textContent = saved ? "记录已导出为文本文件。" : "未保存导出文件。";
                    return;
                }
                const href = URL.createObjectURL(new Blob([text],{type:"text/plain;charset=utf-8"}));
                const link = Object.assign(document.createElement("a"),{href,download:`聊天片段见证记录-${id}.txt`});
                body.append(link);
                link.click();
                link.remove();
                setTimeout(() => URL.revokeObjectURL(href),1000);
                notice.textContent = "已生成记录导出文件。";
            },
            print:async () => {
                if (localAction) {
                    if (!await localAction("receipt-print",{})) notice.textContent = "当前设备无法打开打印窗口。";
                } else window.print();
            }
        });
    }

    function showPending(records) {
        const count = records.filter(row => belongsToOrder(row) && row.state === "Pending" && !row.initiatedByMe).length;
        open.textContent = count ? `聊天片段见证 · ${count} 条待确认` : "聊天片段见证";
        if (menuLabel) {
            const label=count ? `见证 · ${count} 条待确认` : "见证";
            if(menuLabel.classList.contains("composer-icon")) {
                menuLabel.title=label;menuLabel.setAttribute("aria-label",label);
                menuLabel.querySelector(".composer-icon-label").textContent=label;
            } else menuLabel.textContent=label;
        }
    }

    async function poll() {
        if (fetching || signal.aborted || !current()?.ready || document.hidden) return;
        fetching = true;
        try { showPending(await call("list",{})); }
        catch { /* The records dialog reports failures on demand. */ }
        finally { fetching = false; }
    }
    const timer = setInterval(poll,12000);
    signal.addEventListener("abort",() => {
        clearInterval(timer);
        if (dialog.open) dialog.close();
        body.replaceChildren();
    },{once:true});
    dialog.addEventListener("close",() => {
        generation++;
        body.replaceChildren();
        notice.textContent = "";
    });
    review.hidden = true;

    return {
        selectedIds: () => new Set(selected().map(row => row.id)),
        decorate(entry,row,picked) {
            if (!selecting || !row.delivered || row.files?.length || row.forwarded) return;
            const toggle = button(entry,picked ? "已选" : "选入片段",() => {
                if (first && !last) last = row.id;
                else { first = row.id; last = undefined; }
                redraw();
                conversation.querySelector(`[data-excerpt-message="${row.id}"]`)?.focus({preventScroll:true});
            });
            toggle.classList.add("chat-excerpt-mark");
            toggle.dataset.excerptMessage = row.id;
            toggle.setAttribute("aria-pressed",String(picked));
            if (picked) entry.classList.add("chat-excerpt-selected");
        },
        ready:poll,
        showError(message) {
            if (!dialog.open) return false;
            notice.textContent = message;
            return true;
        }
    };
}
