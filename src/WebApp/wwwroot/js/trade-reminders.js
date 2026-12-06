(() => {
    const panel = document.querySelector("[data-trade-notices]");
    if (!panel) return;
    const toggle = panel.querySelector("[data-notice-toggle]");
    const status = panel.querySelector("[data-notice-status]");
    const seen = new Set();
    const storageKey = "trade-reminders.enabled:" + panel.dataset.tradeNotices;
    let session = null;

    function remember(enabled) {
        try {
            if (enabled) localStorage.setItem(storageKey, "1");
            else localStorage.removeItem(storageKey);
        } catch { /* Storage can be unavailable in private windows. */ }
    }

    function stop(text, forget) {
        if (session) {
            clearInterval(session.timer);
            session.abort.abort();
            session = null;
        }
        toggle.textContent = "开启系统通知";
        status.textContent = text;
        if (forget) remember(false);
    }

    async function poll(current) {
        if (current.busy || current !== session) return;
        current.busy = true;
        try {
            const response = await fetch("/trade-reminders/live", {
                headers: { "X-Trade-Account": panel.dataset.tradeNotices },
                signal: current.abort.signal, cache: "no-store", redirect: "manual"
            });
            if (current !== session) return;
            if (response.type === "opaqueredirect" || [401, 403, 409].includes(response.status)) {
                document.querySelectorAll("[data-trade-reminder-card]").forEach(card => card.remove());
                stop("登录状态已变更，请重新打开交易提醒。", true);
                toggle.disabled = true;
                return;
            }
            if (!response.ok) throw new Error("unavailable");
            const feed = await response.json();
            if (current !== session) return;
            if (!feed.available || Notification.permission !== "granted") {
                stop("系统通知当前不可用，仍可刷新查看站内提醒。", true);
                return;
            }
            const hasNew = feed.keys.some(key => !seen.has(key));
            feed.keys.forEach(key => seen.add(key));
            if (current.initialized && hasNew) {
                const notice = new Notification("新的交易提醒", { body: "请返回街商汇查看。", tag: "trade-reminder" });
                notice.onclick = () => { window.focus(); notice.close(); };
            }
            current.initialized = true;
            status.textContent = feed.partial
                ? "部分店铺的提醒暂不可查；本页打开时才会提示。"
                : "本页打开时提示新提醒；关闭页面后无法收到。";
        } catch (error) {
            if (current === session && error.name !== "AbortError")
                status.textContent = "暂时无法检查系统通知，仍可刷新查看站内提醒。";
        } finally {
            current.busy = false;
        }
    }

    async function start() {
        if (session) return;
        toggle.disabled = true;
        try {
            if (await Notification.requestPermission() !== "granted") {
                status.textContent = "浏览器未授权，仍可查看站内提醒。";
                remember(false);
                return;
            }
            remember(true);
            const current = { abort: new AbortController(), busy: false, initialized: false, timer: null };
            session = current;
            toggle.textContent = "关闭系统通知";
            current.timer = setInterval(() => void poll(current), 30000);
            await poll(current);
        } catch {
            stop("当前浏览器无法开启系统通知，仍可查看站内提醒。", true);
        } finally {
            toggle.disabled = false;
        }
    }

    if (typeof Notification === "undefined") {
        toggle.disabled = true;
        status.textContent = "当前浏览器未提供系统通知，仍可查看站内提醒。";
        return;
    }

    toggle.addEventListener("click", async () => {
        if (session) {
            stop("系统通知已关闭，仍可刷新查看站内提醒。", true);
            return;
        }
        await start();
    });

    window.addEventListener("pagehide", () => stop("重新打开本页后可继续检查新提醒。", false));

    try {
        if (localStorage.getItem(storageKey) === "1" && Notification.permission === "granted") {
            toggle.disabled = true;
            const current = { abort: new AbortController(), busy: false, initialized: true, timer: null };
            session = current;
            toggle.textContent = "关闭系统通知";
            current.timer = setInterval(() => void poll(current), 30000);
            status.textContent = "本页打开时提示新提醒；关闭页面后无法收到。";
            void poll(current).finally(() => { toggle.disabled = false; });
        }
    } catch { /* Ignore unavailable storage. */ }
})();
