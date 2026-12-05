const assert=require('node:assert/strict');
const crypto=require('node:crypto');
const fs=require('node:fs/promises');
const path=require('node:path');

const ready=page=>page.locator('[data-private-chat].is-ready').waitFor({timeout:60000});
const action=(page,name)=>page.getByRole('button',{name,exact:true});
const line=(page,text)=>page.locator('.private-chat-entry').filter({has:page.locator('.private-chat-note',{hasText:text})});

async function send(sender,receiver,text) {
    await sender.getByRole('textbox',{name:'消息',exact:true}).fill(text);
    await action(sender,'发送').evaluate(button=>{
        document.activeElement?.blur();
        button.form.requestSubmit(button);
    });
    await line(receiver,text).waitFor({timeout:60000});
    await line(sender,text).locator('.private-chat-meta').filter({hasText:'已送达'}).waitFor({timeout:60000});
}

async function menu(page,name) {
    const button=action(page,name);
    if(!await button.isVisible())await page.locator('.chat-excerpt-menu summary').click();
    await button.click();
}

async function pairNativeOrderDevices(devices,api,contact,out) {
    const endpoint=`/api/messages/chats/contacts/${contact}/olm/state`;
    const before=await api('customer',endpoint,{});
    await Promise.all(devices.map(device=>device.command('baseline')));
    const [customer,merchant]=await Promise.all(devices.map(device=>device.page()));
    if(!before.own?.verified||!before.peer?.verified) {
        assert.ok(!before.own?.verified&&!before.peer?.verified,'Do not replace a previously verified device');
        await action(customer,'请求核对配对码').click({timeout:60000});
        await action(merchant,'接受配对').click({timeout:60000});
        const [customerCode,merchantCode]=await Promise.all([customer,merchant].map(async page=>{
            const code=page.locator('.private-chat-code');
            await code.waitFor({state:'visible',timeout:60000});
            return code.innerText();
        }));
        assert.ok(customerCode.trim());
        assert.equal(customerCode,merchantCode);
        await Promise.all([action(customer,'配对码一致').click(),action(merchant,'配对码一致').click()]);
    }
    await Promise.all([ready(customer),ready(merchant)]);
    const baseline=`下单前既有会话 ${contact}`;
    await send(customer,merchant,baseline);
    const state=await api('customer',endpoint,{});
    assert.ok(state.own.verified&&state.peer.verified);
    const pair=[state.own.deviceId,state.peer.deviceId];
    await fs.writeFile(path.join(out,'paired-before-orders.json'),JSON.stringify({contact,pair,baseline,
        alreadyVerifiedAtStartup:Boolean(before.own?.verified&&before.peer?.verified)},null,2));
    await Promise.all(devices.map(device=>device.command('close')));
    return {devices,pair,baseline};
}

async function witnessOnTwoNativeDevices({native,out,origin,scope,contact,template,api,witnessPath}) {
    const {devices,pair,baseline}=native;
    const paths=['windows-customer','android-merchant'].map(platform=>path.join(out,platform));
    await Promise.all(paths.map(folder=>fs.mkdir(folder,{recursive:true})));
    const screen=(name)=>Promise.all(devices.map((device,i)=>device.screenshot(path.join(paths[i],name))));
    const both=(name,input)=>Promise.all(devices.map(device=>device.command(name,input)));
    const proof=(role,excerptId,contractId,status=200)=>api(role,witnessPath+'/witness/order-proof',{order:scope,excerptId,contractId},status);

    await both('order',{order:scope.orderId,rental:scope.purpose==='rental-return'});
    await screen('01-native-order-witness.png');
    await both('chat');
    const [customer,merchant]=await Promise.all(devices.map(device=>device.page()));
    await Promise.all([ready(customer),ready(merchant)]);
    await Promise.all([customer,merchant].map(page=>line(page,baseline).waitFor()));
    const state=await api('customer',witnessPath+'/olm/state',{});
    const peerState=await api('merchant',witnessPath+'/olm/state',{});
    assert.ok(state.own.verified&&state.peer.verified&&peerState.own.verified&&peerState.peer.verified);
    assert.deepEqual([state.own.deviceId,state.peer.deviceId],pair);
    assert.deepEqual([peerState.peer.deviceId,peerState.own.deviceId],pair);
    const offer=`请核对本单补充约定 ${scope.version}`;
    const reply=`我已核对本单补充约定 ${scope.version}`;
    await send(customer,merchant,offer);
    await send(merchant,customer,reply);
    await screen('02-native-chat-window.png');
    await Promise.all([customer,merchant].map((page,i)=>page.screenshot({path:path.join(paths[i],'03-delivered-chat.png')})));

    await menu(customer,'选择见证片段');
    for(const text of [offer,reply])await line(customer,text).getByRole('button',{name:'选入片段'}).click();
    await action(customer,'核对所选片段').click();
    await action(customer,'同意并发起见证').click();
    let pending;
    for(let i=0;i<40&&!pending;i++) {
        const cases=await api('merchant',witnessPath+'/olm/excerpt-list',{device:pair[1],peer:pair[0]});
        pending=cases.find(item=>item.order?.version===scope.version&&item.state==='Pending');
        if(!pending)await new Promise(resolve=>setTimeout(resolve,250));
    }
    assert.ok(pending,'The initiating native client must save the order-scoped request');
    await menu(merchant,/^聊天片段见证/);
    const row=merchant.locator('.chat-excerpt-case').filter({hasText:scope.version});
    if(!await row.count())await action(merchant,'刷新记录').click();
    await row.waitFor({timeout:30000});
    const excerptId=await row.getAttribute('data-witness-id');
    const excerptDigest=await row.getAttribute('data-witness-digest');
    assert.equal(excerptId,pending.id);
    assert.equal(excerptDigest,pending.digest);
    await proof('customer',excerptId,null,409);
    await row.getByRole('button',{name:'在本机核对'}).click();
    await merchant.screenshot({path:path.join(paths[1],'04-excerpt-before-confirm.png')});
    await action(merchant,'同意保存这段对话').click();
    await merchant.locator('dialog.is-receipt[open]').waitFor();
    const excerpt=await api('customer',witnessPath+'/olm/excerpt-receipt',{device:pair[0],peer:pair[1],id:excerptId});
    assert.deepEqual(excerpt.lines.map(item=>item.text),[offer,reply]);

    await both('close');
    await devices[0].command('contract');
    await devices[0].screenshot(path.join(paths[0],'05-native-agreement.png'));
    await devices[0].command('sign');
    const cases=await api('customer',witnessPath+'/witness/list');
    const agreement=cases.find(item=>item.order?.version===scope.version);
    assert.ok(agreement);
    const contractId=agreement.id;
    await proof('customer',excerptId,contractId,409);
    await devices[1].command('contract');
    await devices[1].screenshot(path.join(paths[1],'05-native-agreement.png'));
    await devices[1].command('confirm-contract');
    const verified=await proof('customer',excerptId,contractId);
    assert.deepEqual(await proof('merchant',excerptId,contractId),verified);
    await proof('other',excerptId,contractId,404);
    await both('close');
    const [{portal},{portal:merchantPortal}]=await both('attach');
    for(const address of [portal,merchantPortal]) {
        const handoff=new URL(address,origin);
        assert.equal(handoff.searchParams.get('nativeVersion'),scope.version);
        assert.equal(handoff.searchParams.get('nativeContact'),contact);
        assert.equal(handoff.searchParams.get('nativeExcerpt'),excerptId);
        assert.equal(handoff.searchParams.get('nativeContract'),contractId);
    }
    if(scope.purpose==='repair-change')assert.equal(new URL(merchantPortal,origin).pathname,`/user/orders/1/${scope.orderId}/repair/merchant`);
    await screen('06-native-witness-attached.png');
    const document=template.replace('{EXCERPT-ID}',excerptId).replace('{EXCERPT-HASH}',excerptDigest);
    const sha=value=>crypto.createHash('sha256').update(value).digest('hex').toUpperCase();
    assert.equal(verified.contractDigest,sha(`jsh-witness-v1\n${Buffer.from('订单补充协议.txt').toString('base64')}:${sha(document)}\n`));
    await fs.writeFile(path.join(out,'witness.json'),JSON.stringify({proof:verified,excerpt,document,pairedDevices:pair,
        nativeReusedPair:true,customerPortal:portal,merchantPortal},null,2));
    return {contactId:contact,excerptId,contractId,portal};
}

module.exports={pairNativeOrderDevices,witnessOnTwoNativeDevices};
