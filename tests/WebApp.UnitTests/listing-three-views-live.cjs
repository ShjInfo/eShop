const assert = require('node:assert/strict');
const fs = require('node:fs/promises');
const path = require('node:path');
const { chromium } = require(process.env.ESHOP_TEST_REPAIR_PLAYWRIGHT || 'playwright');

const origin = process.env.REPAIR_FIXTURE_WEB;
const artifacts = process.env.ESHOP_TEST_REPAIR_BROWSER_ARTIFACTS;
const templates = JSON.parse(process.env.LISTING_FIXTURE_TEMPLATES);
const examplePhotos = { G08: 'demo-food-hot-dish.jpg', S25: 'demo-rental-audio-kit.jpg' };

async function run() {
    const browser = await chromium.launch({ executablePath: process.env.ESHOP_TEST_REPAIR_CHROME });
    const receipts = [];
    try {
        const context = await browser.newContext({ viewport: { width: 1180, height: 870 }, reducedMotion: 'reduce' });
        const login = await context.request.post(new URL('/fixture/session', origin).href, {
            data: { role: 'merchant', key: process.env.REPAIR_FIXTURE_BOOTSTRAP }
        });
        assert.equal(login.status(), 204);
        const page = await context.newPage();
        page.setDefaultTimeout(12000);
        await fs.mkdir(path.join(artifacts, 'web'), { recursive: true });
        for (const template of templates) {
            let receipt;
            try { receipt = await verifyTemplate(page, template); }
            catch (error) {
                await page.screenshot({ path: path.join(artifacts, 'web', template.code, 'failure.png'), fullPage: true });
                await fs.writeFile(path.join(artifacts, 'web', template.code, 'failure.txt'),
                    page.url() + '\n' + await page.locator('body').innerText());
                throw error;
            }
            receipts.push(receipt);
            await fs.writeFile(path.join(artifacts, 'web-receipts.json'), JSON.stringify(receipts, null, 2));
            console.log('Web PASS', receipt.code, receipt.draftKey, receipt.second);
        }
    } finally { await browser.close(); }
}

async function verifyTemplate(page, { code, example }) {
    const directory = path.join(artifacts, 'web', code);
    await fs.mkdir(directory, { recursive: true });
    const title = `${code} · ${example}`;
    await page.goto(new URL(`/operations/listing-templates?template=${code}`, origin).href);
    await page.getByLabel('上架名称').fill(title);
    const fields = await page.locator('[name^="Field."]').evaluateAll(nodes => nodes.map(node => ({
        name: node.name, type: node.type, min: Number(node.min), value: node.value,
        choice: node.tagName === 'SELECT' ? node.options[1]?.value : undefined
    })));
    const values = code === 'G08'
        ? { price: '18', dish_portion: '每盘 300 克', ingredients: '番茄、鸡蛋', allergens: '含鸡蛋', availability: '11:00–20:00' }
        : code === 'S25' ? { rental_days: '2', rental_fee: '240', deposit: '500', acceptance: '归还时双方确认配件和功能' }
        : code === 'S29' ? { quantity:'2',unit_fee:'28.50',scope:'棉质衬衫，按原件干洗',
            handover:'逐件挂牌、登记原状瑕疵、双方确认',delivery:'逐件洗护，按原编号交还验收' } : {};
    for (const field of fields) {
        const input = page.locator(`[name="${field.name}"]`);
        if (field.choice) await input.selectOption(field.choice);
        else await input.fill(values[field.name.slice(6)] ?? (field.type === 'number' ? String(Math.max(12, field.min))
            : field.type === 'date' ? '2026-12-21' : `隔离样例 ${code}`));
    }
    await page.getByRole('button', { name: /保存(服务约定)?草稿/ }).click();
    await page.getByRole('status').getByText('本店草稿已保存。').waitFor();
    const draftKey = new URL(page.url()).searchParams.get('draft');
    assert.ok(draftKey);
    const editor = page.url();
    const galleryLink = () => page.getByRole('link', { name: '编辑草稿图集', exact: true });
    const radios = page.locator('input[name="Primary"]');
    const selected = page.locator('input[name="Primary"]:checked');
    await galleryLink().click();
    await upload('A');
    await radios.first().waitFor();
    const first = await selected.inputValue();

    const priority = code === 'G08' || code === 'S25';
    if (priority) await checkScreens(first, 'before-');
    await page.goto(editor);
    await galleryLink().click();
    const sample = page.getByRole('button', { name: '添加到图集' });
    if (await sample.count()) await sample.first().click();
    else await upload('B');
    await radios.nth(1).waitFor();
    assert.equal(await selected.inputValue(), first, `${code} retained primary when adding`);
    const second = await radios.nth(1).inputValue();
    assert.notEqual(first, second);
    await radios.nth(1).check();
    await page.getByRole('button', { name: '保存图集' }).click();
    await page.getByRole('status').getByText('已保存。').waitFor();
    await page.reload();
    assert.equal(await selected.inputValue(), second);
    await checkScreens(second, '');
    return { code, draftKey, title, first, second };

    async function upload(variant) {
        const source = examplePhotos[code];
        const data = await page.evaluate(async ({ source, code, variant }) => {
            const canvas = document.createElement('canvas');
            canvas.width = canvas.height = 480;
            const paint = canvas.getContext('2d');
            paint.fillStyle = variant === 'A' ? '#274c62' : '#733b50';
            paint.fillRect(0, 0, 480, 480);
            if (source) {
                const image = new Image();
                image.src = '/images/' + source;
                await image.decode();
                paint.drawImage(image, 25, 25, 430, 430);
            }
            paint.fillStyle = '#162629';
            paint.fillRect(25, 365, 300, 65);
            paint.fillStyle = '#fff';
            paint.font = '26px sans-serif';
            paint.fillText(`隔离测试 ${code} ${variant}`, 44, 406);
            return canvas.toDataURL('image/png').split(',')[1];
        }, { source, code, variant });
        await page.locator('input[type=file][name=Image]').setInputFiles({
            name: `${code}-fixture-${variant}.png`, mimeType: 'image/png', buffer: Buffer.from(data, 'base64')
        });
        await page.getByRole('button', { name: '上传图片' }).click();
        await page.getByRole('status').getByText('已保存。').waitFor();
    }

    async function checkScreens(cover, prefix) {
        await page.goto(editor);
        assert.equal(await page.getByLabel('上架名称').inputValue(), title);
        await checkImage('.listing-editor-cover', cover);
        await screenshot(prefix + '01-editor');
        await page.getByRole('link', { name: '预览方卡和详情' }).click();
        await page.getByRole('heading', { name: title, exact: true }).waitFor();
        await checkImage('.draft-preview-card img', cover);
        await screenshot(prefix + '02-square-card');
        await page.getByRole('link', { name: code.startsWith('I') ? '信息详情' : '商品详情', exact: true }).click();
        await checkImage('.draft-preview-detail img', cover);
        if (code === 'S29') assert.match(await page.locator('.draft-preview-detail').innerText(), /每件费用[^\r\n]*28\.50/);
        assert.equal(await page.getByRole('heading', { name: title, exact: true }).count(), 1);
        assert.equal(await page.locator('.draft-preview-detail').getByRole('button', { name: /下单|付款/ }).count(), 0);
        await screenshot(prefix + '03-detail');
    }

    async function checkImage(selector, key) {
        const locator = page.locator(selector);
        assert.ok((await locator.getAttribute('src')).endsWith(`/${draftKey}/${key}`), `${code} ${selector} uses the same draft primary`);
        assert.equal(await locator.evaluate(async image => { await image.decode(); return image.naturalWidth > 0; }), true);
        const bounds = await locator.boundingBox();
        assert.ok(bounds && Math.abs(bounds.width - bounds.height) <= 1, `${code} ${selector} keeps the cover square`);
    }

    function screenshot(name) {
        return page.screenshot({ path: path.join(directory, name + '.png'), fullPage: true, animations: 'disabled' });
    }
}

run().catch(error => { console.error(error); process.exitCode = 1; });
