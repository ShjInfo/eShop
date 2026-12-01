(() => {
    const root = document.querySelector('[data-mall-browser]');
    const panel = root?.querySelector('[data-mall-magnet-panel]');
    if (!panel) return;
    const handle = panel.querySelector('[data-mall-drag-handle]');
    const status = panel.querySelector('[data-mall-panel-status]');
    const header = document.querySelector('.workspace-header');
    let drag = null;
    let announcementTimer;
    function announce(message) {
        clearTimeout(announcementTimer);
        announcementTimer = setTimeout(() => { status.textContent = message; }, 80);
    }
    function measureHeader() {
        root.style.setProperty('--mall-sticky-top', `${Math.max(12, header?.getBoundingClientRect().bottom ?? 0) + 12}px`);
    }
    function bounds() {
        const rect = panel.getBoundingClientRect();
        const area = root.getBoundingClientRect();
        const bottomBar = document.querySelector('.workspace-nav.mobile');
        const bottom = bottomBar && getComputedStyle(bottomBar).display !== 'none' ? bottomBar.getBoundingClientRect().top : innerHeight;
        const top = Math.max(12, (header?.getBoundingClientRect().bottom ?? 0) + 12);
        const minX = Math.max(12, area.left);
        const maxX = Math.max(minX, Math.min(innerWidth - 12, area.right) - rect.width);
        const maxY = Math.max(top, bottom - rect.height - 12);
        return { minX, maxX, minY: Math.min(maxY, Math.max(top, area.top)), maxY };
    }
    const clamp = (value, min, max) => Math.max(min, Math.min(max, value));
    function move(x, y, snap = false) {
        const box = bounds();
        let left = clamp(x, box.minX, box.maxX);
        let top = clamp(y, box.minY, box.maxY);
        const nearLeft = Math.abs(left - box.minX) <= 28;
        const nearRight = Math.abs(left - box.maxX) <= 28;
        const nearTop = Math.abs(top - box.minY) <= 28;
        const nearBottom = Math.abs(top - box.maxY) <= 28;
        panel.classList.toggle('is-magnetized', !snap && (nearLeft || nearRight || nearTop || nearBottom));
        panel.classList.toggle('is-snapping', snap);
        if (snap) {
            if (nearLeft) left = box.minX; else if (nearRight) left = box.maxX;
            if (nearTop) top = box.minY; else if (nearBottom) top = box.maxY;
            panel.classList.remove('is-magnetized');
            if (nearLeft && nearTop) { home(); return; }
            announce(nearLeft || nearRight || nearTop || nearBottom ? '分类导航已吸附到边缘。' : '分类导航位置已调整。');
        }
        panel.style.left = `${left}px`;
        panel.style.top = `${top}px`;
    }
    function float() {
        if (panel.classList.contains('is-floating')) return;
        const rect = panel.getBoundingClientRect();
        panel.closest('.mall-category-slot').style.minHeight = `${rect.height}px`;
        panel.style.width = `${rect.width}px`;
        panel.classList.add('is-floating');
        panel.style.left = `${rect.left}px`;
        panel.style.top = `${rect.top}px`;
    }
    function home() {
        if (drag) {
            const pointerId = drag.id; drag = null;
            if (handle.hasPointerCapture(pointerId)) handle.releasePointerCapture(pointerId);
        }
        panel.classList.remove('is-floating', 'is-dragging', 'is-magnetized', 'is-snapping');
        for (const property of ['left', 'top', 'width']) panel.style.removeProperty(property);
        panel.closest('.mall-category-slot').style.removeProperty('min-height');
        announce('分类导航已回到左上角。');
    }
    handle.addEventListener('pointerdown', event => {
        if (!event.isPrimary || event.button !== 0) return;
        const rect = panel.getBoundingClientRect();
        drag = { id: event.pointerId, x: event.clientX, y: event.clientY, left: rect.left, top: rect.top, moved: false };
        handle.setPointerCapture(event.pointerId);
    });
    handle.addEventListener('pointermove', event => {
        if (!drag || drag.id !== event.pointerId) return;
        const dx = event.clientX - drag.x, dy = event.clientY - drag.y;
        if (!drag.moved && Math.hypot(dx, dy) < 5) return;
        if (!drag.moved) { float(); drag.moved = true; panel.classList.add('is-dragging'); }
        move(drag.left + dx, drag.top + dy);
    });
    function finish(event, cancelled = false) {
        if (!drag || drag.id !== event.pointerId) return;
        const moved = drag.moved;
        drag = null;
        panel.classList.remove('is-dragging');
        if (handle.hasPointerCapture(event.pointerId)) handle.releasePointerCapture(event.pointerId);
        if (cancelled) home();
        else if (moved) { const rect = panel.getBoundingClientRect(); move(rect.left, rect.top, true); }
    }
    handle.addEventListener('pointerup', event => finish(event));
    handle.addEventListener('pointercancel', event => finish(event, true));
    handle.addEventListener('lostpointercapture', event => { if (drag) finish(event, true); });
    handle.addEventListener('keydown', event => {
        if (event.key === 'Home' || event.key === 'Escape') { event.preventDefault(); home(); return; }
        const direction = { ArrowLeft: [-1, 0], ArrowRight: [1, 0], ArrowUp: [0, -1], ArrowDown: [0, 1] }[event.key];
        if (!direction) return;
        event.preventDefault(); float();
        const rect = panel.getBoundingClientRect(), step = event.shiftKey ? 40 : 16;
        move(rect.left + direction[0] * step, rect.top + direction[1] * step);
        announce('分类导航位置已调整。');
    });
    panel.querySelector('[data-mall-panel-home]').addEventListener('click', home);
    const collapse = panel.querySelector('[data-mall-panel-collapse]');
    collapse.addEventListener('click', () => {
        const links = panel.querySelector('.mall-category-links');
        links.hidden = !links.hidden;
        collapse.setAttribute('aria-expanded', String(!links.hidden));
        collapse.setAttribute('aria-label', links.hidden ? '展开分类导航' : '收起分类导航');
        home();
    });
    window.addEventListener('resize', () => {
        // A changed viewport must never leave the navigation outside the screen.
        drag = null; home(); measureHeader();
        if (innerWidth > 760) {
            panel.querySelector('.mall-category-links').hidden = false;
            collapse.setAttribute('aria-expanded', 'true');
            collapse.setAttribute('aria-label', '收起分类导航');
        }
    });
    if (header) new ResizeObserver(measureHeader).observe(header);
    measureHeader();
})();
