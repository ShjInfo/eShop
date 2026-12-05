const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { randomUUID, createHash } = require('node:crypto');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT);

async function run() {
    const order = JSON.parse(process.env.SERVICE_FULFILLMENT_CASE);
    const { timed } = order;
    const folder = path.join(process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS, order.code);
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME });
    await fs.mkdir(folder, { recursive: true });
    try {
        const buyer = await session('customer');
        const worker = await session(['G08','G09','G10','G11','S19','S27','S22','S23','S24','S26','S28','S29','S30','S31','S32'].includes(order.code) ? 'merchant' : 'careworker');
        if (['G08','G09','G10','G11','S19','S20','S22','S23','S24','S26','S28','S29','S30','S31','S32'].includes(order.code)) {
            await walkAfterSale();
            return;
        }
        if (order.code === 'S27') {
            await open(buyer, false);
            await apply(buyer, 'BoardAuthorize', null, { pet: timed.pet, scope: '四天按本单约定照护小型犬，归还时核对原有状况和随身用品。' });
            await shot(buyer, '01-customer.png');
            await setTime(timed.intakeAt);
            await open(worker, true);
            await apply(worker, 'BoardIntake', null, { condition: '右耳原有小缺口，精神正常，附蓝色航空箱。' }, 'demo-pet-boarding.png');
            await open(buyer, false);
            await shot(buyer, '02-worker.png');
            await apply(buyer, 'BoardConfirmIntake');
            for (const day of timed.days) {
                await setTime(day.endsAt);
                await open(worker, true);
                await apply(worker, 'BoardDay', day.lineKey, { feeding: '定量喂食与补水', care: '清洁并观察活动', condition: '状态平稳', evidence: randomUUID() });
                await open(buyer, false);
                await apply(buyer, 'Accept', day.lineKey);
            }
            await shot(buyer, '03-accept.png');
            assert.equal(await buyer.locator('button[value="Settle"]').count(), 0);
            if (timed.pickup)
                await apply(buyer, 'BoardDelegate', null, { delegate: timed.pickup });
            await open(worker, true);
            await apply(worker, 'BoardReturn', null, { condition: '右耳原有缺口无变化，蓝色航空箱已归还。' }, 'demo-pet-grooming.jpg');
            await open(buyer, false);
            if (timed.pickup) {
                assert.equal(await buyer.locator('button[value="BoardConfirmReturn"]').count(), 0);
                const link = await buyer.getByRole('link', { name: '代接人确认归还' }).getAttribute('href');
                const url = new URL(link, process.env.REPAIR_FIXTURE_WEB).href;
                const stranger = await session('other');
                await stranger.goto(url);
                assert.match(await stranger.getByRole('alert').innerText(), /无权查看/);
                assert.equal(await stranger.getByRole('button', { name: '确认已按清单接回' }).count(), 0);
                const delegate = await session('pickup');
                const pickupResponse = await delegate.goto(url);
                assert.match(pickupResponse.headers()['cache-control'], /no-store/);
                await delegate.getByText('蓝色航空箱已归还', { exact: false }).waitFor();
                const [submit] = await Promise.all([
                    delegate.waitForResponse(response => response.request().method() === 'POST' && response.url().endsWith('/confirm')),
                    delegate.waitForNavigation(),
                    delegate.getByRole('button', { name: '确认已按清单接回' }).click()
                ]);
                assert.equal(submit.status(), 302, `代接确认 HTTP ${submit.status()}: ${await submit.text().catch(() => '')}`);
                assert.match(await delegate.getByRole('status').innerText(), /归还已签收/);
                await shot(delegate, '05-delegate.png');
                await open(buyer, false);
            } else await apply(buyer, 'BoardConfirmReturn');
            await buyer.getByText('归还已签收', { exact: false }).waitFor();
            await shot(buyer, '04-missing.png');
            if (timed.afterSale) await walkAfterSale();
            return;
        }
        const line = page => page.locator(`[data-fulfillment-line="${timed.line}"]`);
        const readButton = line(worker).locator('[data-visit-access] button');
        await open(worker, true);
        assert.equal(await readButton.count(), 0);
        await open(buyer, false);
        await buyer.getByText('确认本单照护授权', { exact: false }).waitFor();
        await shot(buyer, '01-customer.png');
        await setTime(timed.startsAt);
        await open(worker, true);
        const [reply] = await Promise.all([
            worker.waitForResponse(response => response.url().endsWith('/access')),
            readButton.click()
        ]);
        assert.equal(reply.status(), 200);
        assert.match(reply.headers()['cache-control'], /no-store/);
        const output = line(worker).locator('output');
        await line(worker).getByText(timed.keyReference, { exact: false }).waitFor();
        assert.ok((await output.innerText()).includes(timed.address));
        await shot(worker, '02-worker.png');
        await act(worker, 'Handoff');
        await open(buyer, false);
        await act(buyer, 'Confirm');
        await open(worker, true);
        await act(worker, 'Work');
        await setTime(timed.endsAt);
        await open(worker, true);
        assert.equal(await readButton.count(), 0);
        await line(worker).getByRole('textbox', { name: '履约结果' }).fill('模拟喂食、补水和猫砂检查');
        await act(worker, 'Report');
        await open(buyer, false);
        await shot(buyer, '03-accept.png');
        await act(buyer, 'Accept');
        assert.equal(await buyer.locator('button[value="Settle"]').count(), 0);
        await shot(buyer, '04-missing.png');
        if (timed.afterSale) await walkAfterSale();

        async function act(page, action) { await apply(page, action, timed.line); }
        async function walkAfterSale() {
            if(timed.transcriptPurchase) {
                const trial=new URL(`/demo/listing-trial/S22/${timed.draftKey}?detail=true`,process.env.REPAIR_FIXTURE_WEB).href;
                await buyer.goto(trial);
                await buyer.getByRole('link',{name:'提交录音并获取报价'}).click();
                const upload=buyer.getByRole('button',{name:'上传录音并授权'});
                const submitAudio=async buffer=>{
                    await buyer.locator('input[name="recording"]').setInputFiles({name:'synthetic.wav',mimeType:'audio/wav',buffer});
                    await buyer.locator('textarea[name="scope"]').fill(timed.scope);
                    await buyer.locator('input[name="consent"]').check();
                    await Promise.all([buyer.waitForNavigation(),upload.click()]);
                };
                const wave=Buffer.alloc(1000044,128);
                wave.write('RIFF',0); wave.writeUInt32LE(wave.length-8,4); wave.write('WAVEfmt ',8);
                wave.writeUInt32LE(16,16); wave.writeUInt16LE(1,20); wave.writeUInt16LE(1,22);
                wave.writeUInt32LE(8000,24); wave.writeUInt32LE(8000,28);
                wave.writeUInt16LE(1,32); wave.writeUInt16LE(8,34); wave.write('data',36); wave.writeUInt32LE(1000000,40);
                const bad=Buffer.from(wave); bad.writeUInt16LE(16,34);
                await submitAudio(bad);
                await buyer.getByRole('alert').filter({hasText:'8 kHz'}).waitFor();
                await shot(buyer,'01-format-rejected.png');
                await submitAudio(wave);
                assert.equal(await buyer.locator('#transcript-intake-seconds').innerText(),'125');
                await repeat(async()=>await buyer.getByRole('button',{name:'确认本单报价'}).count()>0);
                assert.equal(await buyer.locator('#transcript-intake-total').innerText(),'应付 ¥26.04');
                await shot(buyer,'02-quote.png');
                const approve=buyer.getByRole('button',{name:'确认本单报价'});
                await Promise.all([buyer.waitForNavigation(),approve.click()]);
                await shot(buyer,'03-approved.png');
                const checkout=buyer.getByRole('button',{name:'创建待付款订单'});
                await Promise.all([buyer.waitForNavigation(),checkout.click()]);
                assert.match(await buyer.locator('.store-order-heading').innerText(),/待付款/);
                const orderUrl=buyer.url();
                await shot(buyer,'04-awaiting-payment.png');
                let cashier=buyer.getByRole('link',{name:'前往本单收银台'});
                if(!await cashier.count()){
                    const resume=buyer.getByRole('button',{name:'重新获取收银台'});
                    await Promise.all([buyer.waitForNavigation(),resume.click()]);
                    cashier=buyer.getByRole('link',{name:'前往本单收银台'});
                }
                const [popup]=await Promise.all([buyer.waitForEvent('popup'),cashier.click()]);
                await popup.waitForLoadState();
                assert.equal(new URL(popup.url()).origin,new URL(timed.gateway).origin);
                await popup.getByRole('button',{name:'Success'}).waitFor();
                await shot(popup,'05-mock-cashier.png');
                await popup.close();
                await setTime(timed.paidSignal);
                await buyer.goto(orderUrl);
                await buyer.getByRole('link',{name:'订单售后'}).click();
                await repeat(async()=>await buyer.locator('#transcript-source-status').count() &&
                    (await buyer.locator('#transcript-source-status').innerText()).includes('在线副本已清理') &&
                    await buyer.locator('#after-sale-refund').count()>0);
                assert.equal(await buyer.locator('#after-sale-refund').innerText(),'¥21.87');
                assert.equal(await buyer.locator('#transcript-source-duration').innerText(),'成交时长 125 秒');
                await shot(buyer,'06-refund-and-expiry.png');
                const [delivery]=await Promise.all([buyer.waitForEvent('popup'),
                    buyer.getByRole('link',{name:'查看已验收转写稿'}).click()]);
                assert.match(await delivery.locator('body').innerText(),/00:00–00:20/);
                await shot(delivery,'07-retained-transcript.png');
                return;

                async function repeat(check) {
                    for(let attempt=0;attempt<100;attempt++){
                        await buyer.reload();
                        if(await check()) return;
                        await new Promise(resolve=>setTimeout(resolve,500));
                    }
                    throw new Error('录音报价或退款状态未更新');
                }
            }
            if(timed.transcriptExpiryView) {
                await buyer.goto(new URL(`/user/orders/1/${order.normal}`,process.env.REPAIR_FIXTURE_WEB).href);
                await buyer.getByRole('link',{name:'订单售后'}).click();
                await buyer.reload({waitUntil:'networkidle'});
                assert.equal(await buyer.locator('#transcript-source-duration').innerText(),'成交时长 125 秒');
                assert.equal(await buyer.locator('#transcript-source-status').innerText(),'原录音已到期，在线副本已清理');
                assert.equal(await buyer.locator('#after-sale-refund').innerText(),'¥21.87');
                assert.equal(await buyer.locator('audio').count(),0);
                await shot(buyer,'01-expired-recording-and-refund.png');
                return;
            }
            if(timed.maintenanceMonths) {
                const workspace=key=>new URL(`/user/after-sales/1/${key}/buyer`,process.env.REPAIR_FIXTURE_WEB).href;
                const merchantOrder=async key=>{
                    await worker.goto(new URL('/operations/work/orders',process.env.REPAIR_FIXTURE_WEB).href);
                    const form=worker.locator('form[action="/user/after-sales/find/merchant"]');
                    await form.locator('input[name="order"]').fill(key);
                    await form.getByRole('button',{name:'处理本店订单售后'}).click();
                };
                await buyer.goto(new URL(`/user/orders/1/${order.normal}`,process.env.REPAIR_FIXTURE_WEB).href);
                await shot(buyer,'00-order-entry.png');
                await buyer.getByRole('link',{name:'订单售后'}).click();
                await report('冷藏柜旧月','上月最后一分钟发现报警。');
                await shot(buyer,'01-prior-fault.png');
                await submit(buyer,'ApproveMaintenanceRenewal');
                assert.equal(await buyer.locator('#maintenance-renewal-status').innerText(),'下月报价已确认，待创建续单');
                await shot(buyer,'02-renewal-approved.png');
                await submit(buyer,'CheckoutMaintenanceRenewal');
                await buyer.getByRole('heading',{name:'订单详情'}).waitFor();
                const next=buyer.url().split('/').at(-1);
                assert.match(await buyer.locator('.store-order-heading').innerText(),/待付款|未付款/);
                await shot(buyer,'03-renewal-unpaid.png');
                await setTime(timed.previousDue);
                await buyer.goto(workspace(order.normal));
                await refreshUntil(async()=>await buyer.locator('#after-sale-refund').count()>0 &&
                    (await buyer.locator('#after-sale-refund').innerText())==='¥90.00' &&
                    (await buyer.locator('#maintenance-renewal-status').innerText())==='下月订单已付款');
                await shot(buyer,'04-prior-refund.png');
                await setTime(timed.respondPreviousAt);
                await merchantOrder(order.normal);
                await submit(worker,'RespondMaintenanceFault','已联系门店，指导切换备用冷藏柜。');
                assert.match(await worker.locator('[data-maintenance-elapsed]').innerText(),/31 分/);
                const starts=new Date(new Date(timed.previousDue).getTime()+60000).toISOString();
                await setTime(starts);
                await buyer.goto(workspace(next));
                await report('冷藏柜续单月','下月设备间歇报警。');
                await setTime(timed.respondNextAt);
                await merchantOrder(next);
                assert.match(await worker.locator('[data-maintenance-status]').innerText(),/已超时/);
                await submit(worker,'RespondMaintenanceFault','已通知门店先停用故障设备并检查供电。');
                await shot(worker,'05-merchant-response.png');
                await buyer.goto(workspace(next));
                assert.match(await buyer.locator('[data-maintenance-status]').innerText(),/首次响应已超时/);
                assert.match(await buyer.locator('[data-maintenance-elapsed]').innerText(),/5 小时 0 分 0 秒 · 超时 1 小时/);
                assert.equal(await buyer.locator('[data-maintenance-overdue]').count(),1);
                await shot(buyer,'06-response-and-overdue.png');
                return;

                async function report(equipment,description) {
                    const button=buyer.locator('button[value="ReportMaintenanceFault"]');
                    await button.locator('xpath=ancestor::form').locator('input[name="kind"]').fill(equipment);
                    await submit(buyer,'ReportMaintenanceFault',description);
                }
                async function refreshUntil(predicate) {
                    for(let attempt=0;attempt<60;attempt++){
                        await buyer.reload();
                        if(await predicate()) return;
                        await new Promise(resolve=>setTimeout(resolve,500));
                    }
                    throw new Error('原单退款与下月付款状态未在隔离验收时限内更新');
                }
            }
            if(timed.gardenTermination) {
                await buyer.goto(new URL(`/user/orders/1/${order.normal}`,process.env.REPAIR_FIXTURE_WEB).href);
                await buyer.getByRole('heading',{name:'订单详情'}).waitFor();
                await shot(buyer,'00-order-entry.png');
                await buyer.getByRole('link',{name:'订单售后'}).click();
                assert.equal(await buyer.locator('#garden-termination-status').count(),0);
                await worker.goto(new URL('/operations/work/orders',process.env.REPAIR_FIXTURE_WEB).href);
                const merchantEntry=worker.locator('form[action="/user/after-sales/find/merchant"]');
                await merchantEntry.locator('input[name="order"]').fill(order.normal);
                await merchantEntry.getByRole('button',{name:'处理本店订单售后'}).click();
                await submit(worker,'ProposeGardenTermination','双方约定保留两次已验收养护，取消剩余两次。');
                assert.equal(await worker.locator('#garden-termination-status').innerText(),'待客户确认');
                await shot(worker,'01-merchant-proposal.png');
                await buyer.reload();
                assert.equal(await buyer.locator('#garden-termination-status').innerText(),'待客户确认');
                assert.equal(await buyer.locator('#garden-termination-amount').innerText(),'原付款应退 ¥200.01');
                assert.equal(await buyer.locator('[data-garden-retained]').count(),2);
                assert.equal(await buyer.locator('[data-garden-released]').count(),2);
                for(const key of timed.released) assert.equal(await buyer.locator(`[data-garden-released="${key}"]`).count(),1);
                const blocked=await fetch(new URL(`/api/hosted-shops/1/commerce/occasion-quotes/${timed.repeatQuote}/checkout`,
                    process.env.REPAIR_FIXTURE_API),{method:'POST',headers:{Authorization:`Bearer ${timed.outsiderToken}`,
                    'Content-Type':'application/json'},body:JSON.stringify({requestId:timed.repeatOrder,expectedTotal:888})});
                assert.equal(blocked.status,409);
                await shot(buyer,'02-customer-confirmation.png');
                const confirmation=await submit(buyer,'AcceptGardenTermination');
                await replay(buyer,confirmation);
                const refundAmount=buyer.locator('#garden-termination-amount');
                for(let attempt=0;attempt<20;attempt++){
                    await buyer.reload();
                    if((await refundAmount.innerText())==='已原路退回 ¥200.01') break;
                    await new Promise(resolve=>setTimeout(resolve,500));
                }
                assert.equal(await refundAmount.innerText(),'已原路退回 ¥200.01');
                assert.match(await buyer.locator('#garden-termination-status').innerText(),/剩余档期已释放/);
                assert.equal(await buyer.locator('button[value="AcceptGardenTermination"]').count(),0);
                await shot(buyer,'03-refund.png');
                await worker.reload();
                assert.equal(await worker.locator('#garden-termination-refund').innerText(),
                    await buyer.locator('#garden-termination-refund').innerText());
                return;
            }
            const foodPickup=['G08','G09'].includes(order.code);
            const noodle=order.code==='G10';
            const dumpling=order.code==='G11';
            const shortDumplings=dumpling&&timed.shortDumplings;
            const counterHandoff=noodle||dumpling;
            const cleaning=order.code==='S19';
            const laundry=order.code==='S29';
            const deliveryService=['S30','S31','S32'].includes(order.code);
            const fixedInspection=order.code==='S28';
            const squareMeters=cleaning&&timed.unit==='平方米';
            const perUnit=cleaning&&timed.unit==='台';
            const care=order.code==='S21';
            const delegation=order.code==='S20';
            const transcript=order.code==='S22';
            const inspection=order.code==='S23';
            const garden=order.code==='S24';
            const maintenance=order.code==='S26';
            const showLines=garden||maintenance||transcript||cleaning||foodPickup||laundry||deliveryService;
            const timedReview=care||delegation||inspection||showLines||counterHandoff||fixedInspection;
            const amount=dumpling?(shortDumplings?'5.05':'19.99'):cleaning||laundry||deliveryService?timed.amount.toFixed(2):
                {G08:'18.00',G09:'4.00',G10:'26.00',S20:'100.00',S21:'45.00',S22:'25.00',S23:'60.00',S24:'200.01',S26:'90.00',S28:'60.00',S27:'160.02'}[order.code];
            let expiredFreeze;
            let expiredSettlementStatus;
            let blockedPickupDuringDispute;
            let refusalFreeze;
            let repeatedRefusalCase;
            let blockedSettlementDuringDispute;
            let blockedDecisionBeforeBothEvidence;
            let blockedUnearnedDecision;
            if(timedReview){
                if(care) await setTime(timed.missedAt);
                const orderUrl=new URL(`/user/orders/1/${order.normal}`,process.env.REPAIR_FIXTURE_WEB).href;
                const response=await buyer.goto(orderUrl);
                assert.equal(response.status(),200);
                await buyer.getByRole('heading',{name:'订单详情'}).waitFor();
                await shot(buyer,'00-order-entry.png');
                if(delegation){
                    await buyer.getByRole('link',{name:'进入履约'}).click();
                    await buyer.getByText('尚未收到递交回执，缺回执时无法结算。').waitFor();
                    assert.equal(await buyer.locator('button[value="Settle"]').count(),0);
                    const material=await buyer.locator('[data-custody="material"]').getAttribute('href');
                    const original=await buyer.request.get(new URL(material,buyer.url()).href);
                    assert.equal(original.status(),200);
                    assert.equal(await original.text(),timed.marker);
                    await shot(buyer,'04-missing.png');
                    await buyer.goto(orderUrl);
                }
                if(inspection){
                    await buyer.getByRole('link',{name:'进入履约'}).click();
                    await buyer.locator(`[data-fulfillment-line="${timed.line}"]`).getByText('已验收',{exact:true}).waitFor();
                    assert.equal(await buyer.locator(`[data-fulfillment-line="${timed.missing}"] [data-custody="photo"]`).count(),0);
                    assert.equal(await buyer.locator('button[value="Settle"]').count(),0);
                    await shot(buyer,'04-missing.png');
                    await buyer.goto(orderUrl);
                }
            }
            await buyer.getByRole('link', { name: '订单售后' }).click();
            if(fixedInspection){
                await assertMissingInspection(buyer);
                await shot(buyer,'04-missing.png');
            }
            if(foodPickup){
                await assertFoodPickup(buyer);
                await shot(buyer,'04-missing.png');
            } else if(showLines){
                assert.equal(await buyer.locator('[data-after-sale-visit]').count(),timed.visits.length);
                for(const visit of timed.visits){
                    const text=await buyer.locator(`[data-after-sale-visit="${visit.key}"]`).innerText();
                    assert.ok(text.includes(`¥${visit.share.toFixed(2)}`));
                    assert.ok(text.includes(visit.accepted?'已验收':'未履约'));
                    if(transcript) assert.ok(text.includes(`${visit.minutes} 分钟`));
                }
                if(cleaning) await assertMeasurements(buyer);
                if(laundry) await assertLaundry(buyer,false);
                if(maintenance){
                    assert.equal(await buyer.getByText('月度基础费实付',{exact:true}).count(),1);
                    assert.ok((await buyer.locator(`[data-after-sale-acceptance="${timed.line}"]`).innerText()).includes(timed.proofKey));
                }
                await shot(buyer,'04-missing.png');
            }
            const opening={G08:'两盘番茄炒蛋只自取了第一盘，申请退回第二盘的实付。',
                G09:'套餐只收到卤鸡和米饭，少一份配菜，申请退回配菜的实付。',
                S19:perUnit?'厨房 A 已验收，厨房 B 未清洗，申请退回该台费用。':squareMeters?'成交 8 平方米，只验收 6 平方米，申请退回未清洗的 2 平方米。':'厨房和储物间已验收，走廊未清洗，申请退回该区域费用。',
                S20:'本单材料已交接，未完成递交，也没有受理回执。',S21:'首次到访已验收，第二次预约未到访。',
                S22:'第一批转写已经验收，第二批两分钟未交付。',
                S23:'入口灯箱已验收，收银展示架漏检。',S24:'只完成并验收第 1、3 次养护，申请退回第 2、4 次。',
                S30:'菜单初稿已验收，未收到源文件和商用授权。',S31:'第二批只签收 12 份，少送两份。',S32:'已到店交接，基础洗护未实施。',
                S28:'仅付上门检测费，未收到约定报告，申请退款。',S29:'白衬衫已领回，蓝衬衫未交还，请按本件及已付加项处理。',S26:'月度首检已验收，第二次未巡检，申请退回该次基础费。',S27:'寄养两天已接回，请核对未使用两天的款项。'};
            if(counterHandoff){
                await assertCounterHandoff(buyer,false);
                await shot(buyer,'04-missing.png');
                await submit(buyer,shortDumplings?'ConfirmShortPickup':'Refuse');
                await assertCounterHandoff(buyer,true);
                refusalFreeze=Number((await buyer.locator('#after-sale-frozen').innerText()).slice(1));
                const orderPath=`/api/hosted-shops/1/commerce/occasion-orders/${order.normal}`;
                if(!shortDumplings){
                    const repeated=await fixturePost(`${orderPath}/hot-dish/refuse`,timed.buyerToken,{key:timed.ready});
                    assert.equal(repeated.status,200);
                    repeatedRefusalCase=(await repeated.json()).id;
                }
                const pickup=dumpling?{key:timed.ready,pieces:shortDumplings?9:12}:{key:timed.ready,lineKey:timed.line};
                blockedPickupDuringDispute=(await fixturePost(`${orderPath}/hot-dish/pickup`,timed.buyerToken,pickup)).status;
                blockedSettlementDuringDispute=(await fixturePost(`${orderPath}/settle`,timed.buyerToken)).status;
                assert.equal(blockedPickupDuringDispute,409);
                assert.equal(blockedSettlementDuringDispute,409);
            } else await submit(buyer,'Open',opening[order.code]);
            assert.equal(await buyer.locator('#after-sale-frozen').innerText(),`¥${amount}`);
            assert.equal(await buyer.locator('#after-sale-refund').count(),0);
            if(foodPickup){
                const endpoint=new URL(`/api/hosted-shops/1/commerce/occasion-orders/${order.normal}/hot-dish/pickup`,process.env.REPAIR_FIXTURE_API);
                const result=await fetch(endpoint,{method:'POST',headers:{Authorization:`Bearer ${timed.buyerToken}`,'Content-Type':'application/json'},
                    body:JSON.stringify({key:timed.ready,lineKey:timed.missing})});
                blockedPickupDuringDispute=result.status;
                assert.equal(blockedPickupDuringDispute,409);
            }
            if(timedReview) await fieldsHidden(buyer);
            if(delegation){
                const workerFile=new URL(`/user/service-orders/1/${order.normal}/worker/files/${timed.material}`,process.env.REPAIR_FIXTURE_WEB).href;
                assert.equal((await worker.request.get(workerFile)).status(),404);
            }
            if(laundry) await assertLaundry(buyer,true);
            await shot(buyer,'05-frozen.png');
            const buyerEvidence={G08:'核对本单自取凭据，只收到第一盘番茄炒蛋。',
                G09:'自取时核对包装，只收到卤鸡和米饭，没有配菜。',
                G10:'订单约定汤面分装，柜台给的是汤面同装，我没有接收。',
                G11:shortDumplings?'柜台点数实取九个，缺三个。':'订单约定热食，柜台提供冷食，我没有接收。',
                S19:perUnit?'客户已验收厨房 A 的清洗及另付加项，厨房 B 漏洗。':squareMeters?'核对验收记录，实际完成 6 平方米，另 2 平方米未做。':'已验收厨房和储物间，走廊没有交付凭据。',
                S20:'客户已确认材料交接，未收到递交回执。',S21:'客户提交首次验收记录，第二次没有签到或履约回执。',
                S22:'客户确认首批第 2 版，第二批没有收到书面转写。',
                S23:'已核对入口灯箱照片和报告，收银展示架没有巡检记录。',S24:'第 1、3 次已经验收，第 2、4 次均未到访。',
                S30:'初稿版本 v1 已验收，源文件与商用授权都未收到。',S31:'第一批 16 份、第二批 12 份，已按实收签收。',S32:'接宠原状已确认，未验收洗护，除结报价已拒绝。',
                S28:'师傅已到场，但客户未收到检测报告。',S29:'核对两件收衣吊牌，白衬衫已验收，蓝衬衫未领回。',S26:'首检及维修已验收，第二次没有收到巡检报告。',S27:'客户已经接回宠物，提交本单归还照片。'};
            await submit(buyer,'Evidence',buyerEvidence[order.code],timedReview?null:2);
            await shot(buyer,'06-buyer-evidence.png');
            const reviewer=await session('reviewer');
            const reviewUrl=new URL(`/user/after-sales/find/reviewer?shop=1&order=${order.normal}`,process.env.REPAIR_FIXTURE_WEB).href;
            if(counterHandoff||fixedInspection){
                assert.equal((await reviewer.goto(reviewUrl)).status(),200);
                if(fixedInspection) await assertMissingInspection(reviewer);
                else await assertCounterHandoff(reviewer,true);
                assert.equal(await reviewer.locator('#after-sale-frozen').innerText(),`¥${amount}`);
                assert.equal(await reviewer.locator('[data-evidence-party]').count(),1);
                assert.equal(await reviewer.locator('button[value="Resolve"]').count(),0);
                blockedDecisionBeforeBothEvidence=(await fixturePost(
                    fixedInspection?`/api/hosted-shops/1/api/repair-refunds/${order.normal}/inspection`:
                        `/api/hosted-shops/1/api/occasion-review/${order.normal}/resolve`,timed.reviewerToken,
                    {retain:shortDumplings?[timed.line]:[],reason:'验证仅客户举证时不能裁定',checkedTransfers:[]})).status;
                assert.equal(blockedDecisionBeforeBothEvidence,409);
                await shot(reviewer,'08-reviewer-held.png');
            }
            const merchant=timedReview?await session('merchant'):worker;
            if(timedReview) await merchant.goto(new URL(`/user/after-sales/find/merchant?shop=1&order=${order.normal}`,process.env.REPAIR_FIXTURE_WEB).href);
            else {
                await open(merchant,true);
                await merchant.getByRole('link',{name:'订单售后'}).click();
            }
            const merchantEvidence={G08:'核对柜台交接，第二盘没有客户自取凭据。',
                G09:'核对本单柜台交接，配菜未交付，也没有自取凭据。',
                G10:'柜台记录实际为汤面同装，客户已拒收。',
                G11:shortDumplings?'交接记录登记热食九个。':'现场实际登记冷食，客户已拒收。',
                S19:perUnit?'商家核对作业记录，厨房 B 未清洗。':squareMeters?'核对作业报告，2 平方米未清洗。':'核对作业报告，走廊未清洗。',
                S20:'核对委托交接后确认未完成递交，未上传受理回执。',S21:'商家核对到访记录，确认第二次未派员到访。',
                S22:'商家核对版本记录，第二批尚未提交。',
                S23:'入口灯箱已巡检并验收，收银展示架未上传报告和点位照片。',S24:'核对档期及作业记录，第 2、4 次没有到访或报告。',
                S30:'核对交付记录，初稿已送审，源文件与商用授权尚未交付。',S31:'按分批签收记录，第二批少送两份。',S32:'商家确认仅交接宠物，未洗护，也未收取加项。',
                S28:'商家确认没有交付约定检测报告，维修加项未付款、未施工。',S29:'按两件原吊牌核对，蓝衬衫尚无交还记录。',S26:'核对签到和作业记录，第二次未巡检，维修加项已另单支付。',S27:'商家核对接管原状和前两天照护，提交接管照片。'};
            await submit(merchant,'Evidence',merchantEvidence[order.code],timedReview?null:1);
            assert.equal(await merchant.locator('[data-evidence-party]').count(),2);
            if(timedReview) await fieldsHidden(merchant);
            await shot(merchant,'07-merchant-evidence.png');
            const response=await reviewer.goto(reviewUrl);
            assert.equal(response.status(),200);
            const photos=reviewer.locator('img[data-after-sale-photo]');
            assert.equal(await photos.count(),inspection?1:timedReview?0:2);
            assert.equal(await reviewer.locator('#after-sale-frozen').innerText(),`¥${amount}`);
            if(counterHandoff||fixedInspection){
                if(fixedInspection) await assertMissingInspection(reviewer);
                else await assertCounterHandoff(reviewer,true);
                assert.equal(await reviewer.locator('[data-evidence-party]').count(),2);
                assert.equal(await reviewer.locator('button[value="Resolve"]').count(),1);
                assert.equal(await reviewer.locator('input[name="retain"][type="checkbox"]:enabled').count(),0);
                const retained=await reviewer.locator('input[name="retain"][type="hidden"]').evaluateAll(inputs=>inputs.map(input=>input.value));
                assert.deepEqual(retained,shortDumplings?[timed.line]:[]);
                if(shortDumplings){
                    blockedUnearnedDecision=(await fixturePost(
                        `/api/hosted-shops/1/api/occasion-review/${order.normal}/resolve`,timed.reviewerToken,
                        {retain:[timed.line,timed.tail],reason:'验证禁止结算未交付的尾件',checkedTransfers:[]})).status;
                    assert.equal(blockedUnearnedDecision,409);
                }
                await shot(reviewer,'08b-reviewer-eligible.png');
            } else if(timedReview){
                assert.equal(await reviewer.locator('button[value="Resolve"]').count(),0);
                await reviewer.getByText(/未履约款仍冻结/).waitFor();
                await fieldsHidden(reviewer);
                const form=reviewer.locator('form').filter({has:reviewer.locator('input[name="retain"][type="checkbox"]')});
                const held=await form.evaluate(element=>({url:new URL(element.getAttribute('action'),location.href).href,
                    body:new URLSearchParams(new FormData(element)).toString()}));
                const early=await reviewer.request.post(held.url,{data:`${held.body}&action=Resolve&text=${encodeURIComponent('未到期裁定验证')}`,
                    maxRedirects:0,headers:{'Content-Type':'application/x-www-form-urlencoded'}});
                assert.equal(early.status(),302);
                assert.match(decodeURIComponent(early.headers().location),maintenance ? /notice=.*本服务月结束后/
                    : transcript ? /notice=.*成果仍在约定时限内/ : /notice=.*服务仍在交付期内/);
                await shot(reviewer,'08-reviewer-held.png');
                await setTime(showLines?timed.afterDue:timed.due);
                if(showLines){
                    const orderType=transcript?'document-orders':'occasion-orders';
                    const settle=new URL(`/api/hosted-shops/1/commerce/${orderType}/${order.normal}/settle`,process.env.REPAIR_FIXTURE_API);
                    const ordinary=await fetch(settle,{method:'POST',headers:{Authorization:`Bearer ${timed.buyerToken}`}});
                    expiredSettlementStatus=ordinary.status;
                    assert.equal(expiredSettlementStatus,409);
                    await buyer.reload();
                    if(garden) await buyer.locator('#after-sale-expired-hold').waitFor();
                    await buyer.getByText('争议处理中',{exact:true}).waitFor();
                    const frozen=await buyer.locator('#after-sale-frozen').innerText();
                    assert.equal(frozen,`¥${amount}`);
                    expiredFreeze=Number(frozen.slice(1));
                    assert.equal(await buyer.locator('#after-sale-refund').count(),0);
                    await shot(buyer,'08a-expired-frozen.png');
                }
                await reviewer.reload();
                assert.equal(await reviewer.locator('button[value="Resolve"]').count(),1);
                const retained=reviewer.locator('input[name="retain"][type="hidden"]');
                if(delegation){
                    assert.equal(await retained.count(),0);
                    assert.equal(await reviewer.locator('input[name="retain"][type="checkbox"]:enabled').count(),0);
                    const noReceipt=await reviewer.request.post(held.url,{data:`${held.body}&action=Resolve&retain=${timed.line}&text=${encodeURIComponent('强制结算缺回执明细验证')}`,
                        maxRedirects:0,headers:{'Content-Type':'application/x-www-form-urlencoded'}});
                    assert.equal(noReceipt.status(),302);
                    assert.match(decodeURIComponent(noReceipt.headers().location),/notice=.*缺少本单递交回执/);
                } else if(garden||cleaning||foodPickup||laundry||deliveryService) {
                    const retainedKeys=await retained.evaluateAll(inputs=>inputs.map(input=>input.value));
                    assert.deepEqual(retainedKeys,timed.retained);
                    assert.equal(await reviewer.locator('[data-after-sale-acceptance]').count(),timed.retained.length);
                    assert.equal(await reviewer.locator('#after-sale-frozen').innerText(),`¥${amount}`);
                    if(cleaning) await assertMeasurements(reviewer);
                    if(laundry) await assertLaundry(reviewer,true);
                } else assert.equal(await retained.inputValue(),timed.line);
                if(maintenance||transcript){
                    const acceptance=await reviewer.locator(`[data-after-sale-acceptance="${timed.line}"]`).innerText();
                    assert.ok(acceptance.includes(timed.proofKey));
                    if(transcript) assert.ok(acceptance.includes('第 2 版'));
                    assert.equal(await reviewer.locator(`[data-after-sale-acceptance="${timed.missing}"]`).count(),0);
                }
                if(foodPickup) await assertFoodPickup(reviewer);
                if(inspection){
                    const unchecked=await reviewer.request.post(held.url,{data:`${held.body}&action=Resolve&text=${encodeURIComponent('未核对照片裁定验证')}`,
                        maxRedirects:0,headers:{'Content-Type':'application/x-www-form-urlencoded'}});
                    assert.equal(unchecked.status(),302);
                    assert.match(decodeURIComponent(unchecked.headers().location),/notice=.*请核对本单点位照片/);
                    assert.equal(await photos.getAttribute('data-after-sale-photo'),timed.photoKey);
                    await reviewer.waitForFunction(()=>document.querySelector('img[data-after-sale-photo]')?.naturalWidth>0);
                    const source=new URL(await photos.getAttribute('src'),reviewer.url());
                    const original=await reviewer.request.get(source.href);
                    assert.equal(original.status(),200);
                    assert.equal(createHash('sha256').update(await original.body()).digest('hex'),timed.photoDigest);
                    source.searchParams.set('point',timed.missing);
                    assert.equal((await reviewer.request.get(source.href)).status(),404);
                    const accepted=reviewer.locator(`[data-after-sale-acceptance="${timed.line}"]`);
                    assert.ok((await accepted.innerText()).includes(timed.proofKey));
                    assert.equal(await reviewer.locator(`[data-after-sale-acceptance="${timed.missing}"]`).count(),0);
                    await reviewer.getByLabel('我已核对本单点位照片和验收记录').check();
                }
                await fieldsHidden(reviewer);
                await shot(reviewer,'08b-reviewer-eligible.png');
            } else {
                await reviewer.waitForFunction(()=>Array.from(document.querySelectorAll('img[data-after-sale-photo]')).every(photo=>photo.naturalWidth>0));
                await shot(reviewer,'08-reviewer-photos.png');
                await reviewer.getByLabel('我已核对接管和归还照片').check();
            }
            const advice={G08:'保留已自取的第一盘，未交付的第二盘按成交分摊原路退 18 元。',
                G09:'保留已自取的卤鸡和米饭，未交付的配菜按成交分摊原路退 4 元。',
                G10:'核对分装约定、同装记录和客户拒收，原路退 26 元。',
                G11:shortDumplings?'实取九个，缺三个按原成交分摊及尾差原路退 5.05 元。':'核对热食约定、冷食记录和客户拒收，原路退 19.99 元。',
                S19:perUnit?'保留厨房 A 及已验收的加项，漏洗厨房 B 按基础费原路退 160 元。':squareMeters?'核对清洗计量及验收凭据，未完成的 2 平方米按原成交分摊退 37 元。':'保留已验收的厨房和储物间，走廊按成交明细原路退 90 元。',
                S20:'核对双方举证，本单未递交且缺回执，原路退回100元。',S21:'核对双方凭据与本单到访，首次已验收，第二次按成交分摊原路退45元。',
                S22:'保留已验收的第一批，漏转两分钟按原成交分摊原路退 25 元。',
                S23:'已核对入口灯箱照片及客户验收，保留该点位，漏检点位按成交分摊原路退60元。',
                S24:'保留已验收的第 1、3 次，未履约的第 2、4 次按原成交分摊退回 200.01 元。',
                S30:'初稿已验收，缺可编辑源文件和商用授权。',S31:'第二批缺送两份，按原成交分摊退款。',S32:'基础洗护未实施，加项已拒绝。',
                S28:'本单未交付检测报告，按检测费原付款退回 60 元。',S29:'核对两件收衣原状、吊牌和交还凭据，蓝衬衫及对应未履约加项按原付款退款。',S26:'核对首检报告及客户验收，漏检的一次按原成交分摊退回基础费 90 元。',
                S27:'核对接管与归还照片和两天照护记录，原路退还未使用两天的款项。'};
            const decision=await submit(reviewer,'Resolve',advice[order.code]);
            await replay(reviewer,decision);
            for(let attempt=0;attempt<30 && await reviewer.locator('button[value="Close"]').count()===0;attempt++){
                await new Promise(resolve=>setTimeout(resolve,400));
                await reviewer.reload();
            }
            const closure=await submit(reviewer,'Close');
            await replay(reviewer,closure);
            await buyer.reload();
            assert.match(await buyer.locator('#after-sale-status').innerText(),/已结案/);
            assert.match(await buyer.locator('#after-sale-frozen').innerText(),/0\.00/);
            assert.equal(await buyer.locator('#after-sale-refund').innerText(),`¥${amount}`);
            await buyer.getByText('已原路退回',{exact:true}).waitFor();
            if(garden) assert.equal(await buyer.locator('#after-sale-expired-hold').count(),0);
            if(timedReview){
                await fieldsHidden(buyer);
                const extraRefund=buyer.locator('[data-after-sale-refund-source="supplement"]');
                const baseRefund=buyer.locator('[data-after-sale-refund-source="base"]');
                if(laundry&&timed.extraFrozen){
                    assert.match(await baseRefund.innerText(),/洗护付款 .*已原路退回 ¥28\.50/);
                    assert.match(await extraRefund.innerText(),/加项付款 .*已原路退回 ¥6\.50/);
                }
                const receipt=await (laundry&&timed.extraFrozen?baseRefund:buyer.getByText(/^退款凭据 /)).innerText();
                const extraRefundKey=laundry&&timed.extraFrozen?(await extraRefund.innerText()).trim().split(/\s+/).at(-1):undefined;
                await fs.writeFile(path.join(folder,'after-sale-checks.json'),JSON.stringify({
                    orderEntry:true,earlyDecision:'blocked',eligibleAt:timed.due,privateFieldsHidden:true,
                    replayed:['resolve','close'],refundKey:receipt.trim().split(/\s+/).at(-1),extraRefundKey,
                    ...(delegation?{missingReceipt:true,workerAccessDuringDispute:404}: {}),
                    ...(inspection?{reviewedPhoto:timed.photoKey,reviewedAcceptance:timed.proofKey}: {}),
                    ...(showLines?{expiredFreeze,expiredSettlementStatus}: {}),
                    ...(foodPickup||counterHandoff?{blockedPickupDuringDispute}: {}),
                    ...(counterHandoff||fixedInspection?{refusalFreeze,repeatedRefusalCase,blockedSettlementDuringDispute,blockedDecisionBeforeBothEvidence,blockedUnearnedDecision}: {})
                },null,2));
            }
            if(counterHandoff) await assertCounterHandoff(buyer,true);
            if(fixedInspection) await assertMissingInspection(buyer);
            await shot(buyer,'09-buyer-refunded.png');

            async function fixturePost(route,token,data){
                return fetch(new URL(route,process.env.REPAIR_FIXTURE_API),{method:'POST',
                    headers:{Authorization:`Bearer ${token}`,'Content-Type':'application/json'},
                    body:data===undefined?undefined:JSON.stringify(data)});
            }

            async function assertCounterHandoff(page,confirmed){
                const packaging=await page.locator('#after-sale-packaging').innerText();
                assert.equal(packaging,noodle?'成交约定 汤面分装 · 柜台登记 汤面同装':
                    `成交约定 热食 · 柜台登记 ${shortDumplings?'热食':'冷食'}`);
                assert.equal(await page.locator('#after-sale-refused').count(),confirmed&&!shortDumplings?1:0);
                assert.equal(await page.locator('button[value="Refuse"]').count(),!confirmed&&!shortDumplings?1:0);
                if(!dumpling) return;
                assert.equal(await page.locator('#after-sale-pieces').innerText(),
                    `成交 12 个 · 柜台登记 ${shortDumplings?9:12} 个 · 已自取 ${confirmed&&shortDumplings?9:0} 个`);
                assert.equal(await page.locator('button[value="ConfirmShortPickup"]').count(),!confirmed&&shortDumplings?1:0);
                if(confirmed&&shortDumplings){
                    const measured=page.locator(`[data-after-sale-measurement="${timed.line}"]`);
                    assert.match(await measured.innerText(),/已自取 9 个 · 未自取 2 个（¥3.32）/);
                    assert.match(await page.locator(`[data-after-sale-measurement="${timed.tail}"]`).innerText(),/未自取 1 个（¥1.73）/);
                    assert.match(await page.locator(`[data-after-sale-acceptance="${timed.line}"]`).innerText(),/自取凭据/);
                }
            }

            async function assertFoodPickup(page){
                for(const item of timed.pickupLines){
                    const state=item.picked?'已自取':'未自取';
                    assert.equal(await page.getByText(`${item.label} · ¥${item.amount.toFixed(2)} · ${state}`,{exact:true}).count(),1);
                    const proof=page.locator(`[data-after-sale-acceptance="${item.key}"]`);
                    if(item.picked) assert.ok((await proof.innerText()).includes(`自取凭据 ${item.proofKey}`));
                    else assert.equal(await proof.count(),0);
                }
            }

            async function assertLaundry(page,frozen){
                assert.equal(await page.locator('#after-sale-laundry-base').innerText(),'¥57.00');
                assert.equal(await page.locator('#after-sale-laundry-extra').innerText(),'¥6.50');
                if(frozen){
                    assert.equal(await page.locator('#after-sale-laundry-base-held').innerText(),'¥28.50');
                    assert.equal(await page.locator('#after-sale-laundry-extra-held').innerText(),`¥${timed.extraFrozen.toFixed(2)}`);
                }
                for(const visit of timed.visits){
                    const handoff=await page.locator(`[data-after-sale-laundry-handoff="${visit.key}"]`).innerText();
                    for(const part of [visit.handoff,visit.label,visit.condition,'客户已确认']) assert.ok(handoff.includes(part));
                }
            }

            async function assertMeasurements(page){
                if(perUnit){
                    assert.equal(await page.locator('#after-sale-cleaning-base').innerText(),'¥320.00');
                    assert.equal(await page.locator('#after-sale-cleaning-supplement').innerText(),'¥40.00');
                }
                for(const visit of timed.visits){
                    const measure=await page.locator(`[data-after-sale-measurement="${visit.key}"]`).innerText();
                    assert.ok(measure.includes(`成交 ${visit.ordered} ${visit.unit} · 已验收 ${visit.completed} ${visit.unit}`));
                    if(visit.ordered>visit.completed)
                        assert.ok(measure.includes(`未验收 ${visit.ordered-visit.completed} ${visit.unit}（¥${amount}）`));
                    if(visit.completed>0 && visit.completed<visit.ordered) await page.getByText(/部分已验收/).waitFor();
                    const proof=page.locator(`[data-after-sale-acceptance="${visit.key}"]`);
                    if(visit.accepted) assert.ok((await proof.innerText()).includes(visit.proofKey));
                    else assert.equal(await proof.count(),0);
                }
            }

            async function assertMissingInspection(page){
                assert.equal(await page.locator('#after-sale-inspection-report').innerText(),'缺少检测报告，检测费不可结算。');
                assert.equal(await page.locator('#after-sale-inspection-paid').innerText(),'¥60.00');
                assert.equal(await page.locator('#after-sale-inspection-extra').innerText(),'¥0.00');
            }

            async function fieldsHidden(page){
                if(transcript){
                    const html=(await page.content()).toLowerCase();
                    for(const reference of [timed.sourceKey,timed.sourceRequest,timed.sourceDigest])
                        assert.ok(!html.includes(reference.toLowerCase()));
                    assert.equal(await page.locator('audio,[data-after-sale-photo]').count(),0);
                    return;
                }
                if(inspection||showLines||counterHandoff||fixedInspection) return;
                const text=await page.locator('body').innerText();
                if(delegation){
                    assert.ok(!text.includes(timed.marker));
                    assert.ok(!(await page.content()).includes(timed.material));
                    assert.match(await page.locator('#after-sale-receipt-status').innerText(),/缺少有效递交回执/);
                    return;
                }
                assert.ok(!text.includes(timed.address) && !text.toLowerCase().includes(timed.keyReference.toLowerCase()));
                assert.doesNotMatch(text,/钥匙|查看地址/);
            }

            async function submit(page,action,statement,photoIndex) {
                const button=page.locator(`button[value="${action}"]`);
                const form=button.locator('xpath=ancestor::form');
                if(statement) await form.locator('textarea').fill(statement);
                if(photoIndex) await form.locator('select[name="photo"]').selectOption({index:photoIndex});
                const saved=await form.evaluate((element,chosen)=>{
                    const data=new URLSearchParams(new FormData(element));
                    data.set('action',chosen);
                    return {url:new URL(element.getAttribute('action'),location.href).href,body:data.toString()};
                },action);
                await Promise.all([page.waitForNavigation(),button.click()]);
                const warning=page.getByRole('alert');
                if(await warning.count()) throw new Error(await warning.innerText());
                return saved;
            }
            async function replay(page,record) {
                const response=await page.request.post(record.url,{data:record.body,maxRedirects:0,
                    headers:{'Content-Type':'application/x-www-form-urlencoded'}});
                assert.equal(response.status(),302);
                assert.doesNotMatch(response.headers().location,/notice=/);
            }
        }
        async function apply(page, action, lineKey, values = {}, fixture) {
            const scope = lineKey ? page.locator(`[data-fulfillment-line="${lineKey}"]`) : page;
            const button = scope.locator(`button[value="${action}"]`);
            const form = button.locator('xpath=ancestor::form');
            for (const [field, value] of Object.entries(values))
                await form.locator(`input[name="value-${field}"]`).fill(value);
            if (fixture) await form.locator('input[type=file]').setInputFiles(path.join('src', 'WebApp', 'wwwroot', 'images', fixture));
            await Promise.all([page.waitForNavigation(), button.click()]);
            const problem = page.getByRole('alert');
            if (await problem.count()) throw new Error(await problem.innerText());
        }
        async function open(page, workerSide) {
            const url = `/user/service-orders/1/${order.normal}/${workerSide ? 'worker' : 'customer'}`;
            assert.equal((await page.goto(new URL(url, process.env.REPAIR_FIXTURE_WEB).href)).status(), 200);
            await page.locator('#fulfillment-status').waitFor();
        }
        async function session(role) {
            const context = await browser.newContext({ viewport: { width: 1080, height: 900 }, reducedMotion: timed.maintenanceMonths || timed.transcriptExpiryView || timed.transcriptPurchase ? 'reduce' : 'no-preference' });
            const response = await context.request.post(new URL('/fixture/session', process.env.REPAIR_FIXTURE_WEB).href,
                { data: { role, key: process.env.REPAIR_FIXTURE_BOOTSTRAP } });
            assert.equal(response.status(), 204);
            return context.newPage();
        }
        async function setTime(at) {
            const url = new URL('/fixture/fulfillment-clock', process.env.REPAIR_FIXTURE_API);
            url.searchParams.set('at', at);
            const response = await fetch(url, { method: 'POST', headers: { 'X-Fixture-Clock': timed.clockKey } });
            assert.equal(response.status, 204);
        }
        async function shot(page, name) {
            await page.screenshot({ path: path.join(folder, name), fullPage: true });
        }
    } finally { await browser.close(); }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
