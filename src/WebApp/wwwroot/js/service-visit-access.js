(() => {
    for (const view of document.querySelectorAll('[data-visit-access]')) {
        const output = view.querySelector('output');
        let timer;
        let request;
        function clear() {
            request?.abort();
            clearTimeout(timer);
            output.textContent = '';
        }
        view.querySelector('button').addEventListener('click', async () => {
            clear();
            const current = request = new AbortController();
            const start = performance.now();
            try {
                const response = await fetch(view.dataset.visitAccess, { cache: 'no-store', signal: current.signal });
                if (!response.ok) throw new Error('当前账号无权查看，或本次授权时段已结束。');
                const access = await response.json();
                if (current.signal.aborted) return;
                const remaining = access.availableMilliseconds - (performance.now() - start);
                if (remaining <= 0) throw new Error('本次授权时段已结束。');
                output.textContent = '地址 ' + access.visitAddress + '\n钥匙交接编号 ' + access.keyHandoffReference;
                timer = setTimeout(clear, remaining);
            } catch (error) {
                if (!current.signal.aborted) output.textContent = error.message;
            }
        });
        addEventListener('pagehide', clear);
        document.addEventListener('visibilitychange', () => { if (document.hidden) clear(); });
    }
})();
