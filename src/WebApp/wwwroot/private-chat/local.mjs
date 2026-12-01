const encoder = new TextEncoder();
const decoder = new TextDecoder();
const bytesHex = bytes => Array.from(bytes, x => x.toString(16).padStart(2,"0")).join("");

function database() {
    return new Promise((resolve, reject) => {
        let blocked=false;
        const req = indexedDB.open("jieshanghui-private-v1",2);
        req.onupgradeneeded = () => {
            if (!req.result.objectStoreNames.contains("devices")) req.result.createObjectStore("devices");
            if (!req.result.objectStoreNames.contains("messages")) req.result.createObjectStore("messages", {keyPath:["scope","id"]});
            if (!req.result.objectStoreNames.contains("transfers")) req.result.createObjectStore("transfers", {keyPath:["scope","id"]});
        };
        req.onsuccess = () => { if(blocked){req.result.close();return;} req.result.onversionchange=()=>req.result.close();resolve(req.result); };
        req.onerror = () => reject(req.error);
        req.onblocked = () => { blocked=true;reject(new Error("请关闭本机其他旧版私聊窗口后重试，聊天记录不会清除。")); };
    });
}

export async function localChat(scope) {
    const db = await database();
    function run(table, mode, action) {
        return new Promise((resolve,reject) => {
            const tx = db.transaction(table,mode);
            const req = action(tx.objectStore(table));
            tx.oncomplete = () => resolve(req.result);
            tx.onabort = () => reject(tx.error ?? new Error("本机存储不可用。"));
        });
    }
    let device = await run("devices","readonly",store=>store.get(scope));
    if (!device) {
        device = {
            id: bytesHex(crypto.getRandomValues(new Uint8Array(16))),
            password: bytesHex(crypto.getRandomValues(new Uint8Array(32))),
            key: await crypto.subtle.generateKey({name:"AES-GCM",length:256},false,["encrypt","decrypt"])
        };
        await run("devices","readwrite",store=>store.add(device,scope));
    }
    async function decrypt(row) {
        if (!row) return null;
        const bytes = await crypto.subtle.decrypt({name:"AES-GCM",iv:row.iv,additionalData:encoder.encode(scope+"/"+row.id)},device.key,row.data);
        return JSON.parse(decoder.decode(bytes));
    }
    async function put(table,row) {
        const iv = crypto.getRandomValues(new Uint8Array(12));
        const data = await crypto.subtle.encrypt({name:"AES-GCM",iv,additionalData:encoder.encode(scope+"/"+row.id)},device.key,encoder.encode(JSON.stringify(row)));
        await run(table,"readwrite",store=>store.put({scope,id:row.id,iv,data}));
    }
    return {
        get device() { return device; },
        async accountState(state) {
            device = {...device,state};
            await run("devices","readwrite",store=>store.put(device,scope));
        },
        async rows() {
            const rows = await run("messages","readonly",store=>store.getAll(
                IDBKeyRange.bound([scope,""],[scope,"\uffff"])));
            return Promise.all(rows.map(decrypt));
        },
        async save(row) {
            await put("messages",row);
        },
        async remove(id) { await run("messages","readwrite",store=>store.delete([scope,id])); },
        async transfer(id) { return decrypt(await run("transfers","readonly",store=>store.get([scope,id]))); },
        async saveTransfer(row) { await put("transfers",row); },
        async transferParts(id) {
            const rows = await run("transfers","readonly",store=>store.getAll(IDBKeyRange.bound([scope,id+":"],[scope,id+":\uffff"])));
            return Promise.all(rows.map(decrypt));
        },
        async clearTransfer(id) {
            await run("transfers","readwrite",store=>store.delete(IDBKeyRange.bound([scope,id],[scope,id+":\uffff"])));
        },
        close() { db.close(); }
    };
}
