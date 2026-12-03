const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT || 'playwright');

const web = process.env.REPAIR_FIXTURE_WEB;
const directory = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
const listing = '/demo/housing-referral';
const commission = '另行确认并生成佣金订单';
const url = (route, data) => new URL(`${route}?${new URLSearchParams(data)}`, web).href;
const orderUrl = (quote, desk, values = {}) => url(listing + '/transaction', { quote, desk, ...values });

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME || undefined });
    try {
        const buyer = await signIn('customer');
        const landlord = await signIn('landlord');
        const merchant = await signIn('merchant');
        const reviewer = await signIn('reviewer');

        const intent = await baseJourney(process.env.HOUSING_INTENT_QUOTE, true);
        await shot(buyer, '04-viewing-no-commission');
        await submitMaterial(intent, 'Intent', 'INTENT-HOME', '双方仅表达租房意向，未签订正式租约。');
        await openReview(intent);
        await reviewer.getByLabel('核验说明').fill('仅有意向书，未形成正式租约。');
        await press(reviewer, '核验正式成交');
        await reviewer.getByRole('alert').getByText(/意向书.*不能触发收费/).waitFor();
        await shot(reviewer, '05-intent-blocked');
        await buyer.goto(orderUrl(intent.quote, 'customer'));
        await noCommission();

        const formal = await baseJourney(process.env.HOUSING_FORMAL_QUOTE, true);
        await submitMaterial(formal, 'ExecutedLease', 'LEASE-HOME', '隔离样例。房东及租客就城北两居住宅正式签订租赁合同。');
        await openReview(formal);
        await reviewer.getByLabel('核验说明').fill('已核对同份材料、签约双方、房源标的和看房验收记录。');
        await press(reviewer, '核验正式成交');
        await buyer.goto(orderUrl(formal.quote, 'customer'));
        await buyer.getByRole('button', { name: commission }).waitFor();
        await buyer.getByText('尚无佣金订单').waitFor();
        await shot(buyer, '06-verified-no-charge');

        const stale = await buyer.context().newPage();
        await stale.goto(buyer.url());
        await startDispute(formal, '核对正式租约与原看房服务的对应关系。');
        await press(stale, commission);
        await stale.getByRole('alert').getByText(/存在争议/).waitFor();
        await stale.close();
        await noCommission();
        await shot(buyer, '07-commission-frozen');
        await addDisputeEvidence(formal, '看房已验收，请核对签约材料。', '该房源与正式租约对应已验收的看房服务。');
        await reviewer.getByLabel('处理决定及依据').fill('看房服务已验收，保留基础费，正式租约按原核验记录办理。');
        await press(reviewer, '维持基础费并关闭争议');
        await reviewer.getByText('争议已关闭', { exact: true }).waitFor();
        await buyer.goto(orderUrl(formal.quote, 'customer'));
        await buyer.getByText('尚无佣金订单').waitFor();
        await press(buyer, commission);
        formal.resultOrder = await key(buyer, 'referral-result-key');
        await buyer.getByText(/佣金实付 ¥0\.00/).waitFor();
        await pay(buyer, '支付成交佣金', /佣金实付 ¥900\.00/);
        await press(buyer, '确认结算成交佣金');
        await buyer.getByText(/佣金实付 ¥900\.00 · 已结算 ¥900\.00/).waitFor();
        await shot(buyer, '08-formal-commission-paid');

        const unfulfilled = await baseJourney(process.env.HOUSING_REFUND_QUOTE, false);
        await startDispute(unfulfilled, '已付款，商家仍未安排看房。');
        await addDisputeEvidence(unfulfilled, '约定期限内未看到房屋，也未收到可验收的看房记录。', '未安排看房，也没有可提交的看房凭据。');
        await reviewer.getByLabel('处理决定及依据').fill('核对尚无交付凭据，验证期限内不能提前退款。');
        await press(reviewer, '批准基础费原路退款');
        await reviewer.getByRole('alert').getByText(/仍在期限内/).waitFor();
        await shot(reviewer, '09-before-deadline-blocked');
        const ticket = process.env.HOUSING_CLOCK_PROOF;
        await fs.writeFile(path.join(directory, `${ticket}.request`), 'advance isolated time past the agreed deadline');
        await eventually(async () => fs.access(path.join(directory, `${ticket}.ready`)).then(() => true, () => false));
        await reviewer.getByLabel('处理决定及依据').fill('服务期限已过，双方确认没有安排看房及可验收凭据。原路全额退基础费。');
        await press(reviewer, '批准基础费原路退款');
        const requestedRefund = new URL(reviewer.url()).searchParams.get('refund');
        assert.ok(requestedRefund);
        await press(reviewer, '查询或重试原路退款');
        assert.equal(new URL(reviewer.url()).searchParams.get('refund'), requestedRefund);
        await buyer.goto(orderUrl(unfulfilled.quote, 'customer'));
        await eventually(async () => {
            await buyer.reload();
            return (await buyer.getByText(/基础费实付 ¥100\.00 · 已结算 ¥0\.00 · 原路已退 ¥100\.00/).count()) > 0;
        });
        await press(reviewer, '核对退款到账并结案');
        await reviewer.getByText('争议已关闭', { exact: true }).waitFor();
        unfulfilled.refundKey = await key(reviewer, 'referral-refund-key');
        assert.equal(unfulfilled.refundKey, requestedRefund);
        await shot(reviewer, '10-refund-closed');
        await buyer.reload();
        await shot(buyer, '11-customer-refund');
        await fs.writeFile(path.join(directory, 'housing-orders.json'), JSON.stringify({ intent, formal, unfulfilled }, null, 2));

        async function signIn(role) {
            const context = await browser.newContext({ viewport: { width: 1220, height: 950 }, reducedMotion: 'reduce' });
            const response = await context.request.post(new URL('fixture/session', web).href,
                { data: { role, key: process.env.REPAIR_FIXTURE_BOOTSTRAP } });
            assert.equal(response.status(), 204, role);
            return context.newPage();
        }

        async function baseJourney(quote, fulfill) {
            await buyer.goto(url(listing, { quote }));
            await buyer.getByRole('link', { name: '查看详情：住宅租房中介 · 城北两居' }).click();
            await buyer.getByRole('link', { name: '查看本单中介报价' }).click();
            await buyer.getByText(/看房服务截止.*北京时间/).waitFor();
            await buyer.getByText('待房东本人确认委托').waitFor();
            assert.ok(await buyer.getByRole('button', { name: '确认基础费及佣金条件' }).isDisabled());
            if (quote === process.env.HOUSING_INTENT_QUOTE) await shot(buyer, '01-unconfirmed-authorization');
            await landlord.goto(orderUrl(quote, 'landlord'));
            await press(landlord, '确认房源引荐委托');
            await landlord.getByRole('status').getByText('房东已确认委托').waitFor();
            if (quote === process.env.HOUSING_INTENT_QUOTE) await shot(landlord, '02-landlord-authorization');
            await buyer.reload();
            await press(buyer, '确认基础费及佣金条件');
            await press(buyer, '生成100元基础费订单');
            const baseOrder = await key(buyer, 'referral-base-key');
            await pay(buyer, '支付基础引荐费', /基础费实付 ¥100\.00/);
            if (quote === process.env.HOUSING_INTENT_QUOTE) await shot(buyer, '03-base-payment');
            const result = { quote, baseOrder };
            if (fulfill) {
                await merchant.goto(orderUrl(quote, 'merchant'));
                await merchant.getByLabel('看房服务记录').fill('房东已授权。已安排城北两居现场看房一次，由客户确认服务。');
                await press(merchant, '提交看房凭据');
                await buyer.reload();
                await press(buyer, '确认看房验收');
                await buyer.getByText(/基础费实付 ¥100\.00 · 已结算 ¥100\.00/).waitFor();
                result.proofKey = await key(buyer, 'referral-proof-key');
                await noCommission();
            }
            return result;
        }

        async function submitMaterial(result, kind, reference, content) {
            await merchant.goto(orderUrl(result.quote, 'merchant'));
            await merchant.getByLabel('材料类型').selectOption(kind);
            await merchant.getByLabel('合同或意向书编号').fill(reference);
            await merchant.getByLabel('签署时间（含时区）').fill(new Date().toISOString());
            await merchant.getByLabel('签约材料正文').fill(content);
            await press(merchant, '保存签约材料');
            const link = merchant.getByRole('link', { name: new RegExp(reference) });
            const location = new URL(await link.getAttribute('href'), web);
            result.evidenceKey = location.searchParams.get('material');
            assert.ok(result.evidenceKey);
            const target = { order: result.baseOrder, material: result.evidenceKey };
            await reviewer.goto(orderUrl(result.quote, 'reviewer', target));
            await reviewer.getByRole('alert').waitFor();
            await buyer.goto(orderUrl(result.quote, 'customer', target));
            assert.equal(await buyer.locator('pre').textContent(), content);
            await press(buyer, '确认已查阅这份材料');
            await landlord.goto(orderUrl(result.quote, 'landlord', target));
            assert.equal(await landlord.locator('pre').textContent(), content);
            await press(landlord, '确认已查阅这份材料');
            result.digest = await landlord.locator('p.muted output').innerText();
        }

        async function openReview(result) {
            await reviewer.goto(orderUrl(result.quote, 'reviewer', { order: result.baseOrder, material: result.evidenceKey }));
            assert.equal(await reviewer.locator('p.muted output').innerText(), result.digest);
        }

        async function noCommission() {
            await buyer.getByText('尚无佣金订单').waitFor();
            assert.equal(await buyer.getByRole('button', { name: commission }).count(), 0);
        }

        async function startDispute(result, reason) {
            await buyer.getByLabel('争议说明').fill(reason);
            await press(buyer, '提交争议并冻结');
            await buyer.getByText('争议处理中，收费与结算已冻结').waitFor();
            result.disputeKey = await key(buyer, 'referral-dispute-key');
        }

        async function addDisputeEvidence(result, clientEvidence, shopEvidence) {
            await buyer.getByLabel('本方凭据').fill(clientEvidence);
            await press(buyer, '提交本方凭据');
            await merchant.goto(orderUrl(result.quote, 'merchant'));
            await merchant.getByLabel('本方凭据').fill(shopEvidence);
            await press(merchant, '提交本方凭据');
            await reviewer.goto(orderUrl(result.quote, 'reviewer', { order: result.baseOrder }));
            await reviewer.getByText(new RegExp(shopEvidence)).waitFor();
        }

        async function pay(page, button, paid) {
            await press(page, button);
            const popup = page.waitForEvent('popup');
            await page.getByRole('link', { name: '打开模拟收银台' }).click();
            const cashier = await popup;
            await press(cashier, 'Success');
            await cashier.close();
            await eventually(async () => {
                await page.goto(page.url());
                return (await page.getByText(paid).count()) > 0;
            });
        }

        async function eventually(check) {
            for (let attempt = 0; attempt < 40; attempt++) {
                if (await check()) return;
                await new Promise(resolve => setTimeout(resolve, 150));
            }
            throw new Error('Isolated state did not arrive.');
        }

        async function press(page, name) {
            await page.getByRole('button', { name, exact: true }).click();
            await page.waitForLoadState();
        }

        async function key(page, id) { return page.locator(`#${id}`).innerText(); }
        async function shot(page, name) {
            await page.screenshot({ path: path.join(directory, `${name}.png`), fullPage: true, animations: 'disabled' });
            console.log(name);
        }
    } finally {
        await browser.close();
    }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
