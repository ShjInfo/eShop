// Transport only: every queued packet is produced/decrypted by the existing verified Matrix SDK.
// Settings and ciphertexts never contain message text, file names, voice bytes or attachment keys in clear.
export function createMailbox({saved,history,save,rpc,seal,media,incoming,identity,policy,ready}) {
    let lastReceive=0,lastSend=0;
    const outKey=id=>"mail-out-"+id;
    const inKey=id=>"mail-in-"+id;
    async function prepare(row) {
        const mailId=crypto.randomUUID(),key=outKey(mailId);
        let count=0;
        const values=row.files?.length ? media.offlinePackets(row) :
            [{kind:"note",id:row.id,text:row.text,created:row.created,...(row.forwarded?{forwarded:row.forwarded}:{})}];
        for await(const value of values) {
            const content=await seal(value);
            await saved.saveTransfer({id:key+":"+count,content});count++;
        }
        const next={...row,mail:{id:mailId,count,uploaded:0,state:"Preparing"}};
        await save(next);return next;
    }
    async function status(row) {
        let result;
        try {result=await rpc("mail-status",{...identity(),mailId:row.mail.id});}
        catch(error){if(error.status===404)return null;throw error;}
        if(result.state==="Delivered") {
            if(!result.receipt)throw Error("等待接收设备的加密回执；平台受理不等于已送达。");
            const receiptKey=outKey(row.mail.id)+":receipt";
            await incoming(result.receipt,{key:receiptKey,cached:await saved.transfer(receiptKey)});
            if(!history.get(row.id)?.delivered)throw Error("接收设备回执未通过核对，消息仍待确认。");
            await save({...history.get(row.id),deliveredAt:result.deliveredOnUtc,mail:{...row.mail,state:"Delivered"}});
            await saved.clearTransfer(outKey(row.mail.id));media?.delivered(row.id);
        } else if(result.state==="Expired") {
            await save({...row,mail:{...row.mail,state:"Expired"}});
            await saved.clearTransfer(outKey(row.mail.id));
        }
        return result;
    }
    return {
        async receive() {
            if(!ready()||policy()?.protocol!==1||Date.now()-lastReceive<1800)return;
            lastReceive=Date.now();
            const rows=await rpc("mail-list",identity());
            for(const mail of rows) {
                let meta=await saved.transfer(inKey(mail.id))??{id:inKey(mail.id),position:0};
                if(meta.position<mail.packetCount) {
                    const batch=await rpc("mail-fetch",{...identity(),mailId:mail.id,position:meta.position});
                    for(const packet of batch.packets) {
                        if(packet.position!==meta.position)throw Error("离线投递分块顺序不完整，保留待重新领取。");
                        const cacheKey=inKey(mail.id)+":"+packet.position;
                        const cached=await saved.transfer(cacheKey);
                        const complete=await incoming({sender:batch.sender,type:"m.room.encrypted",content:packet.content},
                            {key:cacheKey,cached});
                        meta={...meta,position:packet.position+1,...(complete?{logicalId:complete}:{})};
                        await saved.saveTransfer(meta);
                    }
                }
                if(meta.position===mail.packetCount) {
                    const row=history.get(meta.logicalId);
                    if(!row||row.own||!row.delivered)throw Error("离线内容尚未完整保存，请重试领取；不会标记已送达。");
                    const ackKey=inKey(mail.id)+":ack";
                    let ack=await saved.transfer(ackKey);
                    if(!ack){ack={id:ackKey,content:await seal({kind:"ack",id:meta.logicalId})};await saved.saveTransfer(ack);}
                    await rpc("mail-ack",{...identity(),mailId:mail.id,content:ack.content});
                    await saved.clearTransfer(inKey(mail.id));
                }
            }
        },
        async send(row) {
            if(!ready()||policy()?.protocol!==1||Date.now()-lastSend<500)return false;
            lastSend=Date.now();
            if(row.mail) {
                const result=await status(row);
                if(result?.state==="Delivered"||result?.state==="Expired")return true;
                if(result?.state==="Queued") {
                    if(row.mail.state!=="Queued")await save({...row,mail:{...row.mail,state:"Queued"}});
                    return true;
                }
            } else {
                const p=policy();
                if(!row.allowMailbox||!p.own.allowSend||!p.peerAllowsReceive)return false;
                row=await prepare(row);
            }
            if(row.mail.state==="Expired")return true;
            try {
                const begun=await rpc("mail-begin",{...identity(),mailId:row.mail.id,packetCount:row.mail.count});
                if(begun.state!=="Uploading")return true;
                // A prepared/accepted upload may finish after consent changes; new uploads may not begin.
                const start=row.mail.uploaded;
                if(start<row.mail.count) {
                    const packets=[];
                    for(let i=start;i<Math.min(start+2,row.mail.count);i++) {
                        const stored=await saved.transfer(outKey(row.mail.id)+":"+i);
                        if(!stored?.content)throw Error("本机密文暂存不完整，原消息仍保留在本机。");
                        packets.push({position:i,content:stored.content});
                    }
                    await rpc("mail-put",{...identity(),mailId:row.mail.id,packets});
                    row={...row,mail:{...row.mail,uploaded:start+packets.length,state:"Uploading"}};await save(row);
                }
                if(row.mail.uploaded===row.mail.count) {
                    const committed=await rpc("mail-commit",{...identity(),mailId:row.mail.id});
                    await save({...row,mail:{...row.mail,state:committed.state}});
                }
            } catch(error) {
                if(error.status!==412)throw error;
                await saved.clearTransfer(outKey(row.mail.id));
                await save({...row,mail:null,allowMailbox:false});
            }
            return true;
        }
    };
}
