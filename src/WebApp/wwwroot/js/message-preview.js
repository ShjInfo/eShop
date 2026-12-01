import { NotificationCursor } from './message-notification-cursor.js?v=1';

const sessions = new WeakMap();
const getPreview = () => document.querySelector('[data-message-preview][open]');
function close(preview, focus = false) {
    preview.open = false;
    sessions.get(preview)?.stop();
    if (focus) preview.querySelector('summary')?.focus();
}
document.addEventListener('click', event => {
    const preview = getPreview();
    if (!preview || !(event.target instanceof Element)) return;
    if (event.target.closest('[data-message-preview-close]')) close(preview, true);
    else if (!preview.contains(event.target)) close(preview);
});
document.addEventListener('keydown', event => {
    const preview = getPreview();
    if (preview && event.key === 'Escape' && !event.defaultPrevented) { event.preventDefault(); close(preview, true); }
});
document.addEventListener('toggle', event => {
    const preview = event.target;
    if (!(preview instanceof HTMLDetailsElement) || !preview.hasAttribute('data-message-preview')) return;
    sessions.get(preview)?.stop();
    const container = preview.querySelector('[data-message-preview-rows]');
    container.replaceChildren();
    const account = preview.querySelector('summary')?.dataset.messageAccount;
    if (!preview.open || !account) return;
    const status = preview.querySelector('[data-message-preview-status]');
    const prev = preview.querySelector('[data-notification-prev]');
    const next = preview.querySelector('[data-notification-next]');
    const position = preview.querySelector('[data-notification-position]');
    const filter = preview.querySelector('[data-notification-unread]');
    const refresh = preview.querySelector('[data-notification-refresh]');
    const count = preview.querySelector('[data-notification-count]');
    let unread = Number(count.dataset.notificationCount) || 0;
    const preferenceKey = 'message-notifications-unread:' + account;
    try { filter.checked = localStorage.getItem(preferenceKey) === 'true'; } catch { filter.checked = false; }
    const cursor = new NotificationCursor(filter.checked);
    let stopped = false, marking = false, pending, timer, controller;
    const active = () => !stopped && preview.open && sessions.get(preview) === session;
    const session = { stop() { stopped = true; clearInterval(timer); controller?.abort(); container.replaceChildren(); } };
    sessions.set(preview, session);
    function render() {
        unread = Number(count.dataset.notificationCount) || 0;
        container.replaceChildren();
        const total = cursor.visible.length;
        count.textContent = `未读 ${unread} 条`;
        count.dataset.notificationCount = String(unread);
        position.textContent = `${total ? cursor.index + 1 : 0}/${total}`;
        prev.disabled = marking || !cursor.canPrevious;
        next.disabled = marking || !cursor.canNext;
        filter.disabled = marking; refresh.disabled = marking;
        status.textContent = total ? '' : cursor.onlyUnread ? '暂无未读通知。' : '暂无私信通知。';
        status.hidden = total > 0;
        const row = cursor.current;
        if (!row) return;
        const item = document.createElement('li');
        const content = document.createElement('a'); content.href = row.url; content.className = 'workspace-notification-content';
        const meta = document.createElement('div'); meta.className = 'workspace-message-preview-meta';
        const dot = document.createElement('span'); dot.className = 'workspace-notification-dot'; dot.hidden = !row.unread; dot.setAttribute('aria-hidden', 'true');
        const sender = document.createElement('strong'); sender.textContent = row.name;
        const time = document.createElement('time'); time.textContent = row.time;
        meta.append(dot, sender, time);
        const summary = document.createElement('p'); summary.textContent = row.preview ?? '';
        content.append(meta, summary);
        const actions = document.createElement('div'); actions.className = 'workspace-notification-actions';
        if (row.readToken) {
            const label = document.createElement('label');
            const check = document.createElement('input'); check.type = 'checkbox'; check.checked = !row.unread; check.disabled = !row.unread || marking;
            check.setAttribute('aria-label', '标记为已读'); label.append(check, document.createTextNode('已读'));
            check.onchange = async () => {
                if (!check.checked || marking || !active()) return;
                marking = true; render();
                const body = new FormData(preview.querySelector('[data-message-notification-form]')); body.set('Token', row.readToken);
                try {
                    const response = await fetch('/messages/notifications/read', { method: 'POST', body, credentials: 'same-origin', redirect: 'manual' });
                    if (!response.ok) throw new Error('Read failed');
                    const value = await response.json();
                    if (value.account !== account) throw new Error('Account changed');
                    if (!active()) return;
                    unread = value.count; count.dataset.notificationCount = String(unread); cursor.markRead(row.id); pending = undefined; refresh.hidden = true;
                    window.dispatchEvent(new Event('private-message-changed'));
                } catch {
                    if (active()) { marking = false; render(); status.hidden = false; status.textContent = '标记未确认，请重试或重新打开通知。'; return; }
                } finally { marking = false; }
                if (active()) render();
            };
            actions.append(label);
        }
        const details = document.createElement('a'); details.href = row.url; details.textContent = '详情'; details.className = 'workspace-notification-details';
        actions.append(details); item.append(content, actions); container.append(item);
    }
    async function load(poll = false) {
        if (!active() || controller || marking || document.hidden) return;
        controller = new AbortController();
        const timeout = setTimeout(() => controller?.abort(), 10000);
        try {
            const response = await fetch('/messages/preview', { credentials: 'same-origin', cache: 'no-store', redirect: 'manual', headers: { Accept: 'application/json' }, signal: controller.signal });
            if (!response.ok) throw new Error('Notifications unavailable');
            const result = await response.json();
            if (!active()) return;
            if (result.account !== account) { session.stop(); position.textContent = '0/0'; status.hidden = false; status.textContent = '账号已切换，请刷新页面后查看。'; return; }
            unread = result.unread; count.textContent = `未读 ${unread} 条`; count.dataset.notificationCount = String(unread);
            if (poll) {
                if (!marking && cursor.hasNew(result.rows)) { pending = result.rows; refresh.hidden = false; }
            } else { cursor.replace(result.rows); render(); }
        } catch { if (active() && !poll) { status.hidden = false; status.textContent = '暂时无法读取私信，请关闭后重试。'; } }
        finally { clearTimeout(timeout); controller = undefined; }
    }
    prev.onclick = () => { cursor.move(-1); render(); };
    next.onclick = () => { cursor.move(1); render(); };
    filter.onchange = () => { cursor.filter(filter.checked); try { localStorage.setItem(preferenceKey, String(filter.checked)); } catch { } render(); };
    refresh.onclick = () => { if (pending && !marking) { cursor.replace(pending); pending = undefined; refresh.hidden = true; render(); } };
    refresh.hidden = true;
    render(); status.hidden = false; status.textContent = '正在读取私信…';
    void load(); timer = setInterval(() => void load(true), 30000);
}, true);
window.addEventListener('pagehide', () => { const preview = getPreview(); if (preview) close(preview); });
