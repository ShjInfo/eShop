import {base64,unbase64,safeName,mediaLimits} from "./media-transfer.mjs";
import {voiceInfo,voiceWaveform} from "./voice-format.mjs";
import {composerIcon} from "./composer-icons.mjs";

export const fileSize = bytes => bytes < 1024 ? bytes+" B" : bytes < 1024*1024 ? (bytes/1024).toFixed(1)+" KB" : (bytes/1024/1024).toFixed(1)+" MB";
function imageType(bytes) {
    if(bytes[0]===0x89&&bytes[1]===0x50&&bytes[2]===0x4e&&bytes[3]===0x47)return "image/png";
    if(bytes[0]===0xff&&bytes[1]===0xd8&&bytes[2]===0xff)return "image/jpeg";
    if(bytes[0]===0x47&&bytes[1]===0x49&&bytes[2]===0x46&&bytes[3]===0x38)return "image/gif";
    if(bytes[0]===0x52&&bytes[1]===0x49&&bytes[2]===0x46&&bytes[3]===0x46&&bytes[8]===0x57&&bytes[9]===0x45&&bytes[10]===0x42&&bytes[11]===0x50)return "image/webp";
    if(bytes[0]===0x42&&bytes[1]===0x4d)return "image/bmp";
    return null;
}
export function createAttachmentViewer(parent,add,signal,saveFile) {
    const urls=new Set(),cache=new WeakMap();
    const dialog=add(parent,"dialog","","chat-excerpt-dialog private-attachment-preview");
    dialog.setAttribute("aria-label","附件预览");
    const header=add(dialog,"div","","chat-excerpt-header");
    const title=add(header,"h2","附件预览");
    const close=add(header,"button","关闭","private-chat-button");close.type="button";
    close.addEventListener("click",()=>dialog.close(),{signal});
    const body=add(dialog,"div");
    function content(file) {
        let item=cache.get(file);
        if(!item){
            const bytes=unbase64(file.data),image=imageType(bytes),voice=file.voice?voiceInfo(bytes):null,
                url=URL.createObjectURL(new Blob([bytes],{type:voice?"audio/wav":image||"application/octet-stream"}));
            urls.add(url);item={bytes,image,voice,url,wave:voice?voiceWaveform(bytes):[]};cache.set(file,item);
        }
        return item;
    }
    function open(file) {
        const item=content(file);body.replaceChildren();title.textContent=safeName(file.name);
        add(body,"p",fileSize(file.size)+" · "+(item.image||file.type||"文件"),"composer-help");
        if(item.voice)player(body,item);
        else if(item.image){const image=add(body,"img");image.src=item.url;image.alt=safeName(file.name);}
        else if(/\.(txt|csv|json|log|md)$/i.test(file.name)) {
            add(body,"pre",new TextDecoder().decode(item.bytes.subarray(0,100000))+(item.bytes.length>100000?"\n（预览仅显示前 100 KB）":""));
        } else add(body,"p","此类型显示文件信息，可另存后用本机程序查看。");
        if(saveFile){
            const download=add(body,"button","另存文件","private-chat-button");download.type="button";
            const notice=add(body,"small","","composer-help");
            download.addEventListener("click",async()=>{
                download.disabled=true;
                try{notice.textContent=await saveFile(file)?"文件已另存。":"未保存文件。";}
                catch(error){notice.textContent=error.message;}
                finally{download.disabled=false;}
            },{signal});
        } else {
            const download=add(body,"a","另存文件","private-chat-button");download.href=item.url;download.download=safeName(file.name);
        }
        add(body,"small","私聊附件未提交平台见证。完整文件可通过合约见证由双方核对确认。","composer-help");
        if(!dialog.open)dialog.showModal();
    }
    dialog.addEventListener("close",()=>body.replaceChildren(),{signal});
    signal.addEventListener("abort",()=>{if(dialog.open)dialog.close();body.replaceChildren();for(const url of urls)URL.revokeObjectURL(url);urls.clear();},{once:true});
    function player(parent,item){
        add(parent,"span",`语音留言 · ${(item.voice.durationMs/1000).toFixed(1)} 秒`);
        const wave=add(parent,"div","","private-voice-wave");wave.setAttribute("aria-hidden","true");
        for(const value of item.wave){const bar=add(wave,"i");bar.style.height=Math.round(value*22)+"px";}
        const audio=add(parent,"audio");audio.src=item.url;audio.controls=true;audio.preload="metadata";audio.setAttribute("aria-label","播放语音留言");
        audio.addEventListener("play",()=>{for(const other of document.querySelectorAll('audio'))if(other!==audio)other.pause();},{signal});
    }
    function compactPlayer(parent,item,file){
        const duration=`${(item.voice.durationMs/1000).toFixed(1)} 秒`;
        const play=add(parent,"button","","private-chat-button private-voice-toggle");play.type="button";
        composerIcon(play,"play","播放语音留言");play.title=`播放语音留言 · ${duration}`;
        const wave=add(parent,"div","","private-voice-wave");wave.setAttribute("aria-hidden","true");
        for(const value of item.wave){const bar=add(wave,"i");bar.style.height=Math.round(value*18)+"px";}
        add(parent,"span",duration,"private-voice-duration");
        const audio=add(parent,"audio");audio.src=item.url;audio.hidden=true;audio.preload="metadata";
        audio.setAttribute("aria-label","播放语音留言");
        const notice=add(parent,"span","","private-voice-error");notice.setAttribute("role","alert");notice.hidden=true;
        play.addEventListener("click",async()=>{
            notice.hidden=true;
            if(!audio.paused){audio.pause();return;}
            play.disabled=true;
            try{await audio.play();}catch{notice.textContent="暂时无法播放，请打开详情重试。";notice.hidden=false;}
            finally{play.disabled=false;}
        },{signal});
        function update(){
            composerIcon(play,audio.paused?"play":"pause",audio.paused?"播放语音留言":"暂停语音留言");
            parent.classList.toggle("is-playing",!audio.paused);
        }
        audio.addEventListener("play",()=>{for(const other of document.querySelectorAll('audio'))if(other!==audio)other.pause();update();},{signal});
        audio.addEventListener("pause",update,{signal});audio.addEventListener("ended",update,{signal});
        signal.addEventListener("abort",()=>audio.pause(),{once:true});
        const more=add(parent,"button","","private-chat-button private-voice-more");more.type="button";
        composerIcon(more,"more","查看录音");more.title="查看录音、调整进度或另存";
        more.addEventListener("click",()=>{audio.pause();open(file);},{signal});
    }
    return {
        open,
        render(parent,file) {
            const item=content(file);
            if(item.voice){
                const bubble=add(parent,"div","","private-attachment-card private-voice-bubble");
                compactPlayer(bubble,item,file);return;
            }
            const button=add(parent,"button","","private-chat-button private-attachment-card");button.type="button";
            button.setAttribute("aria-label","预览附件 "+safeName(file.name));
            if(item.image){const image=add(button,"img");image.src=item.url;image.alt=safeName(file.name);image.loading="lazy";}
            add(button,"span",safeName(file.name));add(button,"small",fileSize(file.size));
            button.addEventListener("click",()=>open(file),{signal});
        }
    };
}

export function mountAttachmentDraft({form,toolbar,text,add,signal,changed,viewer,before,pick}) {
    const files=[];
    let loading=false,picking=false,disabled=true;
    const notice=add(form,"small","","composer-attachment-notice");notice.setAttribute("role","status");
    const strip=add(form,"div","","composer-attachment-strip");
    form.insertBefore(strip,text.parentElement);form.insertBefore(notice,strip);
    const inputs=[];
    function picker(caption,accept) {
        const input=add(toolbar,"input");input.type="file";input.multiple=true;input.hidden=true;
        input.setAttribute("aria-label",caption);if(accept)input.accept=accept;
        const button=add(toolbar,"button",caption,"private-chat-button");button.type="button";
        if(before)toolbar.insertBefore(button,before);
        button.addEventListener("click",async()=>{
            if(disabled||loading||picking)return;
            if(!pick){input.click();return;}
            picking=true;changed();
            try{const selected=await pick(!!accept);picking=false;await addFiles(selected);}
            catch(error){notice.textContent=error.message;}
            finally{picking=false;changed();}
        },{signal});
        input.addEventListener("change",()=>{void addFiles(input.files);input.value="";},{signal});inputs.push(button);
    }
    picker("图片","image/png,image/jpeg,image/gif,image/webp,image/bmp");picker("文件");
    async function addFiles(incoming) {
        if(disabled||loading)return;
        loading=true;notice.textContent="正在读取附件…";changed();
        try {
            const selected=Array.from(incoming||[]),total=files.reduce((sum,file)=>sum+file.size,0)+selected.reduce((sum,file)=>sum+file.size,0);
            if(files.length+selected.length>mediaLimits.files||total>mediaLimits.totalBytes||selected.some(file=>file.size>mediaLimits.fileBytes))
                throw Error("每条最多 6 个附件；单个不超过 2 MB，总计不超过 6 MB。");
            const prepared=[];
            for(const file of selected){
                const data=typeof file.data==="string"?file.data:base64(new Uint8Array(await file.arrayBuffer()));
                if(signal.aborted)return;
                prepared.push({id:crypto.randomUUID(),name:safeName(file.name),type:file.type||"application/octet-stream",size:file.size,data});
            }
            files.push(...prepared);notice.textContent="";render();
        } catch(error){notice.textContent=error.message;}
        finally{loading=false;changed();}
    }
    function render() {
        strip.replaceChildren();strip.hidden=files.length===0;
        for(const file of files){
            const card=add(strip,"div","","composer-attachment-item");viewer.render(card,file);
            const remove=add(card,"button","×","private-chat-button composer-remove-attachment");remove.type="button";
            remove.setAttribute("aria-label","移除附件 "+file.name);
            remove.addEventListener("click",()=>{if(disabled||loading)return;files.splice(files.indexOf(file),1);render();changed();},{signal});
        }
    }
    text.addEventListener("paste",event=>{
        if(event.clipboardData?.files.length){event.preventDefault();void addFiles(event.clipboardData.files);}
    },{signal});
    form.addEventListener("dragover",event=>{
        if(Array.from(event.dataTransfer?.types||[]).includes("Files")){event.preventDefault();event.dataTransfer.dropEffect=disabled?"none":"copy";}
    },{signal});
    form.addEventListener("drop",event=>{
        if(event.dataTransfer?.files.length){event.preventDefault();event.stopPropagation();void addFiles(event.dataTransfer.files);}
    },{signal});
    signal.addEventListener("abort",()=>{files.length=0;strip.replaceChildren();notice.textContent="";},{once:true});
    render();
    return {
        get ready(){return !loading&&!picking;},get count(){return files.length;},payload:()=>files.slice(),
        clear(){files.length=0;notice.textContent="";render();changed();},
        setDisabled(value){disabled=value;for(const button of [...inputs,...strip.querySelectorAll('.composer-remove-attachment')])button.disabled=value||loading||picking;}
    };
}
