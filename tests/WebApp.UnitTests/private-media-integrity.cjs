const assert=require('node:assert/strict');
(async()=>{
 const {createMediaTransfer,base64,validateFiles}=await import('../../src/WebApp/wwwroot/private-chat/media-transfer.mjs');
 function endpoint(){
  const records=new Map(),history=new Map(),controls=[],acks=[];
  const saved={transfer:async id=>structuredClone(records.get(id)),saveTransfer:async row=>records.set(row.id,structuredClone(row)),
   transferParts:async id=>Array.from(records).filter(([key])=>key.startsWith(id+':')).map(([,value])=>structuredClone(value)),
   clearTransfer:async id=>{for(const key of records.keys())if(key===id||key.startsWith(id+':'))records.delete(key);}};
  return {records,history,controls,acks,transport:createMediaTransfer({saved,history,save:async row=>history.set(row.id,row),ack:id=>acks.push(id),control:value=>controls.push(value)})};
 }
 const file={id:crypto.randomUUID(),name:'完整性验证.txt',type:'text/plain',size:11000,data:base64(new Uint8Array(11000).fill(65))};
 const row={id:crypto.randomUUID(),text:'附件完整性验证',files:[file]};
 const sender=endpoint(),receiver=endpoint();
 await receiver.transport.incoming(await sender.transport.next(row));
 await sender.transport.incoming(receiver.controls.shift());
 const corrupt=await sender.transport.next(row);
 corrupt.data=(corrupt.data[0]==='A'?'B':'A')+corrupt.data.slice(1);
 await receiver.transport.incoming(corrupt);
 while(receiver.controls.length){await sender.transport.incoming(receiver.controls.shift());const part=await sender.transport.next(row);if(part)await receiver.transport.incoming(part);}
 assert.equal(receiver.history.size,0);assert.equal(receiver.acks.length,0);
 assert.equal(sender.transport.progress()[row.id].error,'附件校验未通过，请重试连接。');
 sender.transport.retry();
 await receiver.transport.incoming(await sender.transport.next(row));
 while(receiver.controls.length){await sender.transport.incoming(receiver.controls.shift());const part=await sender.transport.next(row);if(part)await receiver.transport.incoming(part);}
 assert.deepEqual(receiver.history.get(row.id).files,[file]);assert.deepEqual(receiver.acks,[row.id]);
 assert.equal(receiver.records.size,0);
 assert.throws(()=>validateFiles([{...file,size:2*1024*1024+1}]),/大小无效/);
 assert.throws(()=>validateFiles([file,file]),/信息或大小无效/);
 const {encodeVoice,voiceInfo}=await import('../../src/WebApp/wwwroot/private-chat/voice-format.mjs');
 const wave=encodeVoice(new Float32Array(70*16000).fill(.2)),info=voiceInfo(wave);
 assert.equal(info.durationMs,60000);assert.ok(wave.length<2*1024*1024);
 const voice={id:crypto.randomUUID(),name:'voice.wav',type:'audio/wav',size:wave.length,data:base64(wave),voice:info};
 assert.equal(validateFiles([voice])[0].voice.durationMs,60000);
 assert.throws(()=>validateFiles([{...voice,voice:{version:1,durationMs:60001}}]),/语音格式或时长无效/);
 const oversized={kind:'media-start',id:crypto.randomUUID(),bytes:100*1024*1024,count:1,hash:'a'.repeat(64)};
 await receiver.transport.incoming(oversized);assert.equal(receiver.records.size,0);
 console.log('PASS: complete bundle integrity before ACK, corrupt block rejected without a visible message, retry retains ID, incomplete receiver cache cleared only after completion/error, file/count bounds.');
})().catch(error=>{console.error(error);process.exitCode=1;});
