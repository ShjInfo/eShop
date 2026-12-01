import {base64} from "./media-transfer.mjs";
import {encodeVoice,voiceInfo,voiceLimits,voiceWaveform} from "./voice-format.mjs";

export function mountVoiceNote({form,toolbar,add,signal,changed}) {
    const record=add(toolbar,"button","语音","private-chat-button");record.type="button";record.title="录制语音留言，最长 60 秒";
    const panel=add(form,"section","","private-voice-panel");form.insertBefore(panel,form.querySelector(".composer-attachment-notice"));panel.hidden=true;
    panel.setAttribute("aria-label","语音留言编辑");
    let state="idle",file=null,previewUrl,stream,recorder,context,analyser,timer,hardStop,started=0,generation=0,disabled=true,discard=false;
    let chunks=[],audio=null,notice="",decodeContext;
    const busy=()=>["requesting","recording","preparing"].includes(state);
    function releaseCapture(){
        clearInterval(timer);clearTimeout(hardStop);timer=hardStop=undefined;
        for(const track of stream?.getTracks()??[])track.stop();stream=undefined;
        if(context){void context.close().catch(()=>{});context=undefined;}analyser=undefined;
    }
    function revokePreview(){audio?.pause();audio=null;if(previewUrl)URL.revokeObjectURL(previewUrl);previewUrl=undefined;}
    function controls(){
        record.disabled=disabled||busy();
        for(const button of panel.querySelectorAll("button"))button.disabled=disabled&&button.dataset.cancel!=="true";
    }
    function render(){
        audio?.pause();audio=null;panel.replaceChildren();panel.hidden=state==="idle"&&!notice;
        if(state==="requesting"||state==="recording"){
            const header=add(panel,"div","","private-voice-recording");
            add(header,"span",state==="requesting"?"请允许麦克风，准备录音…":"正在录音","private-voice-record-label");
            const stamp=add(header,"time","00:00 / 01:00");stamp.dataset.recordTimer="true";
            const meter=add(header,"meter");meter.min=0;meter.max=1;meter.value=0;meter.setAttribute("aria-label","麦克风音量");
            if(state==="recording")action(panel,"停止录音",()=>stop(false));
            action(panel,"取消录音",()=>stop(true)).dataset.cancel="true";
        } else if(state==="preparing")add(panel,"p","正在整理录音，尚未发送…");
        else if(file){
            add(panel,"strong",`语音留言 · ${(file.voice.durationMs/1000).toFixed(1)} 秒`);
            const bars=add(panel,"div","","private-voice-wave");bars.setAttribute("aria-hidden","true");
            const bytes=Uint8Array.from(atob(file.data),value=>value.charCodeAt(0));
            for(const level of voiceWaveform(bytes)){const bar=add(bars,"i");bar.style.height=Math.round(level*22)+"px";}
            if(!previewUrl)previewUrl=URL.createObjectURL(new Blob([bytes],{type:"audio/wav"}));
            audio=add(panel,"audio");audio.src=previewUrl;audio.controls=true;audio.preload="metadata";audio.setAttribute("aria-label","试听语音留言");
            const ownAudio=audio;
            ownAudio.addEventListener("play",()=>{for(const other of document.querySelectorAll('audio'))if(other!==ownAudio)other.pause();},{signal});
            action(panel,"重录",()=>void start());action(panel,"移除语音",remove);
            add(panel,"small","可先试听；点击发送后才进入加密队列。","composer-help");
        }
        if(notice)add(panel,"small",notice,"private-voice-notice");
        controls();changed();
    }
    function action(parent,caption,handler){const button=add(parent,"button",caption,"private-chat-button");button.type="button";button.addEventListener("click",handler,{signal});return button;}
    function updateMeter(){
        const elapsed=Math.min(voiceLimits.seconds,(performance.now()-started)/1000);
        const stamp=panel.querySelector('[data-record-timer]');
        if(stamp)stamp.textContent=`${Math.floor(elapsed/60).toString().padStart(2,"0")}:${Math.floor(elapsed%60).toString().padStart(2,"0")} / 01:00`;
        if(analyser){const values=new Uint8Array(analyser.fftSize);analyser.getByteTimeDomainData(values);let energy=0;for(const value of values)energy+=((value-128)/128)**2;
            const meter=panel.querySelector('meter');if(meter)meter.value=Math.min(1,Math.sqrt(energy/values.length)*5);}
        if(elapsed>=voiceLimits.seconds)stop(false);
    }
    async function start(){
        if(disabled||busy()||signal.aborted)return;
        const attempt=++generation;state="requesting";notice="";discard=false;render();
        try {
            for(const audio of document.querySelectorAll('audio'))audio.pause();
            if(!navigator.mediaDevices?.getUserMedia||!globalThis.MediaRecorder)throw Error("当前录音组件不可用，请更新浏览组件。");
            const captured=await navigator.mediaDevices.getUserMedia({audio:{channelCount:1,echoCancellation:true,noiseSuppression:true},video:false});
            if(signal.aborted||attempt!==generation){for(const track of captured.getTracks())track.stop();return;}
            stream=captured;
            const mime=["audio/webm;codecs=opus","audio/ogg;codecs=opus","audio/webm"].find(value=>MediaRecorder.isTypeSupported(value));
            recorder=new MediaRecorder(stream,{...(mime?{mimeType:mime}:{}),audioBitsPerSecond:48000});chunks=[];
            context=new AudioContext();const source=context.createMediaStreamSource(stream);analyser=context.createAnalyser();analyser.fftSize=256;source.connect(analyser);
            recorder.addEventListener("dataavailable",event=>{if(event.data.size)chunks.push(event.data);if(state==="recording"&&performance.now()-started>=60000)stop(false);});
            recorder.addEventListener("error",()=>{notice="录音中断，请重试。";stop(true);});
            recorder.addEventListener("stop",()=>void finish(attempt),{once:true});
            recorder.start(250);started=performance.now();state="recording";render();
            timer=setInterval(updateMeter,100);hardStop=setTimeout(()=>stop(false),60000);
            for(const track of stream.getAudioTracks())track.addEventListener("ended",()=>{if(state==="recording")stop(false);},{once:true});
        } catch(error){
            releaseCapture();if(signal.aborted||attempt!==generation)return;
            state=file?"preview":"idle";
            notice=error.name==="NotAllowedError"?"麦克风未获允许。可在授权后重试，原待发内容保留。":error.name==="NotFoundError"?"没有找到可用的麦克风，请连接后重试。":error.message||"无法开始录音，请重试。";
            render();
        }
    }
    function stop(cancel){
        if(state==="requesting"){
            generation++;releaseCapture();state=file?"preview":"idle";notice="";render();return;
        }
        if(state!=="recording")return;
        discard=cancel;state="preparing";
        if(recorder?.state!=="inactive")recorder.stop();
        releaseCapture();render();
    }
    async function finish(attempt){
        releaseCapture();
        if(signal.aborted||attempt!==generation){chunks=[];return;}
        if(discard){chunks=[];state=file?"preview":"idle";render();return;}
        try {
            const blob=new Blob(chunks,{type:recorder.mimeType});chunks=[];
            decodeContext=new AudioContext();const decoded=await decodeContext.decodeAudioData(await blob.arrayBuffer());
            const frames=Math.min(voiceLimits.samples,Math.floor(decoded.duration*voiceLimits.sampleRate));
            if(frames<1600)throw Error("录音太短，请至少录制片刻后再停止。");
            const offline=new OfflineAudioContext(1,frames,voiceLimits.sampleRate),source=offline.createBufferSource();source.buffer=decoded;source.connect(offline.destination);source.start();
            const rendered=await offline.startRendering(),bytes=encodeVoice(rendered.getChannelData(0));
            if(signal.aborted||attempt!==generation)return;
            const info=voiceInfo(bytes);if(!info)throw Error("录音内容无效，请重录。");
            revokePreview();
            const now=new Date(),stamp=[now.getFullYear(),now.getMonth()+1,now.getDate(),now.getHours(),now.getMinutes(),now.getSeconds()].map(value=>String(value).padStart(2,"0")).join("");
            file={id:crypto.randomUUID(),name:"语音留言-"+stamp+".wav",type:"audio/wav",size:bytes.length,data:base64(bytes),voice:info};
            state="preview";notice="";render();
        } catch(error){if(!signal.aborted&&attempt===generation){state=file?"preview":"idle";notice=error.message||"录音处理失败，请重试。";render();}}
        finally{if(decodeContext){void decodeContext.close().catch(()=>{});decodeContext=undefined;}}
    }
    function remove(){if(disabled||busy())return;generation++;revokePreview();file=null;state="idle";notice="";render();}
    record.addEventListener("click",()=>void start(),{signal});
    signal.addEventListener("abort",()=>{generation++;discard=true;if(recorder?.state==="recording")recorder.stop();releaseCapture();revokePreview();file=null;chunks=[];panel.replaceChildren();if(decodeContext)void decodeContext.close().catch(()=>{});},{once:true});
    controls();
    return {
        get busy(){return busy();},get file(){return file;},
        clear(){generation++;revokePreview();file=null;state="idle";notice="";render();},
        setDisabled(value){if(disabled===value)return;disabled=value;if(value&&(state==="recording"||state==="requesting"))stop(true);controls();}
    };
}
