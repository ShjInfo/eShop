(() => {
    const root = document.querySelector("[data-witness]");
    if (!root) return;
    const find = name => root.querySelector("[data-witness-" + name + "]");
    const status = find("status"), result = find("receipt");
    const order = root.dataset.orderWitness ? JSON.parse(root.dataset.orderWitness) : null;
    const utf8 = new TextEncoder();
    const toHex = bytes => Array.from(new Uint8Array(bytes), b => b.toString(16).padStart(2, "0")).join("").toUpperCase();
    const sha = async bytes => toHex(await crypto.subtle.digest("SHA-256", bytes));
    const b64 = bytes => {
        let binary = "";
        for (let offset = 0; offset < bytes.length; offset += 8192)
            binary += String.fromCharCode(...bytes.subarray(offset, offset + 8192));
        return btoa(binary);
    };
    let busy = false;

    async function rpc(action, input = {}) {
        const response = await fetch("/messages/witness-command/" + root.dataset.contact + "/" + action, {
            method: "POST", cache: "no-store", redirect: "error",
            headers: {
                "Content-Type": "application/json",
                "RequestVerificationToken": root.querySelector("[name=__RequestVerificationToken]").value,
                "X-Chat-Token": root.dataset.token
            },
            body: JSON.stringify(input)
        });
        if (!response.ok) {
            const error = await response.json().catch(() => ({}));
            throw new Error(error.detail || "未能完成见证操作，请刷新后重试。");
        }
        return response.json();
    }

    async function prepare() {
        const main = find("main").files[0], extra = Array.from(find("files").files);
        if (!main) throw new Error("请选择合约正文。");
        const files = [main, ...extra];
        if (files.length > 5 || files.some(file => !file.size || file.name.length > 150) ||
            files.reduce((sum, file) => sum + file.size, 0) > 4 * 1024 * 1024)
            throw new Error("请选择一份合约正文和最多四份附件，合计不超过 4 MB。");
        let manifest = "jsh-witness-v1\n";
        const contents = [];
        for (const file of files) {
            const bytes = new Uint8Array(await file.arrayBuffer());
            manifest += b64(utf8.encode(file.name)) + ":" + await sha(bytes) + "\n";
            contents.push({ name: file.name, bytes });
        }
        return { digest: await sha(utf8.encode(manifest)), files: contents };
    }

    function paragraph(parent, text) {
        const element = document.createElement("p");
        element.textContent = text;
        parent.append(element);
        return element;
    }

    function action(parent, label, callback) {
        const element = document.createElement("button");
        element.type = "button";
        element.className = "workspace-button";
        element.textContent = label;
        element.addEventListener("click", () => void run(callback));
        parent.append(element);
    }

    function consent(prepared, text) {
        const dialog = find("consent");
        find("consent-text").textContent = text;
        const files = find("consent-files");
        files.replaceChildren();
        for (const [index, file] of prepared.files.entries()) {
            const item = document.createElement("li");
            item.textContent = (index === 0 ? "正文 " : "附件 ") + file.name;
            files.append(item);
        }
        return new Promise(resolve => {
            dialog.returnValue = "cancel";
            dialog.addEventListener("close", () => resolve(dialog.returnValue === "confirm"), { once: true });
            dialog.showModal();
        });
    }

    async function decide(row, decision) {
        let files;
        if (decision === "confirm") {
            const prepared = await prepare();
            if (prepared.digest !== row.digest) throw new Error("文件内容、文件名或附件顺序和对方确认的版本不一致。");
            const scope = row.order ? "\n订单 " + row.order.orderId + " · 版本 " + row.order.version : "";
            if (!await consent(prepared, "我已阅读这些文件，并自愿同意由平台保存这份合约和附件。" + scope)) return;
            files = prepared.files.map(file => ({ name: file.name, content: b64(file.bytes) }));
        }
        await rpc("decision", { id: row.id, action: decision, files });
        await refresh();
    }

    async function receipt(row) {
        const data = await rpc("receipt", row.id);
        result.replaceChildren();
        paragraph(result, "见证编号 " + data.case.id);
        paragraph(result, "文件指纹 " + data.case.digest);
        paragraph(result, "发起确认 " + new Date(data.case.requestedOnUtc).toLocaleString() +
            " · 对方确认 " + new Date(data.case.completedOnUtc).toLocaleString());
        for (const file of data.files) action(result, "下载 " + file.name, () => {
            const bytes = Uint8Array.from(atob(file.content), c => c.charCodeAt(0));
            const url = URL.createObjectURL(new Blob([bytes], { type: "application/octet-stream" }));
            const link = document.createElement("a");
            link.href = url;
            link.download = file.name;
            link.click();
            setTimeout(() => URL.revokeObjectURL(url), 30000);
        });
    }

    async function refresh() {
        const list = find("list");
        const rows = await rpc("list");
        list.replaceChildren();
        if (!rows.length) paragraph(list, "暂无见证记录。");
        const labels = { Pending: "待对方确认", Witnessed: "已见证", Declined: "已拒绝", Withdrawn: "已撤回", Expired: "已过期" };
        for (const row of rows) {
            const item = document.createElement("section");
            paragraph(item, (row.initiatedByMe ? "我发起" : "对方发起") + " · " +
                (row.state === "Pending" && !row.initiatedByMe ? "待我确认" : labels[row.state]) + " · " +
                new Date(row.requestedOnUtc).toLocaleString());
            paragraph(item, "文件指纹 " + row.digest).style.overflowWrap = "anywhere";
            if (row.order) paragraph(item, "订单 " + row.order.orderId + " · 版本 " + row.order.version + " · 见证编号 " + row.id);
            if (row.state === "Pending" && row.initiatedByMe) action(item, "撤回", () => decide(row, "withdraw"));
            if (row.state === "Pending" && !row.initiatedByMe) {
                action(item, "核对文件并同意见证", () => decide(row, "confirm"));
                action(item, "拒绝", () => decide(row, "decline"));
            }
            if (row.state === "Witnessed") action(item, "查看记录和文件", () => receipt(row));
            list.append(item);
        }
    }

    async function run(callback) {
        if (busy) return;
        busy = true;
        find("start").disabled = find("refresh").disabled = true;
        status.textContent = "";
        try { await callback(); }
        catch (error) { status.textContent = error.message; }
        finally {
            busy = false;
            find("start").disabled = find("refresh").disabled = false;
            root.dataset.ready = "true";
        }
    }

    find("start").addEventListener("click", () => void run(async () => {
        const prepared = await prepare();
        if (!await consent(prepared, "我已阅读这些文件，并同意对方确认后由平台保存这份合约和附件。")) return;
        await rpc("start", { digest: prepared.digest, order });
        await refresh();
    }));
    find("refresh").addEventListener("click", () => void run(refresh));
    void run(refresh);
})();
