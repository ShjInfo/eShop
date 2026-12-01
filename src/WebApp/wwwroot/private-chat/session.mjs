import {
    initAsync, OlmMachine, UserId, DeviceId, DeviceLists, RequestType, VerificationMethod,
    VerificationRequestPhase, CollectStrategy, ProcessedToDeviceEventType
} from "./vendor/matrix-18.7.0/index.mjs";
import {localChat} from "./local.mjs?v=2";
import {createMediaTransfer,validateFiles} from "./media-transfer.mjs?v=3";
import {forwardInfo} from "./forward-format.mjs";
import {createMailbox} from "./mailbox.mjs?v=2";
import {retryGate} from "./retry-gate.mjs";

const wait = ms => new Promise(resolve => setTimeout(resolve,ms));
const TYPES = {encrypted:"m.room.encrypted",message:"m.room.message",request:"m.key.verification.request"};
const idPattern = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/;
let wasm;

async function startWasm() {
    if (!wasm) wasm = (async () => {
        const response = await fetch(new URL("./vendor/matrix-18.7.0/pkg/matrix_sdk_crypto_wasm_bg.wasm",import.meta.url));
        if (!response.ok) throw new Error("无法加载 Matrix 加密组件。");
        // Local HybridWebView runtimes may serve the asset as application/octet-stream.
        const url = URL.createObjectURL(new Blob([await response.arrayBuffer()],{type:"application/wasm"}));
        try { await initAsync(url); }
        finally { URL.revokeObjectURL(url); }
    })();
    return wasm;
}

export class OlmRemoteError extends Error {
    constructor(status,message) { super(message); this.status = status; }
}

export async function openPrivateChat(scope, rpc, update, signal, options = {}) {
    const throttled = retryGate();
    await startWasm();
    if (signal.aborted) return;
    const saved = await localChat(scope);
    let machine;
    try { await runSession(); }
    finally { machine?.close(); saved.close(); }

    async function runSession() {
        const device = saved.device.id;
        let state;
        try { state = await rpc("state",{}); }
        catch (error) {
            if (!saved.device.state || [400,401,403,404,409].includes(error.status)) throw error;
            state = saved.device.state;
        }
        if (state.own && state.own.deviceId !== device)
            throw new Error("此联系人使用另一台设备配对，请在原设备打开。");
        machine = await OlmMachine.initialize(new UserId(state.ownUser),new DeviceId(device),scope,saved.device.password);
        machine.roomKeyForwardingEnabled = false;
        machine.roomKeyRequestsEnabled = false;
        const keys = machine.identityKeys;
        const ownKeys = {curve:keys.curve25519.toBase64(),signing:keys.ed25519.toBase64()};
        keys.free();
        const stateUser = state.ownUser, targetUser = state.peerUser;
        const history = new Map((await saved.rows()).map(row => [row.id,row]));
        const receivingAcks = new Set();
        const verificationOutbox = new Map();
        let current, sas, startedHere = false, myConfirmation = false, peerDeviceId;
        let peerCurve, peerSigning, ready = false, online = false, lastAttempt = 0, lastSync = 0;
        let phaseNotice = "", errorNotice = "", terminated = false;
        let sendingId = null;
        const awaitingAckIds = new Set();
        const controls = new Map();
        const capabilities=await saved.transfer("peer-capabilities");
        let peerMedia = capabilities?.media===true, peerForward = capabilities?.forward===true, featuresSentAt = 0;
        const featureId = crypto.randomUUID();
        const media = options.media ? createMediaTransfer({saved,history,save,ack:id=>receivingAcks.add(id),
            control:value=>controls.set(value.kind+":"+value.id,value)}) : null;
        const mailbox=createMailbox({saved,history,save,rpc,seal:sealed,media,incoming,
            identity:()=>({device,peer:peerDeviceId}),policy:()=>state.delivery,ready:()=>ready});
        let tail = Promise.resolve();

        function serial(action) {
            const next = tail.then(() => {
                if (signal.aborted || terminated) return;
                return action();
            });
            tail = next.catch(() => {});
            return next;
        }

        const peerDevice = () => machine.getDevice(new UserId(targetUser),new DeviceId(peerDeviceId));
        function localKey(record,name) { return record.deviceKeys.keys[name + ":" + record.deviceId]; }
        function show() {
            if (signal.aborted) return;
            update({
                ready, online, delivery:state.delivery, rows:Array.from(history.values()).sort((a,b)=>a.created-b.created),
                sendingId, awaitingAckIds:Array.from(awaitingAckIds), peerMedia, peerForward, mediaProgress:media?.progress() ?? {},
                state:phaseNotice, error:errorNotice,
                canStart:Boolean(peerDeviceId && !ready && (!current || current.isCancelled())),
                canAccept:Boolean(current && !startedHere && current.phase() === VerificationRequestPhase.Requested),
                code:sas?.decimals() ? Array.from(sas.decimals()) : null,
                canConfirm:Boolean(sas?.canBePresented() && !sas.isDone() && !myConfirmation),
                canCancel:Boolean(current && !current.isDone() && !current.isCancelled()),
                send: (text,files,forwarded) => serial(() => enqueue(text,files,forwarded)),
                saveDelivery:(input)=>serial(async()=>{state.delivery=await rpc("delivery-settings",{...input,device,peer:peerDeviceId});show();}),
                retry: () => serial(async () => {
                    try {
                        for(const row of history.values())if(row.own&&!row.delivered&&row.mail?.state==="Expired")
                            await save({...row,mail:null,allowMailbox:state.delivery?.own?.allowSend===true});
                        lastAttempt = lastSync = 0; media?.retry(); await tick();
                    }
                    catch (error) { fault(error); throw error; }
                }),
                excerpt: (action,input) => {
                    if (!ready || terminated || signal.aborted) throw new Error("请先完成双方设备配对。");
                    return rpc("excerpt-" + action,{...input,device,peer:peerDeviceId});
                },
                start: () => serial(begin), accept: () => serial(accept),
                confirm: () => serial(confirm), cancel: () => serial(cancel)
            });
        }

        async function updateState(next) {
            if (next.ownUser !== stateUser || next.peerUser !== targetUser ||
                (next.own && (next.own.deviceId !== device || localKey(next.own,"curve25519") !== ownKeys.curve ||
                localKey(next.own,"ed25519") !== ownKeys.signing)))
                throw new OlmRemoteError(409,"设备密钥已变化，请使用原配对设备。");
            if (next.peer) {
                const curve = localKey(next.peer,"curve25519"), signing = localKey(next.peer,"ed25519");
                if (peerDeviceId && (next.peer.deviceId !== peerDeviceId || curve !== peerCurve || signing !== peerSigning))
                    throw new OlmRemoteError(409,"对方设备密钥已变化，请停止发送并重新核对。");
                if (!peerDeviceId) {
                    const query = machine.queryKeysForUsers([new UserId(targetUser)]);
                    await machine.markRequestAsSent(query.id,query.type,JSON.stringify({
                        device_keys:{[targetUser]:{[next.peer.deviceId]:next.peer.deviceKeys}}
                    }));
                    const enrolled = await machine.getDevice(new UserId(targetUser),new DeviceId(next.peer.deviceId));
                    if (!enrolled) throw new OlmRemoteError(409,"对方设备公钥签名无法通过校验。");
                    peerDeviceId = next.peer.deviceId;
                    peerCurve = curve;
                    peerSigning = signing;
                }
            }
            state = next;
            if (next.own && next.peer) {
                const prior = saved.device.state;
                if (prior?.peer && (localKey(prior.peer,"ed25519") !== peerSigning || localKey(prior.peer,"curve25519") !== peerCurve))
                    throw new OlmRemoteError(409,"对方设备密钥已变化，请停止发送并重新核对。");
                if (!prior || prior.own.verified !== next.own.verified || prior.peer.verified !== next.peer.verified ||
                    prior.delivery?.own?.revision!==next.delivery?.own?.revision || prior.delivery?.peerAllowsReceive!==next.delivery?.peerAllowsReceive)
                    await saved.accountState(next);
                const enrolled = await peerDevice();
                const verified = enrolled?.isVerified();
                if (verified && !state.own.verified) {
                    await rpc("confirmed",{device,peer:peerDeviceId});
                    state.own.verified = true;
                    await saved.accountState(state);
                }
                ready = Boolean(verified && state.own.verified && state.peer.verified);
            } else ready = false;
            phaseNotice = ready ? "已通过双方设备验证。"
                : !peerDeviceId ? "请对方在设备上打开本聊天。"
                : current?.isDone() ? "已确认配对码，等待对方设备完成确认。"
                : current?.isCancelled() ? "配对已取消，可以重新发起。"
                : sas?.decimals() ? (myConfirmation ? "已确认，等待对方核对。" : "请通过电话或当面核对这三组数字。")
                : current ? (startedHere ? "等待对方接受或完成配对。" : "对方邀请你核对配对码。")
                : "双方核对配对码后即可发送消息。";
        }

        function queueVerify(requests) {
            for (const request of requests) {
                if (request?.type !== RequestType.ToDevice || !request.event_type.startsWith("m.key.verification.")) continue;
                const content = JSON.parse(request.body).messages?.[targetUser]?.[peerDeviceId];
                if (content && !verificationOutbox.has(request.id))
                    verificationOutbox.set(request.id,{type:request.event_type,content,created:Date.now()});
            }
        }

        async function replenish() {
            const count = state.own?.keyCount ?? 0;
            const requests = await machine.outgoingRequests();
            queueVerify(requests);
            const upload = requests.find(r => r.type === RequestType.KeysUpload);
            if (!upload || (state.own && count > 24)) return;
            const packet = JSON.parse(upload.body);
            if (!state.own && !packet.device_keys) throw new OlmRemoteError(409,"本机设备公钥缺失，请使用原配对设备。");
            const result = await rpc("keys",{device,upload:packet});
            await machine.markRequestAsSent(upload.id,upload.type,JSON.stringify({
                one_time_key_counts:{signed_curve25519:result.count}
            }));
            state = await rpc("state",{});
        }

        async function begin() {
            if (ready || !peerDeviceId || (current && !current.isCancelled())) return;
            const target = await peerDevice();
            const [request,packet] = target.requestVerification([VerificationMethod.SasV1]);
            current = request;
            sas = undefined;
            myConfirmation = false;
            startedHere = true;
            queueVerify([packet]);
            phaseNotice = "等待对方接受配对。";
            show();
        }

        async function accept() {
            if (!current || startedHere) return;
            queueVerify([current.acceptWithMethods([VerificationMethod.SasV1])]);
            phaseNotice = "正在生成配对码。";
            show();
        }

        async function confirm() {
            if (!sas?.canBePresented() || sas.isDone() || myConfirmation) return;
            queueVerify(await sas.confirm());
            myConfirmation = true;
            phaseNotice = "已确认，等待对方核对。";
            show();
        }

        async function cancel() {
            if (!current || current.isDone()) return;
            queueVerify([current.cancel()]);
            phaseNotice = "配对已取消，可以重新发起。";
            show();
        }

        async function save(row) {
            await saved.save(row);
            history.set(row.id,row);
        }

        async function enqueue(value,attachments,marker) {
            const text = value.trim();
            const files = attachments?.length ? validateFiles(attachments) : null;
            const forwarded = forwardInfo(marker);
            if (forwarded && !options.forwarding) throw new Error("当前客户端不支持转发。");
            if (!ready || (!text && !files) || text.length > 2000 || (files && !media)) throw new Error("双方完成配对后可发送 2000 字以内的消息；附件需使用支持的客户端。");
            const lastCreated = Array.from(history.values()).reduce((last,row)=>row.own ? Math.max(last,row.created) : last,0);
            const id=crypto.randomUUID();
            await save({id, own:true, delivered:false, allowMailbox:state.delivery?.own?.allowSend===true,
                text, ...(files ? {files} : {}), ...(forwarded?{forwarded}:{}), created:Math.max(Date.now(),lastCreated+1)});
            show();
            return id;
        }

        async function incoming(event,recovery) {
            if (!event || event.sender !== targetUser) return;
            if (!peerDeviceId) await updateState(await rpc("state",{}));
            const processed = recovery?.cached?.events ?? await machine.receiveSyncChanges(JSON.stringify([event]),new DeviceLists(),
                new Map([["signed_curve25519",state.own?.keyCount ?? 0]]));
            if(recovery&&!Array.from(processed).some(result=>result.type===ProcessedToDeviceEventType.Decrypted))
                throw Error("离线密文尚未通过设备解密，保留待领取；不会标为已送达。");
            // Persist decrypted application events locally before advancing the mailbox cursor.
            if(recovery&&!recovery.cached)await saved.saveTransfer({id:recovery.key,
                events:Array.from(processed,result=>({type:result.type,rawEvent:result.rawEvent}))});
            let completed;
            if (event.type === TYPES.request && !ready) {
                const flow = machine.getVerificationRequest(new UserId(targetUser),event.content.transaction_id);
                if (flow && current && startedHere && !current.isCancelled() && !current.isDone() &&
                    flow.flowId !== current.flowId) {
                    if (stateUser < targetUser) queueVerify([flow.cancel()]);
                    else queueVerify([current.cancel()]);
                }
                if (flow && (!current || current.isCancelled() || current.isDone())) {
                    current = flow;
                    startedHere = myConfirmation = false;
                    sas = undefined;
                }
            }
            if (current && !current.isCancelled() && !current.isDone()) {
                if (startedHere && !sas && current.phase() === VerificationRequestPhase.Ready) {
                    const exchange = await current.startSas();
                    if (exchange) { sas = exchange[0]; queueVerify([exchange[1]]); }
                } else if (!sas) {
                    const exchange = machine.getVerification(new UserId(targetUser),current.flowId);
                    if (exchange && exchange instanceof Object && typeof exchange.decimals === "function") {
                        sas = exchange;
                        queueVerify([sas.accept()]);
                    }
                }
            }
            queueVerify(await machine.outgoingRequests());
            if (event.type === TYPES.encrypted && ready) {
                const sender = await peerDevice();
                if (!sender?.isVerified() || event.content.sender_key !== peerCurve) return;
                for (const result of processed) {
                    if (result.type !== ProcessedToDeviceEventType.Decrypted) continue;
                    const clear = JSON.parse(result.rawEvent);
                    if (clear.type !== TYPES.message || clear.sender !== targetUser || clear.content?.msgtype !== "m.text") continue;
                    let value;
                    try { value = JSON.parse(clear.content.body); } catch { continue; }
                    if (!idPattern.test(value?.id ?? "")) continue;
                    const original = history.get(value.id);
                    if(value.kind === "features" && media && value.media === 1) {
                        peerMedia = true;
                        peerForward = value.forward === 1;
                        await saved.saveTransfer({id:"peer-capabilities",media:peerMedia,forward:peerForward});
                        // A capability packet can arrive before the other side finishes SAS verification.
                        // Reply to requests even if we have already advertised, without creating a reply loop.
                        if(!value.reply) controls.set("features",{kind:"features",id:featureId,media:1,reply:true,...(options.forwarding?{forward:1}:{})});
                    } else if(typeof value.kind === "string" && value.kind.startsWith("media-") && media) {
                        await media.incoming(value);
                    } else if (value.kind === "ack" && original?.own && !original.delivered) {
                        await save({...original,delivered:true,deliveredAt:Date.now()});
                        awaitingAckIds.delete(original.id);
                        media?.delivered(original.id);
                    } else if (value.kind === "note" && typeof value.text === "string" &&
                        value.text.length > 0 && value.text.length <= 2000 && !original?.own) {
                        let forwarded;
                        try { forwarded=forwardInfo(value.forwarded); } catch { continue; }
                        if (forwarded && !options.forwarding) continue;
                        if (!original) await save({id:value.id,own:false,delivered:true,text:value.text,...(forwarded?{forwarded}:{}),created:Date.now()});
                        receivingAcks.add(value.id);
                    }
                    if(recovery&&history.get(value.id)?.own===false&&history.get(value.id)?.delivered) {
                        completed=value.id;receivingAcks.delete(value.id);
                        for(const [key,control] of controls)if(control.id===value.id)controls.delete(key);
                    }
                }
            }
            await updateState(state);
            show();
            return completed;
        }

        async function sealed(value) {
            const target = await peerDevice();
            if (!target?.isVerified()) throw new OlmRemoteError(409,"请重新核对配对设备。");
            const claim = await machine.getMissingSessions([new UserId(targetUser)]);
            if (claim) {
                const oneTimeKey = await rpc("claim",{device,peer:peerDeviceId});
                await machine.markRequestAsSent(claim.id,claim.type,JSON.stringify({
                    one_time_keys:{[targetUser]:{[peerDeviceId]:oneTimeKey}}
                }));
            }
            return JSON.parse(await target.encryptToDeviceEvent(TYPES.message,{
                msgtype:"m.text",body:JSON.stringify(value)
            },CollectStrategy.onlyTrustedDevices()));
        }

        function fault(error) {
            if (signal.aborted) return;
            if (throttled.limited(error)) {
                errorNotice = `操作频繁，${throttled.seconds} 秒后自动重试；未送达内容仍保留在本机。`;
                show();
                return;
            }
            if ([401,403,404].includes(error.status) ||
                (error.status === 409 && /密钥已变化|另一台设备|公钥签名|原配对设备/.test(error.message))) {
                terminated = true;
                ready = false;
                history.clear();
            }
            online = false;
            errorNotice = error.message || "连接暂时中断，消息保留在本机。";
            show();
        }

        async function receive() {
            while (!signal.aborted && !terminated) {
                if (!state.own) { await wait(500); continue; }
                try {
                    const result = await rpc("receive",{device});
                    if (result.event) await serial(() => incoming(result.event));
                } catch (error) { fault(error); await wait(1250); }
            }
        }

        async function tick() {
            const now = Date.now();
            if (throttled.blocked) { show(); return; }
            if (now - lastSync > 1400) {
                lastSync = now;
                await updateState(await rpc("state",{}));
                await replenish();
                online = Boolean(state.peerListening);
                errorNotice = "";
            }
            if(ready)await mailbox.receive();
            const verification = verificationOutbox.entries().next().value;
            if (verification) {
                const [id,packet] = verification;
                if (now - packet.created > 120000) { verificationOutbox.delete(id); return; }
                if (await rpc("send",{device,peer:peerDeviceId,type:packet.type,content:packet.content})) {
                    verificationOutbox.delete(id);
                    await machine.markRequestAsSent(id,RequestType.ToDevice,"{}");
                }
            } else if (ready) {
                const ack = receivingAcks.values().next().value;
                // IndexedDB restores rows by random message ID, so explicitly restore queue order.
                const note = Array.from(history.values()).filter(row => row.own && !row.delivered)
                    .sort((a,b)=>a.created-b.created || a.id.localeCompare(b.id))[0];
                const control = controls.entries().next().value;
                if(note?.mail){await mailbox.send(note);show();return;}
                if(note&&!online&&(!note.files?.length||peerMedia)&&(!note.forwarded||peerForward)) {
                    if(await mailbox.send(note)){show();return;}
                }
                if(!online){show();return;}
                const fast = Boolean(control || note?.files?.length);
                if(now-lastAttempt < (fast ? 80 : 2000)){show();return;}
                const features = media && (!featuresSentAt || ((!peerMedia || options.forwarding && !peerForward) && now-featuresSentAt>15000));
                const blockedForward = note?.forwarded && !peerForward;
                const value = ack ? {kind:"ack",id:ack} : control ? control[1] : features ? {kind:"features",id:featureId,media:1,...(options.forwarding?{forward:1}:{})} :
                    blockedForward ? null : note?.files?.length ? peerMedia ? await media.next(note) : null : note ? {kind:"note",id:note.id,text:note.text,...(note.forwarded?{forwarded:note.forwarded}:{})} : null;
                if (value) {
                    lastAttempt = now;
                    const isNote = value.id===note?.id && (value.kind==="note"||value.kind==="media-start"||value.kind==="media-part");
                    if (isNote) { sendingId = note.id; show(); }
                    try {
                        const content = await sealed(value);
                        if (await rpc("send",{device,peer:peerDeviceId,type:TYPES.encrypted,content})) {
                            if (ack) receivingAcks.delete(ack);
                            else if(control) controls.delete(control[0]);
                            else if(isNote) awaitingAckIds.add(note.id);
                            if(value.kind==="features") featuresSentAt=now;
                        }
                    } finally { sendingId = null; }
                }
            }
            show();
        }

        // Start with the stored verification state so a paired device can still queue messages offline.
        try { await updateState(state); } catch (error) { fault(error); }
        show();
        const receiving = receive();
        try {
            while (!signal.aborted && !terminated) {
                try { await serial(tick); } catch (error) { fault(error); }
                await wait(media && (controls.size || Array.from(history.values()).some(row=>row.own&&!row.delivered&&row.files?.length)) ? 80 : 450);
            }
        } finally { await receiving; await tail; }
    }
}
