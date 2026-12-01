// Throttling changes scheduling only; never replace or discard an outbox message.
export function retryGate(now = () => Date.now()) {
    let until = 0, failures = 0;
    return {
        limited(error) {
            if (error?.status !== 429) return false;
            failures = Math.min(failures + 1, 4);
            const seconds = Number(error.retryAfterSeconds);
            const delay = Number.isFinite(seconds) && seconds > 0 ? Math.min(seconds, 300) : Math.min(10 * 2 ** (failures - 1), 60);
            until = Math.max(until, now() + delay * 1000);
            return true;
        },
        get blocked() { return now() < until; },
        get seconds() { return Math.max(0, Math.ceil((until - now()) / 1000)); }
    };
}
