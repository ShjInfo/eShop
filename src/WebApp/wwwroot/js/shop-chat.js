(() => {
    const root = document.querySelector('[data-shop-chat]');
    const list = document.querySelector('[data-chat-list]');
    const account = document.querySelector('[data-message-account]')?.dataset.messageAccount;
    if (!account) return;
    let stopped = false, stream, retry;
    function connect() {
        if (stopped) return;
        stream = new EventSource('/messages/chat-live');
        stream.addEventListener('ready', changed);
        stream.addEventListener('changed', changed);
        stream.onerror = () => {
            if (connection) connection.textContent = '重新连接中，消息已保存';
            stream.close(); retry = setTimeout(connect, 4000);
        };
    }
    const connection = root?.querySelector('[data-chat-connection]');
    function changed() {
        window.dispatchEvent(new Event('private-message-changed'));
        if (connection) connection.textContent = '实时连接';
        if (root) refresh().catch(report);
        if (list && document.visibilityState === 'visible') refreshList();
    }
    async function refreshList() {
        try {
            const response = await fetch('/messages/chat-list', { cache: 'no-store', redirect: 'manual', headers: { 'X-Chat-Token': list.dataset.token } });
            if (!response.ok) { if ([401, 403, 409].includes(response.status) || response.type === 'opaqueredirect') { list.querySelector('[data-chat-list-items]').replaceChildren(); stopped = true; stream?.close(); } return; }
            const rows = await response.json(), items = list.querySelector('[data-chat-list-items]');
            const nodes = rows.map(row => {
                const a = document.createElement('a'); a.className = 'workspace-panel chat-list-item'; a.href = `/messages/chat/${row.id}`;
                for (const [tag, text] of [['strong', `${row.shopName} · ${row.isCustomer ? '店主' : row.customerName}${row.unread ? ` · ${row.unread > 99 ? '...' : row.unread}条未读` : ''}`], ['span', row.preview]]) { const n = document.createElement(tag); n.textContent = text; a.append(n); }
                return a;
            }); items.replaceChildren(...nodes);
        } catch { }
    }
    window.addEventListener('pagehide', () => { stopped = true; stream?.close(); clearTimeout(retry); });
    connect();
    if (!root) return;
    const id = root.dataset.id, token = root.dataset.token;
    const csrf = root.querySelector('input[name="__RequestVerificationToken"]').value;
    const compose = root.querySelector('form[data-chat-compose]'), editor = compose.querySelector('textarea');
    const fileInput = root.querySelector('[data-chat-files]'), fileNames = root.querySelector('[data-chat-file-names]');
    const messages = root.querySelector('[data-chat-messages]'), addresses = root.querySelector('[data-chat-addresses]');
    const status = root.querySelector('[data-chat-status]'), older = root.querySelector('[data-chat-older]');
    let draft, snapshot, timer, queue = Promise.resolve(), loading = false, pending = null, productSent = false;
    const shown = new Map();
    function report(error) { status.textContent = error.message || '服务暂不可用，内容保留，请稍后重试。'; }
    async function api(action, body, query = '') {
        const response = await fetch(`/messages/chat-api/${id}/${action}${query}`, {
            method: body === undefined ? 'GET' : 'POST', cache: 'no-store', credentials: 'same-origin', redirect: 'manual',
            headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': csrf, 'X-Chat-Token': token },
            body: body === undefined ? undefined : JSON.stringify(body)
        });
        if (!response.ok) {
            let value; try { value = await response.json(); } catch { }
            if ([401, 403].includes(response.status) || response.status === 409 && body === undefined || response.type === 'opaqueredirect') { stopped = true; stream?.close(); messages.replaceChildren(); addresses.replaceChildren(); editor.value = ''; compose.hidden = true; }
            const error = new Error(value?.detail || '请求未完成，请核对登录状态后刷新。'); error.status = response.status; throw error;
        }
        return response.json();
    }
    function el(tag, text, cls) { const node = document.createElement(tag); if (text) node.textContent = text; if (cls) node.className = cls; return node; }
    function button(text, action) { const node = el('button', text, 'workspace-button'); node.type = 'button'; node.onclick = async () => { node.disabled = true; try { await action(); } catch (e) { report(e); } finally { node.disabled = false; } }; return node; }
    function render(value, prepend = false) {
        const nearBottom = messages.scrollHeight - messages.scrollTop - messages.clientHeight < 80;
        if (!prepend) {
            const floor = value.snapshot.messages[0]?.sequence ?? -Infinity, returned = new Set(value.snapshot.messages.map(m => m.id));
            for (const [key, box] of shown) if (Number(box.dataset.sequence) >= floor && !returned.has(key)) shown.delete(key);
        }
        for (const m of value.snapshot.messages) {
            const prior = shown.get(m.id);
            if (prior) { prior.querySelector('small').textContent = `${m.fromName} · ${new Date(m.createdOnUtc).toLocaleString()}${!m.isIncoming ? (m.isRead ? ' · 已读' : ' · 已发送') : ''}`; continue; }
            const box = el('article', '', `chat-bubble ${m.isIncoming ? 'incoming' : 'outgoing'}`); box.dataset.sequence = m.sequence;
            box.append(el('small', `${m.fromName} · ${new Date(m.createdOnUtc).toLocaleString()}${!m.isIncoming ? (m.isRead ? ' · 已读' : ' · 已发送') : ''}`), el('p', m.text));
            for (const f of m.attachments) {
                const link = el('a', f.fileName); link.href = value.files[f.id]; link.target = '_blank'; link.rel = 'noopener noreferrer'; box.append(link);
                if (/\.(png|jpe?g)$/i.test(f.fileName)) {
                    const image = el('img'); image.src = link.href; image.alt = f.fileName; image.loading = 'lazy'; box.append(image);
                    box.append(button('识别图片收货信息', () => recognize(m.id, f.id)));
                }
            }
            if (m.text) box.append(button('识别文字收货信息', () => recognize(m.id)));
            shown.set(m.id, box);
        }
        messages.replaceChildren(...[...shown.values()].sort((a, b) => Number(a.dataset.sequence) - Number(b.dataset.sequence)));
        if (!prepend && nearBottom) messages.scrollTop = messages.scrollHeight;
        for (const candidate of value.snapshot.addresses) renderAddress(candidate, value.snapshot.conversation.isCustomer);
        if (!prepend) snapshot = value.snapshot;
        older.hidden = !value.snapshot.hasMore;
    }
    async function refresh() {
        if (loading || stopped) return;
        loading = true;
        try {
            const value = await api('state'); render(value);
            if (!document.hidden && value.snapshot.messages.length) await api('read', { through: value.snapshot.messages.at(-1).sequence });
        } finally { loading = false; }
    }
    older.onclick = async () => { try { const first = Math.min(...[...shown.values()].map(n => Number(n.dataset.sequence))); render(await api('state', undefined, `?before=${first}`), true); } catch (e) { report(e); } };
    async function recognize(messageId, attachmentId = null) {
        if (!confirm('从这条消息识别收货信息？结果仅作为候选，核对并确认订单后才会应用。图片由平台本地识别。')) return;
        const value = await api('recognize', { messageId, attachmentId, confirmed: true });
        renderAddress(value, snapshot.conversation.isCustomer); addresses.parentElement.open = true;
    }
    function renderAddress(c, isCustomer) {
        const old = addresses.querySelector(`[data-candidate="${c.id}"]`);
        if (old?.dataset.revision === `${c.revision}/${c.state}`) return;
        const card = el('section', '', 'chat-address'); card.dataset.candidate = c.id; card.dataset.revision = `${c.revision}/${c.state}`;
        card.append(el('strong', c.state === 'Applied' ? '已确认用于订单' : '待核对的收货信息'), el('p', c.warning || '请逐项核对姓名、电话及完整地址。'));
        card.append(button('查看来源消息', () => { const source = shown.get(c.messageId); if (source) source.scrollIntoView({ block: 'center', behavior: 'smooth' }); else report(new Error('请加载更早消息查看来源。')); }));
        const entries = {};
        for (const [key, label] of [['recipient', '收货人'], ['phone', '联系电话'], ['address', '收货地址']]) {
            const wrapper = el('label', label), field = el(key === 'address' ? 'textarea' : 'input'); field.value = c.fields[key]; field.disabled = c.state === 'Applied'; entries[key] = field; wrapper.append(field); card.append(wrapper);
        }
        const fields = () => Object.fromEntries(Object.entries(entries).map(([key, field]) => [key, field.value]));
        if (c.state !== 'Applied') {
            card.append(button('保存核对后的候选', async () => renderAddress(await api('edit', { candidate: c.id, revision: c.revision, fields: fields() }), isCustomer)));
            if (!isCustomer) card.append(el('p', '由客户本人选择订单并确认应用。'));
            else {
                const orders = el('select'), original = el('p'), consent = el('input'); consent.type = 'checkbox';
                orders.append(new Option('请选择本店尚未发货的配送订单', ''));
                const check = el('label', '我已核对新旧地址，确认用于所选订单'); check.prepend(consent);
                card.append(button('选择可修改的订单', async () => {
                    const rows = await api('orders'); orders.replaceChildren(new Option('请选择本店尚未发货的配送订单', ''));
                    for (const row of rows) { const option = new Option(row.orderNumber, row.id); option.dataset.revision = row.revision; option.dataset.address = row.shippingAddress; orders.append(option); }
                    if (!rows.length) original.textContent = '暂无可修改的配送订单。';
                }), orders, original, check, button('确认用于订单', async () => {
                    const selected = orders.selectedOptions[0];
                    if (!selected?.value || !consent.checked) throw new Error('请选择订单并勾选核对确认。');
                    if (!confirm(`将订单 ${selected.textContent} 的收货信息更新为：\n${Object.values(fields()).join('\n')}\n请确认。`)) return;
                    await api('apply', { candidate: c.id, revision: c.revision, fields: fields(), orderId: selected.value, orderRevision: Number(selected.dataset.revision), confirmed: true });
                    status.textContent = '收货信息已更新，回执已保存。'; await refresh();
                }));
                orders.onchange = () => {
                    let text = ''; try { const f = JSON.parse(orders.selectedOptions[0]?.dataset.address || '{}'); text = [f.recipient || f.Recipient, f.phone || f.Phone, f.address || f.Address].filter(Boolean).join(' · '); } catch { text = '原地址暂不可预览，请到订单核对。'; }
                    original.textContent = `原收货信息：${text}`; consent.checked = false;
                };
            }
        }
        if (old) old.replaceWith(card); else addresses.append(card);
    }
    function save() {
        const text = editor.value;
        queue = queue.catch(() => {}).then(async () => {
            if (!draft) return;
            draft = await api('draft', { ...draft, text, requestId: pending?.id || crypto.randomUUID() });
            status.textContent = '文字草稿已保存。附件需在当前窗口发送。';
        });
        return queue;
    }
    editor.oninput = () => { if (pending) return; clearTimeout(timer); timer = setTimeout(() => save().catch(report), 900); };
    fileInput.onchange = () => { fileNames.textContent = [...fileInput.files].map(f => f.name).join('、'); };
    editor.onkeydown = e => { if (e.ctrlKey && e.key === 'Enter') { e.preventDefault(); compose.requestSubmit(); } };
    compose.onsubmit = async e => {
        e.preventDefault(); clearTimeout(timer);
        const controls = [...compose.querySelectorAll('button,input,textarea')]; controls.forEach(n => n.disabled = true);
        try {
            await queue;
            if (!pending) {
                const files = [...fileInput.files]; if (files.length > 6 || files.reduce((s, f) => s + f.size, 0) > 20 * 1024 * 1024) throw new Error('附件最多6个，总大小不超过20MB。');
                if (!editor.value.trim() && !files.length) throw new Error('请输入消息或选择附件。');
                const uploads = await Promise.all(files.map(f => new Promise((resolve, reject) => { const reader = new FileReader(); reader.onerror = reject; reader.onload = () => resolve({ fileName: f.name, content: reader.result.split(',')[1] }); reader.readAsDataURL(f); })));
                const productId = Number(root.dataset.product) || null;
                pending = { id: draft.requestId, text: (productId && !productSent ? `关于商品 #${productId}\n` : '') + editor.value, files: uploads, productId };
            }
            await api('send', pending); productSent = true; editor.value = ''; fileInput.value = ''; fileNames.textContent = ''; pending = null;
            await save(); status.textContent = '已发送'; await refresh();
        } catch (error) { if (error.status >= 400 && error.status < 500) pending = null; report(error); if (pending) status.textContent += ' 发送结果未确认，可按原内容重试。'; }
        finally { controls.forEach(n => n.disabled = false); if (pending) { editor.disabled = true; fileInput.disabled = true; } }
    };
    document.addEventListener('visibilitychange', () => { if (!document.hidden) refresh().catch(report); });
    const fallback = setInterval(() => { if (!document.hidden) refresh().catch(report); }, 15000);
    window.addEventListener('pagehide', () => clearInterval(fallback));
    (async () => { draft = await api('draft'); editor.value = draft.text; await refresh(); })().catch(report);
})();
