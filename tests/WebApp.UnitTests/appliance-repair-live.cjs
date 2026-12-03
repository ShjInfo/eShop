const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT || 'playwright');

const web = process.env.REPAIR_FIXTURE_WEB;
const artifacts = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
const route = '/demo/appliance-repair';
const orderUrl = (id, desk) => new URL(`${route}/transaction?order=${id}&desk=${desk}`, web).href;
const catalogUrl = quote => new URL(`${route}?quote=${quote}`, web).href;
const proof = {};

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME || undefined });
    try {
        const customer = await signIn('customer');
        const merchant = await signIn('merchant');
        const reviewer = await signIn('reviewer');
        const other = await signIn('other');
        proof.normal = await journey(process.env.REPAIR_FIXTURE_NORMAL_QUOTE, false);
        proof.disputed = await journey(process.env.REPAIR_FIXTURE_DISPUTE_QUOTE, true);
        await fs.writeFile(path.join(artifacts, 'browser-orders.json'), JSON.stringify(proof, null, 2));

        async function signIn(role) {
            const context = await browser.newContext({ viewport: { width: 1240, height: 960 } });
            const login = await context.request.post(new URL('fixture/session', web).href, {
                data: { role, key: process.env.REPAIR_FIXTURE_BOOTSTRAP }
            });
            assert.equal(login.status(), 204, `isolated sign-in for ${role}`);
            return context.newPage();
        }

        async function journey(quote, disputed) {
            const prefix = disputed ? 'disputed' : 'normal';
            await customer.goto(catalogUrl(quote));
            await customer.getByRole('heading', { name: '商汇商品列表' }).waitFor();
            if (!disputed) await capture(customer, '01-card');
            await customer.getByRole('link', { name: '查看详情：空调上门检修', exact: true }).click();
            await customer.getByRole('link', { name: '查看本单报价' }).waitFor();
            if (!disputed) await capture(customer, '02-detail');
            await customer.getByRole('link', { name: '查看本单报价' }).click();
            await customer.getByRole('heading', { name: '核对本单报价' }).waitFor();
            await customer.getByText('¥200.00', { exact: true }).waitFor();
            if (!disputed) await capture(customer, '03-quote');
            if (disputed) {
                await other.goto(customer.url());
                await other.getByRole('alert').waitFor();
                assert.equal(await other.getByRole('button', { name: '确认报价并下单' }).count(), 0);
            }
            await press(customer, '确认报价并下单');
            const main = await customer.locator('#repair-order-key').innerText();
            await pay(customer, '支付原单');
            await customer.getByRole('status').getByText('已付款，待上门').waitFor();
            await merchant.goto(orderUrl(main, 'merchant'));
            await press(merchant, '确认到场并开工');
            await merchant.getByLabel('新增配件件数').fill(disputed ? '2' : '1');
            await merchant.getByLabel('加项原因').fill('排水线路需加装同规格软管');
            await press(merchant, '提交加项报价');
            await merchant.getByText('待客户确认和付款。付款前不可施工或计费。').waitFor();

            if (disputed) await blockedReport('04-unconfirmed');
            await customer.reload();
            await press(customer, '确认加项并生成待付款单');
            const extra = await customer.locator('#repair-extra-key').innerText();
            if (disputed) {
                await merchant.reload();
                await merchant.getByText('客户已确认，待付款。付款前不可施工或计费。').waitFor();
                await blockedReport('05-unpaid');
            }
            await pay(customer, '支付加项');
            await customer.getByText(new RegExp(`加项实付 ¥${disputed ? '160' : '80'}\\.00`)).waitFor();
            await merchant.reload();
            assert.equal(await merchant.getByText('试机凭据', { exact: false }).count(), 0,
                'Refreshing an earlier rejected report after payment must leave the order unreported');
            await fillQuantities(merchant, '30', '1', disputed ? '2' : '1');
            await merchant.getByLabel('试机及交付记录').fill('通电与排水试机通过，记录人工和软管使用量。');
            await press(merchant, '提交试机报告');
            const trial = await merchant.getByText('试机凭据', { exact: false }).locator('output').innerText();
            await customer.reload();
            const result = { quote, main, extra, trial };
            if (!disputed) {
                await press(customer, '确认试机验收');
                await customer.getByRole('status').getByText('已验收并结算').waitFor();
                await capture(customer, '06-normal-complete');
                return result;
            }

            const stale = await customer.context().newPage();
            await stale.goto(customer.url());
            await stale.getByRole('button', { name: '确认试机验收' }).waitFor();
            await reviewer.goto(orderUrl(main, 'reviewer'));
            await reviewer.getByRole('alert').waitFor();
            assert.equal(await reviewer.locator('#repair-order-key').count(), 0);
            await customer.getByLabel('异议说明').fill('试机通过，申报人工时间和加项实际用件有差额。');
            await press(customer, '提交争议并暂停结算');
            await customer.getByText('结算冻结 ¥360.00', { exact: true }).waitFor();
            await press(stale, '确认试机验收');
            await stale.getByRole('alert').waitFor();
            await stale.close();
            assert.equal(await customer.getByRole('button', { name: '确认试机验收' }).count(), 0);
            result.dispute = await customer.getByText('争议编号', { exact: false }).locator('output').innerText();
            await capture(customer, '07-frozen');
            await merchant.goto(orderUrl(main, 'reviewer'));
            await merchant.getByRole('alert').waitFor();
            assert.equal(await merchant.getByRole('button', { name: /确认复核/ }).count(), 0);
            await reviewer.goto(orderUrl(main, 'reviewer'));
            await fillQuantities(reviewer, '20', '1', '1');
            await reviewer.getByLabel('复核决定及依据').fill('人工 20 分钟、原单及加项各用一件。');
            await press(reviewer, '确认复核并按原付款退款');
            await reviewer.getByRole('alert').getByText(/双方凭据/).waitFor();
            await capture(reviewer, '08-review-needs-evidence');
            await customer.getByLabel('本方凭据').fill('通电与排水试机通过，实际人工 20 分钟，额外软管用一件。');
            await press(customer, '提交本方凭据');
            await reviewer.reload();
            await fillQuantities(reviewer, '20', '1', '1');
            await reviewer.getByLabel('复核决定及依据').fill('仍待商家核对。');
            await press(reviewer, '确认复核并按原付款退款');
            await reviewer.getByRole('alert').getByText(/双方凭据/).waitFor();
            await merchant.goto(orderUrl(main, 'merchant'));
            await merchant.getByLabel('本方凭据').fill('核对工时和材料，确认人工 20 分钟，第二件加项软管未使用或交付。');
            await press(merchant, '提交本方凭据');
            await reviewer.reload();
            await reviewer.getByText('客户凭据', { exact: true }).waitFor();
            await reviewer.getByText('商家凭据', { exact: true }).waitFor();
            await fillQuantities(reviewer, '20', '1', '1');
            await reviewer.getByLabel('复核决定及依据').fill('核对双方凭据，原单未发生人工 10 分钟，加项一件未使用，各按原付款退差额。');
            await press(reviewer, '确认复核并按原付款退款');
            await refreshFor(reviewer, /原单实付 ¥200\.00 · 预收余额 ¥0\.00 · 原路已退 ¥20\.00/);
            await refreshFor(reviewer, /加项实付 ¥160\.00 · 预收余额 ¥0\.00 · 原路已退 ¥80\.00/);
            await press(reviewer, '核对退款到账并关闭争议');
            await reviewer.getByRole('status').getByText('争议已关闭').waitFor();
            await capture(reviewer, '09-review-closed');
            await customer.reload();
            await customer.getByText(/原单实付 .*原路已退 ¥20\.00/).waitFor();
            await customer.getByText(/加项实付 .*原路已退 ¥80\.00/).waitFor();
            await capture(customer, '10-customer-refunds');
            return result;

            async function blockedReport(name) {
                await fillQuantities(merchant, '30', '1', '2');
                await merchant.getByLabel('试机及交付记录').fill('尝试登记未付款的加项用量，应由后台拦截。');
                await press(merchant, '提交试机报告');
                await merchant.getByRole('alert').getByText(/超过已付款确认的明细/).waitFor();
                assert.equal(await merchant.getByText('试机凭据', { exact: false }).count(), 0);
                await capture(merchant, name);
            }
        }

        async function pay(page, button) {
            await press(page, button);
            const opening = page.waitForEvent('popup');
            await page.getByRole('link', { name: '打开模拟收银台' }).click();
            const cashier = await opening;
            await cashier.getByRole('button', { name: 'Success', exact: true }).click();
            await cashier.waitForLoadState();
            await cashier.close();
            await refreshFor(page, button === '支付原单' ? /原单实付 ¥200\.00/ : /加项实付 ¥(?:80|160)\.00/);
        }

        async function refreshFor(page, text) {
            for (let attempt = 0; attempt < 35; attempt++) {
                await page.reload();
                if (await page.getByText(text).count()) return;
                await new Promise(resolve => setTimeout(resolve, 200));
            }
            throw new Error(`Order page never showed ${text}`);
        }

        async function press(page, name) {
            await page.getByRole('button', { name, exact: true }).click();
            await page.waitForLoadState();
        }

        async function fillQuantities(page, labor, original, added) {
            await page.getByLabel('确认已到场').check();
            await page.getByLabel('实际人工分钟').fill(labor);
            await page.getByLabel('原单用件数').fill(original);
            await page.getByLabel('加项用件数').fill(added);
        }

        async function capture(page, name) {
            await page.screenshot({ path: path.join(artifacts, `${name}.png`), fullPage: true, animations: 'disabled' });
            console.log(name);
        }
    } finally {
        await browser.close();
    }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
