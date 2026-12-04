const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT);

const base = process.env.REPAIR_FIXTURE_WEB;
const test = JSON.parse(process.env.SERVICE_FULFILLMENT_CASE);
const delegation = test.code === 'S20';
const folder = path.join(process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS, 'web');
const photo = Buffer.from(test.photo, 'base64');

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME });
    await fs.mkdir(folder, { recursive: true });
    try {
        const buyer = await session('customer');
        const seller = await session('merchant');
        await walk(test.normal, false);
        await walk(test.missing, true);

        async function walk(order, incomplete) {
            await open(buyer, order, false);
            const lines = await buyer.locator('[data-fulfillment-line]').evaluateAll(rows => rows.map(row => row.dataset.fulfillmentLine));
            if (delegation) {
                const material = buyer.locator('form').filter({ has: buyer.locator('button[value="Material"]') });
                await material.getByRole('checkbox').check();
                await upload(material, 'fixture.txt', 'text/plain', Buffer.from('模拟委托材料'));
                await act(buyer, 'Material');
                if (!incomplete) await screenshot(buyer, '01-customer.png');
            }
            for (const line of incomplete && !delegation ? lines.slice(0, -1) : lines) {
                await open(seller, order, true);
                await act(seller, 'Handoff', line);
                await open(buyer, order, false);
                await act(buyer, 'Confirm', line);
                await open(seller, order, true);
                if (delegation) await download(seller, '[data-custody="material"]', Buffer.from('模拟委托材料'));
                await act(seller, 'Work', line);
                if (delegation && incomplete) break;
                const action = delegation ? 'Receipt' : 'Photo';
                const file = section(seller, line).locator('form').filter({ has: seller.locator(`button[value="${action}"]`) });
                await upload(file, delegation ? 'receipt.txt' : 'point.png', delegation ? 'text/plain' : 'image/png',
                    delegation ? Buffer.from('模拟受理回执') : photo);
                await act(seller, action, line);
                if (!incomplete) await screenshot(seller, '02-worker.png');
                await section(seller, line).getByRole('textbox', { name: '履约结果' }).fill('模拟履约已完成，附上本单凭据');
                await act(seller, 'Report', line);
                await open(buyer, order, false);
                await download(buyer, delegation ? '[data-custody="receipt"]' :
                    `[data-fulfillment-line="${line}"] [data-custody="photo"]`, delegation ? Buffer.from('模拟受理回执') : photo);
                if (!incomplete && !delegation) await screenshot(buyer, '01-customer.png');
                if (!incomplete) await screenshot(buyer, '03-accept.png');
                await act(buyer, 'Accept', line);
            }
            await open(buyer, order, false);
            if (incomplete) {
                assert.equal(await buyer.locator('button[value="Settle"]').count(), 0);
                await screenshot(buyer, '04-missing.png');
            } else {
                await act(buyer, 'Settle');
                assert.match(await buyer.locator('#fulfillment-status').innerText(), /已结算/);
                await screenshot(buyer, '05-settled.png');
            }
        }

        async function session(role) {
            const context = await browser.newContext({ viewport: { width: 1080, height: 900 } });
            const login = await context.request.post(new URL('/fixture/session', base).href,
                { data: { role, key: process.env.REPAIR_FIXTURE_BOOTSTRAP } });
            assert.equal(login.status(), 204);
            return context.newPage();
        }
    } finally { await browser.close(); }
}

const section = (page, line) => page.locator(`[data-fulfillment-line="${line}"]`);
async function open(page, order, worker) {
    const response = await page.goto(new URL(`/user/service-orders/1/${order}/${worker ? 'worker' : 'customer'}`, base).href);
    assert.equal(response.status(), 200);
    await page.locator('#fulfillment-status').waitFor();
}
async function act(page, action, line) {
    const target = line ? section(page, line) : page;
    await Promise.all([page.waitForNavigation(), target.locator(`button[value="${action}"]`).click()]);
    const problem = page.getByRole('alert');
    if (await problem.count()) throw new Error(await problem.innerText());
}
const upload = (form, name, mimeType, buffer) => form.locator('input[type=file]').setInputFiles({ name, mimeType, buffer });
async function download(page, selector, expected) {
    const [file] = await Promise.all([page.waitForEvent('download'), page.locator(selector).click()]);
    assert.deepEqual(await fs.readFile(await file.path()), expected);
}
const screenshot = (page, file) => page.screenshot({ path: path.join(folder, file), fullPage: true });

run().catch(error => { console.error(error.stack); process.exitCode = 1; });
