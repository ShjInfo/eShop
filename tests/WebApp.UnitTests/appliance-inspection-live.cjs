const assert = require('node:assert/strict');
const {createHash} = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT || 'playwright');

const web = process.env.REPAIR_FIXTURE_WEB;
const folder = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
const draft = process.env.REPAIR_FIXTURE_INSPECTION_DRAFT;
const platform = process.env.INSPECTION_ACCOUNTING_API;
const gateway = process.env.INSPECTION_ACCOUNTING_GATEWAY;
const token = process.env.INSPECTION_ACCOUNTING_MERCHANT;
const {readBook,checkReceipt,checkFinalBook,verifyRefundReplay,exportBook}=require('./repair-accounting.cjs');

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME || undefined });
    try {
        const merchant = await signIn('merchant');
        const customer = await signIn('customer');
        const other = await signIn('other');
        const reviewer = await signIn('reviewer');
        await merchant.goto(new URL('/operations/listing-templates?draft=' + draft, web).href);
        await merchant.getByLabel('上架名称').waitFor();
        assert.equal(await merchant.getByLabel('上架名称').inputValue(), '空调上门检测');
        await merchant.getByText('每次检测费', {exact:true}).waitFor();
        const cover = merchant.locator('.listing-editor-cover');
        assert.ok(await cover.evaluate(async img => { await img.decode(); return img.naturalWidth > 0; }));
        const primary=await imageDigest(merchant,cover);
        await capture(merchant, '01-seller');

        await customer.goto(new URL('/demo/appliance-inspection', web).href);
        await customer.getByRole('heading', {name:'商汇商品列表'}).waitFor();
        assert.match(await customer.locator('.mall-service-availability').textContent(),/仅含检测和报告/);
        assert.equal(await imageDigest(customer,customer.locator('.store-products img')),primary);
        await capture(customer, '02-square-card');
        await customer.getByRole('link', {name:'查看详情：空调上门检测'}).click();
        await customer.getByRole('heading', {name:'固定检测费用'}).waitFor();
        await customer.getByText('¥60.00／次', {exact:true}).waitFor();
        assert.equal(await imageDigest(customer,customer.locator('.repair-photo img')),primary);
        await capture(customer, '03-detail');
        await customer.getByLabel('上门地址').fill('隔离测试地址，城北片区 10 号');
        await press(customer, '仅下单上门检测');
        const main = await customer.locator('#repair-order-key').innerText();
        if(process.env.REPAIR_FIXTURE_INSPECTION_CHECKOUT_ONLY==='1'){
            await capture(customer,'04-order');
            await fs.writeFile(path.join(folder,'order.json'),JSON.stringify({orderKey:main,draftKey:draft,total:60,cover:primary},null,2));
            return;
        }
        const merchantUrl = new URL('/demo/appliance-repair/transaction?order=' + main + '&desk=merchant', web).href;
        await other.goto(customer.url());
        await other.getByRole('alert').waitFor();
        assert.equal(await other.locator('#repair-order-key').count(), 0);
        const diagnosisPayment=await pay(customer, '支付原单', /原单实付 ¥60\.00/);
        const diagnosisAdvance=platform&&await advance(main,diagnosisPayment,60);
        await capture(customer, '04-diagnosis-paid');

        await merchant.goto(merchantUrl);
        await press(merchant, '确认到场并开始检测');
        await merchant.getByLabel('维修人工分钟', {exact:true}).fill('30');
        await merchant.getByLabel('每分钟人工费').fill('2');
        await merchant.getByLabel('新增配件件数').fill('1');
        await merchant.getByLabel('配件名称').fill('排水软管');
        await merchant.getByLabel('每件配件费').fill('80');
        await merchant.getByLabel('加项原因').fill('发现排水软管开裂，人工和配件分别报价。');
        await press(merchant, '提交加项报价');
        await blocked('05-unconfirmed');

        await customer.reload();
        await customer.getByText('加项应付 ¥140.00', {exact:true}).waitFor();
        await press(customer, '确认加项并生成待付款单');
        const extra = await customer.locator('#repair-extra-key').innerText();
        await merchant.reload();
        await blocked('06-confirmed-unpaid');
        const repairPayment=await pay(customer, '支付加项', /加项实付 ¥140\.00/);
        const repairAdvance=platform&&await advance(extra,repairPayment,140);
        await merchant.reload();
        await report();
        await merchant.getByRole('alert').getByText(/超过已付款确认的明细/).waitFor();
        await press(merchant, '确认开始维修施工');
        await merchant.getByText('维修已登记开工。', {exact:true}).waitFor();
        await capture(merchant, '07-paid-repair-started');
        await report();
        const trial = await merchant.getByText('试机凭据', {exact:false}).locator('output').innerText();
        if(platform) {
            assert.deepEqual(await readBook(api,main,diagnosisPayment),diagnosisAdvance);
            assert.deepEqual(await readBook(api,extra,repairPayment),repairAdvance);
        }
        await customer.reload();
        await press(customer, '确认试机验收');
        await customer.getByText('已验收并结算', {exact:true}).waitFor();
        await capture(customer, '08-settled');
        await customer.goto(new URL('/demo/appliance-inspection?view=detail',web).href);
        await customer.getByLabel('上门地址').fill('隔离测试地址，城北片区 11 号');
        await press(customer,'仅下单上门检测');
        const disputed = await customer.locator('#repair-order-key').innerText();
        const disputedPayment=await pay(customer,'支付原单',/原单实付 ¥60\.00/);
        const disputedAdvance=platform&&await advance(disputed,disputedPayment,60);
        const transaction = '/demo/appliance-repair/transaction?order='+disputed;
        await merchant.goto(new URL(transaction+'&desk=merchant',web).href);
        await press(merchant,'确认到场并开始检测');
        await customer.reload();
        await customer.getByLabel('异议说明').fill('未收到约定检测项目的正式报告，请复核。');
        await press(customer,'提交争议并暂停结算');
        await customer.getByText('结算冻结 ¥60.00',{exact:true}).waitFor();
        const dispute=await customer.getByText('争议编号',{exact:false}).locator('output').innerText();
        await capture(customer,'09-dispute-frozen');
        if(platform) {
            const frozen=await readBook(api,disputed,disputedPayment);
            assert.deepEqual(frozen,disputedAdvance);
            const payment=await paymentStatus(disputedPayment.paymentId);
            assert.equal(payment.refundedAmount,0);
            await fs.writeFile(path.join(folder,'frozen-accounting.json'),JSON.stringify({disputed,dispute,frozen,payment},null,2));
        }
        await customer.getByLabel('本方凭据').fill('双方约定要提交检测报告，本单只有到场记录。');
        await press(customer,'提交本方凭据');
        await merchant.reload();
        await merchant.getByLabel('本方凭据').fill('说明未能提供约定检测报告，接受复核。');
        await press(merchant,'提交本方凭据');
        await reviewer.goto(new URL(transaction+'&desk=reviewer',web).href);
        await reviewer.getByText('缺少检测报告，本单无可结算的履约明细。',{exact:true}).waitFor();
        await reviewer.getByLabel('复核决定及依据').fill('未交付约定检测成果，检测项目不予结算，原路退回检测费。');
        await press(reviewer,'确认复核并按原付款退款');
        await refreshFor(reviewer,/原路已退 ¥60\.00/);
        const refund=await reviewer.getByText('原单退款凭据',{exact:false}).locator('output').innerText();
        await press(reviewer,'核对退款到账并关闭争议');
        await reviewer.getByText('争议已关闭',{exact:true}).waitFor();
        await capture(reviewer,'10-dispute-refunded');
        if(platform) {
            const disputedBook=await readBook(api,disputed,disputedPayment);
            const replay=await verifyRefundReplay(reviewer.request,gateway,disputed);
            assert.deepEqual(await readBook(api,disputed,disputedPayment),disputedBook);
            for(const [label,key,payment,amount,refunded,refundKey] of [
                ['inspection',main,diagnosisPayment,60,0],['repair',extra,repairPayment,140,0],
                ['missing-report',disputed,disputedPayment,60,60,refund]
            ]) {
                const book=await readBook(api,key,payment);
                checkFinalBook(book,payment,amount,refunded,refundKey);
                assert.equal((await paymentStatus(payment.paymentId)).refundedAmount,refunded);
                await exportBook(api,platform,token,folder,label,book);
            }
            await fs.writeFile(path.join(folder,'gateway-receipts.json'),JSON.stringify({main:await paymentStatus(diagnosisPayment.paymentId),
                repair:await paymentStatus(repairPayment.paymentId),disputed:await paymentStatus(disputedPayment.paymentId),refund,replay},null,2));
        }
        await fs.writeFile(path.join(folder,'browser-orders.json'),JSON.stringify({draft,main,extra,trial,primary,
            firstPayment:60,additionPayment:140,unauthorizedReadRejected:true,unconfirmedStartRejected:true,
            unpaidStartRejected:true,reportBeforeRepairStartRejected:true,disputed,dispute,refund},null,2));

        async function signIn(role) {
            const ctx = await browser.newContext({ viewport:{width:1240,height:920} });
            ctx.setDefaultTimeout(12000);
            const result = await ctx.request.post(new URL('/fixture/session',web).href,{
                data:{role,key:process.env.REPAIR_FIXTURE_BOOTSTRAP}
            });
            assert.equal(result.status(),204);
            return ctx.newPage();
        }
        async function blocked(name) {
            assert.equal(await merchant.getByRole('button',{name:'确认开始维修施工'}).count(),0);
            // Submit the ordinary form action even when the UI hides it to verify the backend gate.
            await merchant.locator('form').evaluate(form=>{
                const button=document.createElement('button');
                Object.assign(button,{type:'submit',name:'Input.Action',value:'start-repair',id:'fixture-check-start'});
                form.append(button);
                form.requestSubmit(button);
            });
            await merchant.getByRole('alert').getByText(/须经客户确认及付款后才能施工/).waitFor();
            await capture(merchant,name);
            await report();
            await merchant.getByRole('alert').getByText(/超过已付款确认的明细/).waitFor();
            assert.equal(await merchant.getByText('试机凭据',{exact:false}).count(),0);
        }
        async function report() {
            await merchant.getByLabel('加项实际人工分钟').fill('30');
            await merchant.getByLabel('加项用件数').fill('1');
            await merchant.getByLabel('检测及交付记录').fill('上门排查后确认软管开裂，维修后通电排水试机。');
            await press(merchant,'提交试机报告');
        }
        async function pay(page, button, expected) {
            await press(page,button);
            const popup=page.waitForEvent('popup');
            await page.getByRole('link',{name:'打开模拟收银台'}).click();
            const cashier=await popup;
            const paymentId=new URL(cashier.url()).pathname.split('/').at(-1);
            await cashier.getByRole('button',{name:'Success',exact:true}).click();
            await cashier.waitForLoadState();
            await cashier.close();
            await refreshFor(page,expected);
            if(platform)return paymentStatus(paymentId);
        }
        async function api(role,route) {
            assert.equal(role,'merchant');
            const response=await fetch(new URL(route,platform),{headers:{Authorization:`Bearer ${token}`}});
            assert.ok(response.ok,`${route}: HTTP ${response.status}`);
            return response.json();
        }
        async function paymentStatus(paymentId) {
            const response=await fetch(new URL('/api/payments/'+paymentId,gateway));
            assert.ok(response.ok,`MockPay payment HTTP ${response.status}`);
            return response.json();
        }
        async function advance(order,payment,amount) {
            assert.equal(payment.orderKey,order);
            assert.equal(payment.status,'paid');
            const book=await readBook(api,order,payment);
            checkReceipt(book,payment,amount);
            assert.equal(book.total,2);
            return book;
        }
        async function refreshFor(page,expected) {
            for(let attempt=0;attempt<35;attempt++){
                await page.reload();
                if(await page.getByText(expected).count())return;
                await new Promise(resolve=>setTimeout(resolve,200));
            }
            throw Error('Expected sandbox payment did not arrive: '+expected);
        }
        async function capture(page,name) {
            await page.screenshot({path:path.join(folder,name+'.png'),fullPage:true,animations:'disabled'});
            console.log(name);
        }
    } finally {
        await browser.close();
    }
}

async function press(page,name) {
    await page.getByRole('button',{name,exact:true}).click();
    await page.waitForLoadState();
}

async function imageDigest(page,image) {
    assert.ok(await image.evaluate(async img => { await img.decode(); return img.naturalWidth > 0; }));
    const src=await image.getAttribute('src');
    const response=await page.request.get(new URL(src,page.url()).href);
    assert.equal(response.status(),200);
    return createHash('sha256').update(await response.body()).digest('hex');
}

run().catch(error=>{console.error(error.stack);process.exitCode=1;});
