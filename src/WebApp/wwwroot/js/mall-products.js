(() => {
    const clocks = Array.from(document.querySelectorAll('[data-mall-countdown]'));
    if (!clocks.length) return;
    function tick() {
        const now = Date.now();
        for (const clock of clocks) {
            const deadline = Date.parse(clock.dataset.mallCountdown);
            if (!Number.isFinite(deadline)) continue;
            const seconds = Math.max(0, Math.ceil((deadline - now) / 1000));
            const time = clock.querySelector('time');
            if (!seconds) {
                // Re-read the real offer at its boundary; never keep showing an expired price.
                location.reload();
                return;
            }
            const days = Math.floor(seconds / 86400);
            const pad = value => String(value).padStart(2, '0');
            time.textContent = `${clock.dataset.mallUpcoming === 'true' ? '距开始' : '距结束'} ${days ? days + '天 ' : ''}${pad(Math.floor(seconds / 3600) % 24)}:${pad(Math.floor(seconds / 60) % 60)}:${pad(seconds % 60)}`;
        }
    }
    tick();
    setInterval(tick, 1000);
})();

document.addEventListener('DOMContentLoaded',()=>{const selected=document.querySelector('[data-mall-selected]');if(selected){selected.focus({preventScroll:true});selected.scrollIntoView({block:'center'});}});
