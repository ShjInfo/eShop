export class NotificationCursor {
    constructor(onlyUnread = false) { this.rows = []; this.onlyUnread = onlyUnread; this.index = 0; }
    get visible() { return this.rows.filter(row => !this.onlyUnread || row.unread); }
    get current() { return this.visible[this.index]; }
    get canPrevious() { return this.index > 0; }
    get canNext() { return this.index + 1 < this.visible.length; }
    replace(rows) {
        const id = this.current?.id;
        this.rows = [...rows].sort((a, b) => {
            const left = BigInt(a.stamp), right = BigInt(b.stamp);
            return left === right ? String(a.id).localeCompare(String(b.id)) : left > right ? -1 : 1;
        });
        const found = this.visible.findIndex(row => row.id === id);
        this.index = found >= 0 ? found : 0;
    }
    filter(value) { this.onlyUnread = value; this.index = 0; }
    move(direction) { this.index = Math.max(0, Math.min(this.index + direction, this.visible.length - 1)); }
    markRead(id) {
        this.rows = this.rows.map(row => row.id === id ? { ...row, unread: false } : row);
        this.index = Math.min(this.index, Math.max(0, this.visible.length - 1));
    }
    hasNew(rows) { return rows.some(row => !this.rows.some(old => old.id === row.id && old.stamp === row.stamp)); }
}
