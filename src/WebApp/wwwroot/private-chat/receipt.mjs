export function receiptElapsed(start, end) {
    let seconds = Math.floor(Date.parse(end) / 1000) - Math.floor(Date.parse(start) / 1000);
    if (!Number.isFinite(seconds) || seconds < 0) return "未提供";
    const parts = [];
    for (const [unit, span] of [["天",86400],["小时",3600],["分",60],["秒",1]]) {
        const count = Math.floor(seconds / span);
        if (count || unit === "秒" && !parts.length) parts.push(`${count} ${unit}`);
        seconds %= span;
    }
    return parts.join(" ");
}

const role = line => line.fromInitiator ? "发起方" : "接收方";
const format = value => value ? new Date(value).toLocaleString("zh-CN",{hour12:false}) : "未提供";

export function receiptText(record) {
    const details = record.case;
    return ["聊天片段见证记录", `双方已确认 · ${record.lines.length} 条已存证片段`,
        `见证编号：${details.id}`, `发起方确认：${format(details.requestedOnUtc)}`,
        `接收方确认：${format(details.confirmedOnUtc)}`,
        `双方确认间隔：${receiptElapsed(details.requestedOnUtc,details.confirmedOnUtc)}`, "",
        ...record.lines.flatMap((line,index) => [`片段 #${index+1} · ${role(line)}`,line.text,"原始发送时间：未提供", ""])
    ].join("\r\n");
}

export function renderReceipt(body, record, add, button, actions) {
    const details = record.case;
    const shortId = details.id.slice(0,8) + "-…-" + details.id.slice(-4);
    const panel = add(body,"section","","excerpt-receipt-panel");
    const heading = add(panel,"div","","excerpt-receipt-bar");
    const summary = add(heading,"div","","excerpt-receipt-summary");
    add(summary,"strong","见证记录");
    const caption = add(summary,"small",`${record.lines.length} 条片段 · 双方已确认`);
    const controls = add(heading,"div","","excerpt-receipt-controls");
    const content = add(panel,"div","","excerpt-receipt-content");
    content.id = "excerpt-receipt-content";
    const setCollapsed = collapsed => {
        content.hidden = footer.hidden = collapsed;
        collapse.disabled = collapsed;
        expand.disabled = !collapsed;
        for (const control of [collapse,expand]) control.setAttribute("aria-expanded",String(!collapsed));
        caption.textContent = `${collapsed ? shortId + " · " : ""}${record.lines.length} 条片段 · 双方已确认`;
        if (collapsed) expand.focus(); else collapse.focus();
    };
    const collapse = button(controls,"↙",() => setCollapsed(true));
    const expand = button(controls,"↗",() => setCollapsed(false));
    for (const [control,label] of [[collapse,"收起记录内容"],[expand,"展开记录内容"]]) {
        control.title = label;
        control.setAttribute("aria-label",label);
        control.setAttribute("aria-controls",content.id);
        control.setAttribute("aria-expanded","true");
    }
    expand.disabled = true;

    const status = add(content,"section","","excerpt-receipt-card excerpt-receipt-status");
    add(status,"span","✓","excerpt-receipt-seal").setAttribute("aria-hidden","true");
    const statusText = add(status,"div");
    add(statusText,"strong","平台已保存以下片段");
    add(statusText,"small",`共 ${record.lines.length} 条 · 发起方与接收方均已完成确认`);

    const evidence = add(content,"section","","excerpt-receipt-card");
    add(evidence,"h3","见证信息");
    const idRow = add(evidence,"div","","excerpt-receipt-id-row");
    add(idRow,"code",shortId,"excerpt-receipt-id-short");
    button(idRow,"复制编号",() => actions.copy(details.id));
    const toggleId = button(idRow,"展开全号",() => {
        fullId.hidden = !fullId.hidden;
        toggleId.textContent = fullId.hidden ? "展开全号" : "收起全号";
        toggleId.setAttribute("aria-expanded",String(!fullId.hidden));
    });
    const fullId = add(evidence,"code",details.id,"excerpt-receipt-id-full");
    fullId.id = "excerpt-receipt-full-id";
    fullId.hidden = true;
    toggleId.setAttribute("aria-expanded","false");
    toggleId.setAttribute("aria-controls",fullId.id);
    const timeline = add(evidence,"ol","","excerpt-receipt-timeline");
    for (const [label,date] of [["发起方确认",details.requestedOnUtc],["接收方确认",details.confirmedOnUtc]]) {
        const item = add(timeline,"li");
        add(item,"small",label);
        const time = add(item,"time",format(date));
        if (date) time.dateTime = date;
    }
    const interval = add(evidence,"p","双方确认间隔 ","excerpt-receipt-interval");
    add(interval,"strong",receiptElapsed(details.requestedOnUtc,details.confirmedOnUtc));

    const fragmentHeader = add(content,"div","","excerpt-receipt-fragment-header");
    add(fragmentHeader,"h3","已存证片段");
    add(fragmentHeader,"small","按保存顺序展示");
    for (const [index,line] of record.lines.entries()) {
        const card = add(content,"article","","excerpt-receipt-card excerpt-receipt-fragment");
        const identity = add(card,"div","","excerpt-receipt-fragment-author");
        const own = line.fromInitiator === details.initiatedByMe;
        add(identity,"span",own ? "我" : "对","excerpt-receipt-avatar").setAttribute("aria-hidden","true");
        const author = add(identity,"div");
        add(author,"strong",own ? "我" : "对方");
        add(author,"small",role(line));
        add(identity,"span",`#${index+1}`,"excerpt-receipt-fragment-number");
        const tagged = /^(【[^】\r\n]{1,32}】)(.*)$/s.exec(line.text);
        if (tagged) add(card,"span",tagged[1],"excerpt-receipt-tag");
        add(card,"p",tagged ? tagged[2] : line.text,"excerpt-receipt-text");
        add(card,"small","原始发送时间：未提供","excerpt-receipt-fragment-meta");
    }

    const footer = add(body,"div","","excerpt-receipt-actions");
    button(footer,"导出记录",() => actions.export(details.id,receiptText(record))).classList.add("excerpt-receipt-primary");
    button(footer,"打印 / 存 PDF",actions.print);
    button(footer,"返回见证列表",actions.back);
}
