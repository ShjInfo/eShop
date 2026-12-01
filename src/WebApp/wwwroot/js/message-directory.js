(() => {
    const form = document.querySelector('[data-message-directory-presence]');
    if (!form) return;

    const indicators = [...document.querySelectorAll('[data-message-presence]')];
    if (indicators.length === 0) return;
    const unknown = { state: 'unknown', label: '在线状态未知', elapsed: null };
    let pending = false, stopped = false;

    function display(states) {
        for (const indicator of indicators) {
            const presence = states.get(indicator.dataset.messagePresence) ?? unknown;
            const light = indicator.querySelector('.message-presence-light');
            const elapsed = indicator.querySelector('[data-message-last-seen]');
            light.dataset.state = presence.state;
            light.setAttribute('aria-label', presence.label);
            indicator.title = presence.label;
            elapsed.hidden = !presence.elapsed;
            elapsed.textContent = presence.elapsed ?? '';
        }
    }

    async function refresh() {
        if (pending || stopped || document.hidden) return;
        pending = true;
        try {
            const response = await fetch(form.action, {
                method: 'POST', body: new FormData(form), cache: 'no-store', credentials: 'same-origin',
                redirect: 'manual', signal: AbortSignal.timeout(10000)
            });
            if (!response.ok) {
                if (response.type === 'opaqueredirect' || [400, 401, 403].includes(response.status)) stopped = true;
                display(new Map());
                return;
            }
            const rows = await response.json();
            display(new Map(rows.map(row => [row.contactId ?? row.threadId, row.presence])));
        } catch {
            display(new Map());
        } finally {
            pending = false;
        }
    }

    let timer;
    function start() {
        if (!timer) timer = setInterval(refresh, 30000);
        refresh();
    }
    window.addEventListener('pageshow', start);
    window.addEventListener('pagehide', () => { clearInterval(timer); timer = undefined; });
    document.addEventListener('visibilitychange', refresh);
    start();
})();
