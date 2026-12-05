const assert = require('node:assert/strict');
const { randomUUID } = require('node:crypto');
const fs = require('node:fs/promises');
const path = require('node:path');

const api = new URL(process.env.LISTING_FIXTURE_API);
const web = new URL(process.env.LISTING_FIXTURE_WEB);
const key = process.env.ESHOP_TEST_INFORMATION_KEY;
const folder = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
const infoHeaders = { 'X-Information-Fixture': key };
const examples = [
    ['housing-offer', '仓库出租'], ['housing-wanted', '求租商铺'], ['job-opening', '招聘装卸工'],
    ['job-wanted', '求职周末场务'], ['used-goods', '闲置书桌转让'], ['recycling', '旧手机回收']
];
const region = '371083';

async function apiRequest(route, method = 'GET', actor) {
    return fetch(new URL(route, api), { method, headers: actor ? { Authorization: 'Bearer ' + actor } : infoHeaders });
}

async function runWeb(fixture) {
    const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT);
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME, headless: true });
    async function pageFor(role) {
        const context = await browser.newContext({ locale: 'zh-CN', reducedMotion: 'reduce', viewport: { width: 1180, height: 920 } });
        const session = await context.request.post(new URL('/fixture/session', web).href, {
            data: { Role: role, Key: process.env.REPAIR_FIXTURE_BOOTSTRAP }
        });
        assert.equal(session.status(), 204);
        return context.newPage();
    }
    try {
        const run = randomUUID().slice(0, 6);
        const owner = await pageFor('merchant');
        const guest = await pageFor('customer');
        const home = await owner.goto(web.href);
        assert.equal(home.status(), 200);
        await owner.getByRole('link', { name: '便民信息', exact: true }).click();
        assert.equal(new URL(owner.url()).pathname, '/local-listings');
        for (const [index, [category, example]] of examples.entries()) {
            const code = 'I' + String(index + 1).padStart(2, '0');
            const directory = path.join(folder, 'web', code);
            await fs.mkdir(directory, { recursive: true });
            const list = new URL(`/local-listings?region=${region}&category=${category}`, web).href;
            const title = code + ' ' + example + ' · Web 撤回样例 ' + run;
            const expiryTitle = code + ' ' + example + ' · Web 到期样例 ' + run;
            const screenshot = (page, file) => page.screenshot({ path: path.join(directory, file), fullPage: true });

            async function publish(text, days) {
                await owner.goto(list);
                await owner.getByRole('link', { name: '发布信息' }).click();
                await owner.getByLabel('标题').fill(text);
                await owner.getByLabel('地区行政编码').fill(region);
                await owner.getByLabel('片区或地点').fill('测试片区');
                await owner.getByLabel('可联系时段').fill('周六上午');
                await owner.getByLabel('说明').fill('隔离测试信息，参考价用于联系');
                await owner.getByLabel('参考价起').fill('50');
                await owner.getByLabel('参考价止').fill('60');
                await owner.getByLabel('单位').selectOption({ index: 1 });
                await owner.getByLabel('有效天数').fill(String(days));
                if (fixture.grants[category]) {
                    if (category === 'recycling') await owner.getByLabel('发布身份').selectOption('collector');
                    await owner.getByLabel('授权主体').fill('隔离测试发布主体');
                    await owner.getByLabel('平台审核授权编号').fill(fixture.grants[category]);
                }
                await owner.getByRole('button', { name: '发布信息' }).click();
                try {
                    await owner.getByRole('heading', { name: text }).waitFor({ timeout: 12000 });
                } catch (error) {
                    throw new Error(`${code} publish result: ${await owner.getByRole('alert').allTextContents()}`, { cause: error });
                }
                return new URL(owner.url()).pathname.split('/').at(-1);
            }

            const id = await publish(title, 2);
            await screenshot(owner, '01-published.png');
            await guest.goto(list);
            await guest.getByRole('link', { name: new RegExp(title) }).waitFor();
            await screenshot(guest, '02-public-list.png');
            await guest.getByRole('link', { name: new RegExp(title) }).click();
            await guest.getByText('参考价 ¥50–60', { exact: false }).waitFor();
            assert.equal(await guest.getByRole('button', { name: /下单|购买|加入购物车|付款/ }).count(), 0);
            await guest.getByRole('button', { name: '联系发布者' }).click();
            await guest.getByText('联系人申请待确认', { exact: false }).waitFor();
            await screenshot(guest, '03-contact.png');

            const root = '/api/local-listings/' + id;
            const replay = await apiRequest(root + '/contact', 'POST', fixture.visitor);
            assert.equal(replay.status, 200);
            const contact = await replay.json();
            assert.equal(contact.state, 'Pending');
            for (const action of ['withdraw', 'checkout', 'payment'])
                assert.equal((await apiRequest(root + '/' + action, 'POST', fixture.visitor)).status, 404);

            await owner.getByRole('link', { name: '我的发布' }).click();
            const record = owner.locator('article').filter({ has: owner.getByRole('heading', { name: title, exact: true }) });
            await record.getByRole('button', { name: '撤回信息' }).click();
            await record.getByText('已撤回', { exact: false }).waitFor();
            await screenshot(owner, '04-withdrawn.png');
            await guest.goto(new URL('/local-listings/' + id, web).href);
            await guest.getByText('该信息已停止公开', { exact: false }).waitFor();
            assert.equal(await guest.getByRole('heading', { name: title }).count(), 0);
            assert.equal((await apiRequest(root)).status, 404);
            assert.equal((await apiRequest(root + '/contact', 'POST', fixture.visitor)).status, 404);

            const expiredId = await publish(expiryTitle, 1);
            await guest.goto(list);
            assert.equal(await guest.getByRole('link', { name: new RegExp(title) }).count(), 0);
            await guest.getByRole('link', { name: new RegExp(expiryTitle) }).waitFor();
            const expired = await (await apiRequest('/api/local-listings/' + expiredId)).json();
            const changed = await apiRequest('/fixture/information/clock?at=' + encodeURIComponent(expired.expiresAt), 'POST');
            assert.equal(changed.status, 204);
            await guest.goto(new URL('/local-listings/' + expiredId, web).href);
            await guest.getByText('该信息已停止公开', { exact: false }).waitFor();
            assert.equal(await guest.getByRole('heading', { name: expiryTitle }).count(), 0);
            assert.equal((await apiRequest(`/api/local-listings/${expiredId}`)).status, 404);
            await screenshot(guest, '05-expired-detail.png');
            await guest.goto(list);
            assert.equal(await guest.getByRole('link', { name: new RegExp(expiryTitle) }).count(), 0);
            assert.equal(await guest.getByRole('link', { name: new RegExp(title) }).count(), 0);
            await screenshot(guest, '06-expired-list.png');
            assert.equal((await apiRequest(`/api/local-listings/${expiredId}/contact`, 'POST', fixture.visitor)).status, 404);
            await owner.getByRole('link', { name: '我的发布' }).click();
            await owner.locator('article').filter({ has: owner.getByRole('heading', { name: expiryTitle, exact: true }) })
                .getByText('已到期', { exact: false }).waitFor();
            await screenshot(owner, '07-expired-mine.png');
            await fs.writeFile(path.join(directory, 'receipt.json'), JSON.stringify({
                code, listing: id, expiring: expiredId, contact: contact.id, expiresAt: expired.expiresAt,
                unauthorizedWithdraw: 404, checkout: 404, payment: 404, withdrawnContact: 404, expiredContact: 404, withdrawnDetail: 404
            }));
            process.stdout.write(`Web ${code} ${id} ${expiredId}\n`);
        }
    } finally { await browser.close(); }
}

async function run() {
    assert.equal(api.hostname, '127.0.0.1');
    assert.equal(web.hostname, '127.0.0.1');
    const response = await apiRequest('/fixture/information');
    assert.equal(response.status, 200);
    const fixture = await response.json();
    if (process.env.ESHOP_TEST_INFORMATION_CLIENT === 'web') {
        await runWeb(fixture);
    } else {
        await fs.writeFile(path.join(folder, 'web-receipts.json'), JSON.stringify(examples.map((_, index) => ({
            code: 'I' + String(index + 1).padStart(2, '0')
        }))));
        process.env.LISTING_FIXTURE_TOKEN = fixture.publisher;
        process.env.LISTING_FIXTURE_INFORMATION_NATIVE = [fixture.visitor, key,
            Buffer.from(JSON.stringify(fixture.grants)).toString('base64')].join('|');
        await require('./listing-three-views-native.cjs');
    }
}
run().catch(error => { console.error(error); process.exitCode = 1; });
