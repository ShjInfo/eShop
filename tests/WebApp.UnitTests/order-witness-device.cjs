const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT);

async function witnessOnDevices({page, out, origin, bootstrap, scope, contact, template, chat, contract, api, witnessPath, shot}) {
    const base = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
    const peer = await chromium.launchPersistentContext(path.join(base,'paired-merchant'), {
        executablePath:process.env.ESHOP_TEST_REPAIR_CHROME, headless:true, viewport:{width:1120,height:900}
    });
    const merchant = peer.pages()[0];
    merchant.on('dialog', dialog=>dialog.accept());
    const proof = (order,excerptId,contractId,status=200) =>
        api('customer',witnessPath+'/witness/order-proof',{order,excerptId,contractId},status);
    const marker = `${scope.purpose} ${scope.version}`;
    const offer = `请核对本单补充约定 ${marker}`;
    const reply = `我已核对本单补充约定 ${marker}`;
    const wire = [];
    const requests = request => {
        if (request.url().includes('/send') && request.method()==='POST') {
            const body=request.postDataJSON();
            if(body?.type==='m.room.encrypted') wire.push(body);
        }
    };
    for(const device of [page,merchant]) device.on('request',requests);
    const action=(device,name)=>device.getByRole('button',{name,exact:true});
    const record=(device,text)=>device.locator('.private-chat-entry').filter({has:device.locator('.private-chat-note',{hasText:text})});
    const ready=device=>device.locator('[data-private-chat].is-ready').waitFor({timeout:60000});
    async function send(device,receiver,text) {
        await device.getByRole('textbox',{name:'消息',exact:true}).fill(text);
        await action(device,'发送').evaluate(button=>{
            document.activeElement?.blur();
            button.form.requestSubmit(button);
        });
        await record(receiver,text).waitFor({timeout:60000});
        await record(device,text).locator('.private-chat-meta').filter({hasText:'已送达'}).waitFor({timeout:60000});
    }
    async function witnessMenu(device,name) {
        const direct=action(device,name);
        if(!await direct.isVisible())await device.locator('.chat-excerpt-menu summary').click();
        await direct.click();
    }
    async function response(device,suffix,click) {
        const [result]=await Promise.all([device.waitForResponse(r=>r.url().endsWith(suffix)&&r.request().method()==='POST'),click()]);
        assert.ok(result.ok(),await result.text());
        return result.json();
    }
    try {
        const login=await merchant.request.post(new URL('/fixture/session',origin).href,{data:{Key:bootstrap,Role:'merchant'}});
        assert.equal(login.status(),204);
        await Promise.all([page.goto(chat,{waitUntil:'commit'}),merchant.goto(chat,{waitUntil:'commit'})]);
        await page.waitForFunction(()=>document.querySelector('[data-private-chat]')?.classList.contains('is-ready') ||
            Array.from(document.querySelectorAll('button')).some(button=>button.textContent==='请求核对配对码' && button.offsetParent),null,{timeout:60000});
        if(!await page.locator('[data-private-chat].is-ready').count()) {
            await action(page,'请求核对配对码').click();
            await action(merchant,'接受配对').click();
            const first=page.locator('.private-chat-code');
            const second=merchant.locator('.private-chat-code');
            await Promise.all([first.waitFor(),second.waitFor()]);
            assert.equal(await first.innerText(),await second.innerText());
            await Promise.all([action(page,'配对码一致').click(),action(merchant,'配对码一致').click()]);
        }
        await Promise.all([ready(page),ready(merchant)]);
        const state=await api('customer',witnessPath+'/olm/state',{});
        assert.ok(state.own.verified && state.peer.verified);
        await send(page,merchant,offer);
        await send(merchant,page,reply);
        assert.ok(wire.length>=2 && !JSON.stringify(wire).includes(marker));
        await shot('04-encrypted-chat.png');
        await witnessMenu(page,'选择见证片段');
        for(const text of [offer,reply])await record(page,text).getByRole('button',{name:'选入片段'}).click();
        await action(page,'核对所选片段').click();
        const excerpt=await response(page,'/excerpt-start',()=>action(page,'同意并发起见证').click());
        assert.deepEqual(excerpt.order,scope);
        await proof(scope,excerpt.id,null,409);
        await witnessMenu(merchant,/^聊天片段见证/);
        const pending=merchant.locator('.chat-excerpt-case').filter({hasText:scope.version});
        await pending.getByRole('button',{name:'在本机核对'}).click();
        await response(merchant,'/excerpt-confirm',()=>action(merchant,'同意保存这段对话').click());
        await proof({...scope,version:'2bd11c03-c1c6-415b-8e9e-e1b54b40e047'},excerpt.id,null,409);
        const document=template.replace('{EXCERPT-ID}',excerpt.id).replace('{EXCERPT-HASH}',excerpt.digest);
        const file={name:'订单补充协议.txt',mimeType:'text/plain',buffer:Buffer.from(document)};
        await Promise.all([page.goto(contract,{waitUntil:'commit'}),merchant.goto(contract,{waitUntil:'commit'})]);
        await Promise.all([page,merchant].map(device=>device.locator('[data-witness][data-ready=true]').waitFor()));
        await page.locator('[data-witness-main]').setInputFiles(file);
        const consentDialog=page.locator('[data-witness-consent]');
        await action(page,'发起并同意见证').click();
        await consentDialog.getByRole('button',{name:'取消'}).click();
        await consentDialog.waitFor({state:'hidden'});
        assert.equal(await page.locator('[data-witness-list] section').filter({hasText:scope.version}).count(),0);
        await action(page,'发起并同意见证').click();
        const created=await response(page,'/start',()=>action(page,'同意并继续').click());
        await proof(scope,excerpt.id,created.id,409);
        await merchant.locator('[data-witness-refresh]').click();
        const row=merchant.locator('[data-witness-list] section').filter({hasText:created.id});
        await merchant.locator('[data-witness-main]').setInputFiles({...file,buffer:Buffer.from(document+'改动')});
        await row.getByRole('button',{name:'核对文件并同意见证'}).click();
        await merchant.locator('[data-witness-status]').filter({hasText:'不一致'}).waitFor();
        await merchant.locator('[data-witness-main]').setInputFiles(file);
        await row.getByRole('button',{name:'核对文件并同意见证'}).click();
        await response(merchant,'/decision',()=>action(merchant,'同意并继续').click());
        await page.locator('[data-witness-refresh]').click();
        await page.locator('[data-witness-list] section').filter({hasText:created.id}).getByText('已见证',{exact:false}).waitFor();
        await shot('05-agreement-confirmed.png');
        const verified=await proof(scope,excerpt.id,created.id);
        await api('other',witnessPath+'/witness/order-proof',{order:scope,excerptId:excerpt.id,contractId:created.id},404);
        const receipt=await api('customer',witnessPath+'/olm/excerpt-receipt',{
            device:state.own.deviceId,peer:state.peer.deviceId,id:excerpt.id
        });
        assert.deepEqual(receipt.lines.map(line=>line.text),[offer,reply]);
        await fs.writeFile(path.join(out,'witness.json'),JSON.stringify({proof:verified,excerpt:receipt,document,
            pairedDevices:[state.own.deviceId,state.peer.deviceId],encryptedEnvelopes:wire.length},null,2));
        return {contactId:contact,excerptId:excerpt.id,contractId:created.id};
    } catch(error) {
        for(const [role,device] of [['customer',page],['merchant',merchant]]) {
            await device.screenshot({path:path.join(out,`device-error-${role}.png`),timeout:5000}).catch(()=>{});
            const status=await device.locator('main,.private-chat-page').first().innerText({timeout:3500}).catch(()=>"");
            console.error(role,device.url(),status.slice(0,1200));
        }
        throw error;
    } finally {
        page.off('request',requests);
        await peer.close();
    }
}

module.exports = { witnessOnDevices };
