(() => {
    if (location.hostname !== "private-chat.jieshanghui.invalid" || !window.chrome?.webview) return;
    document.documentElement.classList.add("private-native-windows");
    const channel = window.chrome.webview;
    const pending = new Map();
    let nextId = 0;
    channel.addEventListener("message", ({data}) => {
        const request = pending.get(data?.id);
        if (!request) return;
        pending.delete(data.id);
        if (typeof data.result === "string") request.resolve(data.result);
        else request.reject(new Error(data.error ?? "Windows 私密聊天连接已中断。"));
    });
    window.HybridWebView = {
        InvokeDotNet(method, [action, body] = []) {
            return new Promise((resolve,reject) => {
                const id = ++nextId;
                pending.set(id,{resolve,reject});
                channel.postMessage({id,method,action,body});
            });
        }
    };
})();
