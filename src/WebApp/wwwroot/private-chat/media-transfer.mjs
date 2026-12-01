// Application framing carried entirely inside the existing verified Matrix/Olm encrypted events.
// The relay sees only the original small ciphertext envelopes, never file names, bytes or hashes.
import {voiceInfo} from "./voice-format.mjs";
import {forwardInfo} from "./forward-format.mjs";
export const mediaLimits = {files:6,fileBytes:2*1024*1024,totalBytes:6*1024*1024,chunkBytes:9000,bundleBytes:9*1024*1024};
const uuid = /^[a-f0-9]{8}(?:-[a-f0-9]{4}){3}-[a-f0-9]{12}$/;
const hashPattern = /^[a-f0-9]{64}$/;
const encoder = new TextEncoder();
export function base64(bytes) {
    let result="";
    for(let i=0;i<bytes.length;i+=8192)result+=String.fromCharCode(...bytes.subarray(i,i+8192));
    return btoa(result);
}
export function unbase64(value) {
    if(typeof value!=="string" || value.length%4 || !/^[A-Za-z0-9+/]*={0,2}$/.test(value))throw Error("附件编码无效。");
    return Uint8Array.from(atob(value),character=>character.charCodeAt(0));
}
export const safeName = name => {
    let value=String(name||"附件").replace(/[\\/\x00-\x1f\x7f<>:"|?*]/g,"_").slice(0,120).trim().replace(/[. ]+$/,"") || "附件";
    if(/^(con|prn|aux|nul|com[1-9]|lpt[1-9])(?:\.|$)/i.test(value))value="_"+value;
    return value;
};
export async function digest(bytes) { return Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256",bytes)),x=>x.toString(16).padStart(2,"0")).join(""); }
export function validateFiles(files) {
    if(!Array.isArray(files)||!files.length||files.length>mediaLimits.files)throw Error("每条消息最多添加 6 个附件。");
    let total=0;const ids=new Set();
    return files.map(file=>{
        if(!uuid.test(file.id)||ids.has(file.id)||!Number.isSafeInteger(file.size)||file.size<0||file.size>mediaLimits.fileBytes ||
            typeof file.data!=="string"||file.data.length>Math.ceil(mediaLimits.fileBytes/3)*4)throw Error("附件信息或大小无效。");
        ids.add(file.id);total+=file.size;
        const bytes=unbase64(file.data);
        if(total>mediaLimits.totalBytes||bytes.length!==file.size)throw Error("附件总量超过 6 MB，或内容不完整。");
        const voice=file.voice?voiceInfo(bytes):null;
        if(file.voice && (!voice||voice.durationMs<100||file.voice.version!==1||file.type!=="audio/wav"||voice.durationMs!==file.voice.durationMs))
            throw Error("语音格式或时长无效，单条最长 60 秒。");
        return {id:file.id,name:safeName(file.name),type:typeof file.type==="string"?file.type.slice(0,100):"application/octet-stream",size:file.size,data:file.data,...(voice?{voice}:{})};
    });
}
export function createMediaTransfer({saved,history,save,ack,control}) {
    const sending=new Map();
    async function encoded(row) {
        if(sending.has(row.id))return sending.get(row.id);
        const bytes=encoder.encode(JSON.stringify({version:1,text:row.text,files:validateFiles(row.files),forwarded:forwardInfo(row.forwarded)}));
        if(bytes.length>mediaLimits.bundleBytes)throw Error("附件消息超过传输上限。");
        const state={bytes,hash:await digest(bytes),count:Math.ceil(bytes.length/mediaLimits.chunkBytes),next:0,offered:false,sentAt:0,error:""};
        sending.set(row.id,state);return state;
    }
    const validStart=value=>Number.isSafeInteger(value.bytes)&&value.bytes>0&&value.bytes<=mediaLimits.bundleBytes&&
        value.count===Math.ceil(value.bytes/mediaLimits.chunkBytes)&&hashPattern.test(value.hash||"");
    function report(meta) { control({kind:"media-progress",id:meta.id,hash:meta.hash,next:meta.next}); }
    async function assemble(meta) {
        const parts=(await saved.transferParts(meta.id)).sort((a,b)=>a.index-b.index);
        if(parts.length!==meta.count||parts.some((part,index)=>part.index!==index))throw Error("附件分块不完整。");
        const bytes=new Uint8Array(meta.bytes);let offset=0;
        for(const part of parts){const data=unbase64(part.data);bytes.set(data,offset);offset+=data.length;}
        if(offset!==meta.bytes||await digest(bytes)!==meta.hash)throw Error("附件校验未通过。");
        const bundle=JSON.parse(new TextDecoder("utf-8",{fatal:true}).decode(bytes));
        if(bundle.version!==1||typeof bundle.text!=="string"||bundle.text.length>2000)throw Error("附件消息格式无效。");
        const files=validateFiles(bundle.files);
        const forwarded=forwardInfo(bundle.forwarded);
        await save({id:meta.id,own:false,delivered:true,text:bundle.text,files,...(forwarded?{forwarded}:{}),mediaHash:meta.hash,created:Date.now()});
        await saved.clearTransfer(meta.id);
        ack(meta.id);
    }
    return {
        async *offlinePackets(row) {
            const state=await encoded(row);
            yield {kind:"media-start",id:row.id,hash:state.hash,bytes:state.bytes.length,count:state.count};
            for(let index=0;index<state.count;index++) yield {kind:"media-part",id:row.id,hash:state.hash,index,
                data:base64(state.bytes.subarray(index*mediaLimits.chunkBytes,(index+1)*mediaLimits.chunkBytes))};
        },
        progress() { return Object.fromEntries(Array.from(sending,([id,state])=>[id,{received:state.next,total:state.count,error:state.error}])); },
        retry() { for(const state of sending.values()){state.error="";state.offered=false;state.sentAt=0;} },
        delivered(id) { sending.delete(id); },
        async next(row) {
            const state=await encoded(row),now=Date.now();
            if(state.error||now-state.sentAt<1600)return null;
            state.sentAt=now;
            if(!state.offered||state.next>=state.count)return {kind:"media-start",id:row.id,hash:state.hash,bytes:state.bytes.length,count:state.count};
            return {kind:"media-part",id:row.id,hash:state.hash,index:state.next,
                data:base64(state.bytes.subarray(state.next*mediaLimits.chunkBytes,(state.next+1)*mediaLimits.chunkBytes))};
        },
        async incoming(value) {
            if(!uuid.test(value.id||"")||!hashPattern.test(value.hash||""))return;
            if(value.kind==="media-progress"||value.kind==="media-error") {
                const state=sending.get(value.id);
                if(!state||state.hash!==value.hash)return;
                if(value.kind==="media-error"){state.error="附件校验未通过，请重试连接。";return;}
                if(!Number.isSafeInteger(value.next)||value.next<0||value.next>state.count)return;
                state.offered=true;state.next=value.next;state.sentAt=0;return;
            }
            const existing=history.get(value.id);
            if(existing) { if(!existing.own&&existing.mediaHash===value.hash)ack(value.id); return; }
            if(value.kind==="media-start") {
                if(!validStart(value))return;
                let meta=await saved.transfer(value.id);
                if(meta&&(meta.hash!==value.hash||meta.bytes!==value.bytes||meta.count!==value.count))return;
                if(!meta){meta={id:value.id,hash:value.hash,bytes:value.bytes,count:value.count,next:0};await saved.saveTransfer(meta);}
                if(meta.next===meta.count)await assemble(meta);else report(meta);
                return;
            }
            if(value.kind!=="media-part")return;
            const meta=await saved.transfer(value.id);
            if(!meta||meta.hash!==value.hash||!Number.isSafeInteger(value.index)||value.index<0||value.index>=meta.count)return;
            if(value.index!==meta.next){report(meta);return;}
            try {
                if(typeof value.data!=="string"||value.data.length>12000)return;
                const bytes=unbase64(value.data),expected=Math.min(mediaLimits.chunkBytes,meta.bytes-value.index*mediaLimits.chunkBytes);
                if(bytes.length!==expected)return;
                await saved.saveTransfer({id:meta.id+":"+value.index,index:value.index,data:value.data});
                meta.next++;await saved.saveTransfer(meta);
                if(meta.next===meta.count)await assemble(meta);else report(meta);
            } catch(error) {
                // No final ACK or visible message is created for invalid/incomplete attachments.
                await saved.clearTransfer(meta.id).catch(()=>{});
                control({kind:"media-error",id:meta.id,hash:meta.hash});
            }
        }
    };
}
