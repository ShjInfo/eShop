(function (global) {
    "use strict";
    // Estimates are for display only. The protected server quote is the authority for checkout.
    function changeLine(cart, product, quantity) {
        if (!Number.isSafeInteger(product.id) || product.id <= 0 || !Number.isSafeInteger(quantity) || quantity < 0 || quantity > 100000)
            throw new Error("商品数量应为1至100000的整数。");
        if (quantity === 0) { cart.delete(product.id); return; }
        if (product.trackInventory && Number.isFinite(product.available) && quantity > product.available)
            throw new Error("本单数量超过当前可售库存，请刷新核对。");
        if (!cart.has(product.id) && cart.size >= 100) throw new Error("本单最多100种商品。");
        cart.set(product.id, { product, quantity, overridePrice: cart.get(product.id)?.overridePrice ?? null });
    }
    function estimate(cart) { return [...cart.values()].reduce((n, l) => n + (l.overridePrice ?? l.product.price) * l.quantity, 0); }
    function lineFields(cart) {
        const fields = { "body.lines.__count": String(cart.size) };
        [...cart.values()].forEach((line, i) => {
            const prefix = `body.lines.${i}`;
            fields[`${prefix}.__present`] = "true";
            fields[`${prefix}.productId`] = String(line.product.id);
            fields[`${prefix}.quantity`] = String(line.quantity);
            fields[`${prefix}.overridePrice`] = line.overridePrice === null ? "" : String(line.overridePrice);
        });
        return fields;
    }
    if (typeof module === "object" && module.exports) module.exports = { changeLine, estimate, lineFields };
    if (!global.document) return;
    const root = document.querySelector("[data-pos-workspace]");
    if (!root) return;
    const one = s => root.querySelector(s), all = s => [...root.querySelectorAll(s)];
    const form = one("[data-pos-form]"), payment = one("[data-pos-payment]"), camera = one("[data-pos-camera]");
    const search = one("[data-pos-search]"), cart = new Map(), products = new Map();
    const field = name => form.elements.namedItem(name);
    const money = value => `¥${Number(value || 0).toFixed(2)}`;
    let generation = 0, busy = false, pending = null, reviewed = null, mode = "sale", done = false;
    let searchRequest = null, searchSequence = 0, stream = null, cameraTimer = null, cameraGeneration = 0, options = null;
    const lastScans = new Map();
    let pendingScan = null;
    const recoveryKey = root.dataset.recoveryKey;

    function el(tag, text, cls) {
        const node = document.createElement(tag);
        if (text !== undefined) node.textContent = String(text);
        if (cls) node.className = cls;
        return node;
    }
    function message(text, failed = false) {
        const box = one("[data-pos-message]"); box.replaceChildren(document.createTextNode(text)); box.classList.toggle("failed", failed);
    }
    function immutable() { return busy || !!pending || done; }
    function changed() {
        ++generation; reviewed = null; one("[data-pos-confirmed]").checked = false;
        one("[data-pos-confirm]").disabled = true;
        one("[data-pos-quote]").textContent = "内容已变化，请重新核对后端金额。";
    }
    function showPane(name) {
        one(".pos-sale-grid").dataset.posCurrentPane = name;
        all("[data-pos-pane]").forEach(b => b.setAttribute("aria-pressed", String(b.dataset.posPane === name)));
    }
    function renderCart() {
        all('[name^="body."]').forEach(input => input.disabled = !!pending || done);
        const holder = one("[data-pos-cart]"); holder.replaceChildren();
        if (!cart.size) holder.append(el("p", "扫描条码或点商品，加入本单。", "pos-empty-cart"));
        for (const line of cart.values()) {
            const row = el("div", undefined, "pos-cart-row");
            const title = el("div"); title.append(el("strong", line.product.name));
            title.append(el("div", `${line.product.sku || line.product.barcode || "商品 #" + line.product.id} · 单价 ${money(line.overridePrice ?? line.product.price)}`, "pos-cart-price"));
            row.append(title, el("div", money((line.overridePrice ?? line.product.price) * line.quantity), "pos-cart-amount"));
            const controls = el("div", undefined, "pos-quantity");
            function adjust(quantity) {
                if (immutable()) return;
                try { changeLine(cart, line.product, quantity); changed(); renderCart(); }
                catch (error) { message(error.message, true); renderCart(); }
            }
            for (const [text, delta] of [["−", -1], ["+", 1]]) {
                const b = el("button", text); b.type = "button"; b.disabled = immutable();
                b.setAttribute("aria-label", `${delta < 0 ? "减少" : "增加"}${line.product.name}数量`);
                b.onclick = () => adjust(line.quantity + delta); controls.append(b);
                if (delta === -1) {
                    const input = el("input"); input.type = "number"; input.min = "1"; input.max = "100000"; input.step = "1"; input.value = line.quantity;
                    input.disabled = immutable(); input.setAttribute("aria-label", `${line.product.name}数量`);
                    input.onchange = () => adjust(Number(input.value)); controls.append(input);
                }
            }
            const remove = el("button", "移除", "pos-remove"); remove.type = "button"; remove.disabled = immutable(); remove.onclick = () => adjust(0); controls.append(remove); row.append(controls);
            if (root.dataset.canOverride === "true") {
                const details = el("details", undefined, "pos-price-edit"); details.append(el("summary", "改价"));
                const label = el("label", "本次单价 "); const price = el("input"); price.type = "number"; price.min = "0"; price.step = "0.01";
                price.placeholder = String(line.product.price); price.value = line.overridePrice ?? ""; price.disabled = immutable();
                price.onchange = () => {
                    if (immutable()) return;
                    const value = price.value === "" ? null : Number(price.value);
                    if (value !== null && (!Number.isFinite(value) || value < 0 || Math.round(value * 100) / 100 !== value)) { message("请输入有效的两位小数单价。", true); renderCart(); return; }
                    line.overridePrice = value; changed(); renderCart();
                };
                label.append(price); details.append(label); row.append(details);
            }
            holder.append(row);
        }
        const units = [...cart.values()].reduce((n, l) => n + l.quantity, 0);
        all("[data-pos-count]").forEach(n => n.textContent = String(units));
        one("[data-pos-summary]").textContent = cart.size ? `${cart.size} 种商品 · ${units} 件` : "本单尚无商品";
        one("[data-pos-estimate]").textContent = money(estimate(cart));
    }
    function readProduct(product) {
        return { ...product, id: Number(product.id), price: Number(product.price), available: product.available === null || product.available === undefined ? null : Number(product.available) };
    }
    function add(product) {
        if (immutable()) return;
        try {
            changeLine(cart, product, (cart.get(product.id)?.quantity || 0) + 1);
            changed(); renderCart(); message(`已加入 ${product.name}，尚未收款。`);
        } catch (error) { message(error.message, true); }
    }
    function bindProducts() {
        products.clear();
        all("[data-pos-product]").forEach(b => {
            const p = readProduct(JSON.parse(b.dataset.posProduct)); products.set(p.id, p);
            b.onclick = () => add(p);
            b.setAttribute("aria-disabled", String(p.trackInventory && p.available !== null && p.available < 1));
        });
        const select = one("[data-pos-category]"); select.replaceChildren(new Option("全部分类", ""));
        [...new Set([...products.values()].map(p => p.category).filter(Boolean))].sort().forEach(c => select.add(new Option(c, c)));
        one("[data-pos-empty-products]").hidden = products.size > 0;
    }
    function baseFields() {
        return new URLSearchParams({ __RequestVerificationToken: field("__RequestVerificationToken").value, ContextToken: field("ContextToken").value });
    }
    async function request(path, fields, signal) {
        const controller = new AbortController(), abort = () => controller.abort();
        if (signal?.aborted) controller.abort(); else signal?.addEventListener("abort", abort, { once: true });
        const timeout = setTimeout(abort, 20000);
        try {
            const response = await fetch(`/operations/pos/${path}`, { method: "POST", body: fields, credentials: "same-origin", headers: { Accept: "application/json" }, cache: "no-store", signal: controller.signal });
            if (response.redirected || !response.headers.get("content-type")?.includes("json")) throw new Error("登录或页面已变化，请重新打开本店收银页。");
            const value = await response.json();
            if (!response.ok) { const error = new Error(value.detail || value.title || "本店收银请求未通过，请核对后重试。"); error.status = response.status; error.outcome = value.outcome; error.editToken = value.editToken; error.action = value.action; throw error; }
            return value;
        } finally { clearTimeout(timeout); signal?.removeEventListener("abort", abort); }
    }
    async function searchProducts() {
        if (immutable()) return;
        const query = search.value.trim() || "*", current = ++searchSequence;
        searchRequest?.abort(); searchRequest = new AbortController();
        const data = baseFields(); data.set("Query", query);
        one("[data-pos-search-note]").textContent = "正在查找…";
        try {
            const rows = await request("products", data, searchRequest.signal);
            if (current !== searchSequence || immutable()) return;
            const holder = one("[data-pos-products]"); holder.replaceChildren();
            rows.forEach(raw => {
                const p = readProduct(raw), b = el("button", undefined, "pos-product"); b.type = "button"; b.dataset.posProduct = JSON.stringify(p);
                b.append(el("strong", p.name), el("span", p.sku || p.barcode || ""));
                const bottom = el("span", undefined, "pos-product-bottom"); bottom.append(el("b", money(p.price)), el("small", p.trackInventory ? `可售 ${p.available ?? "待核对"}` : "不跟踪库存")); b.append(bottom); holder.append(b);
            });
            bindProducts(); one("[data-pos-search-note]").textContent = `找到 ${rows.length} 项${rows.length >= 30 ? "，可继续搜索缩小范围" : ""}`;
            const exact = [...products.values()].filter(p => p.barcode === query || p.sku === query);
            if (exact.length === 1) {
                const product = exact[0], now = Date.now(), previous = lastScans.get(product.id), elapsed = (now - previous) / 1000;
                if (root.dataset.canSell === "true" && (pendingScan?.productId === product.id || previous !== undefined && elapsed <= 60)) {
                    pendingScan = pendingScan?.productId === product.id ? pendingScan : { id: crypto.randomUUID(), productId: product.id, elapsed };
                    const guard = baseFields(); guard.set("ScanId", pendingScan.id); guard.set("ProductId", String(product.id)); guard.set("Elapsed", String(pendingScan.elapsed));
                    await request("scan-check", guard, searchRequest.signal);
                    if (current !== searchSequence || immutable()) return;
                    pendingScan = null;
                }
                lastScans.set(product.id, now); add(product); search.select();
            }
        } catch (error) { if (error.name !== "AbortError" && current === searchSequence) { message(error.message, true); one("[data-pos-search-note]").textContent = "查找未完成，可重试"; } }
    }
    function quoteFields() {
        const fields = baseFields();
        for (const [name, value] of new FormData(form)) if (name.startsWith("body.")) fields.set(name, value);
        Object.entries(lineFields(cart)).forEach(([k, v]) => fields.set(k, v));
        fields.set("Token", field(mode === "sale" ? "SaleToken" : "SendToken").value);
        fields.set("body.tender.provider", "Manual");
        if (!fields.get("body.tender.received")) fields.set("body.tender.received", "0");
        return fields;
    }
    function paymentError(text) { one("[data-pos-payment-error]").textContent = text; }
    function showQuote(data) {
        const q = data.quote;
        if (!q || !Number.isFinite(Number(q.amount))) throw new Error("后端未返回可核验的应收金额。");
        const summary = one("[data-pos-quote]"); summary.replaceChildren();
        if (q.items?.length) {
            const list = el("div"); q.items.forEach(l => list.append(el("div", `${l.name} × ${l.quantity}　${money(l.amount)}`))); summary.append(list);
        }
        summary.append(el("div", `商品合计 ${money(q.subtotal)}　优惠 ${money(q.discount)}`));
        summary.append(el("strong", `本店应收 ${money(q.amount)}`));
        if (mode === "sale" && !pending) {
            const received = Number(field("body.tender.received").value || 0);
            summary.append(el("div", field("body.tender.method").value === "Cash" ? `实收 ${money(received)}　找零 ${money(Math.max(0, received - Number(q.amount)))}` : `实收 ${money(received)}`));
        }
        one("[data-pos-payment-shop]").textContent = data.shopName;
    }
    async function paymentOptions() {
        if (options) return;
        options = await request("payment-options", baseFields());
        const accounts = Array.isArray(options.accounts) ? options.accounts : options.accounts?.data || [];
        const account = field("body.tender.fundAccountId");
        account.replaceChildren(new Option("使用后端默认账户", ""));
        accounts.filter(a => a.isActive !== false).forEach(a => account.add(new Option(a.name, a.id)));
        const qrs = Array.isArray(options.qrs) ? options.qrs : options.qrs?.data || [];
        const qr = field("body.tender.qrId"); qr.replaceChildren(new Option("请选择已配置收款码", ""));
        qrs.filter(q => q.isActive !== false).forEach(q => qr.add(new Option(`${q.name} · ${q.merchantName || q.provider}`, q.id)));
    }
    async function methodChanged() {
        changed(); const method = field("body.tender.method").value;
        one("[data-pos-account-field]").hidden = method === "Cash";
        one("[data-pos-qr-field]").hidden = method !== "AggregateQr";
        if (method === "Cash") { field("body.tender.fundAccountId").value = ""; field("body.tender.qrId").value = ""; return; }
        try { await paymentOptions(); if (method === "BankCard") field("body.tender.qrId").value = ""; }
        catch (error) { options = null; paymentError(`收款配置未读取：${error.message}`); }
    }
    function openPayment(action) {
        if (done || busy) return;
        if (pending) { payment.showModal(); return; }
        if (!cart.size) { message("先添加本单商品。", true); showPane("products"); return; }
        if (!field(action === "sale" ? "SaleToken" : "SendToken").value) { message("当前状态不能收银，请核对经营权限与班次。", true); return; }
        if (action === "send" && !field("body.memberCode").value.trim()) { message("发送客户清单前，请在会员／优惠中输入客户会员码。", true); one(".pos-member").open = true; showPane("cart"); field("body.memberCode").focus(); return; }
        if (action === "send" && [...cart.values()].some(l => l.overridePrice !== null)) { message("改价商品暂不支持发送手机，请恢复原价或核对后直接收银。", true); return; }
        mode = action; changed(); paymentError("");
        one("[data-pos-payment-title]").textContent = mode === "sale" ? "核对收款" : "发送客户清单";
        one("[data-pos-confirm]").textContent = mode === "sale" ? "确认到账并收银" : "确认发送清单";
        one("[data-pos-confirm-label]").textContent = mode === "sale" ? "已核对本单及实际到账；确认后登记销售。" : "已核对本单；仅发送客户确认，不代表收款。";
        one("[data-pos-tender-fields]").hidden = mode !== "sale"; one("[data-pos-send-hint]").hidden = mode !== "send";
        payment.showModal();
    }
    function updateConfirm() { one("[data-pos-confirm]").disabled = busy || !reviewed || !one("[data-pos-confirmed]").checked; }
    async function quote() {
        if (busy || pending || done) return;
        const revision = generation; busy = true; one("[data-pos-quote-button]").disabled = true; paymentError("");
        try {
            const data = await request("quote", quoteFields());
            if (revision !== generation) return;
            reviewed = data; showQuote(data);
            const q = Number(data.quote.amount), received = Number(field("body.tender.received").value || 0), method = field("body.tender.method").value;
            if (mode === "sale" && (!Number.isFinite(received) || received < q || (method !== "Cash" && received !== q))) {
                reviewed = null; paymentError(`请填写已核实到账的金额${method === "Cash" ? "，现金不能少于应收" : "，应与应收一致"}，再重新核对。`);
            }
            if (mode === "sale" && method === "AggregateQr" && (!field("body.tender.qrId").value || !field("body.tender.fundAccountId").value)) { reviewed = null; paymentError("请先选商户收款码及对应资金账户，再重新核对。"); }
        } catch (error) { reviewed = null; paymentError(error.message); }
        finally { busy = false; one("[data-pos-quote-button]").disabled = false; updateConfirm(); }
    }
    async function execute() {
        if (busy || !reviewed || !one("[data-pos-confirmed]").checked) return;
        // Persist the sealed original request before sending. Reloads restore this exact request, never a new sale key.
        try { sessionStorage.setItem(recoveryKey, reviewed.token); }
        catch { paymentError("本机浏览器不能保存原请求编号，暂不能提交。请允许本站会话存储，或使用客户端收银。"); return; }
        pending = reviewed.token; busy = true; updateConfirm(); one("[data-pos-quote-button]").disabled = true; paymentError("正在提交，请等待明确结果…");
        renderCart();
        const fields = baseFields(); fields.set("Token", pending); fields.set("Confirmed", "true");
        try {
            const data = await request("execute", fields);
            done = true; pending = null; try { sessionStorage.removeItem(recoveryKey); } catch { /* the saved token still safely replays the same result */ }
            payment.close(); message(data.action === "sale" ? "本单已登记销售，请核对小票。" : "客户清单已发送，尚未收款或登记销售。请到客户清单核对后续状态。");
            const links = el("div", undefined, "pos-result-links"), result = data.result || {};
            if (data.action === "sale" && result.orderId) {
                links.append(el("span", `小票 ${result.receiptNumber || result.orderId} · ${money(result.amount)} · 找零 ${money(result.changeDue)}`));
                const pdf = el("a", "下载／打印小票"); pdf.href = `/operations/work/pos/file/receipt?view=receipt&id=${encodeURIComponent(result.orderId)}`; links.append(pdf);
                const view = el("a", "小票与退货"); view.href = `/operations/work/pos?view=receipt&id=${encodeURIComponent(result.orderId)}`; links.append(view);
                if (result.lossWarnings?.length) links.append(el("span", result.lossWarnings.join("；")));
            }
            if (data.action === "send") { const a = el("a", "查看客户清单／核实到账"); a.href = `/operations/work/pos?view=checkouts&shiftId=${encodeURIComponent(result.shiftId || root.dataset.shiftId || "")}`; links.append(a); }
            const next = el("a", "下一单"); next.href = location.pathname + location.search; links.append(next);
            one("[data-pos-message]").append(links); one("[data-pos-last-receipt]").replaceChildren(links.cloneNode(true));
            cart.clear(); renderCart();
        } catch (error) {
            if (error.outcome === "rejected" && error.editToken) {
                // Only a server-side durable rejection releases this bill for correction.
                pending = null; reviewed = null; sessionStorage.removeItem(recoveryKey);
                field(error.action === "sale" ? "SaleToken" : "SendToken").value = error.editToken;
                one("[data-pos-tender-fields]").hidden = mode !== "sale";
                one("[data-pos-quote-button]").disabled = false;
                changed();
                paymentError(`本次未入账：${error.message}\n请修正本单后重新核对金额。`);
                message("本次请求已被后端拒绝，尚未入账；本单商品保留，可修正后重新核对。", true);
                return;
            }
            // An HTTP error alone cannot prove an earlier attempt did not commit. Keep the original request and frozen bill.
            paymentError(`${error.message}\n本单结果待核对，清单已锁定。可用原请求重试；请勿另开同一单。`);
            one("[data-pos-confirm]").textContent = "用原请求核对／重试";
            message("本单结果待核对，请打开收款窗口，用保留的原请求核对或重试。", true);
            one("[data-pos-tender-fields]").hidden = true;
        } finally { busy = false; updateConfirm(); renderCart(); }
    }
    async function restore() {
        try { pending = sessionStorage.getItem(recoveryKey); } catch { return; }
        if (!pending) return;
        const data = baseFields(); data.set("Token", pending);
        message("发现尚待核对的原收银请求，请先核对结果，不另开同一单。", true);
        try {
            reviewed = await request("restore", data); mode = reviewed.action;
            one("[data-pos-payment-title]").textContent = "恢复原请求 · 结果待核对";
            one("[data-pos-confirm]").textContent = "用原请求核对／重试";
            one("[data-pos-tender-fields]").hidden = true; one("[data-pos-quote-button]").disabled = true;
            one("[data-pos-confirm-label]").textContent = mode === "send" ? "已核对原请求；仅发送清单，不代表收款。" : "已核对原请求及实际到账，沿用原请求核对／重试。";
            showQuote(reviewed); payment.showModal();
        } catch (error) {
            message(`${error.message}\n仍保留原请求。请先核对本店收银记录，勿重复登记。`, true);
        }
        renderCart();
    }
    function stopCamera() {
        ++cameraGeneration; clearTimeout(cameraTimer); stream?.getTracks().forEach(t => t.stop()); stream = null;
        one("[data-pos-video]").srcObject = null; if (camera.open) camera.close();
    }
    async function startCamera() {
        if (immutable()) return;
        stopCamera(); const current = cameraGeneration;
        camera.showModal(); const status = one("[data-pos-camera-status]"); status.textContent = "正在打开相机…";
        try {
            if (!global.BarcodeDetector) throw new Error("此浏览器尚不支持相机商品条码识读。请使用扫码枪或输入条码查询。");
            const formats = await BarcodeDetector.getSupportedFormats();
            const supported = formats.filter(f => ["ean_13", "ean_8", "code_128", "code_39", "upc_a", "upc_e", "qr_code"].includes(f));
            if (!supported.length) throw new Error("此浏览器没有可用的商品条码识读格式，请手工输入。");
            if (current !== cameraGeneration) return;
            const detector = new BarcodeDetector({ formats: supported });
            const capture = await navigator.mediaDevices.getUserMedia({ video: { facingMode: { ideal: "environment" } }, audio: false });
            if (current !== cameraGeneration) { capture.getTracks().forEach(t => t.stop()); return; }
            stream = capture; const video = one("[data-pos-video]"); video.srcObject = stream; await video.play();
            status.textContent = "对准单个商品条码，识读后自动关闭相机并查找商品。";
            async function detect() {
                if (current !== cameraGeneration) return;
                try {
                    const codes = await detector.detect(video);
                    if (current !== cameraGeneration) return;
                    if (codes.length === 1 && codes[0].rawValue) { const value = codes[0].rawValue; stopCamera(); search.value = value; await searchProducts(); return; }
                } catch { /* retry the next ready frame */ }
                if (current === cameraGeneration) cameraTimer = setTimeout(detect, 250);
            }
            await detect();
        } catch (error) { if (current !== cameraGeneration) return; stopCamera(); camera.showModal(); status.textContent = error.message || "相机无法启动，请核对权限或手工输入条码。"; }
    }

    bindProducts(); renderCart();
    form.addEventListener("submit", e => { e.preventDefault(); if (document.activeElement === search) searchProducts(); });
    search.addEventListener("keydown", e => { if (e.key === "Enter") { e.preventDefault(); searchProducts(); } });
    one("[data-pos-search-button]").onclick = searchProducts;
    one("[data-pos-category]").onchange = e => all("[data-pos-product]").forEach(b => { b.hidden = !!e.target.value && JSON.parse(b.dataset.posProduct).category !== e.target.value; });
    all("[data-pos-pane]").forEach(b => b.onclick = () => showPane(b.dataset.posPane));
    all("[data-pos-tab]").forEach(b => b.onclick = () => {
        all("[data-pos-tab]").forEach(t => t.setAttribute("aria-selected", String(t === b)));
        all("[data-pos-section]").forEach(s => s.hidden = s.dataset.posSection !== b.dataset.posTab);
    });
    one("[data-pos-clear]").onclick = () => { if (!immutable() && cart.size && confirm("清空本单商品与优惠？此操作不生成收款或订单。")) { cart.clear(); field("body.couponCode").value = ""; field("body.redeemPoints").value = "0"; changed(); renderCart(); } };
    form.addEventListener("input", e => { if (e.target.name?.startsWith("body.") && !pending) changed(); });
    field("body.memberCode").onchange = () => one("[data-pos-member-note]").textContent = field("body.memberCode").value.trim() ? "待后端核验" : "散客";
    field("body.tender.method").onchange = methodChanged;
    field("body.tender.qrId").onchange = () => {
        changed(); const rows = Array.isArray(options?.qrs) ? options.qrs : options?.qrs?.data || [];
        const qr = rows.find(q => String(q.id) === field("body.tender.qrId").value);
        field("body.tender.fundAccountId").value = qr?.fundAccountId || "";
    };
    one("[data-pos-pay]").onclick = () => openPayment("sale"); one("[data-pos-send]").onclick = () => openPayment("send");
    one("[data-pos-quote-button]").onclick = quote; one("[data-pos-confirm]").onclick = execute;
    one("[data-pos-confirmed]").onchange = updateConfirm;
    one("[data-pos-close-payment]").onclick = () => { if (!busy) payment.close(); };
    payment.addEventListener("cancel", e => { if (busy) e.preventDefault(); });
    one("[data-pos-open-receipt]").onclick = () => { const id = Number(one("[data-pos-receipt-id]").value); if (Number.isSafeInteger(id) && id > 0) location.assign(`/operations/work/pos?view=receipt&id=${id}`); else message("请输入有效的订单编号。", true); };
    one("[data-pos-terminal]").onchange = e => {
        if (pending || busy || cart.size && !confirm("切换收银台将清除本页尚未提交的本单，是否继续？")) { e.target.value = new URL(location.href).searchParams.get("id") || e.target.options[0]?.value; return; }
        e.target.form.requestSubmit();
    };
    one("[data-pos-focus]").onclick = e => { const focused = document.body.classList.toggle("pos-focused"); e.currentTarget.textContent = focused ? "▼" : "▲"; e.currentTarget.setAttribute("aria-pressed", String(focused)); e.currentTarget.setAttribute("aria-label", focused ? "恢复顶栏与经营菜单" : "收起顶栏与经营菜单"); };
    function network() { const n = one("[data-pos-network]"); n.textContent = navigator.onLine ? "联网收银" : "已断网 · 暂不能收款"; n.classList.toggle("offline", !navigator.onLine); }
    global.addEventListener("online", network); global.addEventListener("offline", network); network();
    one("[data-pos-scan]").onclick = startCamera; one("[data-pos-close-camera]").onclick = stopCamera; camera.addEventListener("cancel", stopCamera);
    document.addEventListener("visibilitychange", () => { if (document.hidden) stopCamera(); });
    global.addEventListener("pagehide", () => { stopCamera(); searchRequest?.abort(); });
    global.addEventListener("beforeunload", e => { if (!done && (cart.size || pending)) { e.preventDefault(); e.returnValue = ""; } });
    const grid = one(".pos-sale-grid");
    function sizeWorkspace() { if (grid.getClientRects().length) grid.style.setProperty("--pos-body-top", `${Math.round(grid.getBoundingClientRect().top + global.scrollY)}px`); }
    global.addEventListener("resize", sizeWorkspace);
    if (global.ResizeObserver) { const observer = new ResizeObserver(sizeWorkspace); observer.observe(root); observer.observe(one(".pos-context")); observer.observe(one("[data-pos-message]")); }
    sizeWorkspace();
    restore();
})(typeof window !== "undefined" ? window : globalThis);
