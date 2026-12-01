// A bounded PCM/WAV container for locally recorded voice. Encryption remains in the existing media session.
export const voiceLimits={seconds:60,sampleRate:16000,samples:60*16000};
export function encodeVoice(samples) {
    const count=Math.min(samples.length,voiceLimits.samples),buffer=new ArrayBuffer(44+count*2),view=new DataView(buffer);
    function ascii(offset,text){for(let i=0;i<text.length;i++)view.setUint8(offset+i,text.charCodeAt(i));}
    ascii(0,"RIFF");view.setUint32(4,36+count*2,true);ascii(8,"WAVEfmt ");view.setUint32(16,16,true);
    view.setUint16(20,1,true);view.setUint16(22,1,true);view.setUint32(24,16000,true);view.setUint32(28,32000,true);
    view.setUint16(32,2,true);view.setUint16(34,16,true);ascii(36,"data");view.setUint32(40,count*2,true);
    for(let i=0;i<count;i++){const sample=Math.max(-1,Math.min(1,Number.isFinite(samples[i])?samples[i]:0));view.setInt16(44+i*2,Math.round(sample*(sample<0?32768:32767)),true);}
    return new Uint8Array(buffer);
}
export function voiceInfo(bytes) {
    if(bytes.length<46)return null;
    const view=new DataView(bytes.buffer,bytes.byteOffset,bytes.byteLength);
    const ascii=(offset,count)=>String.fromCharCode(...bytes.subarray(offset,offset+count));
    if(ascii(0,4)!=="RIFF"||ascii(8,8)!=="WAVEfmt "||ascii(36,4)!=="data"||view.getUint32(4,true)!==bytes.length-8||
       view.getUint32(16,true)!==16||view.getUint16(20,true)!==1||view.getUint16(22,true)!==1||view.getUint32(24,true)!==16000||
       view.getUint32(28,true)!==32000||view.getUint16(32,true)!==2||view.getUint16(34,true)!==16||
       view.getUint32(40,true)!==bytes.length-44||(bytes.length-44)%2)return null;
    const samples=(bytes.length-44)/2;
    if(samples>voiceLimits.samples)return null;
    return {version:1,durationMs:Math.round(samples/16)};
}
export function voiceWaveform(bytes) {
    const info=voiceInfo(bytes);if(!info)return [];
    const view=new DataView(bytes.buffer,bytes.byteOffset,bytes.byteLength),count=(bytes.length-44)/2;
    return Array.from({length:28},(_,bar)=>{
        const from=Math.floor(bar*count/28),to=Math.floor((bar+1)*count/28);let energy=0;
        for(let i=from;i<to;i++){const sample=view.getInt16(44+i*2,true)/32768;energy+=sample*sample;}
        return Math.max(.08,Math.min(1,Math.sqrt(energy/Math.max(1,to-from))*4));
    });
}
