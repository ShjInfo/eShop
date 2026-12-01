// This marker is inside the encrypted payload. It carries no original sender, receipt or witness identity.
export function forwardInfo(value) {
    if (value === undefined) return undefined;
    if (!value || value.version !== 1 || typeof value.note !== "string" || value.note.length > 500)
        throw Error("转发说明格式无效，最多 500 字。");
    return {version:1,note:value.note};
}
