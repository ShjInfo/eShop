(() => {
    const link = document.querySelector('[data-message-badge-link]');
    const badge = link?.querySelector('[data-message-badge]');
    const account = link?.dataset.messageAccount;
    if (!badge || !account) return;
    let pending = false, stopped = false, controller;
    function show(count) {
        document.querySelectorAll('[data-notification-count]').forEach(chip => { chip.textContent = `未读 ${Math.max(0, count)} 条`; chip.dataset.notificationCount = String(Math.max(0, count)); });
        badge.hidden = count <= 0;
        badge.textContent = count > 99 ? '...' : String(count);
        const label = count > 0 ? `私信，${count}条未读` : '私信';
        link.setAttribute('aria-label', label);
        link.title = label;
    }
    async function refresh() {
        if (pending || stopped || document.hidden) return;
        pending = true;
        controller = new AbortController();
        const timeout = setTimeout(() => controller.abort(), 10000);
        try {
            const response = await fetch('/messages/unread-count', {
                credentials: 'same-origin', cache: 'no-store', redirect: 'manual',
                headers: { Accept: 'application/json' }, signal: controller.signal
            });
            if (!response.ok) {
                show(0);
                if (response.type === 'opaqueredirect' || [401, 403].includes(response.status)) stopped = true;
                return;
            }
            const value = await response.json();
            // A delayed response after another tab switches accounts must never label the old user's header.
            if (value.account !== account) { stopped = true; show(0); return; }
            if (!Number.isSafeInteger(value.count) || value.count < 0) { show(0); return; }
            show(value.count);
        } catch { show(0); }
        finally { clearTimeout(timeout); pending = false; }
    }
    let timer;
    function start() {
        if (!timer) timer = setInterval(refresh, 30000);
        refresh();
    }
    window.addEventListener('focus', refresh);
    window.addEventListener('private-message-changed', refresh);
    window.addEventListener('pageshow', start);
    document.addEventListener('visibilitychange', refresh);
    window.addEventListener('pagehide', () => { clearInterval(timer); timer = null; controller?.abort(); });
    start();
})();
